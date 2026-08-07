using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OssQuickUpload.Core.Config;
using OssQuickUpload.Core.Upload;

namespace OssQuickUpload.Views;

/// <summary>
/// 上传浮窗。它是任务队列的视图，不是"单个文件的进度条"——
/// 队列随时可能被追加，窗口内容跟着变。
/// </summary>
public partial class UploadWindow : Window
{
    private readonly UploadQueue _queue;
    private readonly AppConfig _config;

    private readonly DispatcherTimer _countdownTimer;
    private int _remainingSeconds;
    private bool _countdownPaused;

    private readonly DispatcherTimer _toastTimer;

    internal UploadWindow(UploadQueue queue, AppConfig config)
    {
        InitializeComponent();

        _queue = queue;
        _config = config;

        TaskList.ItemsSource = _queue.Tasks;
        _queue.Tasks.CollectionChanged += OnTasksChanged;
        _queue.DuplicateRejected += OnDuplicateRejected;
        _queue.Drained += OnDrained;

        foreach (var t in _queue.Tasks) t.PropertyChanged += OnTaskPropertyChanged;

        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdownTimer.Tick += OnCountdownTick;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastText.Visibility = Visibility.Collapsed; };

        // 倒计时期间鼠标移入就暂停——用户正在读链接时窗口自己消失是很糟的体验
        MouseEnter += (_, _) => _countdownPaused = true;
        MouseLeave += (_, _) => _countdownPaused = false;

        Loaded += (_, _) => MoveToBottomRight();
        SizeChanged += (_, _) => MoveToBottomRight();

