using System.Windows;
using OssQuickUpload.Core;
using OssQuickUpload.Core.Config;
using OssQuickUpload.Core.Device;
using OssQuickUpload.Core.History;
using OssQuickUpload.Core.Ipc;
using OssQuickUpload.Core.Oss;
using OssQuickUpload.Core.Shell;
using OssQuickUpload.Core.Upload;
using OssQuickUpload.Views;

namespace OssQuickUpload;

/// <summary>
/// 程序入口与模式分发。
///
/// 同一个 exe 靠命令行参数区分四种模式：
///   (无参数)            打开主界面
///   --upload "路径"     快捷上传（右键菜单触发）
///   --register-menu     注册右键菜单
///   --unregister-menu   卸载右键菜单
///
/// 右键菜单的 command 直接指向本 exe，所以"软件关闭状态下也能上传"是天然成立的，
/// 不需要任何常驻后台进程。
/// </summary>
public partial class App : Application
{
    private InstanceCoordinator? _coordinator;
    private HistoryRepository? _history;
    private UploadQueue? _queue;
    private AppConfig _config = new();

    private UploadWindow? _uploadWindow;
    private MainWindow? _mainWindow;

    internal AppConfig Config => _config;
    internal UploadQueue Queue => _queue!;
    internal HistoryRepository History => _history!;

    internal static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppPaths.EnsureCreated();

        (string mode, List<string> paths) = ParseArgs(e.Args);

        // 注册表模式：做完立即退出，不起 UI
        switch (mode)
        {
            case "register":
                // 这条分支在主流程加载配置之前，单独读一次取用户设置的菜单文案
                ContextMenuRegistrar.Register(ConfigStore.Load().NormalizedMenuText());
                Shutdown(0);
                return;
            case "unregister":
                ContextMenuRegistrar.Unregister();
                Shutdown(0);
                return;
        }

        string command = mode == "upload" ? IpcCommands.Upload : IpcCommands.Show;
        StartupRole role = InstanceCoordinator.Acquire(command, paths, out _coordinator, out string error);

        if (role == StartupRole.Delivered)
        {
            // 已交给主进程处理，本进程使命完成
            Shutdown(0);
            return;
        }

        if (role == StartupRole.Busy)
        {
            MessageBox.Show(error, "OSS 快捷上传", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
            return;
        }

        // ---- 我是主进程 ----
        _config = ConfigStore.Load();

        // 首次运行生成 deviceId 并立刻固化，避免下次重算导致历史"整体丢失"
        string beforeDeviceId = _config.DeviceId;
        DeviceIdentity.GetOrCreate(_config);
        if (beforeDeviceId != _config.DeviceId) ConfigStore.Save(_config);

        // exe 被移动过 或 菜单文案与配置不一致时，就地修正注册表
        ContextMenuRegistrar.RepairIfNeeded(_config.ContextMenuText);

        _history = new HistoryRepository();
        _queue   = new UploadQueue(Dispatcher, _history, _config);
        _queue.Start();

        _coordinator!.MessageReceived += OnMessageReceived;
        _coordinator.StartServer();

        if (mode == "upload") StartUpload(paths);
        else ShowMainWindow();
    }

    private static (string Mode, List<string> Paths) ParseArgs(string[] args)
    {
        var paths = new List<string>();
        string mode = "main";

        foreach (string arg in args)
        {
            switch (arg.ToLowerInvariant())
            {
                case "--upload":
                    mode = "upload";
                    break;
                case "--register-menu":
                    return ("register", paths);
                case "--unregister-menu":
                    return ("unregister", paths);
                default:
                    if (!arg.StartsWith("--", StringComparison.Ordinal)) paths.Add(arg);
                    break;
            }
        }

        // 容错：直接把文件拖到 exe 上时没有 --upload，但确实给了文件
        if (mode == "main" && paths.Count > 0) mode = "upload";

        return (mode, paths);
    }

    /// <summary>其他实例投递过来的消息（后台线程触发，必须回到 UI 线程）。</summary>
    private void OnMessageReceived(string command, List<string> paths)
    {
        Dispatcher.Invoke(() =>
        {
            if (command == IpcCommands.Upload) StartUpload(paths);
            else ShowMainWindow();
        });
    }

