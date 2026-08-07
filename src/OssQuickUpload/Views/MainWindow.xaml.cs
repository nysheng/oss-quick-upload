using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OssQuickUpload.Core;
using OssQuickUpload.Core.Config;
using OssQuickUpload.Core.Device;
using OssQuickUpload.Core.History;
using OssQuickUpload.Core.Oss;
using OssQuickUpload.Core.Upload;

namespace OssQuickUpload.Views;

/// <summary>列表行的展示模型。</summary>
public sealed class HistoryItem
{
    internal HistoryItem(UploadRecord record) => Record = record;

    internal UploadRecord Record { get; }

    public string OriginalName => Record.OriginalName;
    public long   FileSize     => Record.FileSize;
    public string CreatedText  => Record.CreatedAt.ToString("yyyy-MM-dd HH:mm");

    /// <summary>只有仍存在于 OSS 上的成功记录才能生成下载链接。</summary>
    public bool IsAvailable =>
        Record.UploadStatus == "SUCCESS" && Record.RemoteStatus == "EXISTS";

    public string StatusText => Record.UploadStatus switch
    {
        "FAILED"    => "上传失败",
        "CANCELLED" => "已取消",
        "UPLOADING" => "未完成",
        _ => Record.RemoteStatus switch
        {
            "EXISTS"  => "● 有效",
            "EXPIRED" => "○ 已过期",
            "DELETED" => "○ 已删除",
            _         => "未知",
        },
    };

    public Brush StatusBrush => Record.UploadStatus switch
    {
        "FAILED" or "CANCELLED" => ThemeBrushes.Danger,
        "UPLOADING"             => ThemeBrushes.Warning,
        _ => Record.RemoteStatus == "EXISTS" ? ThemeBrushes.Success : ThemeBrushes.Faint,
    };
}

public partial class MainWindow : Window
{
    private readonly HistoryRepository _history;
    private readonly ObservableCollection<HistoryItem> _items = [];
    private List<UploadRecord> _allRecords = [];

    public MainWindow()
    {
        InitializeComponent();

        _history = App.Current.History;
        RecordList.ItemsSource = _items;

        VersionText.Text = AppInfo.Version;
        DeviceText.Text  = DeviceIdentity.DisplayName(App.Current.Config);

        LoadFromDatabase();
        Reconcile();   // 打开即以 OSS 为准对一次账
    }

    private AppConfig Config => App.Current.Config;

    // ------------------------------------------------------------------
    // 加载 / 对账
    // ------------------------------------------------------------------

    private void LoadFromDatabase()
    {
        try { _allRecords = _history.GetAll(); }
        catch (Exception ex)
        {
            SetStatus($"读取历史记录失败：{ex.Message}", error: true);
            _allRecords = [];
        }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        bool showExpired = ShowExpiredBox.IsChecked == true;

        _items.Clear();
        foreach (var r in _allRecords)
        {
            // 默认只显示 OSS 上还在的：生命周期删掉之后就不该继续展示
            bool available = r.UploadStatus == "SUCCESS" && r.RemoteStatus == "EXISTS";
            bool problem   = r.UploadStatus is "FAILED" or "CANCELLED" or "UPLOADING";

            if (available || problem || showExpired) _items.Add(new HistoryItem(r));
        }
    }