        UpdateHeader();
    }

    /// 用户手动拖动过之后就不再自动归位，否则任务增减触发的 SizeChanged 会把窗口拽回去
    private bool _userMoved;

    private void MoveToBottomRight()
    {
        if (_userMoved) return;

        // 窗体内有 12px 透明边距留给投影，视觉边缘要再往外补，贴边距离才是 16px
        const double shadowMargin = 12;
        const double gap = 16;

        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - (gap - shadowMargin);
        Top  = area.Bottom - ActualHeight - (gap - shadowMargin);
    }

    /// 无边框窗口默认无法拖动，手动接管
    private void Root_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ButtonState != System.Windows.Input.MouseButtonState.Pressed) return;

        _userMoved = true;
        try { DragMove(); }
        catch (InvalidOperationException) { /* 极少数情况下按键状态已变化 */ }
    }

    // ------------------------------------------------------------------
    // 队列事件
    // ------------------------------------------------------------------

    private void OnTasksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (UploadTask t in e.NewItems) t.PropertyChanged += OnTaskPropertyChanged;

            // 追加任务时滚到底，让用户看见"刚才那次右键生效了"
            ListScroller.ScrollToEnd();
        }

        if (e.OldItems is not null)
            foreach (UploadTask t in e.OldItems) t.PropertyChanged -= OnTaskPropertyChanged;

        // 有新任务进来就取消自动关闭
        StopCountdown();
        UpdateHeader();
    }

    private void OnTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(UploadTask.State)) return;
        if (sender is not UploadTask task) return;

        UpdateHeader();

        // 单任务才自动复制。多任务时后完成的会覆盖剪贴板，
        // 用户很可能刚复制完第一个正准备粘贴。
        if (task.State == UploadState.Success
            && _config.AutoCopyCommand
            && _queue.Tasks.Count == 1)
        {
            CopyCommand(task, silent: false);
        }
    }

    private void OnDuplicateRejected(object? sender, UploadTask existing)
    {
        Dispatcher.Invoke(() =>
        {
            ShowToast($"「{existing.FileName}」已在队列中，未重复添加。");

            existing.IsHighlighted = true;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            timer.Tick += (_, _) => { timer.Stop(); existing.IsHighlighted = false; };
            timer.Start();
        });
    }

    private void OnDrained(object? sender, EventArgs e) => Dispatcher.Invoke(() =>
    {
        UpdateHeader();

        int success = _queue.Tasks.Count(t => t.State == UploadState.Success);
        CopyAllButton.Visibility = success > 1 ? Visibility.Visible : Visibility.Collapsed;

        StartCountdown();
    });

    private void UpdateHeader()
    {
        int total = _queue.Tasks.Count;
        int done = _queue.Tasks.Count(t => t.IsFinished);
        int failed = _queue.Tasks.Count(t => t.State == UploadState.Failed);

        if (total == 0) { HeaderText.Text = "上传队列"; return; }

        if (done < total)
        {
            HeaderText.Text = total == 1 ? "正在上传" : $"上传队列  {done}/{total} 完成";
            return;
        }

        HeaderText.Text = failed == 0
            ? (total == 1 ? "✓ 上传完成" : $"✓ 全部完成  {total} 个文件")
            : $"完成  {total - failed} 成功 / {failed} 失败";
    }

    // ------------------------------------------------------------------
    // 自动关闭
    // ------------------------------------------------------------------

    private void StartCountdown()
    {
        if (_config.AutoCloseSeconds <= 0) { CountdownText.Text = string.Empty; return; }

        _remainingSeconds = _config.AutoCloseSeconds;
        _countdownPaused = IsMouseOver;
        _countdownTimer.Start();
        UpdateCountdownText();
    }

    private void StopCountdown()
    {
        _countdownTimer.Stop();
        CountdownText.Text = string.Empty;
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        if (_countdownPaused) { CountdownText.Text = "已暂停自动关闭"; return; }
        if (_queue.HasPendingWork) { StopCountdown(); return; }

        _remainingSeconds--;
        if (_remainingSeconds <= 0) { _countdownTimer.Stop(); Close(); return; }

        UpdateCountdownText();
    }

    private void UpdateCountdownText() => CountdownText.Text = $"{_remainingSeconds} 秒后自动关闭";

    // ------------------------------------------------------------------
    // 按钮
    // ------------------------------------------------------------------

    private void CopyOne_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is UploadTask task) CopyCommand(task, silent: false);
    }

    private void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        string text = CommandFormatter.BuildBatch(_config.CommandFormat, _queue.Tasks);
        if (string.IsNullOrEmpty(text)) return;

        if (TrySetClipboard(text))
            ShowToast("已复制全部命令，可直接整段粘贴到服务器终端。");
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not UploadTask task) return;

        _queue.Tasks.Remove(task);
        _queue.Enqueue([task.LocalPath]);
        StopCountdown();
    }

    private void History_Click(object sender, RoutedEventArgs e) => App.Current.ShowMainWindow();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        // 关闭浮窗不等于取消上传
        if (_queue.HasPendingWork)
        {
            ShowToast("上传仍在后台继续，可在主界面查看。");
        }

        _queue.Tasks.CollectionChanged -= OnTasksChanged;
        _queue.DuplicateRejected -= OnDuplicateRejected;
        _queue.Drained -= OnDrained;
        foreach (var t in _queue.Tasks) t.PropertyChanged -= OnTaskPropertyChanged;

        _countdownTimer.Stop();
        _toastTimer.Stop();

        base.OnClosing(e);
    }

    // ------------------------------------------------------------------
    // 工具
    // ------------------------------------------------------------------

    private void CopyCommand(UploadTask task, bool silent)
    {
        if (string.IsNullOrEmpty(task.DownloadUrl)) return;

        string text = CommandFormatter.Build(_config.CommandFormat, task.FileName, task.DownloadUrl, task.Md5);
        if (TrySetClipboard(text) && !silent) ShowToast("下载命令已复制到剪贴板。");
    }

    /// <summary>剪贴板可能被其他程序独占，重试几次再放弃。</summary>
    internal static bool TrySetClipboard(string text)
    {
        for (int i = 0; i < 3; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch (Exception) { Thread.Sleep(80); }
        }
        return false;
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastText.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }
}
