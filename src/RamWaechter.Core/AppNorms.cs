namespace RamWaechter.Core;

public enum NormVerdict
{
    /// <summary>Keine Vergleichswerte (unbekanntes Programm, VM, Datenbank nach eigener Einstellung).</summary>
    Unknown,
    Normal,
    /// <summary>Bis 1,5× über dem üblichen Höchstwert.</summary>
    Above,
    /// <summary>Mehr als 1,5× über dem üblichen Höchstwert.</summary>
    FarAbove,
}

/// <summary>Üblicher RAM-Bereich einer App und woran er sich bemisst.</summary>
public sealed record NormRange(ulong Low, ulong High, string Basis);

public sealed record NormResult(NormVerdict Verdict, NormRange? Range, string Short, string Text)
{
    public static NormResult None { get; } = new(NormVerdict.Unknown, null, "", "");
}

/// <summary>„Ist so viel RAM normal?“ Übliche Bereiche bekannter Programme, auf die Situation angepasst.</summary>
public static class AppNorms
{
    private const ulong MB = 1UL << 20, GB = 1UL << 30;

    public static NormRange? Range(AppGroup g, ulong totalRam, Insights? ins = null)
    {
        int n = Math.Max(1, g.Processes.Count);
        int programs = Math.Max(1, g.Processes.Select(p => p.Sample.Name.ToLowerInvariant()).Distinct().Count());
        static NormRange R(double lowMb, double highMb, string basis) => new((ulong)(lowMb * MB), (ulong)(highMb * MB), basis);

        switch (g.Key)
        {
            case AppCatalog.SqlServerKey:
            {
                var limited = ins?.Sql.Where(c => c.HasLimit).ToList() ?? new List<SqlConfig>();
                if (limited.Count > 0)
                    return R(200, limited.Sum(c => (double)c.MaxServerMemoryMb!.Value) * 1.05 + 150, "dein Limit „max server memory“");
                int inst = Math.Max(1, g.Processes.Count(p => p.Sample.Name.Equals("sqlservr", StringComparison.OrdinalIgnoreCase)));
                return R(300, 4096 * inst, inst == 1 ? "Entwickler-PC, 1 Instanz" : $"Entwickler-PC, {inst} Instanzen");
            }
            case "ssas": return R(300, 4096, "Entwickler-PC");
            case "rider":
            {
                var xmx = ins?.Jvm.Where(j => j.AppKey == "rider").Select(j => (double)j.Xmx / MB).DefaultIfEmpty(0).Max() ?? 0;
                double high = xmx > 0 ? xmx + 4096 : 6144;
                return R(1536, Math.Max(high, 6144), xmx > 0 ? $"Oberfläche bis -Xmx {Fmt.Bytes(xmx * MB)} + Backend" : "kleine bis große Solutions");
            }
            case "jetbrains":
            {
                var xmx = ins?.Jvm.Where(j => j.AppKey == "jetbrains").Select(j => (double)j.Xmx / MB).DefaultIfEmpty(0).Max() ?? 0;
                return R(800, Math.Max(4096, xmx * 1.3), xmx > 0 ? $"bis -Xmx {Fmt.Bytes(xmx * MB)} plus Index" : "je nach Projektgröße");
            }
            case "dotnetbuild": return R(100, Math.Min(4096, 1536 + 400.0 * (n - 1)), $"{n} Build-Prozess(e)");
            case "visualstudio": return R(800, 4096, "je nach Solution");
            case "vscode": return R(250, Math.Min(3072, 1536 + 100.0 * Math.Max(0, n - 10)), "mit Erweiterungen und Sprachservern");
            case "docker": return R(150, 800, "Oberfläche und Dienste, Container zählen bei der VM");
            case "chrome" or "edge" or "firefox" or "otherbrowser":
            {
                int tabs = Math.Max(1, n - 5);
                double high = Math.Clamp(tabs * 250.0, 2048, 6144);
                return R(300, high, $"ca. {tabs} Tabs/Erweiterungen ({n} Prozesse)");
            }
            case "webview2": return R(100, Math.Clamp(n * 120.0, 500, 2048), $"{n} Prozesse für Web-Oberflächen anderer Apps");
            case "teams": return R(300, 1536, "mehr in Meetings");
            case "electron": return R(150, 800.0 * programs, programs == 1 ? "1 App" : $"{programs} Apps");
            case "defender": return R(100, 700, "beim Scannen kurz mehr");
            case "kernel": return R(100, 800, "Registry, Secure System, Systemprozesse");
            case "svchost": return R(300, Math.Max(2048, n * 25.0), $"{n} Dienstprozesse");
            case "dwm": return R(40, 600, "mehr mit mehreren 4K-Monitoren");
            case "explorer": return R(60, 400, "Taskleiste, Startmenü, Ordnerfenster");
            case "search": return R(30, 400, "beim Neuindexieren mehr");
            case "onedrive": return R(40, 400, "mehr bei sehr vielen Dateien");
            case "office":
            {
                bool outlook = g.Processes.Any(p => p.Sample.Name.Equals("outlook", StringComparison.OrdinalIgnoreCase) || p.Sample.Name.Equals("olk", StringComparison.OrdinalIgnoreCase));
                return R(100, 600.0 * programs + (outlook ? 900 : 0), programs == 1 ? "1 Office-Programm" : $"{programs} Office-Programme");
            }
            case "java":
            {
                var xmx = ins?.Jvm.Select(j => (double)j.Xmx / MB).DefaultIfEmpty(0).Max() ?? 0;
                return xmx > 0 ? R(100, xmx * 1.3, $"-Xmx {Fmt.Bytes(xmx * MB)}") : R(100, totalRam / 4.0 / MB * 1.2, "Java-Standard: bis 25 % des RAM");
            }
            case "node": return R(80, Math.Max(2048, 300.0 * n), $"{n} Prozess(e)");
            case "adobe": return R(500, totalRam * 0.7 / MB, "Adobe-Standard: bis 70 % des RAM");
            case "gamelaunchers": return R(150, 800.0 * programs, programs == 1 ? "1 Launcher" : $"{programs} Launcher");
            case AppCatalog.WslKey:
            {
                if (ins?.Wsl?.Memory is ulong m) return new NormRange(200 * MB, m + 300 * MB, "dein Limit in .wslconfig");
                return new NormRange(200 * MB, Math.Min(totalRam / 2, 4 * GB), "Linux nutzt freien RAM als Cache");
            }
            default:
                return null; // VMs, Datenbanken mit eigener Einstellung, Unbekanntes
        }
    }