    // ------------------------------------------------------------------
    // 上传
    // ------------------------------------------------------------------

    internal void StartUpload(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) { ShowMainWindow(); return; }

        if (!_config.IsOssConfigured)
        {
            MessageBox.Show(
                "尚未配置 OSS 连接信息，请先完成设置后再上传。",
                "OSS 快捷上传", MessageBoxButton.OK, MessageBoxImage.Information);

            if (!ShowSettingsDialog() || !_config.IsOssConfigured)
            {
                ShutdownIfIdle();
                return;
            }
        }

        if (!ConfirmLargeFiles(paths)) { ShutdownIfIdle(); return; }

        EnsureUploadWindow();
        _queue!.Enqueue(paths);

        _uploadWindow!.Show();
        _uploadWindow.Activate();
    }

    /// <summary>
    /// 大文件上传前确认。整批只弹一次，不是每个文件弹一次——
    /// 多选十个大文件连弹十个对话框是灾难。
    /// 返回 false 表示用户取消。
    /// </summary>
    private bool ConfirmLargeFiles(IReadOnlyList<string> paths)
    {
        int thresholdMb = _config.LargeFileWarnMB;
        if (thresholdMb <= 0) return true;

        long threshold = (long)thresholdMb * 1024 * 1024;
        var large = new List<(string Name, long Size)>();

        foreach (string p in paths)
        {
            try
            {
                var info = new FileInfo(p);
                if (info.Exists && info.Length >= threshold)
                    large.Add((info.Name, info.Length));
            }
            catch (Exception)
            {
                // 取不到大小就不拦，交给队列里的存在性校验去报错
            }
        }

        if (large.Count == 0) return true;

        var result = MessageBox.Show(
            CostEstimate.BuildWarning(large),
            "大文件上传确认",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel);   // 默认落在取消，避免顺手回车就传了

        return result == MessageBoxResult.OK;
    }

    private void EnsureUploadWindow()
    {
        if (_uploadWindow is not null) return;

        _uploadWindow = new UploadWindow(_queue!, _config);
        _uploadWindow.Closed += (_, _) =>
        {
            _uploadWindow = null;
            ShutdownIfIdle();
        };
    }

    // ------------------------------------------------------------------
    // 主界面 / 设置
    // ------------------------------------------------------------------

    internal void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow();
            _mainWindow.Closed += (_, _) =>
            {
                _mainWindow = null;
                ShutdownIfIdle();
            };
        }

        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    /// <summary>返回是否保存了设置。</summary>
    internal bool ShowSettingsDialog(Window? owner = null)
    {
        var dialog = new SettingsWindow(_config.Clone());
        if (owner is not null && owner.IsVisible) dialog.Owner = owner;

        bool saved = dialog.ShowDialog() == true;
        if (saved && dialog.Result is not null)
        {
            _config = dialog.Result;
            ConfigStore.Save(_config);
            if (_queue is not null) _queue.Config = _config;

            // 菜单文案可能被改过；已注册的话立刻同步，免得要重启才生效
            if (ContextMenuRegistrar.IsRegistered())
                ContextMenuRegistrar.Register(_config.NormalizedMenuText());
        }
        return saved;
    }

    // ------------------------------------------------------------------
    // 退出
    // ------------------------------------------------------------------

    /// <summary>
    /// 主进程不能"传完就退"——否则用户刚想追加文件时进程正好没了，每次都走降级路径。
    /// 只有队列跑空且没有窗口开着时才真正退出。
    /// </summary>
    internal void ShutdownIfIdle()
    {
        if (_queue?.HasPendingWork == true) return;
        if (_mainWindow is not null) return;
        if (_uploadWindow is not null) return;

        // 顺序要紧：先告诉后来者"我在退出"，再关管道，最后释放 Mutex
        _coordinator?.BeginShutdown();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _queue?.Stop();
        _coordinator?.Dispose();
        base.OnExit(e);
    }
}
