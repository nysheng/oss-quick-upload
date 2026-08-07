using System.Reflection;

namespace OssQuickUpload.Core;

/// <summary>
/// 应用元信息。集中放在这里，界面上多处引用同一份，改一处即可。
/// </summary>
internal static class AppInfo
{
    public const string ProductName = "OSS 快捷上传";
    public const string Developer   = "nysheng";
    public const string Email       = "mail2nys@163.com";

    /// <summary>
    /// 开源仓库地址。留空时界面上会自动隐藏该行，不会显示一个空链接。
    /// </summary>
    public const string RepositoryUrl = "https://github.com/nysheng/oss-quick-upload";

    /// <summary>
    /// 版本号从程序集读取，跟着 csproj 里的 &lt;Version&gt; 走，
    /// 避免界面上写死一个数字后忘记同步。
    /// </summary>
    public static string Version
    {
        get
        {
            Version? v = Assembly.GetEntryAssembly()?.GetName().Version;
            return v is null ? "v1.0" : $"v{v.Major}.{v.Minor}";
        }
    }

    public static string MailToUri => $"mailto:{Email}";
}
