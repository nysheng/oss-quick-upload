using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using OssQuickUpload.Core;
using OssQuickUpload.Core.Config;
using OssQuickUpload.Core.Device;
using OssQuickUpload.Core.Oss;
using OssQuickUpload.Core.Shell;

namespace OssQuickUpload.Views;

public partial class SettingsWindow : Window
{
    private readonly AppConfig _config;

    /// <summary>点了保存才有值。</summary>
    internal AppConfig? Result { get; private set; }

    internal SettingsWindow(AppConfig config)
    {
        InitializeComponent();
        _config = config;
        LoadToUi();
    }

    private void LoadToUi()
    {
        EndpointBox.Text     = _config.Endpoint;
        BucketBox.Text       = _config.Bucket;
        AccessKeyIdBox.Text  = _config.AccessKeyId;
        PrefixBox.Text       = _config.NormalizedPrefix();
        AliasBox.Text        = _config.DeviceAlias;
        DeviceIdBox.Text     = DeviceIdentity.GetOrCreate(_config);
        ExpireDaysBox.Text   = _config.UrlExpireDays.ToString();
        ConcurrencyBox.Text  = _config.MaxConcurrency.ToString();
        AutoCloseBox.Text    = _config.AutoCloseSeconds.ToString();
        MenuTextBox.Text     = _config.NormalizedMenuText();
        LargeFileWarnBox.Text = _config.LargeFileWarnMB.ToString();
        AutoCopyBox.IsChecked = _config.AutoCopyCommand;

        CommandFormatBox.SelectedIndex = _config.CommandFormat switch
        {
            CommandFormat.WithMd5 => 0,
            CommandFormat.Simple  => 1,
            _                     => 2,
        };

        // 已存过密钥时不显示任何明文，只说明"留空即不修改"
        SecretHint.Text = string.IsNullOrEmpty(_config.EncryptedAccessKeySecret)
            ? "尚未设置。"
            : "已保存（不显示明文）。留空表示保持不变，需要更换时才重新输入。";

        // 改用 TextChanged 而非 LostFocus：边打字边给区域反馈，比等失焦才提示更早暴露格式错误
        EndpointBox.TextChanged += (_, _) => UpdateRegionHint();
        UpdateRegionHint();
        UpdateMenuStatus();

        if (Environment.OSVersion.Version.Build >= 22000)
        {
            Win11Hint.Text = "Windows 11 提示：菜单项位于右键菜单的【显示更多选项】中（或按 Shift+F10 直接打开旧版菜单）。";
        }

        LoadAbout();
    }

    private void LoadAbout()
    {
        AboutVersionText.Text   = AppInfo.Version;
        AboutDeveloperText.Text = AppInfo.Developer;

        AboutMailText.Text = AppInfo.Email;
        AboutMailLink.NavigateUri = new Uri(AppInfo.MailToUri);

        // 仓库地址没配时整行隐藏，不显示一个空链接
        if (string.IsNullOrWhiteSpace(AppInfo.RepositoryUrl))
        {
            AboutRepoLabel.Visibility = Visibility.Collapsed;
            AboutRepoRow.Visibility   = Visibility.Collapsed;
            return;
        }

        AboutRepoText.Text = AppInfo.RepositoryUrl;
        AboutRepoLink.NavigateUri = new Uri(AppInfo.RepositoryUrl);
    }

