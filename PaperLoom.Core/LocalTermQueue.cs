using System.Diagnostics;
using System.Text.Json;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("PaperLoom.Tests")]

namespace PaperLoom.Core;

internal sealed record TermPrompt(string Prompt, string Target);

internal interface ITermWorker : IAsyncDisposable
{
    Task StartAsync(CancellationToken token);
    Task<string> ExtractAsync(string prompt, string target, CancellationToken token);
}

/// <summary>One local process per overlapping group of papers. Only one request can own stdio.</summary>
public sealed class LocalTermQueue
{
    private readonly Func<ITermWorker> _factory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ITermWorker? _worker;
    private int _users;
    private int _pending;
    public int Pending => Volatile.Read(ref _pending);
    public bool Loaded => Volatile.Read(ref _worker) != null;

    public LocalTermQueue(MiniCpmInstaller installer) : this(() =>
        installer.Installed ? new NpuWorker(installer) : throw new IOException("请先在设置中安装 MiniCPM5-2B。")) { }

    internal LocalTermQueue(Func<ITermWorker> factory) => _factory = factory;

    private async Task<ITermWorker> EnsureAsync(CancellationToken token)
    {
        if (_worker is not null) return _worker;
        var worker = _factory();
        try
        {
            await worker.StartAsync(token).ConfigureAwait(false);
            _worker = worker;
            return worker;
        }
        catch { await worker.DisposeAsync().ConfigureAwait(false); throw; }
    }

    internal async Task AttachAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureAsync(token).ConfigureAwait(false);
            _users++;
        }
        finally { _gate.Release(); }
    }

    internal async ValueTask DetachAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (--_users == 0 && _worker is { } worker)
            {
                _worker = null;
                await worker.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally { _gate.Release(); }
    }

    internal async Task<string> ExtractAsync(string prompt, string target, CancellationToken token)
    {
        Interlocked.Increment(ref _pending);
        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_users == 0) throw new InvalidOperationException("术语任务已结束。");
                var worker = await EnsureAsync(token).ConfigureAwait(false);
                try { return await worker.ExtractAsync(prompt, target, token).ConfigureAwait(false); }
                catch
                {
                    // A cancelled or broken pipe may have a late reply. Never give it to another paper.
                    _worker = null;
                    await worker.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }
            finally { _gate.Release(); }
        }
        finally { Interlocked.Decrement(ref _pending); }
    }
}

internal sealed class NpuWorker(MiniCpmInstaller installer) : ITermWorker
{
    private Process? _process;
    private Task? _stderr;

    public async Task StartAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var memory = installer.Memory.Read();
        if (!memory.CanLoadModel()) throw new IOException(memory.ModelMemoryMessage + "请在内存恢复后重试。");
        using var reader = new StreamReader(typeof(NpuWorker).Assembly.GetManifestResourceStream("PaperLoom.NpuWorker")!);
        var code = await reader.ReadToEndAsync(token).ConfigureAwait(false);
        var info = ChildProcess.Create(installer.Python, installer.Model, ["-I", "-X", "utf8", "-u", "-c", code, "."]);
        _process = Process.Start(info) ?? throw new IOException("无法启动 NPU 推理环境。");
        _stderr = _process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        if (await ReadAsync(token).ConfigureAwait(false) != "READY")
            throw new IOException("MiniCPM5-2B 加载失败，请检查 Intel NPU 和驱动。");
    }

    public async Task<string> ExtractAsync(string prompt, string target, CancellationToken token)
    {
        var json = JsonSerializer.Serialize(new TermPrompt(prompt, target), AppJson.Default.TermPrompt);
        await _process!.StandardInput.WriteLineAsync(json.AsMemory(), token).ConfigureAwait(false);
        var reply = await ReadAsync(token).ConfigureAwait(false);
        if (!reply.StartsWith('[')) throw new IOException("MiniCPM5-2B 未返回有效术语，请重试。");
        return reply;
    }

    private async Task<string> ReadAsync(CancellationToken token)
    {
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(token);
        watchdog.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            while (await _process!.StandardOutput.ReadLineAsync(watchdog.Token).ConfigureAwait(false) is { } line)
                if (line.StartsWith("PL:", StringComparison.Ordinal)) return line[3..];
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new IOException("Intel NPU 响应超时，请检查设备和驱动。"); }
        throw new IOException("本地术语服务意外退出，请检查 NPU 驱动并在设置中重新验证模型。");
    }

    public async ValueTask DisposeAsync()
    {
        if (_process is not { } process) return;
        _process = null;
        using (process)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await _stderr!.ConfigureAwait(false);
        }
    }
}
