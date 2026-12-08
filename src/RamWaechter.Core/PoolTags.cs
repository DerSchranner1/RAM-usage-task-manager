using System.Buffers.Binary;
using System.Text;

namespace RamWaechter.Core;

/// <summary>Was ein Pool-Tag bedeutet und wem er gehört.</summary>
public sealed record PoolTagMeaning(string Prefix, string Owner, string Meaning, bool Windows);

/// <summary>Kernel-Pool nach Tag: Auswertung von NtQuerySystemInformation(SystemPoolTagInformation).</summary>
public static class PoolTags
{
    /// <summary>Größe eines SYSTEM_POOLTAG-Eintrags auf 64-Bit-Windows.</summary>
    public const int EntrySize = 40;
    /// <summary>Die Einträge beginnen nach dem ULONG Count, auf 8 Bytes ausgerichtet.</summary>
    public const int ArrayOffset = 8;

    /// <summary>Liest den Puffer von SystemPoolTagInformation (Klasse 22).</summary>
    public static List<PoolTagUsage> Parse(ReadOnlySpan<byte> buffer)
    {
        var list = new List<PoolTagUsage>();
        if (buffer.Length < ArrayOffset) return list;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
        for (int i = 0; i < count; i++)
        {
            int o = ArrayOffset + i * EntrySize;
            if (o + EntrySize > buffer.Length) break;
            var e = buffer.Slice(o, EntrySize);
            string tag = TagText(e[..4]);
            long pagedAllocs = (long)BinaryPrimitives.ReadUInt32LittleEndian(e[4..]) - BinaryPrimitives.ReadUInt32LittleEndian(e[8..]);
            ulong paged = BinaryPrimitives.ReadUInt64LittleEndian(e[16..]);
            long npAllocs = (long)BinaryPrimitives.ReadUInt32LittleEndian(e[24..]) - BinaryPrimitives.ReadUInt32LittleEndian(e[28..]);
            ulong nonPaged = BinaryPrimitives.ReadUInt64LittleEndian(e[32..]);
            if (paged == 0 && nonPaged == 0) continue;
            list.Add(new PoolTagUsage(tag, paged, nonPaged, pagedAllocs, npAllocs));
        }
        return list;
    }

    private static string TagText(ReadOnlySpan<byte> b)
    {
        var sb = new StringBuilder(4);
        foreach (var c in b) sb.Append(c is >= 32 and < 127 ? (char)c : '.');
        return sb.ToString();
    }

