using System.Diagnostics;
using System.Runtime.InteropServices;
using RamWaechter.Core;

namespace RamWaechter.Native;

/// <summary>
/// Liest die Arbeitssätze aller zugänglichen Prozesse (QueryWorkingSet) und ordnet jede Seite einer Datei zu
/// (VirtualQueryEx + GetMappedFileName), ähnlich RAMMap „File Summary“ bzw. VMMap. Ohne Adminrechte nur eigene Prozesse.
/// </summary>
internal static class WorkingSetScanner
{
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "Secure System", "Memory Compression", "vmmem", "vmmemWSL", "vmmemCmZygote",
    };

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(45);

    public static WorkingSetScan Scan(IReadOnlyList<ProcessSample> processes, bool isAdmin)
    {
        if (isAdmin) NativeMethods.EnablePrivilege("SeDebugPrivilege");
        var sw = Stopwatch.StartNew();
        var devices = NativeMethods.DeviceMap();
        var agg = new WorkingSetAggregator(4096);
        int candidates = 0;
        IntPtr buffer = IntPtr.Zero;
        long bufferSize = 0;
        var nameBuf = new char[1024];
        try
        {
            foreach (var p in processes.Where(p => p.Pid > 4 && !Skip.Contains(p.Name)).OrderByDescending(p => p.WorkingSet))
            {
                candidates++;
                if (sw.Elapsed > Budget) continue;
                IntPtr h = NativeMethods.OpenProcess(NativeMethods.ProcessQueryInformation | NativeMethods.ProcessVmRead, false, p.Pid);
                if (h == IntPtr.Zero) continue;
                try
                {
                    var regions = Regions(h, devices, nameBuf);
                    // Platz für den aktuellen Arbeitssatz plus Reserve.
                    long need = 8 + (long)(p.WorkingSet / 4096 + 4096) * 8;
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        if (need > bufferSize)
                        {
                            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                            bufferSize = Math.Max(need, 1 << 20);
                            buffer = Marshal.AllocHGlobal((IntPtr)bufferSize);
                        }
                        if (NativeMethods.K32QueryWorkingSet(h, buffer, (uint)Math.Min(bufferSize, uint.MaxValue)))
                        {
                            long n = Marshal.ReadInt64(buffer);
                            n = Math.Min(n, (bufferSize - 8) / 8);
                            unsafe
                            {
                                var entries = new ReadOnlySpan<ulong>((void*)(buffer + 8), (int)n);
                                agg.AddProcess(p.Pid, p.Name, regions, entries);
                            }
                            break;
                        }
                        if (Marshal.GetLastWin32Error() != NativeMethods.ErrorBadLength) break;
                        long reported = Marshal.ReadInt64(buffer);
                        need = 8 + (reported + 8192) * 8;
                    }
                }
                catch (Exception)
                {
                    // Prozess beendet oder nicht lesbar
                }
                finally
                {
                    NativeMethods.CloseHandle(h);
                }
            }
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
        }
        return agg.Result(candidates, sw.Elapsed);
    }

    /// <summary>Alle zugesagten Bereiche mit Datei dahinter (Programme, DLLs, gemappte Dateien), aufsteigend.</summary>
    private static List<MappedRegion> Regions(IntPtr h, Dictionary<string, string> devices, char[] nameBuf)
    {
        var list = new List<MappedRegion>();
        var names = new Dictionary<ulong, string?>();
        ulong addr = 0;
        var size = (UIntPtr)Marshal.SizeOf<NativeMethods.MEMORY_BASIC_INFORMATION>();
        for (int guard = 0; guard < 500_000; guard++)
        {
            if (NativeMethods.VirtualQueryEx(h, (UIntPtr)addr, out var mbi, size) == UIntPtr.Zero) break;
            ulong b = (ulong)mbi.BaseAddress, len = (ulong)mbi.RegionSize;
            if (mbi.State == NativeMethods.MemCommit && (mbi.Type == NativeMethods.MemImage || mbi.Type == NativeMethods.MemMapped))
            {
                ulong ab = (ulong)mbi.AllocationBase;
                if (!names.TryGetValue(ab, out var file))
                {
                    uint n = NativeMethods.K32GetMappedFileNameW(h, (UIntPtr)ab, nameBuf, (uint)nameBuf.Length);
                    file = n == 0 ? null : DosPath(new string(nameBuf, 0, (int)n), devices);
                    names[ab] = file;
                }
                if (file is not null) list.Add(new MappedRegion(b, len, ab, file));
            }
            ulong next = b + len;
            if (len == 0 || next <= addr) break;
            addr = next;
        }
        return list;
    }

    private static string DosPath(string device, Dictionary<string, string> devices)
    {
        foreach (var (dev, drive) in devices)
            if (device.StartsWith(dev + "\\", StringComparison.OrdinalIgnoreCase))
                return drive + device[dev.Length..];
        if (device.StartsWith(@"\Device\Mup\", StringComparison.OrdinalIgnoreCase)) return @"\\" + device[12..];
        return device;
    }
}
