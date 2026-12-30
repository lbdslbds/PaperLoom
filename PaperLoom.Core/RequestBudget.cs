using System.Net;
using System.Net.Http.Headers;

namespace PaperLoom.Core;

public readonly record struct RateSnapshot(int Limit, int EffectiveLimit, int LastSecond,
    double Average, int Waiting, TimeSpan Cooldown)
{
    public bool HasCapacity => Cooldown == TimeSpan.Zero && Waiting == 0 &&
        LastSecond < EffectiveLimit && Average < EffectiveLimit * 0.95;
}

/// <summary>One monotonic sliding window for every outgoing model request, across all batches.</summary>
public sealed class RequestBudget
{
    public const int MaxQps = 1000;
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private readonly TimeProvider _time;
    private readonly long _origin;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _dispatch = new(1, 1);
    private readonly Queue<TimeSpan> _second = new();
    private readonly Queue<TimeSpan> _recent = new();
    private int _limit;
    private int _waiting;
    private int _penalty;
    private TimeSpan _pauseUntil;
    private TimeSpan _recoverAt;
    private TimeSpan? _last;

    public RequestBudget(int limit, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _origin = _time.GetTimestamp();
        Limit = limit;
    }

    private TimeSpan Now => _time.GetElapsedTime(_origin);

    public int Limit
    {
        get { lock (_sync) return _limit; }
        set
        {
            if (value is < 1 or > MaxQps) throw new ArgumentOutOfRangeException(nameof(value));
            lock (_sync) _limit = value; // Keep all outstanding requests and their history.
        }
    }

    private RateSnapshot Read(TimeSpan now)
    {
        while (_second.TryPeek(out var stamp) && now - stamp >= Second) _second.Dequeue();
        while (_recent.TryPeek(out var sample) && now - sample >= 5 * Second) _recent.Dequeue();
        if (now >= _recoverAt) _penalty = 0;
        int effective = Math.Max(1, _limit >> _penalty);
        return new(_limit, effective, _second.Count, _recent.Count / 5d, Volatile.Read(ref _waiting),
            _pauseUntil > now ? _pauseUntil - now : TimeSpan.Zero);
    }

    public RateSnapshot Snapshot()
    {
        lock (_sync) return Read(Now);
    }

    // Pace starts as well as enforcing the rolling count. Only the next sender sleeps.
    // A slow response never holds the dispatch semaphore.
    public async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request,
        CancellationToken cancellation)
    {
        Task<HttpResponseMessage> pending;
        Interlocked.Increment(ref _waiting);
        try
        {
            await _dispatch.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                while (true)
                {
                    TimeSpan wait;
                    lock (_sync)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var now = Now;
                        var state = Read(now);
                        wait = state.Cooldown;
                        if (_last is { } last)
                        {
                            var spacing = TimeSpan.FromTicks((TimeSpan.TicksPerSecond + state.EffectiveLimit - 1) / state.EffectiveLimit);
                            if (last + spacing - now > wait) wait = last + spacing - now;
                        }
                        if (_second.Count >= state.EffectiveLimit && _second.Peek() + Second - now > wait)
                            wait = _second.Peek() + Second - now;
                        if (wait <= TimeSpan.Zero)
                        {
                            pending = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
                            var sent = Now;
                            _last = sent;
                            _second.Enqueue(sent);
                            _recent.Enqueue(sent);
                            break;
                        }
                    }
                    // Reconsider live changes to the limit without a full second of lag.
                    var delay = TimeSpan.FromMilliseconds(Math.Clamp(Math.Ceiling(wait.TotalMilliseconds), 1, 125));
                    await Task.Delay(delay, _time, cancellation).ConfigureAwait(false);
                }
            }
            finally { _dispatch.Release(); }
        }
        finally { Interlocked.Decrement(ref _waiting); }

        var response = await pending.ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests) BackOff(response.Headers.RetryAfter);
        return response;
    }

    private void BackOff(RetryConditionHeaderValue? retry)
    {
        lock (_sync)
        {
            var now = Now;
            // A burst of simultaneous 429s counts as one backoff episode.
            if (now >= _pauseUntil) _penalty = Math.Min(_penalty + 1, 6);
            var delay = retry?.Delta ?? (retry?.Date - _time.GetUtcNow()) ?? TimeSpan.Zero;
            if (delay <= TimeSpan.Zero) delay = TimeSpan.FromSeconds(Math.Min(60, 1 << _penalty));
            if (now + delay > _pauseUntil) _pauseUntil = now + delay;
            _recoverAt = _pauseUntil + TimeSpan.FromSeconds(30);
        }
    }
}