    /// <summary>
    /// 以 OSS 为准对账：一次 ListObjects 拉全量，做差集。
    /// 不逐个 HeadObject——100 条记录能省 99 次请求。
    /// </summary>
    private void Reconcile()
    {
        var oss = OssService.TryCreate(Config, out string error);
        if (oss is null) { SetStatus(error, error: true); return; }

        RefreshButton.IsEnabled = false;
        SetStatus("正在与 OSS 对账…", error: false);

        Task.Run(() =>
        {
            try
            {
                List<OssObjectInfo> remote = oss.ListDeviceObjects();
                var remoteKeys = remote.Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
                var localKeys = _allRecords.Select(r => r.ObjectKey).ToHashSet(StringComparer.Ordinal);

                // 本地有、OSS 无 -> 已被生命周期清理
                foreach (var r in _allRecords.Where(r => r.UploadStatus == "SUCCESS"))
                {
                    string status = remoteKeys.Contains(r.ObjectKey) ? "EXISTS" : "EXPIRED";
                    if (r.RemoteStatus != status)
                    {
                        r.RemoteStatus = status;
                        _history.SetRemoteStatus(r.ObjectKey, status);
                    }
                }

                // OSS 有、本地无 -> 补录（换电脑或重装软件后恢复）
                int recovered = 0;
                foreach (var o in remote.Where(o => !localKeys.Contains(o.Key)))
                {
                    _history.Upsert(new UploadRecord
                    {
                        ObjectKey     = o.Key,
                        OriginalName  = Path.GetFileName(o.Key),
                        LocalPath     = string.Empty,
                        FileSize      = o.Size,
                        UploadStatus  = "SUCCESS",
                        RemoteStatus  = "EXISTS",
                        CreatedAt     = o.LastModified,
                        LastCheckedAt = DateTime.Now,
                    });
                    recovered++;
                }

                Dispatcher.Invoke(() =>
                {
                    LoadFromDatabase();
                    SetStatus(recovered > 0
                        ? $"对账完成，从 OSS 补录 {recovered} 条记录。"
                        : $"对账完成，OSS 上现存 {remote.Count} 个文件。", error: false);
                    RefreshButton.IsEnabled = true;
                });
            }
            catch (Aliyun.OSS.Common.OssException ex)
            {
                Dispatcher.Invoke(() =>
                {
                    SetStatus(OssService.DescribeOssError(ex), error: true);
                    RefreshButton.IsEnabled = true;
                });
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    SetStatus($"对账失败：{ex.Message}", error: true);
                    RefreshButton.IsEnabled = true;
                });
            }
        });
    }

    private void SetStatus(string message, bool error)
    {
        StatusText.Text = message;
        StatusText.Foreground = error ? ThemeBrushes.Danger : ThemeBrushes.Muted;
    }

    // ------------------------------------------------------------------
    // 命令预览
    // ------------------------------------------------------------------

    private void RecordList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecordList.SelectedItem is not HistoryItem item)
        {
            CommandPreview.Text = string.Empty;
            return;
        }

        if (!item.IsAvailable)
        {
            CommandPreview.Text = "该文件已不在 OSS 上（可能已被生命周期规则自动清理），无法生成下载链接。";
            return;
        }

        CommandPreview.Text = BuildCommand(item) ?? string.Empty;
    }

    /// <summary>
    /// 链接是现签的，不从数据库读。这样链接永远是新鲜的 7 天，
    /// 历史库泄露也不等于文件泄露。
    /// </summary>
    private string? BuildCommand(HistoryItem item)
    {
        var oss = OssService.TryCreate(Config, out string error);
        if (oss is null) { SetStatus(error, error: true); return null; }

        try
        {
            string url = oss.GeneratePresignedUrl(item.Record.ObjectKey, item.Record.OriginalName);
            return CommandFormatter.Build(Config.CommandFormat, item.Record.OriginalName, url, item.Record.Md5);
        }
        catch (Exception ex)
        {
            SetStatus($"生成链接失败：{ex.Message}", error: true);
            return null;
        }
    }

    // ------------------------------------------------------------------
    // 按钮
    // ------------------------------------------------------------------

    private void CopyCommand_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(CommandPreview.Text)) return;
        if (UploadWindow.TrySetClipboard(CommandPreview.Text))
            SetStatus("已复制到剪贴板。", error: false);
    }

    private void CopyRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not HistoryItem item) return;

        string? command = BuildCommand(item);
        if (command is null) return;

        CommandPreview.Text = command;
        if (UploadWindow.TrySetClipboard(command))
            SetStatus($"已复制「{item.OriginalName}」的下载命令。", error: false);
    }

    /// <summary>删除 OSS 上的文件，本地记录保留并标记为已删除（保留操作痕迹）。</summary>
    private void DeleteRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not HistoryItem item) return;

        var confirm = MessageBox.Show(
            $"确定要从 OSS 删除以下文件吗？\n\n{item.OriginalName}\n\n删除后已发出的下载链接将立即失效，此操作不可恢复。",
            "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        var oss = OssService.TryCreate(Config, out string error);
        if (oss is null) { SetStatus(error, error: true); return; }

        try
        {
            oss.Delete(item.Record.ObjectKey);
            _history.SetRemoteStatus(item.Record.ObjectKey, "DELETED");
            LoadFromDatabase();
            SetStatus($"已删除「{item.OriginalName}」。", error: false);
        }
        catch (Aliyun.OSS.Common.OssException ex) { SetStatus(OssService.DescribeOssError(ex), error: true); }
        catch (Exception ex) { SetStatus($"删除失败：{ex.Message}", error: true); }
    }

    /// <summary>只从本地列表移除记录，不动 OSS。</summary>
    private void ForgetRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not HistoryItem item) return;

        var confirm = MessageBox.Show(
            $"仅从本地历史中移除这条记录吗？\n\n{item.OriginalName}\n\nOSS 上的文件不会被删除。",
            "移除记录", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            _history.Remove(item.Record.ObjectKey);
            LoadFromDatabase();
            SetStatus("已从本地历史移除。", error: false);
        }
        catch (Exception ex) { SetStatus($"移除失败：{ex.Message}", error: true); }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        LoadFromDatabase();
        Reconcile();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (App.Current.ShowSettingsDialog(this))
        {
            DeviceText.Text = DeviceIdentity.DisplayName(Config);
            LoadFromDatabase();
        }
    }

    private void ShowExpired_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyFilter();
    }
}
