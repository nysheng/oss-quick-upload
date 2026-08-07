using System.Windows;
using System.Windows.Controls;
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

        EndpointBox.LostFocus += (_, _) => UpdateRegionHint();
        UpdateRegionHint();
        UpdateMenuStatus();

        if (Environment.OSVersion.Version.Build >= 22000)
        {
            Win11Hint.Text = "Windows 11 提示：菜单项位于右键菜单的【显示更多选项】中（或按 Shift+F10 直接打开旧版菜单）。";
        }
    }

    private void UpdateRegionHint()
    {
        string region = AppConfig.ResolveRegion(EndpointBox.Text);
        RegionHint.Text = string.IsNullOrEmpty(region)
            ? "无法从该 Endpoint 推导区域，请填写形如 oss-cn-chengdu.aliyuncs.com 的地址。"
            : $"识别到区域：{region}（V4 签名必需）";
    }

    private void UpdateMenuStatus()
    {
        bool registered = ContextMenuRegistrar.IsRegistered();
        MenuStatusText.Text = registered ? "● 已开启" : "○ 未开启";
        MenuStatusText.Foreground = registered
            ? System.Windows.Media.Brushes.Green
            : System.Windows.Media.Brushes.Gray;
        MenuToggleButton.Content = registered ? "关闭右键上传" : "开启右键上传";
    }

    private void ToggleMenu_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ContextMenuRegistrar.IsRegistered()) ContextMenuRegistrar.Unregister();
            else ContextMenuRegistrar.Register();

            UpdateMenuStatus();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"操作注册表失败：{ex.Message}", "OSS 快捷上传",
                            MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        if (!TryCollect(out AppConfig candidate, out string validationError))
        {
            TestResult.Text = validationError;
            TestResult.Foreground = System.Windows.Media.Brushes.Firebrick;
            return;
        }

        if (!candidate.IsOssConfigured)
        {
            TestResult.Text = "请先填完 Endpoint / Bucket / AccessKeyId / AccessKeySecret。";
            TestResult.Foreground = System.Windows.Media.Brushes.Firebrick;
            return;
        }

        TestButton.IsEnabled = false;
        TestResult.Text = "正在测试…";
        TestResult.Foreground = System.Windows.Media.Brushes.Gray;

        Task.Run(() =>
        {
            var oss = OssService.TryCreate(candidate, out string error);
            (bool ok, string message) = oss is null ? (false, error) : oss.TestConnection();

            Dispatcher.Invoke(() =>
            {
                TestResult.Text = message;
                TestResult.Foreground = ok
                    ? System.Windows.Media.Brushes.Green
                    : System.Windows.Media.Brushes.Firebrick;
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
