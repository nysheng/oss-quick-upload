using System.Security.Cryptography;
using System.Text;
using Aliyun.OSS;
using Aliyun.OSS.Common;
using OssQuickUpload.Core.Config;

namespace OssQuickUpload.Core.Oss;

internal sealed record OssObjectInfo(string Key, long Size, DateTime LastModified);

/// <summary>
/// 所有 OSS 交互都收敛在这里，界面层不直接碰 SDK。
/// 每次操作现构建 client：凭证只在需要时解密，不长期驻留内存。
/// </summary>
internal sealed class OssService
{
    private readonly AppConfig _config;
    private readonly string _secret;

    private OssService(AppConfig config, string secret)
    {
        _config = config;
        _secret = secret;
    }

    /// <summary>配置不完整或密钥解不开时返回 null，调用方负责提示用户去设置。</summary>
    public static OssService? TryCreate(AppConfig config, out string error)
    {
        error = string.Empty;

        if (!config.IsOssConfigured)
        {
            error = "尚未配置 OSS 连接信息，请先在【设置】中填写。";
            return null;
        }

        if (!CredentialProtector.TryUnprotect(config.EncryptedAccessKeySecret, out string secret)
            || string.IsNullOrEmpty(secret))
        {
            error = "AccessKeySecret 解密失败。配置可能来自其他电脑或其他 Windows 用户，请重新填写。";
            return null;
        }

        if (string.IsNullOrEmpty(config.ResolveRegion()))
        {
            error = $"无法从 Endpoint 推导区域：{config.Endpoint}\n"
                  + "请填写形如 oss-cn-chengdu.aliyuncs.com 的地址。";
            return null;
        }

        return new OssService(config, secret);
    }

    private OssClient CreateClient()
    {
        var conf = new ClientConfiguration
        {
            // V4 签名（更安全，且预签名 URL 上限正好是需求要的 7 天）
            SignatureVersion  = SignatureVersion.V4,
            ConnectionTimeout = 5 * 60 * 1000,   // 大文件分片，单请求给足时间
            MaxErrorRetry     = 3,
        };

        string endpoint = NormalizeEndpoint(_config.Endpoint);
        var client = new OssClient(endpoint, _config.AccessKeyId, _secret, conf);

        // V4 签名必须指定 region，否则签名校验不过
        client.SetRegion(_config.ResolveRegion());
        return client;
    }

    private static string NormalizeEndpoint(string endpoint)
    {
        string e = endpoint.Trim().TrimEnd('/');
        return e.Contains("://", StringComparison.Ordinal) ? e : "https://" + e;
    }

    // ------------------------------------------------------------------
    // 连接测试
    // ------------------------------------------------------------------

    /// <summary>用一次 ListObjects(MaxKeys=1) 验证配置，错误码原样返回便于排查。</summary>
    public (bool Ok, string Message) TestConnection()
    {
        try
        {
            var client = CreateClient();
            client.ListObjects(new ListObjectsRequest(_config.Bucket)
            {
                Prefix  = _config.NormalizedPrefix(),
                MaxKeys = 1,
            });
            return (true, "连接成功，配置可用。");
        }
        catch (OssException ex)
        {
            return (false, DescribeOssError(ex));
        }
        catch (Exception ex)
        {
            return (false, $"连接失败：{ex.Message}");
        }
    }

    public static string DescribeOssError(OssException ex) => ex.ErrorCode switch
    {
        "InvalidAccessKeyId"     => "AccessKeyId 不存在或已禁用，请检查。",
        "SignatureDoesNotMatch"  => "签名不匹配，通常是 AccessKeySecret 填错。",
        "NoSuchBucket"           => $"Bucket「{ex.HostId}」不存在，请检查 Bucket 名与 Endpoint 区域是否匹配。",
        "AccessDenied"           => "权限不足。请确认 RAM 策略已授权该前缀的 PutObject / GetObject / ListObjects。",
        "RequestTimeTooSkewed"   => "本机时间与服务器相差过大，请校准系统时间后重试。",
        _                        => $"OSS 错误 [{ex.ErrorCode}]：{ex.Message}",
    };

    // ------------------------------------------------------------------
    // 上传
    // ------------------------------------------------------------------

    /// <summary>
    /// 断点续传上传。SDK 内部会按需切分片并维护 checkpoint，
    /// 中断后用同样的 key + checkpointDir 再调一次即可续传。
    /// </summary>
    /// <param name="onProgress">已传字节 / 总字节</param>
    /// <param name="cancel">
    /// SDK 不接受 CancellationToken，只能在进度回调里抛异常来中断，
    /// 这是当前 SDK 下唯一可行的取消方式。
    /// </param>
    public void Upload(
        string localFilePath,
        string objectKey,
        string? md5Hex,
        Action<long, long> onProgress,
        CancellationToken cancel)
    {
        var client = CreateClient();

        var metadata = new ObjectMetadata();
        if (!string.IsNullOrEmpty(md5Hex))
        {
            // 分片上传的 ETag 不是文件 MD5，所以整文件 MD5 自己算好存进元数据
            metadata.UserMetadata["md5"] = md5Hex;
        }
        metadata.UserMetadata["device"]   = _config.DeviceId;
        metadata.UserMetadata["origname"] = Uri.EscapeDataString(Path.GetFileName(localFilePath));

        long fileSize = new FileInfo(localFilePath).Length;

        var request = new UploadObjectRequest(_config.Bucket, objectKey, localFilePath)
        {
            PartSize            = CalculatePartSize(fileSize),
            ParallelThreadCount = 4,                 // 单文件内部并发，足以跑满上行带宽
            CheckpointDir       = AppPaths.CheckpointDir,
            Metadata            = metadata,
        };

        request.StreamTransferProgress += (_, args) =>
        {
            cancel.ThrowIfCancellationRequested();
            onProgress(args.TransferredBytes, args.TotalBytes);
        };

        client.ResumableUploadObject(request);
    }

