using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using Aliyun.OSS;
using Aliyun.OSS.Common;
using OssQuickUpload.Core.Config;
using OssQuickUpload.Core.History;
using OssQuickUpload.Core.Oss;

namespace OssQuickUpload.Core.Upload;

/// <summary>
/// 常驻上传队列（设计方案 7.2）。
///
/// 这是整个程序的核心：右键菜单每次触发都是一个新进程，它们把文件投递给主进程后退出，
/// 主进程把文件追加进这个队列。因此"一次多选 10 个文件"和"传着传着又右键一个"
/// 走的是完全相同的路径，区别只是消费者当时空闲还是在跑。
/// </summary>
internal sealed class UploadQueue
{
    private readonly BlockingCollection<UploadTask> _pending = new();
    private readonly Dispatcher _dispatcher;
    private readonly HistoryRepository _history;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Thread> _workers = [];
    private int _activeCount;

    public UploadQueue(Dispatcher dispatcher, HistoryRepository history, AppConfig config)
    {
        _dispatcher = dispatcher;
        _history    = history;
        Config      = config;
    }

    /// <summary>设置变更后由外部替换，下一个任务即生效。</summary>
    public AppConfig Config { get; set; }

    public ObservableCollection<UploadTask> Tasks { get; } = [];

    /// <summary>已在队列中的文件被重复投递（界面用来闪烁高亮提示）。</summary>
    public event EventHandler<UploadTask>? DuplicateRejected;

    /// <summary>队列跑空（所有任务终态）。界面据此决定是否开始自动关闭倒计时。</summary>
    public event EventHandler? Drained;

    public bool HasPendingWork =>
        _pending.Count > 0 || Volatile.Read(ref _activeCount) > 0;

    public void Start()
    {
        int concurrency = Math.Clamp(Config.MaxConcurrency, 1, 3);
        for (int i = 0; i < concurrency; i++)
        {
            var t = new Thread(WorkerLoop) { IsBackground = true, Name = $"upload-worker-{i}" };
            _workers.Add(t);
            t.Start();
        }
    }

    public void Stop()
    {
        _cts.Cancel();
        _pending.CompleteAdding();
    }

    /// <summary>
    /// 入队。必须在 UI 线程调用（会改 ObservableCollection）。
    /// 返回真正新入队的数量。
    /// </summary>
    public int Enqueue(IEnumerable<string> paths)
    {
        int added = 0;

        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;

            string full;
            try { full = Path.GetFullPath(path); }
            catch (Exception) { continue; }

            // 去重只针对未完成的任务：已传成功的文件允许再传，
            // 用户很可能是改了内容要传新版本，会生成新的 shortId，互不覆盖。
            var existing = Tasks.FirstOrDefault(t =>
                string.Equals(t.LocalPath, full, StringComparison.OrdinalIgnoreCase) && !t.IsFinished);

            if (existing is not null)
            {
                DuplicateRejected?.Invoke(this, existing);
                continue;
            }

            var task = new UploadTask(full);
            Tasks.Add(task);

            if (!File.Exists(full))
            {
                task.ErrorMessage = "文件不存在";
                task.State = UploadState.Failed;
                continue;
            }

            _pending.Add(task);
            added++;
        }

        // 全部文件都在入队阶段就被判定无效（不存在/重复）时，消费者线程根本不会被唤醒，
        // Drained 就永远不会触发，浮窗也就不会进入自动关闭倒计时。这里补一次。
        if (!HasPendingWork)
            _dispatcher.BeginInvoke(() => Drained?.Invoke(this, EventArgs.Empty));

