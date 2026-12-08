using System.Buffers.Binary;

namespace RamWaechter.Core;

/// <summary>
/// Seiten-Analyse wie RAMMap: fragt für jede physische Seite (PFN) ab, wofür sie verwendet wird.
/// Puffer-Layouts für NtQuerySystemInformation(SystemSuperfetchInformation) auf 64-Bit-Windows.
/// Die Windows-Seite ruft die API auf, hier wird nur gepackt und ausgewertet (testbar).
/// </summary>
public static class PageAnalysis
{
    public const int SystemSuperfetchInformation = 79;
    public const int SuperfetchPfnQuery = 6;
    public const int SuperfetchMemoryRangesQuery = 17;
    public const uint SuperfetchVersion = 45;
    /// <summary>'kuhC' als Mehrzeichen-Konstante.</summary>
    public const uint SuperfetchMagic = 0x6B756843;

    /// <summary>SUPERFETCH_INFORMATION: Version, Magic, InfoClass, Data (Zeiger), Length.</summary>
    public const int InfoSize = 32;
    /// <summary>PF_PFN_PRIO_REQUEST bis zum Beginn von PageData (Version, Flags, PfnCount, SYSTEM_MEMORY_LIST_INFORMATION).</summary>
    public const int RequestHeaderSize = 192;
    /// <summary>MMPFN_IDENTITY.</summary>
    public const int IdentitySize = 24;

    public static void WriteInfo(Span<byte> info, int infoClass, long dataPointer, int dataLength)
    {
        info.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(info, SuperfetchVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(info[4..], SuperfetchMagic);
        BinaryPrimitives.WriteInt32LittleEndian(info[8..], infoClass);
        BinaryPrimitives.WriteInt64LittleEndian(info[16..], dataPointer);
        BinaryPrimitives.WriteInt32LittleEndian(info[24..], dataLength);
    }

    /// <summary>Liest PF_MEMORY_RANGE_INFO in Version 1 (Anzahl bei 4) oder 2 (Flags, Anzahl bei 8).</summary>
    public static List<(ulong BasePfn, ulong PageCount)> ParseRanges(ReadOnlySpan<byte> buf, int version)
    {
        var list = new List<(ulong, ulong)>();
        int countOffset = version >= 2 ? 8 : 4;
        int arrayOffset = version >= 2 ? 16 : 8;
        if (buf.Length < arrayOffset) return list;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(buf[countOffset..]);
        for (int i = 0; i < count; i++)
        {
            int o = arrayOffset + i * 16;
            if (o + 16 > buf.Length) break;
            ulong b = BinaryPrimitives.ReadUInt64LittleEndian(buf[o..]);
            ulong n = BinaryPrimitives.ReadUInt64LittleEndian(buf[(o + 8)..]);
            if (n > 0) list.Add((b, n));
        }
        return list;
    }

    public static int RequestSize(int pages) => RequestHeaderSize + pages * IdentitySize;

    /// <summary>Baut eine Anfrage für <paramref name="pages"/> Seiten ab <paramref name="basePfn"/>.</summary>
    public static void WriteRequest(Span<byte> buf, ulong basePfn, int pages)
    {
        buf[..RequestSize(pages)].Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(buf, 1);       // Version
        BinaryPrimitives.WriteUInt32LittleEndian(buf[4..], 1);  // RequestFlags
        BinaryPrimitives.WriteUInt64LittleEndian(buf[8..], (ulong)pages);
        for (int i = 0; i < pages; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(buf[(RequestHeaderSize + i * IdentitySize + 8)..], basePfn + (ulong)i);
    }

    /// <summary>Zählt die Antwort aus: Bits 0–3 = Verwendung, Bits 4–6 = Liste, Bits 57–59 = Priorität.</summary>
    public static void Accumulate(ReadOnlySpan<byte> buf, int pages, PageCounter counter)
    {
        for (int i = 0; i < pages; i++)
        {
            ulong info = BinaryPrimitives.ReadUInt64LittleEndian(buf[(RequestHeaderSize + i * IdentitySize)..]);
            int use = (int)(info & 0xF);
            int list = (int)((info >> 4) & 0x7);
            int prio = (int)((info >> 57) & 0x7);
            counter.Add(use, list, prio);
        }
    }

    /// <summary>Baut das Info-Feld einer Seite (für Tests).</summary>
    public static ulong MakeInfo(int use, int list, int priority = 0) =>
        (ulong)(uint)(use & 0xF) | ((ulong)(uint)(list & 7) << 4) | ((ulong)(uint)(priority & 7) << 57);
}

public sealed class PageCounter
{
    private readonly ulong[] _active = new ulong[13];
    private readonly ulong[] _matrix = new ulong[13 * 8];
    private readonly ulong[] _standbyPrio = new ulong[8];
    public ulong Standby, Modified, Free, Total;

    public void Add(int use, int list, int priority = 0)
    {
        Total++;
        _matrix[Math.Min(use, 12) * 8 + (list & 7)]++;
        if (list == 2) _standbyPrio[priority & 7]++;
        switch (list)
        {
            case 0 or 1: Free++; break;               // genullt, frei
            case 2: Standby++; break;
            case 3 or 4: Modified++; break;           // geändert (mit/ohne Schreibziel)
            case 5: break;                            // defekt
            default: _active[Math.Min(use, 12)]++; break; // aktiv, Übergang
        }
    }

    public PageUsage ToUsage(ulong pageSize, TimeSpan duration)
    {
        var d = new Dictionary<PageUse, ulong>();
        for (int i = 0; i < _active.Length; i++)
            if (_active[i] > 0) d[(PageUse)i] = _active[i] * pageSize;
        return new PageUsage(d, Standby * pageSize, Modified * pageSize, Free * pageSize, Total, duration)
        {
            Matrix = _matrix.Select(v => v * pageSize).ToArray(),
            StandbyPriority = _standbyPrio.Select(v => v * pageSize).ToArray(),
        };
    }
}