    /// <summary>
    /// 计算分片大小。
    ///
    /// OSS 规定一次分片上传最多 10000 个分片。若固定用 8MB，文件超过
    /// 8MB × 10000 ≈ 78 GiB 就会失败。这里在超过阈值时按文件大小自动放大分片，
    /// 使任意大小的文件都能上传（OSS 单对象上限 48.8 TB）。
    /// </summary>
    internal static long CalculatePartSize(long fileSize)
    {
        const long basePartSize = 8L * 1024 * 1024;  // 8MB，绝大多数文件用这个就够
        const int  targetParts  = 9000;              // 相对 10000 上限留一成余量
        const long oneMb        = 1024 * 1024;

        if (fileSize <= basePartSize * targetParts) return basePartSize;

        // 向上取整到整数 MB，避免出现奇怪的分片尺寸
        long needed = (long)Math.Ceiling(fileSize / (double)targetParts);
        return (long)Math.Ceiling(needed / (double)oneMb) * oneMb;
    }

    // ------------------------------------------------------------------
    // 预签名 URL
    // ------------------------------------------------------------------

    /// <summary>
    /// 生成下载用的预签名 URL。
    /// 注意：本地不存储 URL，每次按需重新生成——好处是链接永远新鲜，
    /// 且历史库泄露不等于文件泄露。
    /// </summary>
    public string GeneratePresignedUrl(string objectKey, string downloadFileName)
    {
        // V4 签名硬上限 7 天（604800 秒），超出会被 OSS 以 400 Bad Request 拒绝
        int days = Math.Clamp(_config.UrlExpireDays, 1, 7);

        var request = new GeneratePresignedUriRequest(_config.Bucket, objectKey, SignHttpMethod.Get)
        {
            // 必须用 UtcNow，不能用 Now。
            // SDK 计算 x-oss-expires 时是拿这个值直接减 UTC 当前时间，不做时区换算，
            // 传本地时间会凭空多出一个时区偏移量：东八区下 AddDays(7) 会算成 633599 秒
            // （> 604800），OSS 直接返回 400；AddDays(1) 则会算成 32 小时，
            // 不报错但链接有效期比设定的长 8 小时。
            Expiration      = DateTime.UtcNow.AddDays(days),
            ResponseHeaders = new ResponseHeaderOverrides
            {
                ContentDisposition = BuildContentDisposition(downloadFileName),
            },
        };

        return CreateClient().GeneratePresignedUri(request).AbsoluteUri;
    }

    /// <summary>
    /// 中文文件名不能直接放进 filename=""，按 RFC 5987 同时给 ASCII 兜底名和 UTF-8 编码名。
    /// </summary>
    private static string BuildContentDisposition(string fileName)
    {
        var ascii = new StringBuilder();
        foreach (char c in fileName)
            ascii.Append(c is >= (char)32 and < (char)127 && c != '"' ? c : '_');

        string fallback = ascii.ToString();
        if (string.IsNullOrWhiteSpace(fallback.Replace("_", ""))) fallback = "download";

        return $"attachment; filename=\"{fallback}\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
    }

    // ------------------------------------------------------------------
    // 查询 / 删除
    // ------------------------------------------------------------------

    /// <summary>
    /// 列出本设备目录下的全部对象，用于历史记录对账。
    /// 用一次 ListObjects 翻页，而不是逐个 HeadObject——100 条记录能省 99 次请求。
    /// </summary>
    public List<OssObjectInfo> ListDeviceObjects()
    {
        var client = CreateClient();
        var result = new List<OssObjectInfo>();
        string prefix = ObjectKeyBuilder.DevicePrefix(_config);
        string? marker = null;

        do
        {
            var listing = client.ListObjects(new ListObjectsRequest(_config.Bucket)
            {
                Prefix  = prefix,
                Marker  = marker,
                MaxKeys = 1000,
            });

            foreach (var s in listing.ObjectSummaries)
                result.Add(new OssObjectInfo(s.Key, s.Size, s.LastModified));

            marker = listing.IsTruncated ? listing.NextMarker : null;
        }
        while (!string.IsNullOrEmpty(marker));

        return result;
    }

    public void Delete(string objectKey) => CreateClient().DeleteObject(_config.Bucket, objectKey);
}

/// <summary>整文件 MD5，用于服务器端 md5sum 校验比对。</summary>
internal static class Md5Helper
{
    public static string Compute(string filePath, CancellationToken cancel)
    {
        using var stream = File.OpenRead(filePath);
        using var md5 = MD5.Create();

        byte[] buffer = new byte[1024 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            md5.TransformBlock(buffer, 0, read, null, 0);
        }
        md5.TransformFinalBlock([], 0, 0);

        return Convert.ToHexString(md5.Hash!).ToLowerInvariant();
    }
}
