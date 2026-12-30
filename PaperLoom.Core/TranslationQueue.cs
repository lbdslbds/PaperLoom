namespace PaperLoom.Core;

public enum QueuePause { None, Starting, Capacity, Memory, Backoff }

/// <summary>Admit one paper at a time, then release the gate for the next candidate.</summary>
public sealed class TranslationQueue
{
    private readonly RequestBudget _budget;
    private readonly Func<MemorySnapshot> _memory;
    private readonly TimeProvider _time;
    private readonly TimeSpan _ramp;
    private readonly SemaphoreSlim _admission = new(1, 1);
    private readonly Dictionary<long, long> _active = [];
    private long _sequence;
    private long _lastStart;
    private volatile QueuePause _pause;
    public QueuePause Pause => _pause;

    public TranslationQueue(RequestBudget budget, Func<MemorySnapshot>? memory = null,
        TimeProvider? time = null, TimeSpan? ramp = null)
    {
        _budget = budget;
        _memory = memory ?? new MemoryGuard().Read;
        _time = time ?? TimeProvider.System;
        _ramp = ramp ?? TimeSpan.FromSeconds(3);
    }

    private QueuePause Evaluate(long now, bool reserveModel)
    {
        var rate = _budget.Snapshot();
        if (rate.Cooldown > TimeSpan.Zero) return QueuePause.Backoff;
        if (!rate.HasCapacity) return QueuePause.Capacity;
        if (_active.Count > 0 && _time.GetElapsedTime(_lastStart, now) < _ramp)
            return QueuePause.Starting;
        int starting = _active.Values.Count(t => _time.GetElapsedTime(t, now) < TimeSpan.FromSeconds(10));
        return _memory().CanStart(starting, reserveModel) ? QueuePause.None : QueuePause.Memory;
    }

    private async Task<long> AdmitAsync(CancellationToken token, Func<bool>? reserveModel)
    {
        await _admission.WaitAsync(token).ConfigureAwait(false);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                lock (_active)
                {
                    long now = _time.GetTimestamp();
                    _pause = Evaluate(now, reserveModel?.Invoke() == true);
                    if (_pause == QueuePause.None)
                    {
                        _lastStart = now;
                        _active.Add(++_sequence, now);
                        return _sequence;
                    }
                }
                await Task.Delay(TimeSpan.FromMilliseconds(250), _time, token).ConfigureAwait(false);
            }
        }
        finally
        {
            _pause = QueuePause.None;
            _admission.Release();
        }
    }

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> translate, CancellationToken token,
        Func<bool>? reserveModel = null)
    {
        // Retain the caller's synchronization context for UI progress callbacks.
        var id = await AdmitAsync(token, reserveModel);
        try
        {
            token.ThrowIfCancellationRequested();
            return await translate(token);
        }
        finally { lock (_active) _active.Remove(id); }
    }
}
