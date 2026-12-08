namespace RamWaechter.Core;

/// <summary>
/// Zusatzwissen, das seltener gesammelt wird als die Messwerte: Kernel-Pool, Treiber, VMs,
/// Einstellungen von SQL Server, WSL, Docker und IDEs sowie die Seiten-Analyse (nur als Admin).
/// Alles ist optional: Was nicht lesbar ist, bleibt leer und die Ursache dafür steht im jeweiligen Fehlerfeld.
/// </summary>
public sealed record Insights
{
    public static Insights Empty { get; } = new();

    public bool IsAdmin { get; init; }

    public IReadOnlyList<PoolTagUsage> PoolTags { get; init; } = Array.Empty<PoolTagUsage>();
    /// <summary>Warum die Pool-Tags fehlen (z. B. „Zugriff verweigert“). Null, wenn gelesen oder noch nicht versucht.</summary>
    public string? PoolError { get; init; }
    /// <summary>Treiberdateien, in denen ein Pool-Tag vorkommt (Zuordnung wie „findstr“ in der Microsoft-Anleitung).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<DriverInfo>> TagOwners { get; init; } = new Dictionary<string, IReadOnlyList<DriverInfo>>();
    public int DriverCount { get; init; }
    /// <summary>Alle geladenen Kernel-Treiber (für die sortierbare Treiberliste).</summary>
    public IReadOnlyList<DriverInfo> Drivers { get; init; } = Array.Empty<DriverInfo>();

    public HyperVStatus HyperV { get; init; } = HyperVStatus.None;

    public IReadOnlyList<SqlConfig> Sql { get; init; } = Array.Empty<SqlConfig>();
    public WslSettings? Wsl { get; init; }
    public DockerSettings? Docker { get; init; }
    public IReadOnlyList<JvmLimit> Jvm { get; init; } = Array.Empty<JvmLimit>();

    /// <summary>Windows-Dienste je Prozess-ID (auch ohne Adminrechte lesbar).</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<ServiceInfo>> Services { get; init; } = new Dictionary<int, IReadOnlyList<ServiceInfo>>();

    /// <summary>Seiten-Analyse wie RAMMap (braucht Adminrechte).</summary>
    public PageUsage? Pages { get; init; }
    public string? PagesError { get; init; }

    /// <summary>Dateien und gemeinsamer Speicher in den Arbeitssätzen der Prozesse (ohne Admin nur eigene Prozesse).</summary>
    public WorkingSetScan? WorkingSets { get; init; }
    public string? WorkingSetsError { get; init; }

    /// <summary>Start, Herunterfahren und Ruhezustand aus dem Systemprotokoll.</summary>
    public BootInfo Boot { get; init; } = BootInfo.Empty;
}

/// <summary>Kernel-Pool-Verbrauch eines Tags (4 Zeichen, von Treibern beim Anfordern vergeben).</summary>
public sealed record PoolTagUsage(string Tag, ulong Paged, ulong NonPaged, long PagedAllocs, long NonPagedAllocs)
{
    public ulong Total => Paged + NonPaged;
}

public sealed record DriverInfo(string Name, string DisplayName, string Path, string? Company, string? Description)
{
    public string FileName => Fmt.FileName(Path);

    public string Label
    {
        get
        {
            string who = Company is { Length: > 0 } c ? c : "";
            string what = Description is { Length: > 0 } d && !d.Equals(FileName, StringComparison.OrdinalIgnoreCase) ? d : DisplayName;
            var parts = new[] { what, who }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase);
            string extra = string.Join(", ", parts);
            return extra.Length > 0 ? $"{FileName} ({extra})" : FileName;
        }
    }
}

public sealed record ServiceInfo(int Pid, string Name, string DisplayName, string? Description, string? Path);

public sealed record VmInfo
{
    public string Name { get; init; } = "";
    public string State { get; init; } = "";
    /// <summary>Gerade zugewiesener RAM (Hyper-V-Zähler), falls lesbar.</summary>
    public ulong? AssignedBytes { get; init; }
    public ulong? StartupBytes { get; init; }
    public bool? DynamicMemory { get; init; }
    public ulong? MinimumBytes { get; init; }
    public ulong? MaximumBytes { get; init; }

    public string ConfigText
    {
        get
        {
            if (DynamicMemory == true)
                return $"dynamischer Arbeitsspeicher: Start {Opt(StartupBytes)}, min. {Opt(MinimumBytes)}, max. {Opt(MaximumBytes)}";
            if (DynamicMemory == false)
                return $"statischer Arbeitsspeicher: belegt immer {Opt(StartupBytes)}";
            return "";
        }
    }

