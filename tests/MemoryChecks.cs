using PaperLoom.Core;
using static PaperLoom.Core.MemorySnapshot;

internal static class MemoryChecks
{
    internal static async Task RunAsync(string root, Preferences config, Action<bool, string> check)
    {
        const ulong total = 16 * GiB;
        var auto = new MemorySnapshot(total, 5 * GiB, 5 * GiB);
        check(auto.SystemReserve == 2 * GiB && auto.PaperReserve == 768 * MiB && auto.ModelReserve == 4 * GiB &&
            (auto with { Total = 4 * GiB }).SystemReserve == 768 * MiB &&
            (auto with { Total = 64 * GiB }).SystemReserve == 4 * GiB &&
            (auto with { Total = total - 8 }).SystemReserve == 2 * GiB - 1,
            "Automatic memory reserves keep the original ratio, clamps and precise byte accounting");

        var settings = new SettingsStore(root);
        var path = Path.Combine(root, "settings.json");
        File.WriteAllText(path, """{"GlobalQps":9,"ShareGlossary":true}""");
        check(settings.Load() is { GlobalQps: 9, ShareGlossary: true } old && old.Memory == MemorySettings.Automatic,
            "Upgrading settings without memory fields enables all three automatic values");
        var custom = MemorySettings.FromInputs("1024", "512", "2048", total);
        settings.Save(config with { Memory = custom, GlobalQps = 7, LocalTerms = true });
        var saved = settings.Load();
        check(saved.Memory == new MemorySettings(1024, 512, 2048) && saved.ReadKey() == config.ReadKey(),
            "All three memory overrides and the encrypted connection survive a restart");
        var mixed = MemorySettings.FromInputs(null, " 512 ", null, total);
        settings.Save(saved with { Memory = mixed });
        var partial = auto with { Settings = settings.Load().Memory };
        check(partial.SystemReserve == 2 * GiB && partial.PaperReserve == 512 * MiB &&
            partial.ModelReserve == 4 * GiB && (partial with { Total = 8 * GiB }).SystemReserve == GiB,
            "Automatic fields recompute on another machine independently of the manual paper reserve");
        settings.Save(saved with { Memory = MemorySettings.Automatic });
        check(settings.Load() == (saved with { Memory = MemorySettings.Automatic }),
            "Restoring automatic memory defaults preserves QPS, model and term preferences");
        File.WriteAllText(path, """{"GlobalQps":9,"Memory":{"SystemMiB":-1}}""");
        check(settings.Load().Memory == MemorySettings.Automatic && settings.Load().GlobalQps == 9,
            "Invalid persisted reserves cannot disable memory protection");
        settings.Save(config);

        static bool Invalid(string? system, string? paper, string? model)
        {
            try { MemorySettings.FromInputs(system, paper, model, 16 * GiB); return false; }
            catch (ArgumentException) { return true; }
        }
        check(Invalid("0", null, null) && Invalid(null, " ", null) && Invalid(null, null, "-5") &&
            Invalid(null, "1.2", null) && Invalid("4294967296", null, null) &&
            Invalid("8192", "8192", null) && Invalid(null, null, "15000"),
            "Empty, nonpositive, fractional, overflowing and physically impossible overrides are rejected");
        check(MemorySettings.FromInputs("512", "384", null, 4 * GiB).PaperMiB == 384,
            "Small PCs can adjust ordinary translation with the default NPU reserve");

        var snapshot = auto with { Settings = custom };
        check(snapshot.RequiredForPaper() == 1536 * MiB && snapshot.RequiredForModel == 3 * GiB &&
            snapshot.RequiredForPaper(0, true) == 3584 * MiB && snapshot.RequiredForPaper(2, true) == 4608 * MiB,
            "Memory preview separates ordinary, model-only, cold-start and overlapping papers");
        var limit = snapshot.RequiredForPaper(1, true);
        var exact = snapshot with { Available = limit, CommitRemaining = limit };
        check(exact.CanStart(1, true) && !(exact with { Available = limit - 1 }).CanStart(1, true) &&
            !(exact with { CommitRemaining = limit - 1 }).CanStart(1, true) &&
            !(snapshot with { CommitRemaining = 3 * GiB - 1 }).CanLoadModel() &&
            (snapshot with { Available = 3 * GiB, CommitRemaining = 3 * GiB }).CanLoadModel(),
            "Custom thresholds require both physical and commit headroom at the exact boundary");

        var guard = new MemoryGuard(() => auto);
        var mini = new MiniCpmInstaller(root, guard);
        var queue = new TranslationQueue(new RequestBudget(10), guard.Read, ramp: TimeSpan.Zero);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var waiting = queue.RunAsync(_ => Task.FromResult(1), timeout.Token, () => true);
        check(!waiting.IsCompleted && queue.Pause == QueuePause.Memory && !mini.Memory.Read().CanLoadModel(),
            "Queue and model validation share automatic memory protection");
        guard.Settings = custom;
        check(await waiting == 1 && mini.Memory.Read().CanLoadModel(),
            "Applying custom reserves resumes queued NPU papers without restarting");
        guard.Settings = custom with { ModelMiB = 5120 };
        check(guard.Read().CanStart(0) && !guard.Read().CanStart(0, true),
            "A larger model reserve is charged only when the model is cold");
        await using var worker = new NpuWorker(mini);
        try { await worker.StartAsync(timeout.Token); throw new Exception("NPU memory guard bypassed"); }
        catch (IOException error)
        {
            check(error.Message.Contains(guard.Read().ModelMemoryMessage),
                "NPU worker rejects an unsafe model start before launching Python using the live override");
        }
        guard.Settings = MemorySettings.Automatic;
        check(guard.Read().RequiredForModel == auto.RequiredForModel && !guard.Read().CanStart(0, true),
            "Reset restores automatic NPU admission immediately");
    }
}
