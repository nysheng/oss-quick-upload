using System.Text.RegularExpressions;

namespace OssQuickUpload.Core.Config;

internal enum CommandFormat
{
    /// wget -O "名字" "URL"
    Simple,
    /// wget + md5sum 校验（大文件推荐）
    WithMd5,
    /// 只给 URL
    UrlOnly,
}

/// <summary>
/// 应用配置。所有字段默认为空——严禁在代码里内置任何 OSS 连接信息。
/// AccessKeySecret 只以 DPAPI 密文形式存在于 <see cref="EncryptedAccessKeySecret"/>。
/// </summary>
internal sealed class AppConfig
{
    // ---- OSS 连接 ----
    public string Endpoint    { get; set; } = string.Empty;
    public string Bucket      { get; set; } = string.Empty;
    public string AccessKeyId { get; set; } = string.Empty;

    /// DPAPI 密文（Base64）。明文永远不落盘。
    public string EncryptedAccessKeySecret { get; set; } = string.Empty;

    // ---- 上传 ----
    public string KeyPrefix     { get; set; } = "upload/";
    public string DeviceId      { get; set; } = string.Empty;   // 首次运行生成后固化
    public string DeviceAlias   { get; set; } = string.Empty;
    public int    UrlExpireDays { get; set; } = 7;              // V4 签名上限就是 7 天

    // ---- 行为 ----
    public bool          AutoCopyCommand  { get; set; } = true;
    public CommandFormat CommandFormat    { get; set; } = CommandFormat.WithMd5;
    public int           MaxConcurrency   { get; set; } = 1;    // 见设计 7.2.4：默认串行
    public int           AutoCloseSeconds { get; set; } = 30;

    public bool IsOssConfigured =>
        !string.IsNullOrWhiteSpace(Endpoint)
        && !string.IsNullOrWhiteSpace(Bucket)
        && !string.IsNullOrWhiteSpace(AccessKeyId)
        && !string.IsNullOrWhiteSpace(EncryptedAccessKeySecret);

    /// <summary>V4 签名必须提供 region，从 endpoint 推导，如 oss-cn-chengdu.aliyuncs.com -> cn-chengdu</summary>
    public string ResolveRegion() => ResolveRegion(Endpoint);

    public static string ResolveRegion(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return string.Empty;

        string host = endpoint.Trim();
        if (host.Contains("://")) host = host[(host.IndexOf("://", StringComparison.Ordinal) + 3)..];
        host = host.TrimEnd('/');

        // oss-cn-chengdu.aliyuncs.com / oss-cn-chengdu-internal.aliyuncs.com
        var m = Regex.Match(host, @"^oss-([a-z0-9-]+?)(?:-internal)?\.aliyuncs\.com$",
                            RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : string.Empty;
    }

    /// 规范化前缀：非空、以 / 结尾、不以 / 开头
    public string NormalizedPrefix()
    {
        string p = (KeyPrefix ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrEmpty(p)) p = "upload/";
        if (!p.EndsWith('/')) p += "/";
        return p;
    }

    public AppConfig Clone() => (AppConfig)MemberwiseClone();
}
