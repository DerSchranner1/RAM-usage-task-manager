using System.Diagnostics;
using System.Runtime.InteropServices;
using RamWaechter.Core;

namespace RamWaechter.Native;

/// <summary>Kernel-Pool nach Tag und Seiten-Analyse (wie poolmon bzw. RAMMap).</summary>
internal static class KernelInfo
{
    private static int _poolBuffer = 256 << 10;

    /// <summary>Kernel-Pool nach Tag. Wirft bei Fehler mit lesbarer Meldung.</summary>
    public static unsafe List<PoolTagUsage> ReadPoolTags()
    {
        while (true)
        {
            IntPtr buf = Marshal.AllocHGlobal(_poolBuffer);
            try
            {
                uint status = NativeMethods.NtQuerySystemInformation(NativeMethods.SystemPoolTagInformation, buf, _poolBuffer, out int needed);
                if (status == NativeMethods.StatusInfoLengthMismatch)
                {
                    _poolBuffer = Math.Max(_poolBuffer * 2, needed + (16 << 10));
                    if (_poolBuffer > 64 << 20) throw new InvalidOperationException("Puffer zu groß");
                    continue;
                }
                if (status != 0) throw new InvalidOperationException(NativeMethods.StatusText(status));
                return PoolTags.Parse(new ReadOnlySpan<byte>((void*)buf, _poolBuffer));
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
    }

    private const int PagesPerRequest = 16384;

    /// <summary>
    /// Fragt für jede physische Seite ab, wofür sie verwendet wird (SystemSuperfetchInformation).
    /// Braucht das Recht „Profil eines Einzelprozesses erstellen“, das nur Administratoren haben.
    /// </summary>
    public static unsafe PageUsage ScanPages()
    {
        if (!NativeMethods.EnablePrivilege("SeProfileSingleProcessPrivilege"))
            throw new InvalidOperationException("Recht „Profil eines Einzelprozesses erstellen“ fehlt, nur als Administrator");

        var sw = Stopwatch.StartNew();
        var ranges = QueryRanges();
        if (ranges.Count == 0) throw new InvalidOperationException("keine Speicherbereiche gemeldet");

        int size = PageAnalysis.RequestSize(PagesPerRequest);
        IntPtr req = Marshal.AllocHGlobal(size);
        IntPtr info = Marshal.AllocHGlobal(PageAnalysis.InfoSize);
        var counter = new PageCounter();
        try
        {
            var reqSpan = new Span<byte>((void*)req, size);
            var infoSpan = new Span<byte>((void*)info, PageAnalysis.InfoSize);
            foreach (var (basePfn, count) in ranges)
            {
                for (ulong done = 0; done < count;)
                {
                    int n = (int)Math.Min(PagesPerRequest, count - done);
                    int len = PageAnalysis.RequestSize(n);
                    PageAnalysis.WriteRequest(reqSpan, basePfn + done, n);
                    PageAnalysis.WriteInfo(infoSpan, PageAnalysis.SuperfetchPfnQuery, (long)req, len);
                    uint status = NativeMethods.NtQuerySystemInformation(PageAnalysis.SystemSuperfetchInformation, info, PageAnalysis.InfoSize, out _);
                    if (status != 0) throw new InvalidOperationException("Seitenabfrage: " + NativeMethods.StatusText(status));
                    PageAnalysis.Accumulate(reqSpan, n, counter);
                    done += (ulong)n;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(req);
            Marshal.FreeHGlobal(info);
        }
        var perf = NativeMethods.GetPerformance();
        ulong page = perf is { } p ? (ulong)p.PageSize : 4096;
        return counter.ToUsage(page, sw.Elapsed);
    }

    /// <summary>Physische Speicherbereiche. Neuere Windows-Versionen erwarten Version 2 der Struktur.</summary>
    private static unsafe List<(ulong, ulong)> QueryRanges()
    {
        const int size = 64 << 10;
        uint last = 0;
        foreach (int version in new[] { 1, 2 })
        {
            IntPtr buf = Marshal.AllocHGlobal(size);
            IntPtr info = Marshal.AllocHGlobal(PageAnalysis.InfoSize);
            try
            {
                var span = new Span<byte>((void*)buf, size);
                span.Clear();
                span[0] = (byte)version;
                PageAnalysis.WriteInfo(new Span<byte>((void*)info, PageAnalysis.InfoSize), PageAnalysis.SuperfetchMemoryRangesQuery, (long)buf, size);
                last = NativeMethods.NtQuerySystemInformation(PageAnalysis.SystemSuperfetchInformation, info, PageAnalysis.InfoSize, out _);
                if (last == 0)
                {
                    var ranges = PageAnalysis.ParseRanges(span, version);
                    if (ranges.Count > 0) return ranges;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
                Marshal.FreeHGlobal(info);
            }
        }
        throw new InvalidOperationException("Speicherbereiche: " + NativeMethods.StatusText(last));
    }
}
