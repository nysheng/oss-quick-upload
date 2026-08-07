using System.Text.Json.Serialization;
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

    // ---- 右键菜单 ----
    /// <summary>
    /// 右键菜单显示的文案。用户可自定义。
    /// 默认不用「上传到 OSS」这种平铺直叙的说法——右键菜单里一眼扫过去，
    /// 「闪传」比「上传」更容易被认出来，也更有辨识度。
    /// 纯中文不含 emoji：Win10/Win11 的旧版菜单用 GDI 绘制，emoji 可能显示成方块。
    /// </summary>
    public string ContextMenuText { get; set; } = DefaultContextMenuText;

    public const string DefaultContextMenuText = "闪传到 OSS";

    /// <summary>
    /// 单个文件超过该大小（MB）时，上传前弹确认并展示费用估算。0 表示不提醒。
    /// 不做硬性上限：用户可能确实要传几十 GB，但不该在毫无察觉的情况下产生高额下载费。
    /// </summary>
    public int LargeFileWarnMB { get; set; } = 1024;   // 默认 1GB

    // ---- 行为 ----
    public bool          AutoCopyCommand  { get; set; } = true;
    public CommandFormat CommandFormat    { get; set; } = CommandFormat.WithMd5;
    public int           MaxConcurrency   { get; set; } = 1;    // 见设计 7.2.4：默认串行
    public int           AutoCloseSeconds { get; set; } = 30;

    /// 计算属性，不写进配置文件（否则会让人误以为可以手动改它来开关功能）
    [JsonIgnore]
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

    /// <summary>菜单文案兜底：留空或全空白时退回默认值，避免注册出一个没有名字的菜单项。</summary>
    public string NormalizedMenuText()
    {
        string t = (ContextMenuText ?? string.Empty).Trim();
        return string.IsNullOrEmpty(t) ? DefaultContextMenuText : t;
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
