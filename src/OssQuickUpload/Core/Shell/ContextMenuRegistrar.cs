using Microsoft.Win32;

namespace OssQuickUpload.Core.Shell;

/// <summary>
/// 右键菜单注册。
///
/// 关键选择：写 HKCU\Software\Classes 而不是 HKEY_CLASSES_ROOT / HKLM。
/// HKCU 不需要管理员权限、不弹 UAC、只影响当前用户、卸载残留风险低，
/// 用户在界面上点一下就能开启，体验好得多。
///
/// Windows 11 说明：传统注册表方式的菜单项会被折叠进【显示更多选项】，
/// 这是系统行为。要显示在一级菜单需要 Sparse MSIX + IExplorerCommand（需代码签名），
/// v1 不做。
/// </summary>
internal static class ContextMenuRegistrar
{
    /// `*` = 所有文件类型。文件夹是 Directory\shell，v1 不支持。
    /// 注意：这个键名是内部标识，不是显示文案，改了会导致旧注册项残留，不要动。
    private const string KeyPath = @"Software\Classes\*\shell\OssQuickUpload";

    /// <summary>
    /// 当前 exe 的完整路径。
    /// 不能用 Assembly.Location 兜底——单文件发布时它恒返回空串，
    /// 会往注册表写出一条空命令，菜单点了没反应。
    /// </summary>
    public static string CurrentExePath =>
        Environment.ProcessPath
        ?? Path.Combine(AppContext.BaseDirectory, "OssQuickUpload.exe");

    public static bool IsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key is not null;
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// 注册表里记录的 exe 路径是否还指向当前程序。
    /// 用户把 exe 移动位置后菜单会点了没反应，启动时应检测并自愈。
    /// </summary>
    public static bool IsPathStale()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath + @"\command");
            if (key?.GetValue(null) is not string command) return false;

            return !command.Contains(CurrentExePath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    /// <summary>当前注册的菜单文案；未注册时返回空串。</summary>
    public static string RegisteredText()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(null) as string ?? string.Empty;
        }
        catch (Exception) { return string.Empty; }
    }

    public static void Register(string menuText)
    {
        string exe = CurrentExePath;
        string text = string.IsNullOrWhiteSpace(menuText)
            ? Config.AppConfig.DefaultContextMenuText
            : menuText.Trim();

        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        key.SetValue(null, text);
        key.SetValue("Icon", $"{exe},0");
        // 限制系统单次传递的文件数，配合队列聚合一起用
        key.SetValue("MultiSelectModel", "Player");

        using var command = key.CreateSubKey("command");
        command.SetValue(null, $"\"{exe}\" --upload \"%1\"");
    }

    public static void Unregister()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false); }
        catch (Exception) { /* 本来就没有 */ }
    }

    /// <summary>
    /// 已注册的情况下，若 exe 路径已失效或菜单文案与配置不一致，就地修正。
    /// 返回是否做了修复。
    /// </summary>
    public static bool RepairIfNeeded(string expectedMenuText)
    {
        if (!IsRegistered()) return false;

        string expected = string.IsNullOrWhiteSpace(expectedMenuText)
            ? Config.AppConfig.DefaultContextMenuText
            : expectedMenuText.Trim();

        bool textStale = !string.Equals(RegisteredText(), expected, StringComparison.Ordinal);
        if (!IsPathStale() && !textStale) return false;

        Register(expected);
        return true;
    }
}
