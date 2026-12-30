using System.Runtime.InteropServices;

namespace PaperLoom.Core;

public readonly record struct MemorySnapshot(ulong Total, ulong Available, ulong CommitRemaining)
{
    private const ulong MiB = 1024 * 1024;
    // Keep room for the desktop and reserve an estimated 768 MiB for each newly loading engine.
    public bool CanStart(int warmingUp)
    {
        ulong reserve = Math.Clamp(Total / 8, 768 * MiB, 4096 * MiB);
        ulong required = reserve + (1UL + (ulong)warmingUp) * 768 * MiB;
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
