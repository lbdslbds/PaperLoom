using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using PaperLoom.Core;

internal static class SchedulingChecks
{
    private const ulong MiB = 1024 * 1024;
    private static readonly MemorySnapshot Plenty = new(16384 * MiB, 12000 * MiB, 12000 * MiB);
    private sealed class Recorder : HttpMessageHandler
    {
        public readonly List<long> Starts = [];
        public bool Reject;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Starts.Add(Stopwatch.GetTimestamp());
            if (!Reject) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            Reject = false;
            var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            reply.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return Task.FromResult(reply);
        }
    }

    internal static async Task RunAsync(Preferences config, Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        using var handler = new Recorder();
        using var client = new HttpClient(handler);
        var budget = new RequestBudget(4);
        async Task Send(RequestBudget gate, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.invalid/v1/chat/completions");
            using var response = await gate.SendAsync(client, request, ct);
        }

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Send(budget, token)));
        var times = handler.Starts;
        check(times.Count == 10 && Enumerable.Range(4, 6).All(i =>
            Stopwatch.GetElapsedTime(times[i - 4], times[i]) >= TimeSpan.FromSeconds(1)),
            "Ten concurrent requests obey every rolling 1-second window at 4 QPS");

        var dynamicBudget = new RequestBudget(5);
        await Send(dynamicBudget, token);
        dynamicBudget.Limit = 1;
        var dynamicQueue = new TranslationQueue(dynamicBudget, () => Plenty);
        var paused = dynamicQueue.RunAsync(_ => Task.FromResult(42), token);
        check(!paused.IsCompleted && dynamicQueue.Pause == QueuePause.Capacity,
            "Lowering QPS retains the previous window and queues papers");
        dynamicBudget.Limit = 10;
        check(await paused == 42, "Increasing QPS admits the waiting paper without a restart");

        var backoff = new RequestBudget(6);
        handler.Reject = true;
        await Send(backoff, token);
        var state = backoff.Snapshot();
        check(state.EffectiveLimit == 3 && state.Cooldown > TimeSpan.Zero, "429 halves throughput and sets cooldown");
        var stopped = new TranslationQueue(backoff, () => Plenty);
        using var cancelled = new CancellationTokenSource();
        var skipped = stopped.RunAsync(_ => Task.FromResult(1), cancelled.Token);
        check(stopped.Pause == QueuePause.Backoff, "No paper starts during upstream cooldown");
        var discarded = Send(backoff, cancelled.Token);
        int before = times.Count;
        cancelled.Cancel();
        try { await skipped; throw new Exception("Paper was not cancelled"); } catch (OperationCanceledException) { }
        try { await discarded; throw new Exception("Request was not cancelled"); } catch (OperationCanceledException) { }
        await Send(backoff, token);
        check(times.Count == before + 1 && Stopwatch.GetElapsedTime(times[^2], times[^1]) >= TimeSpan.FromSeconds(1),
            "Retry-After respected and a cancelled request never reached the network");

        int pressure = 1;
        var guarded = new TranslationQueue(new RequestBudget(10),
            () => Volatile.Read(ref pressure) == 1 ? Plenty with { Available = 300 * MiB } : Plenty,
            ramp: TimeSpan.Zero);
        var wait = guarded.RunAsync(_ => Task.FromResult(1), token);
        check(!wait.IsCompleted && guarded.Pause == QueuePause.Memory &&
            !(Plenty with { CommitRemaining = 200 * MiB }).CanStart(0),
            "Physical and commit pressure pause admissions");
        Volatile.Write(ref pressure, 0);
        check(await wait == 1, "Recovery resumes the queue automatically");

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int running = 0;
        async Task<int> Block(CancellationToken ct)
        {
            Interlocked.Increment(ref running);
            await release.Task.WaitAsync(ct);
            return 1;
        }
        var six = Enumerable.Range(0, 6).Select(_ => guarded.RunAsync(Block, token)).ToArray();
        check(running == 6 && six.All(t => !t.IsCompleted), "Six papers can run at once without the old fixed cap");
        release.SetResult();
        await Task.WhenAll(six);

        var twoSlots = new MemorySnapshot(8192 * MiB, 2560 * MiB, 8192 * MiB);
        var queue = new TranslationQueue(new RequestBudget(10), () => twoSlots, ramp: TimeSpan.Zero);
        release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        running = 0;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var cancelWaiting = CancellationTokenSource.CreateLinkedTokenSource(token);
        var one = queue.RunAsync(Block, cancel.Token);
        var two = queue.RunAsync(Block, token);
        var three = queue.RunAsync(Block, cancelWaiting.Token);
        var four = queue.RunAsync(Block, token);
        check(running == 2 && queue.Pause == QueuePause.Memory, "Reserve memory while processes load");
        cancelWaiting.Cancel();
        try { await three; throw new Exception(); } catch (OperationCanceledException) { }
        cancel.Cancel();
        try { await one; throw new Exception(); } catch (OperationCanceledException) { }
        release.SetResult();
        await Task.WhenAll(two, four);
        check(running == 3 && two.IsCompletedSuccessfully, "Cancel active and queued papers independently");
        try { await queue.RunAsync<int>(_ => throw new IOException(), token); } catch (IOException) { }
        check(await queue.RunAsync(_ => Task.FromResult(1), token) == 1, "Failure does not stall the next paper");

        var relay = new ModelRelay(new RequestBudget(4));
        await using var session = await relay.OpenAsync(config, token);
        await using var other = await relay.OpenAsync(config, token);
        check(session.BaseUrl.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) && session.BaseUrl == other.BaseUrl &&
            session.Token != other.Token && session.Token != config.ReadKey(), "One loopback relay, distinct disposable tokens");
        using var local = new HttpClient(new HttpClientHandler { UseProxy = false });
        async Task<HttpStatusCode> Post(string id)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, session.BaseUrl + "/chat/completions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", id);
            request.Content = new StringContent("""{"model":"wrong-model"}""", Encoding.UTF8, "application/json");
            using var response = await local.SendAsync(request, token);
            return response.StatusCode;
        }
        check(await Post("invalid") == HttpStatusCode.Unauthorized &&
            await Post(session.Token) == HttpStatusCode.BadRequest, "Unauthenticated or wrong-model calls are rejected");
        await session.DisposeAsync();
        check(await Post(session.Token) == HttpStatusCode.Unauthorized, "Finished paper token revoked");
    }
}