    public static NormResult Evaluate(AppGroup g, ulong totalRam, Insights? ins = null)
    {
        if (g.Key == AppCatalog.CompressionKey) return NormResult.None;
        if (g.Kind == AppKind.VirtualMachine && g.Key != AppCatalog.WslKey)
            return new NormResult(NormVerdict.Unknown, null, "VM", "VM: belegt so viel, wie ihr zugeteilt ist");
        var r = Range(g, totalRam, ins);
        if (r is null)
            return g.Known is null
                ? new NormResult(NormVerdict.Unknown, null, "?", "keine Vergleichswerte" + (g.LeakSuspect ? ", wächst aber stetig" : ""))
                : new NormResult(NormVerdict.Unknown, null, "?", "hängt von der eigenen Einstellung ab");

        ulong v = g.TotalRam;
        string range = $"üblich {Fmt.Bytes(r.Low)}–{Fmt.Bytes(r.High)}";
        if (v <= r.High) return new NormResult(NormVerdict.Normal, r, "normal", $"normal ({range}, {r.Basis})");
        if (v <= r.High * 1.5) return new NormResult(NormVerdict.Above, r, "etwas mehr", $"etwas mehr als üblich ({range}, {r.Basis})");
        return new NormResult(NormVerdict.FarAbove, r, "deutlich mehr", $"deutlich mehr als üblich ({range}, {r.Basis})");
    }
}