        return added;
    }

    // ------------------------------------------------------------------
    // 消费者
    // ------------------------------------------------------------------

    private void WorkerLoop()
    {
        try
        {
            foreach (var task in _pending.GetConsumingEnumerable(_cts.Token))
            {
                Interlocked.Increment(ref _activeCount);
                try { Process(task); }
                catch (Exception ex) { Fail(task, $"内部错误：{ex.Message}"); }
                finally
                {
                    Interlocked.Decrement(ref _activeCount);
                    if (!HasPendingWork)
                        _dispatcher.BeginInvoke(() => Drained?.Invoke(this, EventArgs.Empty));
                }
            }
        }
        catch (OperationCanceledException) { /* 正常退出 */ }
    }

    private void Process(UploadTask task)
    {
        AppConfig config = Config;

        var oss = OssService.TryCreate(config, out string configError);
        if (oss is null) { Fail(task, configError); return; }

        // 排队期间用户可能把文件删了/移走了，取出时必须重新校验
        if (!File.Exists(task.LocalPath)) { Fail(task, "源文件已不存在或已被移动"); return; }

        // ---- 1. MD5（失败不阻断上传，只是拿不到校验值）----
        Set(task, t => t.State = UploadState.Hashing);
        string md5 = string.Empty;
        try { md5 = Md5Helper.Compute(task.LocalPath, _cts.Token); }
        catch (OperationCanceledException) { Set(task, t => t.State = UploadState.Cancelled); return; }
        catch (Exception) { /* 忽略 */ }

        // ---- 2. 上传 ----
        string objectKey = ObjectKeyBuilder.Build(config, task.LocalPath);
        Set(task, t =>
        {
            t.Md5 = md5;
            t.ObjectKey = objectKey;
            t.State = UploadState.Uploading;
            t.BeginTransfer();
        });

        SaveHistory(task, "UPLOADING", "UNKNOWN");

        const int maxAttempts = 3;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                oss.Upload(task.LocalPath, objectKey, md5,
                           (sent, _) => _dispatcher.BeginInvoke(() => task.ReportProgress(sent)),
                           _cts.Token);
                break;
            }
            catch (OperationCanceledException)
            {
                Set(task, t => t.State = UploadState.Cancelled);
                SaveHistory(task, "CANCELLED", "UNKNOWN");
                return;
            }
            catch (OssException ex) when (IsFatal(ex))
            {
                // 配置/权限类错误重试没有意义，直接给出可操作的提示
                Fail(task, OssService.DescribeOssError(ex));
                return;
            }
            catch (Exception ex)
            {
                if (attempt >= maxAttempts)
                {
                    Fail(task, $"上传失败（已重试 {maxAttempts} 次）：{ex.Message}");
                    return;
                }
                // 指数退避 2s / 4s，期间保留 checkpoint，下次可续传
                Thread.Sleep(TimeSpan.FromSeconds(Math.Pow(2, attempt)));
            }
        }

        // ---- 3. 生成签名 URL（本地签名，不发请求）----
        try
        {
            string url = oss.GeneratePresignedUrl(objectKey, task.FileName);
            Set(task, t =>
            {
                t.DownloadUrl = url;
                t.Transferred = t.FileSize;
                t.State = UploadState.Success;
            });
            SaveHistory(task, "SUCCESS", "EXISTS");
        }
        catch (Exception ex)
        {
            // 文件其实已经传上去了，只是链接没签出来——如实告知，别报成上传失败
            Fail(task, $"上传成功但生成链接失败：{ex.Message}");
            SaveHistory(task, "SUCCESS", "EXISTS");
        }
    }

    private static bool IsFatal(OssException ex) => ex.ErrorCode is
        "InvalidAccessKeyId" or "SignatureDoesNotMatch" or "NoSuchBucket" or
        "AccessDenied" or "InvalidBucketName";

    private void Fail(UploadTask task, string message)
    {
        Set(task, t =>
        {
            t.ErrorMessage = message;
            t.State = UploadState.Failed;
        });

        if (!string.IsNullOrEmpty(task.ObjectKey))
            SaveHistory(task, "FAILED", "UNKNOWN");
    }

    private void SaveHistory(UploadTask task, string uploadStatus, string remoteStatus)
    {
        if (string.IsNullOrEmpty(task.ObjectKey)) return;

        try
        {
            _history.Upsert(new UploadRecord
            {
                ObjectKey     = task.ObjectKey,
                OriginalName  = task.FileName,
                LocalPath     = task.LocalPath,
                FileSize      = task.FileSize,
                Md5           = task.Md5,
                UploadStatus  = uploadStatus,
                RemoteStatus  = remoteStatus,
                CreatedAt     = DateTime.Now,
                LastCheckedAt = DateTime.Now,
                ErrorMessage  = task.ErrorMessage,
            });
        }
        catch (Exception)
        {
            // 历史记录写失败不应该影响上传本身
        }
    }

    /// <summary>所有对 UploadTask 的写入都回到 UI 线程，避免绑定跨线程报错。</summary>
    private void Set(UploadTask task, Action<UploadTask> mutate) =>
        _dispatcher.Invoke(() => mutate(task));
}
