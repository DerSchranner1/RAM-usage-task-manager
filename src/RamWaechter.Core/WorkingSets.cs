namespace RamWaechter.Core;

/// <summary>Eine Datei (DLL, EXE, gemappte Datei), die gerade im RAM von Prozessen liegt.</summary>
public sealed record FileInRam(string Path, ulong Bytes, int Processes, string ExampleProcess)
{
    public string FileName => Fmt.FileName(Path);
}

/// <summary>Arbeitssatz eines Prozesses, aufgeteilt wie in RAMMap/VMMap.</summary>
public sealed record ProcessMemoryDetail(int Pid, string Name, ulong Private, ulong SharedFile, ulong SharedAnon, ulong FileCopies)
{
    public ulong Total => Private + SharedFile + SharedAnon + FileCopies;
}

/// <summary>Ergebnis der Arbeitssatz-Analyse aller lesbaren Prozesse.</summary>
public sealed record WorkingSetScan(
    IReadOnlyList<FileInRam> Files,
    IReadOnlyList<ProcessMemoryDetail> Processes,
    int Scanned,
    int Total,
    ulong UniqueFileBytes,
    ulong SharedAnonBytes,
    TimeSpan Duration);

/// <summary>Speicherbereich eines Prozesses, hinter dem eine Datei steht (aus VirtualQueryEx).</summary>
public readonly record struct MappedRegion(ulong Base, ulong Size, ulong AllocationBase, string File);

/// <summary>
/// Zählt die Seiten aus QueryWorkingSet aus. Gemeinsam genutzte Dateiseiten werden über (Datei, Versatz)
/// nur einmal gezählt, auch wenn sie in vielen Prozessen liegen. So entsteht eine Liste wie „File Summary“ in RAMMap.
/// </summary>
public sealed class WorkingSetAggregator
{
    private sealed class FileAgg
    {
        public readonly HashSet<long> Pages = new();
        public readonly HashSet<int> Pids = new();
        public string Example = "";
        public ulong ExampleBytes;
    }

    private readonly Dictionary<string, FileAgg> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ProcessMemoryDetail> _procs = new();
    private readonly ulong _pageSize;

    public WorkingSetAggregator(ulong pageSize = 4096) => _pageSize = pageSize;

    public int ProcessCount => _procs.Count;

    /// <param name="regions">Dateibereiche, aufsteigend nach Basisadresse.</param>
    /// <param name="entries">PSAPI_WORKING_SET_BLOCK: Bit 8 = geteilt, ab Bit 12 = virtuelle Seite.</param>
    public void AddProcess(int pid, string name, IReadOnlyList<MappedRegion> regions, ReadOnlySpan<ulong> entries)
    {
        ulong priv = 0, sharedFile = 0, sharedAnon = 0, copies = 0;
        var perFile = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        foreach (ulong e in entries)
        {
            ulong va = e & ~0xFFFUL;
            bool shared = ((e >> 8) & 1) != 0;
            int r = Find(regions, va);
            if (r >= 0)
            {
                var reg = regions[r];
                if (!shared)
                {
                    copies++; // Kopie beim Schreiben, gehört nur diesem Prozess
                    continue;
                }
                sharedFile++;
                if (!_files.TryGetValue(reg.File, out var f)) _files[reg.File] = f = new FileAgg();
                f.Pages.Add((long)((va - reg.AllocationBase) / _pageSize));
                f.Pids.Add(pid);
                perFile[reg.File] = perFile.GetValueOrDefault(reg.File) + 1;
            }
            else if (shared) sharedAnon++;
            else priv++;
        }
        foreach (var (file, pages) in perFile)
        {
            var f = _files[file];
            if (pages > f.ExampleBytes)
            {
                f.ExampleBytes = pages;
                f.Example = name;
            }
        }
        _procs.Add(new ProcessMemoryDetail(pid, name, priv * _pageSize, sharedFile * _pageSize, sharedAnon * _pageSize, copies * _pageSize));
    }

    private static int Find(IReadOnlyList<MappedRegion> regions, ulong va)
    {
        int lo = 0, hi = regions.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (regions[mid].Base <= va)
            {
                found = mid;
                lo = mid + 1;
            }
            else hi = mid - 1;
        }
        return found >= 0 && va < regions[found].Base + regions[found].Size ? found : -1;
    }

    public WorkingSetScan Result(int total, TimeSpan duration, int maxFiles = 200)
    {
        var files = _files.Select(kv => new FileInRam(kv.Key, (ulong)kv.Value.Pages.Count * _pageSize, kv.Value.Pids.Count, kv.Value.Example))
                          .OrderByDescending(f => f.Bytes).ToList();
        ulong unique = (ulong)files.Sum(f => (decimal)f.Bytes);
        ulong anon = (ulong)_procs.Sum(p => (decimal)p.SharedAnon);
        return new WorkingSetScan(files.Take(maxFiles).ToList(), _procs.OrderByDescending(p => p.Total).ToList(), _procs.Count, total, unique, anon, duration);
    }
}
