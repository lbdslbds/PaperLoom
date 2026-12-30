using System.Runtime.InteropServices;

namespace PaperLoom.Core;

public readonly record struct MemorySnapshot(ulong Total, ulong Available, ulong CommitRemaining)
{
    private const ulong MiB = 1024 * 1024;
    private ulong Reserve => Math.Clamp(Total / 8, 768 * MiB, 4096 * MiB);
    private const ulong Model = 4096 * MiB;
    public string ModelMemoryMessage =>
        $"加载模型需要约 {(Reserve + Model) / (1024d * MiB):0.0} GiB 余量。当前物理内存可用 {Available / (1024d * MiB):0.0} GiB，可提交内存剩余 {CommitRemaining / (1024d * MiB):0.0} GiB。";
    public bool CanLoadModel() => Total > 0 && Available >= Reserve + Model && CommitRemaining >= Reserve + Model;
    // Keep room for the desktop and reserve an estimated 768 MiB for each newly loading engine.
    public bool CanStart(int warmingUp, bool reserveModel = false)
    {
        ulong required = Reserve + (1UL + (ulong)warmingUp) * 768 * MiB + (reserveModel ? Model : 0);
        return Total > 0 && Available >= required && CommitRemaining >= required;
    }
}

internal static partial class MemoryGuard
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile;
        public ulong TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GlobalMemoryStatusEx(ref Status status);

    internal static MemorySnapshot Read()
    {
        Status status = new() { Length = (uint)Marshal.SizeOf<Status>() };
        return GlobalMemoryStatusEx(ref status) != 0
            ? new(status.TotalPhys, status.AvailPhys, status.AvailPageFile)
            : default;
    }
}
