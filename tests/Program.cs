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

    var queue = new TranslationQueue(2);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int started = 0;
    async Task<int> Block(CancellationToken token)
    {
        Interlocked.Increment(ref started);
        await release.Task.WaitAsync(token);
        return 1;
    }
    using var cancel = new CancellationTokenSource();
    using var cancelWaiting = new CancellationTokenSource();
    var one = queue.RunAsync(Block, cancel.Token);
    var two = queue.RunAsync(Block, default);
    var three = queue.RunAsync(Block, cancelWaiting.Token);
    var four = queue.RunAsync(Block, default);
    Check(started == 2 && !two.IsCompleted, "Two active papers, two waiting");
    cancelWaiting.Cancel();
    try { await three; throw new Exception(); } catch (OperationCanceledException) { }
    cancel.Cancel();
    try { await one; throw new Exception(); } catch (OperationCanceledException) { }
    release.SetResult();
    await Task.WhenAll(two, four).WaitAsync(TimeSpan.FromSeconds(5));
    Check(started == 3 && two.IsCompletedSuccessfully, "Cancel active and waiting jobs independently");
    try { await queue.RunAsync<int>(_ => throw new IOException(), default); } catch (IOException) { }
    Check(await queue.RunAsync(_ => Task.FromResult(1), default) == 1, "Failed paper releases its slot");
    Check(Translator.CreateOutputFolder("same.pdf", root) != Translator.CreateOutputFolder("same.pdf", root),
        "Same-name papers never share output");
    var engine = new EngineInstaller(root);
    Check(!engine.Installed, "No engine by default");
    if (!args.Contains("--engine")) return;

    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(12));
    var token = timeout.Token;
    var status = new Progress<string>(Console.WriteLine);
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
        var translator = new Translator(engine);
        var tasks = new[] { "论文 1.pdf", "论文 2.pdf" }.Select(name =>
            queue.RunAsync(t => translator.TranslateAsync(Path.Combine(root, name), testOptions,
                new Progress<int>(n => Console.WriteLine($"{name} {n}%")), t), token)).ToArray();
        string[] folders = await Task.WhenAll(tasks);
        Check(folders.Distinct().Count() == 2 && folders.All(d => Directory.GetFiles(d, "*.pdf").Length == 2),
            "Two simultaneous papers produced four PDFs");
        Check(File.Exists(Path.Combine(root, "called")), "Mock model received authenticated requests");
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