    private static string Opt(ulong? b) => b is ulong v ? Fmt.Bytes(v) : "?";
}

public sealed record HyperVStatus
{
    public static HyperVStatus None { get; } = new();

    /// <summary>Anzahl vmwp.exe (ein Arbeitsprozess je laufender VM, auch für WSL/Docker/Sandbox).</summary>
    public int WorkerProcesses { get; init; }
    /// <summary>Anzahl vmmem-Prozesse (WSL, Docker, Sandbox; deren RAM ist sichtbar).</summary>
    public int VmmemProcesses { get; init; }
    /// <summary>Namen aus offenen „Verbindung mit virtuellem Computer“-Fenstern (vmconnect).</summary>
    public IReadOnlyList<string> ConnectedNames { get; init; } = Array.Empty<string>();
    /// <summary>VMs aus WMI (root\virtualization\v2), braucht Admin oder Gruppe „Hyper-V-Administratoren“.</summary>
    public IReadOnlyList<VmInfo> Vms { get; init; } = Array.Empty<VmInfo>();
    public string? WmiError { get; init; }

    /// <summary>Klassische Hyper-V-VMs, die laufen: Arbeitsprozesse ohne eigenen vmmem-Prozess.</summary>
    public int ClassicRunning => Math.Max(0, WorkerProcesses - VmmemProcesses);

    public IReadOnlyList<string> RunningNames =>
        Vms.Where(v => v.State == "läuft").Select(v => v.Name)
           .Concat(ConnectedNames)
           .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>Speichereinstellungen einer SQL-Server-Instanz, per Abfrage gelesen.</summary>
public sealed record SqlConfig
{
    public const long Unlimited = 2147483647;

    public string Instance { get; init; } = "";
    public long? MaxServerMemoryMb { get; init; }
    public long? MinServerMemoryMb { get; init; }
    public ulong? PhysicalInUse { get; init; }
    public ulong? LockedPages { get; init; }
    public ulong? LargePages { get; init; }
    public string? Version { get; init; }
    public string? Error { get; init; }

    public bool HasLimit => MaxServerMemoryMb is long m && m < Unlimited;
}

public sealed record WslSettings(bool FileExists, string Path, ulong? Memory, ulong? Swap, string? AutoMemoryReclaim);

public sealed record DockerSettings(string Path, ulong? Memory, bool? WslEngine);

/// <summary>Java-Obergrenze (-Xmx) einer App, z. B. Rider aus der .vmoptions-Datei.</summary>
public sealed record JvmLimit(string AppKey, string Process, ulong Xmx, string Source);

/// <summary>Verwendungszweck einer physischen Seite, wie RAMMap ihn zeigt („Use Counts“).</summary>
public enum PageUse
{
    ProcessPrivate = 0,
    MappedFile = 1,
    Shareable = 2,
    PageTable = 3,
    PagedPool = 4,
    NonPagedPool = 5,
    SystemPte = 6,
    SessionPrivate = 7,
    Metafile = 8,
    Awe = 9,
    DriverLocked = 10,
    KernelStack = 11,
    Other = 12,
}

/// <summary>Liste, auf der eine physische Seite steht (MMPFNLIST).</summary>
public enum PageList
{
    Zeroed = 0,
    Free = 1,
    Standby = 2,
    Modified = 3,
    ModifiedNoWrite = 4,
    Bad = 5,
    Active = 6,
    Transition = 7,
}

/// <summary>Ergebnis der Seiten-Analyse: Bytes je Verwendungszweck auf der „aktiven“ Liste (in Verwendung).</summary>
public sealed record PageUsage(IReadOnlyDictionary<PageUse, ulong> Active, ulong Standby, ulong Modified, ulong Free, ulong TotalPages, TimeSpan Duration)
{
    /// <summary>Bytes je Verwendung × Liste (13 × 8, wie RAMMap „Use Counts“). Leer bei älteren Daten.</summary>
    public IReadOnlyList<ulong> Matrix { get; init; } = Array.Empty<ulong>();
    /// <summary>Standby-Bytes je Priorität 0–7 (wie RAMMap „Priority Summary“).</summary>
    public IReadOnlyList<ulong> StandbyPriority { get; init; } = Array.Empty<ulong>();