    /// <summary>
    /// 用系统默认程序打开链接。必须显式 UseShellExecute=true——
    /// .NET Core 起该属性默认为 false，直接把 URL 当可执行文件路径会抛异常。
    /// </summary>
    private void Link_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开链接：{ex.Message}", "OSS 快捷上传",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        e.Handled = true;
    }

    /// <summary>
    /// 实时反馈 Endpoint 是否可用。V4 签名必须有 region，而 region 是从 Endpoint 推导的，
    /// 填错了要到上传时才报错，所以在这里就给出结论。
    /// </summary>
    private void UpdateRegionHint()
    {
        string endpoint = EndpointBox.Text.Trim();

        if (string.IsNullOrEmpty(endpoint))
        {
            RegionHint.Text = "格式：oss-<区域>.aliyuncs.com，例如 oss-cn-chengdu.aliyuncs.com";
            RegionHint.Foreground = ThemeBrushes.Faint;
            return;
        }

        string region = AppConfig.ResolveRegion(endpoint);

        if (string.IsNullOrEmpty(region))
        {
            // 最常见的错法：把 Bucket 域名（含 Bucket 名前缀）当成 Endpoint 粘进来
            RegionHint.Text = "无法识别区域。这里要填 Endpoint（oss-cn-chengdu.aliyuncs.com），不是 Bucket 域名。";
            RegionHint.Foreground = ThemeBrushes.Danger;
        }
        else
        {
            RegionHint.Text = $"识别到区域：{region}";
            RegionHint.Foreground = ThemeBrushes.Success;
        }
    }

    private void UpdateMenuStatus()
    {
        bool registered = ContextMenuRegistrar.IsRegistered();
        MenuStatusText.Text = registered ? "● 已开启" : "○ 未开启";
        MenuStatusText.Foreground = registered ? ThemeBrushes.Success : ThemeBrushes.Faint;
        MenuToggleButton.Content = registered ? "关闭右键上传" : "开启右键上传";
    }

    private void ToggleMenu_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ContextMenuRegistrar.IsRegistered()) ContextMenuRegistrar.Unregister();
            else ContextMenuRegistrar.Register(MenuTextBox.Text);

            UpdateMenuStatus();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"操作注册表失败：{ex.Message}", "OSS 快捷上传",
                            MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ResetMenuText_Click(object sender, RoutedEventArgs e)
    {
        MenuTextBox.Text = AppConfig.DefaultContextMenuText;
    }

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        if (!TryCollect(out AppConfig candidate, out string validationError))
        {
            TestResult.Text = validationError;
            TestResult.Foreground = ThemeBrushes.Danger;
            return;
        }

        if (!candidate.IsOssConfigured)
        {
            TestResult.Text = "请先填完 Endpoint / Bucket / AccessKeyId / AccessKeySecret。";
            TestResult.Foreground = ThemeBrushes.Danger;
            return;
        }

        TestButton.IsEnabled = false;
        TestResult.Text = "正在测试…";
        TestResult.Foreground = ThemeBrushes.Muted;

        Task.Run(() =>
        {
            var oss = OssService.TryCreate(candidate, out string error);
            (bool ok, string message) = oss is null ? (false, error) : oss.TestConnection();

            Dispatcher.Invoke(() =>
            {
                TestResult.Text = message;
                TestResult.Foreground = ok ? ThemeBrushes.Success : ThemeBrushes.Danger;
                TestButton.IsEnabled = true;
            });
        });
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TryCollect(out AppConfig result, out string error))
        {
            MessageBox.Show(error, "OSS 快捷上传", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Result = result;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private bool TryCollect(out AppConfig config, out string error)
    {
        config = _config.Clone();
        error = string.Empty;

        config.Endpoint    = EndpointBox.Text.Trim();
        config.Bucket      = BucketBox.Text.Trim();
        config.AccessKeyId = AccessKeyIdBox.Text.Trim();
        config.KeyPrefix   = PrefixBox.Text.Trim();
        config.DeviceAlias = AliasBox.Text.Trim();
        config.ContextMenuText = MenuTextBox.Text.Trim();

        // 密码框留空 = 保持原密钥不变
        string secret = SecretBox.Password;
        if (!string.IsNullOrEmpty(secret))
            config.EncryptedAccessKeySecret = CredentialProtector.Protect(secret);

        if (!int.TryParse(ExpireDaysBox.Text.Trim(), out int days) || days is < 1 or > 7)
        {
            error = "链接有效期必须是 1~7 之间的整数（V4 签名上限为 7 天）。";
            return false;
        }
        config.UrlExpireDays = days;

        if (!int.TryParse(ConcurrencyBox.Text.Trim(), out int concurrency) || concurrency is < 1 or > 3)
        {
            error = "同时上传数必须是 1~3 之间的整数。";
            return false;
        }
        config.MaxConcurrency = concurrency;

        if (!int.TryParse(AutoCloseBox.Text.Trim(), out int autoClose) || autoClose < 0)
        {
            error = "浮窗自动关闭秒数必须是 0 或正整数。";
            return false;
        }
        config.AutoCloseSeconds = autoClose;

        if (!int.TryParse(LargeFileWarnBox.Text.Trim(), out int warnMb) || warnMb < 0)
        {
            error = "大文件提醒阈值必须是 0 或正整数（单位 MB，0 表示不提醒）。";
            return false;
        }
        config.LargeFileWarnMB = warnMb;

        config.AutoCopyCommand = AutoCopyBox.IsChecked == true;
        config.CommandFormat = CommandFormatBox.SelectedIndex switch
        {
            0 => CommandFormat.WithMd5,
            1 => CommandFormat.Simple,
            _ => CommandFormat.UrlOnly,
        };

        if (!string.IsNullOrWhiteSpace(config.Endpoint) && string.IsNullOrEmpty(config.ResolveRegion()))
        {
            error = $"无法从 Endpoint 推导区域：{config.Endpoint}\n请填写形如 oss-cn-chengdu.aliyuncs.com 的地址。";
            return false;
        }

        return true;
    }
}
