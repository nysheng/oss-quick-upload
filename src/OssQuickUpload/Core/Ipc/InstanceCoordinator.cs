using System.IO.Pipes;
using System.Text;

namespace OssQuickUpload.Core.Ipc;

internal static class IpcCommands
{
    public const string Upload = "UPLOAD";
    public const string Show   = "SHOW";
}

internal enum DeliveryResult
{
    /// 主进程已收下
    Delivered,
    /// 主进程正在退出，别投给它
    ServerShuttingDown,
    /// 连不上，可能压根没有主进程
    NoServer,
}

internal enum StartupRole
{
    /// 我是主进程，应继续启动
    Primary,
    /// 已把参数交给主进程，我应立即退出
    Delivered,
    /// 抢不到也投不进去，应提示用户
    Busy,
}

/// <summary>
/// 单实例协调（设计方案 7.2.5）。
///
/// 最容易出 bug 的是退出竞态：主进程"队列空了准备退出"时，
/// Mutex 还没释放（新进程抢不到），管道已经关了（新进程连不上），任务会静默丢失。
/// 对策是三层保险：ShuttingDown 握手 → 重试 → 降级为自己当主进程。
/// </summary>
internal sealed class InstanceCoordinator : IDisposable
{
    // Local\ 是会话级：多用户/远程桌面下各会话互不干扰。
    // 用 Global\ 会导致两个用户的实例互抢，管道还会撞上跨会话权限问题。
    private const string MutexName = @"Local\OssQuickUpload.SingleInstance";
    internal const string PipeName = "OssQuickUpload.Pipe";

    private Mutex? _mutex;
    private bool _owned;
    private PipeServer? _server;

    /// <summary>主进程收到其他实例投递过来的消息。</summary>
    public event Action<string, List<string>>? MessageReceived;

    public static StartupRole Acquire(
        string command,
        IReadOnlyList<string> paths,
        out InstanceCoordinator? coordinator,
        out string error)
    {
        error = string.Empty;
        var candidate = new InstanceCoordinator();

        // 快路径 + 重试：主进程可能正好在退出中，等它退干净我就能当主进程
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (candidate.TryOwnMutex(TimeSpan.Zero))
            {
                coordinator = candidate;
                return StartupRole.Primary;
            }

            var result = PipeClient.TrySend(command, paths, timeoutMs: 500);
            if (result == DeliveryResult.Delivered)
            {
                candidate.Dispose();
                coordinator = null;
                return StartupRole.Delivered;
            }

            // ServerShuttingDown / NoServer 都再等等
            Thread.Sleep(200);
        }

        // 降级：主进程迟迟不放手，等它最多 3 秒
        if (candidate.TryOwnMutex(TimeSpan.FromSeconds(3)))
        {
            coordinator = candidate;
            return StartupRole.Primary;
        }

        candidate.Dispose();
        coordinator = null;
        error = "程序正忙，请稍后重试。";
        return StartupRole.Busy;
    }

    private bool TryOwnMutex(TimeSpan timeout)
    {
        _mutex ??= new Mutex(initiallyOwned: false, MutexName);

        try { _owned = _mutex.WaitOne(timeout, exitContext: false); }
        catch (AbandonedMutexException) { _owned = true; }  // 上个持有者崩了，所有权归我

        return _owned;
    }

    /// <summary>成为主进程后调用：开始接收其他实例投递的文件。</summary>
    public void StartServer()
    {
        _server = new PipeServer();
        _server.MessageReceived += (cmd, paths) => MessageReceived?.Invoke(cmd, paths);
        _server.Start();
    }

    /// <summary>
    /// 退出前调用。顺序必须是：置 ShuttingDown → 关管道 → 释放 Mutex。
    /// 反过来先释放 Mutex 会短暂出现两个主进程同时活着。
    /// </summary>
    public void BeginShutdown() => _server?.BeginShutdown();

    public void Dispose()
    {
        _server?.Dispose();
        _server = null;

        if (_mutex is not null)
        {
            if (_owned)
            {
                try { _mutex.ReleaseMutex(); } catch (Exception) { /* 已释放 */ }
                _owned = false;
            }
            _mutex.Dispose();
            _mutex = null;
        }
    }
}

/// <summary>常驻的命名管道服务端——只要主进程活着就一直接收。</summary>
internal sealed class PipeServer : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private volatile bool _shuttingDown;

    public event Action<string, List<string>>? MessageReceived;

    public void Start() => Task.Run(AcceptLoopAsync);

    public void BeginShutdown() => _shuttingDown = true;

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(
                    InstanceCoordinator.PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                await HandleAsync(pipe).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception)
            {
                // 单个连接出错不能让服务端停摆
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
        {
            AutoFlush = true,
        };

        string? header = await reader.ReadLineAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(header)) return;

        if (_shuttingDown)
        {
            // 告诉对方"我要退了，你自己当主进程去"，避免任务丢失
            await writer.WriteLineAsync("SHUTDOWN").ConfigureAwait(false);
            return;
        }

        string[] parts = header.Split(' ', 2);
        string command = parts[0];
        int count = parts.Length > 1 && int.TryParse(parts[1], out int n) ? n : 0;

        var paths = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            string? line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (line is null) break;
            if (!string.IsNullOrWhiteSpace(line)) paths.Add(line);
        }

        await writer.WriteLineAsync("OK").ConfigureAwait(false);
        MessageReceived?.Invoke(command, paths);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}

internal static class PipeClient
{
    public static DeliveryResult TrySend(string command, IReadOnlyList<string> paths, int timeoutMs)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(
                ".", InstanceCoordinator.PipeName, PipeDirection.InOut);

            pipe.Connect(timeoutMs);

            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
            {
                AutoFlush = true,
            };
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);

            writer.WriteLine($"{command} {paths.Count}");
            foreach (string p in paths) writer.WriteLine(p);

            string? response = reader.ReadLine();
            return response == "OK" ? DeliveryResult.Delivered : DeliveryResult.ServerShuttingDown;
        }
        catch (TimeoutException) { return DeliveryResult.NoServer; }
        catch (IOException)      { return DeliveryResult.NoServer; }
        catch (Exception)        { return DeliveryResult.NoServer; }
    }
}
