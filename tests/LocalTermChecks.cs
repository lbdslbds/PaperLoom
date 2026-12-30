using PaperLoom.Core;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed class FixtureWorker : ITermWorker
{
    public int Starts, Stops, Calls, Overlap;
    private int _inFlight;
    public Task StartAsync(CancellationToken token)
    {
        Starts++;
        return Task.CompletedTask;
    }
    public async Task<string> ExtractAsync(string prompt, string target, CancellationToken token)
    {
        Interlocked.Increment(ref Calls);
        if (Interlocked.Increment(ref _inFlight) > 1) Overlap++;
        try
        {
            await Task.Delay(80, token);
            if (target != "zh" || !prompt.Contains("telescope", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Wrong paper text");
            return """[{"src":"telescope","tgt":"望远镜"}]""";
        }
        finally { Interlocked.Decrement(ref _inFlight); }
    }
    public ValueTask DisposeAsync() { Stops++; return ValueTask.CompletedTask; }
}

internal static class LocalTermChecks
{
    private sealed class Mirror : HttpMessageHandler
    {
        public bool Redirect;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host != "modelscope.cn") throw new Exception("Request left the mirror");
            if (Redirect)
            {
                var move = new HttpResponseMessage(HttpStatusCode.Redirect);
                move.Headers.Location = new Uri("https://example.invalid/weights");
                return Task.FromResult(move);
            }
            if (request.Headers.Range?.Ranges.Single().From != 2) throw new Exception("Range not resumed");
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent([3, 4]) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(2, 3, 4);
            return Task.FromResult(response);
        }
    }

    internal static async Task RunAsync(string root, Preferences settings, Action<bool, string> check)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        using var resource = typeof(MiniCpmInstaller).Assembly.GetManifestResourceStream("PaperLoom.NpuWorker");
        check(resource is { Length: > 500 } && !new MiniCpmInstaller(root).Installed &&
            MiniCpmInstaller.Files.Length == 12 && MiniCpmInstaller.Files.All(x => x.Hash.Length == 64),
            "NPU worker is present but no model or runtime is installed by default");
        var file = Path.Combine(root, "fixture.bin");
        byte[] contents = [1, 2, 3, 4];
        var hash = Convert.ToHexString(SHA256.HashData(contents));
        using var mirror = new Mirror();
        using var client = new HttpClient(mirror);
        File.WriteAllBytes(file + ".part", [1, 2]);
        await MiniCpmInstaller.FetchAsync(client, file, 4, hash, _ => { }, token);
        check(File.ReadAllBytes(file).SequenceEqual(contents), "Mirror download resumes and verifies SHA-256");
        File.WriteAllBytes(file + ".part", [9, 9]);
        try
        {
            await MiniCpmInstaller.FetchAsync(client, file, 4, new string('0', 64), _ => { }, token);
            throw new Exception("Tampered file accepted");
        }
        catch (IOException) { }
        check(!File.Exists(file + ".part") && File.ReadAllBytes(file).SequenceEqual(contents),
            "Checksum failure cannot overwrite installed files");
        mirror.Redirect = true;
        try
        {
            await MiniCpmInstaller.FetchAsync(client, file + ".other", 4, hash, _ => { }, token);
            throw new Exception("Unsafe redirect");
        }
        catch (IOException) { check(true, "External model redirect refused"); }

        var glossary = new GlossaryStore(root);
        glossary.Save("en", "zh", GlossaryStore.ParseEditor("star = 恒星\r\nnetwork = 网络"));
        await Task.WhenAll(Enumerable.Range(1, 6).Select(i => Task.Run(() =>
            glossary.Merge("en", "zh", [new("star", "星星"), new($"key{i}", $"值{i}")] ), token)));
        var entries = glossary.Load("en", "zh");
        check(entries.Length == 8 && entries.Any(x => x.Source == "star" && x.Target == "恒星") &&
            glossary.Load("en", "ja").Length == 0, "Concurrent glossary merges preserve edits and language pairs");
        try { GlossaryStore.ParseEditor("x = a\nX = b"); throw new Exception("Duplicate accepted"); }
        catch (ArgumentException) { check(true, "Duplicate glossary entry rejected"); }

        const ulong gib = 1024UL * 1024 * 1024;
        var memory = new MemorySnapshot(16 * gib, 5 * gib, 12 * gib);
        check(memory.CanStart(0) && !memory.CanStart(0, true) && !memory.CanLoadModel(),
            "A cold NPU reserves additional physical and commit headroom");

        var worker = new FixtureWorker();
        var local = new LocalTermQueue(() => worker);
        var budget = new RequestBudget(1);
        var relay = new ModelRelay(budget, local);
        await using var first = await relay.OpenAsync(settings with { LocalTerms = true }, token);
        await using var second = await relay.OpenAsync(settings with { LocalTerms = true }, token);
        await using var cloud = await relay.OpenAsync(settings, token);
        using var loopback = new HttpClient(new HttpClientHandler { UseProxy = false });
        async Task<HttpStatusCode> Post(ModelRelay.Session session)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, session.BaseUrl + "/terms/chat/completions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            request.Content = new StringContent(
                """{"model":"paperloom-minicpm5","messages":[{"role":"user","content":"telescope"}]}""",
                Encoding.UTF8, "application/json");
            using var reply = await loopback.SendAsync(request, token);
            if (reply.IsSuccessStatusCode)
            {
                using var answer = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(token));
                if (!answer.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content")
                    .GetString()!.Contains("望远镜")) throw new Exception("Invalid local response");
            }
            return reply.StatusCode;
        }
        var results = await Task.WhenAll(Post(first), Post(second), Post(first));
        check(results.All(x => x == HttpStatusCode.OK) && worker.Starts == 1 && worker.Calls == 3 &&
            worker.Overlap == 0 && budget.Snapshot().Waiting == 0 && budget.Snapshot().Average == 0,
            "Two papers share a single serialized NPU worker with zero cloud requests");
        check(await Post(cloud) == HttpStatusCode.BadRequest, "Cloud token cannot use local terms endpoint");
        await first.DisposeAsync();
        check(worker.Stops == 0 && await Post(first) == HttpStatusCode.Unauthorized, "Revocation leaves other jobs running");
        await second.DisposeAsync();
        check(worker.Stops == 1 && !local.Loaded, "Last paper unloads the NPU");
    }
}
