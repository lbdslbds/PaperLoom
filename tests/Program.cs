using System.Diagnostics;
using PaperLoom.Core;

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
}

string gate = "PaperLoom.Test." + Guid.NewGuid().ToString("N");
using (var primary = new InstanceGate(gate))
{
    var notified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var secondary = new InstanceGate(gate);
    Check(primary.IsPrimary && !secondary.IsPrimary, "Single-instance election");
    primary.Listen(() => notified.TrySetResult());
    await notified.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(true, "Second launch during startup notifies first window");
}
for (int i = 0; i < 25; i++)
{
    using var next = new InstanceGate(gate);
    if (!next.IsPrimary) throw new Exception($"Restart failed after cycle {i}");
    next.Listen(() => { });
}
Check(true, "Restart immediately after exit for 25 cycles");

string root = Directory.CreateTempSubdirectory("pltest-").FullName;
try
{
    var settings = new SettingsStore(root);
    Check(settings.Load().Theme == "system", "New installations follow the Windows app theme");
    const string secret = "test-only-dummy-token";
    var config = new Preferences().WithConnection("https://example.org/v1/", "fake-model", secret);
    settings.Save(config);
    Check(File.ReadAllText(Path.Combine(root, "settings.json")).Contains(secret) == false,
        "Key is not written as plain text");
    Check(settings.Load().ReadKey() == secret && settings.Load().Endpoint == "https://example.org/v1",
        "DPAPI settings round trip");
    foreach (string address in new[] { "http://example.org", "https://me@example.org", "file:///x", "https://example.org/?key=x", "https://example.org/v1/chat/completions" })
    {
        try { config.WithConnection(address, "fake", secret); throw new Exception("Invalid endpoint accepted"); }
        catch (ArgumentException) { }
    }
    Check(true, "Endpoint validation");

    var legacy = Path.Combine(root, "settings.json");
    File.WriteAllText(legacy, """{"Qps":3,"Parallelism":4}""");
    Check(settings.Load().GlobalQps == 12, "Upgrade v0.1 per-paper settings to the aggregate limit");
    File.WriteAllText(legacy, """{"Memory":{"SystemMiB":1024,"ModelMiB":3072},"GlobalQps":9}""");
    var upgraded = settings.Load();
    Check(upgraded.Theme == "system" && upgraded.Memory == new MemorySettings(1024, null, 3072),
        "Upgrading v0.4 settings preserves independent memory reserves and follows Windows");
    var themed = config with { Memory = upgraded.Memory, GlobalQps = 9, ShareGlossary = true };
    foreach (var theme in new[] { "dark", "light", "system" })
    {
        var changed = themed with { Theme = theme };
        settings.Save(changed);
        Check(settings.Load() == changed, $"Theme {theme} round-trips without changing other settings");
    }
    settings.Save(themed with { Theme = "unknown" });
    Check(settings.Load() == themed, "An unknown theme falls back to Windows without resetting settings");
    settings.Save(config with { GlobalQps = 25 });
    Check(settings.Load().GlobalQps == 25 && !File.ReadAllText(legacy).Contains("Parallelism"),
        "Global QPS persists without a document limit");
    await MemoryChecks.RunAsync(root, config, Check);
    await SchedulingChecks.RunAsync(config, Check);
    await LocalTermChecks.RunAsync(root, config, Check);
    Check(Translator.CreateOutputFolder("same.pdf", root) != Translator.CreateOutputFolder("same.pdf", root),
        "Same-name papers never share output");
    var engine = new EngineInstaller(root);
    Check(!engine.Installed, "No engine by default");
    if (!args.Contains("--engine")) return;

    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(12));
    var token = timeout.Token;
    var status = new Progress<string>(Console.WriteLine);
    var mini = new MiniCpmInstaller(root);
    bool realNpu = args.Contains("--npu");
    if (realNpu)
    {
        int source = Array.IndexOf(args, "--model-dir");
        if (source >= 0)
        {
            Directory.CreateDirectory(mini.Model);
            foreach (var item in MiniCpmInstaller.Files)
                File.Copy(Path.Combine(args[source + 1], item.Name), Path.Combine(mini.Model, item.Name));
        }
        await mini.InstallAsync(status, token);
        Check(mini.Installed, "Real MiniCPM download, hash check and Intel NPU generation");
    }
    await engine.InstallAsync(status, token);
    Check(engine.Installed, "BabelDOC install and import");
    await engine.PrepareAssetsAsync(status, token);
    Check(true, "Layout resources ready");
    var fixture = new ProcessStartInfo(engine.Python)
    {
        UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = root,
        ArgumentList = { "-I", "-X", "utf8", Path.Combine(AppContext.BaseDirectory, "fixture.py") }
    };
    using var server = Process.Start(fixture)!;
    try
    {
        string? port = await server.StandardOutput.ReadLineAsync(token);
        var testOptions = config.WithConnection($"http://127.0.0.1:{int.Parse(port!)}/v1", "fixture-model", secret);
        testOptions = testOptions with { LocalTerms = true, ExportGlossary = true, ShareGlossary = true };
        var budget = new RequestBudget(4);
        var queue = new TranslationQueue(budget);
        var fake = new FixtureWorker();
        var local = realNpu ? new LocalTermQueue(mini) : new LocalTermQueue(() => fake);
        var glossary = new GlossaryStore(root);
        glossary.Save("en", "zh", [new("night sky", "夜空穹顶")]);
        var translator = new Translator(engine, new ModelRelay(budget, local), glossary);
        int active = 0, peak = 0;
        async Task<string> Translate(string name, CancellationToken ct)
        {
            int count = Interlocked.Increment(ref active);
            Interlocked.Exchange(ref peak, Math.Max(peak, count));
            try
            {
                return await translator.TranslateAsync(Path.Combine(root, name), testOptions,
                    new Progress<int>(n => Console.WriteLine($"{name} {n}%")), ct);
            }
            finally { Interlocked.Decrement(ref active); }
        }
        var tasks = new[] { "论文 1.pdf", "论文 2.pdf" }.Select(name =>
            queue.RunAsync(t => Translate(name, t), token)).ToArray();
        string[] folders = await Task.WhenAll(tasks);
        Check(peak == 2, "Real BabelDOC jobs overlapped after adaptive admission");
        Check(folders.Distinct().Count() == 2 && folders.All(d => Directory.GetFiles(d, "*.pdf").Length == 2),
            "Two simultaneous papers produced four PDFs");
        Check(!local.Loaded && (realNpu || (fake.Starts == 1 && fake.Calls >= 2 && fake.Overlap == 0)),
            "BabelDOC routed terms for both papers through one local queue");
        Check(folders.All(d => Directory.GetFiles(d, "*.glossary.csv").Length == 1) &&
            glossary.Load("en", "zh").Any(t => realNpu ? t.Source.Contains("telescope", StringComparison.OrdinalIgnoreCase) :
                t is { Source: "telescope", Target: "望远镜" }), "Bilingual CSV and persistent term library populated");
        Check(!File.Exists(Path.Combine(root, "leak.log")), "Cloud never received term extraction instructions");
        Check(File.Exists(Path.Combine(root, "reuse.log")), "Edited glossary entry reaches the matching translation prompt");
        var stamps = File.ReadAllLines(Path.Combine(root, "calls.log")).Select(long.Parse).ToArray();
        Check(stamps.Length >= 3 && stamps[1] - stamps[0] >= 1_000_000_000L,
            "Authenticated relay retried after the mock provider's 429");
        Check(Enumerable.Range(2, stamps.Length - 2).All(i => stamps[i] - stamps[i - 2] >= 970_000_000L),
            "Both papers together respected the reduced 2 QPS limit at the model endpoint");
        var verify = new ProcessStartInfo(engine.Python)
        {
            UseShellExecute = false,
            WorkingDirectory = root,
            ArgumentList =
            {
                "-I", "-X", "utf8", "-c",
                """
                from pathlib import Path
                import pymupdf
                for folder in Path.cwd().glob('* - 译文 *'):
                    for path in folder.glob('*.pdf'):
                        with pymupdf.open(path) as doc:
                            text = ''.join(page.get_text() for page in doc)
                            assert '恒星' in ''.join(text.split()), path.name
                """
            }
        };
        using var inspection = Process.Start(verify)!;
        await inspection.WaitForExitAsync(token);
        Check(inspection.ExitCode == 0, "The mock translation appears in each output PDF");
    }
    finally { if (!server.HasExited) server.Kill(true); }
}
finally
{
    try { Directory.Delete(root, true); }
    catch (IOException) { }
}
