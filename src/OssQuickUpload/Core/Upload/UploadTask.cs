using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace OssQuickUpload.Core.Upload;

internal enum UploadState
{
    Queued,
    Hashing,
    Uploading,
    Success,
    Failed,
    Cancelled,
}

/// <summary>队列中的一个上传任务。界面直接绑定这个对象。</summary>
internal sealed class UploadTask : INotifyPropertyChanged
{
    public UploadTask(string localPath)
    {
        LocalPath = localPath;
        FileName  = Path.GetFileName(localPath);

        try { FileSize = new FileInfo(localPath).Length; }
        catch (Exception) { FileSize = 0; }
    }

    public string Id        { get; } = Guid.NewGuid().ToString("N");
    public string LocalPath { get; }
    public string FileName  { get; }
    public long   FileSize  { get; }

    private UploadState _state = UploadState.Queued;
    public UploadState State
    {
        get => _state;
        set { if (Set(ref _state, value)) { Notify(nameof(StatusText)); Notify(nameof(IsFinished)); } }
    }

    private long _transferred;
    public long Transferred
    {
        get => _transferred;
        set { if (Set(ref _transferred, value)) { Notify(nameof(Progress)); Notify(nameof(StatusText)); } }
    }

    public double Progress => FileSize <= 0 ? 0 : Math.Clamp(_transferred * 100.0 / FileSize, 0, 100);

    public bool IsFinished => State is UploadState.Success or UploadState.Failed or UploadState.Cancelled;

    private string _objectKey = string.Empty;
    public string ObjectKey { get => _objectKey; set => Set(ref _objectKey, value); }

    private string _md5 = string.Empty;
    public string Md5 { get => _md5; set => Set(ref _md5, value); }

    private string _downloadUrl = string.Empty;
    public string DownloadUrl { get => _downloadUrl; set => Set(ref _downloadUrl, value); }

    /// <summary>重复投递时短暂点亮该行，让用户确认"刚才那次右键生效了"。</summary>
    private bool _isHighlighted;
    public bool IsHighlighted { get => _isHighlighted; set => Set(ref _isHighlighted, value); }

    private string _errorMessage = string.Empty;
    public string ErrorMessage
    {
        get => _errorMessage;
        set { if (Set(ref _errorMessage, value)) Notify(nameof(StatusText)); }
    }

    // ---- 速度 / 剩余时间：用滑动采样，避免瞬时抖动 ----
    private readonly Stopwatch _clock = new();
    private long _lastBytes;
    private TimeSpan _lastTime;
    private double _bytesPerSecond;

    public void BeginTransfer()
    {
        _clock.Restart();
        _lastBytes = 0;
        _lastTime  = TimeSpan.Zero;
    }

    public void ReportProgress(long transferred)
    {
        TimeSpan now = _clock.Elapsed;
        double deltaSec = (now - _lastTime).TotalSeconds;

        if (deltaSec >= 0.5)
        {
            double instant = (transferred - _lastBytes) / deltaSec;
            // 指数平滑，读数不跳
            _bytesPerSecond = _bytesPerSecond <= 0 ? instant : _bytesPerSecond * 0.7 + instant * 0.3;
            _lastBytes = transferred;
            _lastTime  = now;
            Notify(nameof(StatusText));
        }

        Transferred = transferred;
    }

    public string StatusText => State switch
    {
        UploadState.Queued    => "排队中",
        UploadState.Hashing   => "计算校验值…",
        UploadState.Uploading => $"{FormatSize(Transferred)} / {FormatSize(FileSize)}   {FormatSpeed()}   {FormatEta()}",
        UploadState.Success   => FormatSize(FileSize),
        UploadState.Failed    => string.IsNullOrEmpty(ErrorMessage) ? "失败" : ErrorMessage,
        UploadState.Cancelled => "已取消",
        _                     => string.Empty,
    };

    private string FormatSpeed()
        => _bytesPerSecond <= 0 ? string.Empty : $"{FormatSize((long)_bytesPerSecond)}/s";

    private string FormatEta()
    {
        if (_bytesPerSecond <= 0 || FileSize <= 0) return string.Empty;

        double remain = (FileSize - Transferred) / _bytesPerSecond;
        if (remain <= 0 || double.IsInfinity(remain)) return string.Empty;

        var ts = TimeSpan.FromSeconds(remain);
        if (ts.TotalHours >= 1) return $"剩余 {(int)ts.TotalHours} 小时 {ts.Minutes} 分";
        if (ts.TotalMinutes >= 1) return $"剩余 {ts.Minutes} 分 {ts.Seconds} 秒";
        return $"剩余 {ts.Seconds} 秒";
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double v = bytes / 1024.0;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {units[i]}";
    }

    // ---- INotifyPropertyChanged ----
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name);
        return true;
    }

    private void Notify(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
