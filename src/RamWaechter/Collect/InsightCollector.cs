using System.Collections.Concurrent;
using System.Diagnostics;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using RamWaechter.Core;
using RamWaechter.Native;

namespace RamWaechter.Collect;

/// <summary>
/// Sammelt im Hintergrund, was erklärt, woher die Auslastung kommt: Pool-Tags und Treiber, Dienste,
/// Hyper-V-VMs, SQL-Server-Limits, WSL-/Docker-/IDE-Einstellungen und (als Admin) die Seiten-Analyse.
/// Liest nur, ändert nichts.
/// </summary>
internal sealed class InsightCollector
{
    private static readonly Regex Guid = new("^[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly bool _isAdmin;
    private readonly Func<IReadOnlyList<string>> _sqlInstances;
    private volatile IReadOnlyList<ProcessSample> _procs = Array.Empty<ProcessSample>();
    private volatile IReadOnlyList<VmSample> _vid = Array.Empty<VmSample>();
    private readonly ConcurrentDictionary<string, IReadOnlyList<DriverInfo>> _owners = new();

    private readonly Job<List<PoolTagUsage>> _pool;
    private readonly Job<List<DriverInfo>> _drivers;
    private readonly Job<object> _ownerScan;
    private readonly Job<Dictionary<int, IReadOnlyList<ServiceInfo>>> _services;
    private readonly Job<List<VmInfo>> _hyperV;
    private readonly Job<List<string>> _vmConnect;
    private readonly Job<List<SqlConfig>> _sql;
    private readonly Job<ConfigFiles> _config;
    private readonly Job<PageUsage>? _pages;
    private readonly Job<BootInfo> _boot;
    private readonly Job<WorkingSetScan> _workingSets;

    private sealed record ConfigFiles(WslSettings Wsl, DockerSettings? Docker, List<JvmLimit> Jvm);

    public InsightCollector(bool isAdmin, Func<IReadOnlyList<string>> sqlInstances)
    {
        _isAdmin = isAdmin;
        _sqlInstances = sqlInstances;
        _pool = new(TimeSpan.FromSeconds(10), KernelInfo.ReadPoolTags);
        _drivers = new(TimeSpan.FromMinutes(10), ReadDrivers);
        _ownerScan = new(TimeSpan.FromSeconds(20), ScanOwners);
        _services = new(TimeSpan.FromSeconds(60), ReadServices);
        _hyperV = new(TimeSpan.FromSeconds(30), ReadHyperV);
        _vmConnect = new(TimeSpan.FromSeconds(10), ReadVmConnectTitles);
        _sql = new(TimeSpan.FromMinutes(2), () => SqlProbe.Read(_sqlInstances()));
        _config = new(TimeSpan.FromSeconds(60), ReadConfigFiles);
        if (isAdmin) _pages = new(TimeSpan.FromSeconds(60), KernelInfo.ScanPages);
        _boot = new(TimeSpan.FromMinutes(5), BootCollector.Read);
        _workingSets = new(TimeSpan.FromMinutes(5), () => WorkingSetScanner.Scan(_procs, _isAdmin));
    }

    private bool SqlRunning => _procs.Any(p => p.Name.Equals("sqlservr", StringComparison.OrdinalIgnoreCase));
    private bool HyperVActive => _procs.Any(p => p.Name.Equals("vmwp", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("vmms", StringComparison.OrdinalIgnoreCase));
    private IReadOnlyList<string> Unresolved =>
        _pool.Value is { } tags ? PoolTags.TagsToResolve(tags).Where(t => !_owners.ContainsKey(t)).ToList() : Array.Empty<string>();

    public void Poll(Snapshot snap)
    {
        _procs = snap.Processes;
        _vid = snap.Vms;
        _pool.Poll();
        _services.Poll();
        _config.Poll();
        _vmConnect.Poll();
        _pages?.Poll();
        _boot.Poll();
        if (_procs.Count > 0) _workingSets.Poll();
        if (HyperVActive) _hyperV.Poll();
        if (SqlRunning) _sql.Poll();
        if (_pool.Value is not null) _drivers.Poll();
        if (_drivers.Value is not null && Unresolved.Count > 0) _ownerScan.Poll();
    }

    /// <summary>Alle Erstabfragen sind fertig (für den Selbsttest).</summary>
    public bool FirstRoundDone =>
        _pool.Done && _services.Done && _config.Done && _vmConnect.Done &&
        (_pages?.Done ?? true) && _boot.Done && _workingSets.Done &&
        (!HyperVActive || _hyperV.Done) &&
        (!SqlRunning || _sql.Done) &&
        (_pool.Value is null || _drivers.Done) &&
        (_drivers.Value is null || Unresolved.Count == 0 || _ownerScan.Done);

    public Insights Current
    {
        get
        {
            var procs = _procs;
            var vid = _vid;
            var vms = (_hyperV.Value ?? new List<VmInfo>())
                .Select(v => v with { AssignedBytes = vid.FirstOrDefault(x => x.Name.Equals(v.Name, StringComparison.OrdinalIgnoreCase))?.Bytes })
                .ToList();
            var cfg = _config.Value;
            return new Insights
            {
                IsAdmin = _isAdmin,
                PoolTags = _pool.Value ?? (IReadOnlyList<PoolTagUsage>)Array.Empty<PoolTagUsage>(),
                PoolError = _pool.Value is null ? _pool.Error : null,
                TagOwners = new Dictionary<string, IReadOnlyList<DriverInfo>>(_owners),
                DriverCount = _drivers.Value?.Count ?? 0,
                Drivers = (IReadOnlyList<DriverInfo>?)_drivers.Value ?? Array.Empty<DriverInfo>(),
                HyperV = new HyperVStatus
                {
                    WorkerProcesses = procs.Count(p => p.Name.Equals("vmwp", StringComparison.OrdinalIgnoreCase)),
                    VmmemProcesses = procs.Count(p => p.Name.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase)),
                    ConnectedNames = _vmConnect.Value ?? new List<string>(),
                    Vms = vms,
                    WmiError = _hyperV.Error,
                },
                Sql = SqlRunning ? _sql.Value ?? new List<SqlConfig>() : new List<SqlConfig>(),
                Wsl = cfg?.Wsl,
                Docker = cfg?.Docker,
                Jvm = cfg?.Jvm ?? new List<JvmLimit>(),
                Services = _services.Value ?? new Dictionary<int, IReadOnlyList<ServiceInfo>>(),
                Pages = _pages?.Value,
                PagesError = _isAdmin ? _pages?.Error : "nur als Administrator",
                WorkingSets = _workingSets.Value,
                WorkingSetsError = _workingSets.Error,
                Boot = _boot.Value ?? BootInfo.Empty,
            };
        }
    }

    // ------------------------------------------------------------ Treiber

    private static List<DriverInfo> ReadDrivers()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var list = new List<DriverInfo>();
        foreach (var o in Wmi.Query(@"root\CIMV2", "SELECT Name, DisplayName, PathName FROM Win32_SystemDriver WHERE State = 'Running'"))
        {
            string raw = Wmi.S(o, "PathName");
            if (raw.Length == 0) continue;
            string path = ConfigParsers.NormalizeDriverPath(raw, root);
            string? company = null, desc = null;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                company = v.CompanyName?.Trim();
                desc = v.FileDescription?.Trim();
            }
            catch (Exception)
            {
                // Datei nicht lesbar
            }
            list.Add(new DriverInfo(Wmi.S(o, "Name"), Wmi.S(o, "DisplayName"), path, NullIfEmpty(company), NullIfEmpty(desc)));
        }
        return list;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    /// <summary>Sucht die Tags in den Dateien aller geladenen Treiber (wie „findstr /m /l Tag *.sys“).</summary>
    private object ScanOwners()
    {
        var tags = Unresolved;
        var drivers = _drivers.Value;
        if (tags.Count == 0 || drivers is null) return this;
        var hits = tags.ToDictionary(t => t, _ => new List<DriverInfo>());
        foreach (var d in drivers.DistinctBy(d => d.Path, StringComparer.OrdinalIgnoreCase))
        {
            byte[] bytes;
            try
            {
                var fi = new FileInfo(d.Path);
                if (!fi.Exists || fi.Length > 150 << 20) continue;
                bytes = File.ReadAllBytes(d.Path);
            }
            catch (Exception)
            {
                continue;
            }
            foreach (var t in PoolTags.FindTags(bytes, tags)) hits[t].Add(d);
        }
        foreach (var (t, list) in hits) _owners[t] = list;
        return this;
    }

