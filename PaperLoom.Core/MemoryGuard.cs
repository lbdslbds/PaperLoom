using System.Globalization;
using System.Runtime.InteropServices;

namespace PaperLoom.Core;

// Null means automatic for that field. Never persist the current machine's computed reserve.
public sealed record MemorySettings(int? SystemMiB = null, int? PaperMiB = null, int? ModelMiB = null)
{
    public static MemorySettings Automatic { get; } = new();

    public static MemorySettings FromInputs(string? system, string? paper, string? model, ulong total)
    {
        static int? Parse(string? input, string name)
        {
            if (input is null) return null;
            if (int.TryParse(input.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0)
                return value;
            throw new ArgumentException($"{name}请填写大于 0 的整数，单位为 MiB。");
        }
        var settings = new MemorySettings(Parse(system, "系统预留"), Parse(paper, "单篇论文预留"),
            Parse(model, "NPU 模型预留"));
        if (total == 0 || settings == Automatic) return settings;
        var snapshot = new MemorySnapshot(total, 0, 0, settings);
        if (snapshot.RequiredForPaper() >= total)
            throw new ArgumentException("系统与单篇论文的预留之和必须小于本机物理内存。");
        // On a small PC that cannot fit the default model, still allow tuning ordinary translation.
        if (snapshot.RequiredForPaper(0, true) >= total &&
            (model is not null || new MemorySnapshot(total, 0, 0).RequiredForPaper(0, true) < total))
            throw new ArgumentException("三项预留之和必须小于本机物理内存，否则无法启动使用 NPU 的论文。");
        return settings;
    }
}

public readonly record struct MemorySnapshot(ulong Total, ulong Available, ulong CommitRemaining,
    MemorySettings? Settings = null)
{
    public const ulong MiB = 1024 * 1024;
    public const ulong GiB = 1024 * MiB;
    public ulong SystemReserve => Settings?.SystemMiB is int size ? (ulong)size * MiB :
        Math.Clamp(Total / 8, 768 * MiB, 4096 * MiB);
    public ulong PaperReserve => (ulong)(Settings?.PaperMiB ?? 768) * MiB;
    public ulong ModelReserve => (ulong)(Settings?.ModelMiB ?? 4096) * MiB;
    public ulong RequiredForModel => SystemReserve + ModelReserve;
    public ulong RequiredForPaper(int warmingUp = 0, bool reserveModel = false) =>
        SystemReserve + (1UL + (ulong)warmingUp) * PaperReserve + (reserveModel ? ModelReserve : 0);
    public string ModelMemoryMessage =>
        $"加载模型需要约 {RequiredForModel / (double)GiB:0.00} GiB 余量。当前物理内存可用 {Available / (double)GiB:0.00} GiB，可提交内存剩余 {CommitRemaining / (double)GiB:0.00} GiB。";
    private bool Fits(ulong required) => Total > 0 && Available >= required && CommitRemaining >= required;
    public bool CanLoadModel() => Fits(RequiredForModel);
    public bool CanStart(int warmingUp, bool reserveModel = false) => Fits(RequiredForPaper(warmingUp, reserveModel));
}

public sealed partial class MemoryGuard
{
    private readonly Func<MemorySnapshot> _read;
    private volatile MemorySettings _settings = MemorySettings.Automatic;

    public MemoryGuard() : this(ReadWindows) { }
    internal MemoryGuard(Func<MemorySnapshot> read) => _read = read;

    // Publish all three overrides together to the queue and the NPU worker.
    public MemorySettings Settings
    {
        get => _settings;
        set => _settings = value;
    }
    public MemorySnapshot Read() => _read() with { Settings = _settings };

    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile;
        public ulong TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GlobalMemoryStatusEx(ref Status status);

    private static MemorySnapshot ReadWindows()
    {
        Status status = new() { Length = (uint)Marshal.SizeOf<Status>() };
        return GlobalMemoryStatusEx(ref status) != 0
            ? new(status.TotalPhys, status.AvailPhys, status.AvailPageFile)
            : default;
    }
}