    public ulong Cell(PageUse u, PageList l) => Matrix.Count == 13 * 8 ? Matrix[(int)u * 8 + (int)l] : 0;
    /// <summary>
    /// Belegte Seiten einer Verwendung über alle Listen. Freie, genullte und defekte Seiten zählen nicht mit:
    /// Ihr Verwendungsfeld ist nur ein Überbleibsel der früheren Nutzung.
    /// </summary>
    public ulong RowTotal(PageUse u) => Matrix.Count == 13 * 8
        ? (ulong)InUseLists.Sum(l => (decimal)Matrix[(int)u * 8 + (int)l])
        : Get(u);

    private static readonly PageList[] InUseLists = { PageList.Standby, PageList.Modified, PageList.ModifiedNoWrite, PageList.Active, PageList.Transition };

    public ulong Get(PageUse u) => Active.TryGetValue(u, out var v) ? v : 0;
    public ulong ActiveTotal => (ulong)Active.Values.Sum(v => (decimal)v);

    public static string Label(PageUse u) => u switch
    {
        PageUse.ProcessPrivate => "Privat (Prozesse)",
        PageUse.MappedFile => "Dateien in Prozessen (DLLs, gemappte Dateien)",
        PageUse.Shareable => "Gemeinsamer Speicher (Shareable)",
        PageUse.PageTable => "Seitentabellen",
        PageUse.PagedPool => "Auslagerbarer Pool",
        PageUse.NonPagedPool => "Nicht auslagerbarer Pool",
        PageUse.SystemPte => "System-PTEs",
        PageUse.SessionPrivate => "Sitzungsspeicher",
        PageUse.Metafile => "Dateisystem-Metadaten",
        PageUse.Awe => "AWE (gesperrte Seiten, z. B. SQL Server)",
        PageUse.DriverLocked => "Von Treibern gesperrt (Driver Locked)",
        PageUse.KernelStack => "Kernel-Stacks",
        _ => "Sonstige",
    };

    public static string PriorityMeaning(int p) => p switch
    {
        7 => "höchste: von Windows für wichtige Daten reserviert",
        6 => "hoch: oft genutzt oder von SysMain (Superfetch) vorgeladen",
        5 => "normal: zuletzt von laufenden Programmen genutzt",
        4 or 3 => "etwas niedriger: Programme mit gesenkter Priorität",
        2 => "niedrig: Hintergrundarbeit (z. B. Indexer, Updates)",
        1 => "sehr niedrig: Virenscan, Backup, Kopieren großer Dateien",
        _ => "unwichtig: wird zuerst freigegeben",
    };

    public static string ListLabel(PageList l) => l switch
    {
        PageList.Active => "Aktiv",
        PageList.Standby => "Standby",
        PageList.Modified => "Geändert",
        PageList.ModifiedNoWrite => "Geändert (ohne Schreibziel)",
        PageList.Transition => "Übergang",
        PageList.Zeroed => "Genullt",
        PageList.Free => "Frei",
        _ => "Defekt",
    };

    public static string Meaning(PageUse u) => u switch
    {
        PageUse.ProcessPrivate => "RAM, den Programme für sich allein nutzen.",
        PageUse.MappedFile => "Programmdateien, DLLs und gemappte Dateien. Mehrere Prozesse teilen sie sich.",
        PageUse.Shareable => "Gemeinsamer Speicher zwischen Prozessen, z. B. Browser-Tabs, Grafikpuffer, Datenbank-Caches.",
        PageUse.PageTable => "Verwaltung des virtuellen Speichers. Wächst mit sehr vielen oder sehr großen Prozessen.",
        PageUse.DriverLocked => "Typisch für laufende Hyper-V-VMs (Gast-RAM) und Grafiktreiber.",
        PageUse.Awe => "SQL Server mit „Lock Pages in Memory“ oder andere Datenbanken.",
        PageUse.NonPagedPool => "Kernel und Treiber. Über 1–2 GB deutet auf ein Treiberproblem hin.",
        PageUse.PagedPool => "Kernel und Treiber, auslagerbar (z. B. Registry, Dateisystem).",
        PageUse.Metafile => "NTFS-Verwaltungsdaten. Viel davon nach Durchsuchen vieler Dateien (Virenscan, Backup, Indexer).",
        PageUse.KernelStack => "Je Thread ein Stack im Kernel. Viel davon heißt: sehr viele Threads.",
        PageUse.SystemPte => "Adressbereich des Kernels für Treiber, Grafik und Systemdaten.",
        PageUse.SessionPrivate => "Speicher der Anmeldesitzung (Desktop, Fenster, Grafik-Oberfläche).",
        PageUse.Other => "Seiten ohne eindeutige Zuordnung.",
        _ => "",
    };
}