    // ------------------------------------------------------------ Dienste

    private static Dictionary<int, IReadOnlyList<ServiceInfo>> ReadServices()
    {
        var map = new Dictionary<int, List<ServiceInfo>>();
        foreach (var o in Wmi.Query(@"root\CIMV2", "SELECT ProcessId, Name, DisplayName, Description, PathName FROM Win32_Service WHERE ProcessId <> 0"))
        {
            int pid = (int)Wmi.U(o, "ProcessId");
            if (!map.TryGetValue(pid, out var l)) map[pid] = l = new List<ServiceInfo>();
            l.Add(new ServiceInfo(pid, Wmi.S(o, "Name"), Wmi.S(o, "DisplayName"), NullIfEmpty(Wmi.S(o, "Description")), NullIfEmpty(Wmi.S(o, "PathName"))));
        }
        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<ServiceInfo>)kv.Value);
    }

    // ------------------------------------------------------------ Hyper-V

    private static List<VmInfo> ReadHyperV()
    {
        const string ns = @"root\virtualization\v2";
        var memory = new Dictionary<string, ManagementBaseObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in Wmi.Query(ns, "SELECT InstanceID, VirtualQuantity, Reservation, Limit, DynamicMemoryEnabled FROM Msvm_MemorySettingData", throwOnError: true))
        {
            // InstanceID: "Microsoft:<VM-GUID>\<…>"; Snapshots haben eine eigene GUID.
            string id = Wmi.S(m, "InstanceID");
            int colon = id.IndexOf(':'), slash = id.IndexOf('\\');
            if (colon >= 0 && slash > colon) memory.TryAdd(id[(colon + 1)..slash], m);
        }

        var vms = new List<VmInfo>();
        foreach (var o in Wmi.Query(ns, "SELECT Name, ElementName, EnabledState FROM Msvm_ComputerSystem", throwOnError: true))
        {
            string guid = Wmi.S(o, "Name");
            if (!Guid.IsMatch(guid)) continue; // Hostsystem
            var vm = new VmInfo
            {
                Name = Wmi.S(o, "ElementName"),
                State = Wmi.U(o, "EnabledState") switch
                {
                    2 => "läuft",
                    3 => "aus",
                    6 or 32769 => "gespeichert",
                    9 or 32768 => "angehalten",
                    var n => $"Zustand {n}",
                },
            };
            if (memory.TryGetValue(guid, out var m))
            {
                const ulong mb = 1UL << 20;
                bool dyn = m["DynamicMemoryEnabled"] is bool b && b;
                vm = vm with
                {
                    DynamicMemory = dyn,
                    StartupBytes = Wmi.U(m, "VirtualQuantity") * mb,
                    MinimumBytes = dyn ? Wmi.U(m, "Reservation") * mb : null,
                    MaximumBytes = dyn ? Wmi.U(m, "Limit") * mb : null,
                };
            }
            vms.Add(vm);
        }
        return vms;
    }

    private static List<string> ReadVmConnectTitles()
    {
        var names = new List<string>();
        foreach (var p in Process.GetProcessesByName("vmconnect"))
        {
            using (p)
            {
                try
                {
                    if (ConfigParsers.ParseVmConnectTitle(p.MainWindowTitle, Environment.MachineName) is { } n) names.Add(n);
                }
                catch (Exception)
                {
                    // Prozess beendet
                }
            }
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ------------------------------------------------------------ Konfigurationsdateien

    private ConfigFiles ReadConfigFiles()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string wslPath = Path.Combine(profile, ".wslconfig");
        var wsl = ConfigParsers.ParseWslConfig(ReadText(wslPath), wslPath);

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        DockerSettings? docker = null;
        foreach (var name in new[] { "settings-store.json", "settings.json" })
        {
            string p = Path.Combine(appData, "Docker", name);
            if (ReadText(p) is { } json && (docker = ConfigParsers.ParseDockerSettings(json, p)) is not null) break;
        }

        var jvm = new List<JvmLimit>();
        var ides = _procs.Where(p => p.Path is not null && AppCatalog.Match(p.Name)?.Key is "rider" or "jetbrains")
                         .GroupBy(p => p.Path!, StringComparer.OrdinalIgnoreCase);
        foreach (var g in ides)
        {
            string exe = g.Key;
            string file = Path.GetFileName(exe) + ".vmoptions";
            string? source = null;
            ulong? xmx = null;
            // Benutzereinstellung (Help → Change Memory Settings) hat Vorrang vor der Datei im Installationsordner.
            try
            {
                var user = Directory.Exists(Path.Combine(appData, "JetBrains"))
                    ? Directory.GetDirectories(Path.Combine(appData, "JetBrains"))
                        .Select(d => new FileInfo(Path.Combine(d, file))).Where(f => f.Exists)
                        .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
                    : null;
                if (user is not null && (xmx = ConfigParsers.ParseXmx(ReadText(user.FullName))) is not null) source = user.FullName;
            }
            catch (Exception)
            {
            }
            if (xmx is null)
            {
                string install = exe + ".vmoptions";
                if ((xmx = ConfigParsers.ParseXmx(ReadText(install))) is not null) source = install;
            }
            if (xmx is ulong x && source is not null)
                jvm.Add(new JvmLimit(AppCatalog.Match(g.First().Name)!.Key, Path.GetFileName(exe), x, source));
        }
        return new ConfigFiles(wsl, docker, jvm);
    }

    private static string? ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ------------------------------------------------------------ Diagnose

    public string Diagnose()
    {
        var ins = Current;
        var sb = new StringBuilder();
        sb.AppendLine($"Pool-Tags: {ins.PoolTags.Count}" + (_pool.Error is { } pe ? $", Fehler: {pe}" : "") + $", Treiber: {ins.DriverCount} ({_drivers.Error ?? "ok"}, Suche {_ownerScan.LastDuration.TotalSeconds:0.0} s)");
        foreach (var t in ins.PoolTags.OrderByDescending(t => t.Total).Take(8))
            sb.AppendLine($"  {t.Tag}: NP {Fmt.Bytes(t.NonPaged)}, P {Fmt.Bytes(t.Paged)} → {CauseAnalyzer.OwnerText(t.Tag, ins, out _)}");
        sb.AppendLine($"Dienste: {ins.Services.Sum(s => s.Value.Count)} in {ins.Services.Count} Prozessen" + (_services.Error is { } se ? $", Fehler: {se}" : ""));
        var hv = ins.HyperV;
        sb.AppendLine($"Hyper-V: vmwp {hv.WorkerProcesses}, vmmem {hv.VmmemProcesses}, vmconnect [{string.Join(", ", hv.ConnectedNames)}], WMI-VMs {hv.Vms.Count}" + (hv.WmiError is { } he ? $", WMI-Fehler: {he}" : ""));
        foreach (var v in hv.Vms) sb.AppendLine($"  VM {v.Name}: {v.State}, {v.ConfigText}, zugewiesen {(v.AssignedBytes is ulong a ? Fmt.Bytes(a) : "?")}");
        sb.AppendLine($"SQL: {(SqlRunning ? $"{ins.Sql.Count} Instanz(en)" : "kein sqlservr")}");
        foreach (var c in ins.Sql) sb.AppendLine($"  {c.Instance}: max {c.MaxServerMemoryMb?.ToString() ?? "?"} MB, belegt {(c.PhysicalInUse is ulong u ? Fmt.Bytes(u) : "?")}, {c.Version ?? ""} {c.Error ?? ""}");
        sb.AppendLine($"WSL: .wslconfig {(ins.Wsl?.FileExists == true ? "vorhanden" : "fehlt")}, memory {(ins.Wsl?.Memory is ulong wm ? Fmt.Bytes(wm) : "–")}; Docker: {(ins.Docker is { } d ? $"{(d.Memory is ulong dm ? Fmt.Bytes(dm) : "–")}, WSL {d.WslEngine}" : "–")}; JVM: {string.Join(", ", ins.Jvm.Select(j => $"{j.Process} {Fmt.Bytes(j.Xmx)}"))}");
        if (ins.Pages is { } pg)
        {
            sb.AppendLine($"Seiten-Analyse: {pg.TotalPages} Seiten in {pg.Duration.TotalSeconds:0.0} s, aktiv {Fmt.Bytes(pg.ActiveTotal)}, Standby {Fmt.Bytes(pg.Standby)}, geändert {Fmt.Bytes(pg.Modified)}, frei {Fmt.Bytes(pg.Free)}");
            foreach (var (use, bytes) in pg.Active.OrderByDescending(kv => kv.Value))
                sb.AppendLine($"  {PageUsage.Label(use)}: {Fmt.Bytes(bytes)}");
        }
        else sb.AppendLine($"Seiten-Analyse: {ins.PagesError ?? "läuft noch"}");
        if (ins.WorkingSets is { } ws)
        {
            sb.AppendLine($"Arbeitssätze: {ws.Scanned} von {ws.Total} Prozessen in {ws.Duration.TotalSeconds:0.0} s, Dateien eindeutig {Fmt.Bytes(ws.UniqueFileBytes)}, gemeinsam ohne Datei {Fmt.Bytes(ws.SharedAnonBytes)}");
            foreach (var f in ws.Files.Take(8)) sb.AppendLine($"  {Fmt.Bytes(f.Bytes),8}  {f.Processes,3} Proz.  {f.Path}");
        }
        else sb.AppendLine($"Arbeitssätze: {_workingSets.Error ?? "läuft noch"}");
        var b = ins.Boot;
        sb.AppendLine($"Boot: Kernstart {(b.KernelStart is DateTime k ? Fmt.Date(k) : "?")}, Schnellstart {b.FastStartupEnabled?.ToString() ?? "?"}, Update wartet {b.UpdateRestartPending}, Domäne {b.DomainJoined}, " +
                      $"Protokoll ab {(b.LogStart is DateTime l ? Fmt.Date(l) : "?")}, {b.Events.Count} Ereignisse" + (b.EventError is { } ee ? $", Fehler: {ee}" : "") + $", Dauer {_boot.LastDuration.TotalSeconds:0.0} s");
        foreach (var e in b.Events.TakeLast(12)) sb.AppendLine($"  {Fmt.Date(e.Time)}  {e.Kind}  {e.Detail}");
        try
        {
            var wmi = Wmi.Query(@"root\CIMV2", "SELECT LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();
            if (wmi is not null) sb.AppendLine($"  WMI LastBootUpTime: {ManagementDateTimeConverter.ToDateTime(Wmi.S(wmi, "LastBootUpTime")):dd.MM.yyyy HH:mm:ss}");
        }
        catch (Exception)
        {
        }
        return sb.ToString();
    }
}

/// <summary>Kleine WMI-Hilfen.</summary>
internal static class Wmi
{
    public static List<ManagementBaseObject> Query(string ns, string wql, bool throwOnError = false)
    {
        try
        {
            var scope = new ManagementScope(ns, new ConnectionOptions { Timeout = TimeSpan.FromSeconds(15) });
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql), new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(30), ReturnImmediately = false });
            return searcher.Get().Cast<ManagementBaseObject>().ToList();
        }
        catch (ManagementException ex) when (throwOnError)
        {
            throw new InvalidOperationException(ex.ErrorCode switch
            {
                ManagementStatus.AccessDenied => "Zugriff verweigert, nur als Administrator oder in der Gruppe „Hyper-V-Administratoren“",
                ManagementStatus.InvalidNamespace => "Hyper-V-Verwaltung nicht installiert",
                _ => ex.Message.Trim(),
            });
        }
        catch (UnauthorizedAccessException) when (throwOnError)
        {
            throw new InvalidOperationException("Zugriff verweigert, nur als Administrator oder in der Gruppe „Hyper-V-Administratoren“");
        }
        catch (Exception) when (!throwOnError)
        {
            return new List<ManagementBaseObject>();
        }
    }

    public static string S(ManagementBaseObject o, string p)
    {
        try { return o[p]?.ToString()?.Trim() ?? ""; }
        catch (ManagementException) { return ""; }
    }

    public static ulong U(ManagementBaseObject o, string p)
    {
        try { return o[p] is null ? 0 : Convert.ToUInt64(o[p]); }
        catch (Exception) { return 0; }
    }
}