    /// <summary>
    /// Bekannte Tags von Windows selbst (Auszug aus pooltag.txt). Die Zuordnung erfolgt über den Anfang des Tags.
    /// Unbekannte Tags werden über die Treiberdateien gesucht.
    /// </summary>
    public static readonly IReadOnlyList<PoolTagMeaning> Known = new PoolTagMeaning[]
    {
        new("Proc", "Windows (Prozessobjekte)", "Prozessobjekte. Sehr viel davon heißt: beendete Prozesse werden noch festgehalten (Zombie-Prozesse), weil ein Programm seine Handles nicht schließt.", true),
        new("Thre", "Windows (Threadobjekte)", "Threadobjekte. Sehr viel davon heißt: ein Programm hält Handles auf beendete Threads.", true),
        new("Toke", "Windows (Sicherheitstoken)", "Anmelde- bzw. Sicherheitstoken. Wächst, wenn ein Dienst Token-Handles nicht schließt.", true),
        new("File", "Windows (Dateiobjekte)", "Offene Dateien (Dateiobjekte).", true),
        new("Even", "Windows (Ereignisobjekte)", "Synchronisationsobjekte. Viel davon: ein Programm hält sehr viele Handles.", true),
        new("Key ", "Windows (Registry-Schlüssel)", "Offene Registry-Schlüssel.", true),
        new("CM", "Windows (Registry)", "Registry im Speicher. Große Registry-Hives (z. B. viele Benutzerprofile, Software-Inventar) brauchen mehr.", true),
        new("Mm", "Windows (Speicherverwaltung)", "Verwaltung von Dateien im Speicher und virtuellem Speicher. Groß bei sehr vielen gecachten Dateien.", true),
        new("Cc", "Windows (Dateicache)", "Verwaltung des Dateicaches.", true),
        new("Ntf", "Windows (NTFS)", "Dateisystem NTFS.", true),
        new("NtF", "Windows (NTFS)", "Dateisystem NTFS.", true),
        new("FM", "Windows (Filter-Manager)", "Dateisystemfilter. Virenscanner, Backup- und Cloud-Sync-Programme hängen sich hier ein.", true),
        new("Afd", "Windows (Winsock/AFD)", "Netzwerk-Sockets. Sehr viel davon: ein Programm öffnet massenhaft Verbindungen.", true),
        new("Tcp", "Windows (TCP/IP)", "Netzwerkstack TCP/IP.", true),
        new("Wfp", "Windows (Filterplattform)", "Windows-Filterplattform. Firewall, VPN und Virenscanner nutzen sie.", true),
        new("Ndi", "Windows (NDIS)", "Netzwerkkartentreiber (NDIS).", true),
        new("ND", "Windows (NDIS)", "Netzwerkkartentreiber (NDIS).", true),
        new("Etw", "Windows (Ereignisablaufverfolgung)", "Puffer für Ablaufverfolgung (ETW). Viel davon bei laufenden Diagnose-/Überwachungs-Tools.", true),
        new("Dxg", "Windows (DirectX-Grafikkernel)", "Grafiksubsystem (dxgkrnl.sys). Steigt mit Grafiklast und Monitoren.", true),
        new("sm", "Windows (Speicherkomprimierung)", "Store-Manager: Verwaltung des komprimierten Speichers.", true),
        new("Vad", "Windows (Speicherverwaltung)", "Beschreibung des virtuellen Adressraums von Prozessen.", true),
        new("ALPC", "Windows (ALPC)", "Interne Kommunikation zwischen Prozessen.", true),
        new("Irp", "Windows (E/A)", "Ein-/Ausgabe-Anforderungen.", true),
    };

    public static PoolTagMeaning? Lookup(string tag)
    {
        PoolTagMeaning? best = null;
        foreach (var k in Known)
            if (tag.StartsWith(k.Prefix, StringComparison.Ordinal) && (best is null || k.Prefix.Length > best.Prefix.Length))
                best = k;
        return best;
    }

    /// <summary>Tags, deren Besitzer in den Treiberdateien gesucht werden sollen.</summary>
    public static IReadOnlyList<string> TagsToResolve(IReadOnlyList<PoolTagUsage> tags, ulong minBytes = 64UL << 20, int max = 8) =>
        tags.Where(t => t.Total >= minBytes && Lookup(t.Tag) is not { Windows: true } && t.Tag.Trim('.', ' ').Length >= 3)
            .OrderByDescending(t => t.Total).Take(max).Select(t => t.Tag).ToList();

    /// <summary>Welche der Tags kommen in der Datei vor (so wie „findstr /m /l Tag *.sys“).</summary>
    public static IEnumerable<string> FindTags(ReadOnlySpan<byte> file, IReadOnlyList<string> tags)
    {
        var found = new List<string>();
        Span<byte> pattern = stackalloc byte[4];
        foreach (var t in tags)
        {
            for (int i = 0; i < 4; i++) pattern[i] = (byte)(i < t.Length ? t[i] : ' ');
            if (file.IndexOf(pattern) >= 0) found.Add(t);
        }
        return found;
    }
}

/// <summary>Merkt sich die Pool-Werte beim Start, um Wachstum zu erkennen.</summary>
public sealed class PoolTracker
{
    private readonly Dictionary<string, ulong> _first = new();
    private ulong? _firstNonPaged;
    public DateTime? Start { get; private set; }

    public void Add(IReadOnlyList<PoolTagUsage> tags, ulong nonPagedTotal, DateTime now)
    {
        Start ??= now;
        _firstNonPaged ??= nonPagedTotal;
        foreach (var t in tags) _first.TryAdd(t.Tag, t.Total);
    }

    /// <summary>Veränderung seit Messbeginn in Bytes (positiv = gewachsen).</summary>
    public long Growth(PoolTagUsage t) => _first.TryGetValue(t.Tag, out var f) ? (long)t.Total - (long)f : 0;

    public long NonPagedGrowth(ulong now) => _firstNonPaged is ulong f ? (long)now - (long)f : 0;
}
