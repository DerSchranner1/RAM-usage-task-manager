using System.Text;

namespace RamWaechter.Core;

public sealed record FactRow(string Label, string Value, Level Level = Level.Gut);

public sealed record FactSection(string Title, IReadOnlyList<FactRow> Rows);

/// <summary>Alles, was der Steckbrief braucht.</summary>
public sealed record DiagnosisInput
{
    public required SystemSample System { get; init; }
    public History? History { get; init; }
    public PagefileInfo Pagefile { get; init; } = PagefileInfo.Empty;
    public MemoryHardware? Hardware { get; init; }
    public UpgradeAdvice? Upgrade { get; init; }
    public BootStatus Boot { get; init; } = BootStatus.Unknown;
    public Insights Insights { get; init; } = Insights.Empty;
    public IReadOnlyList<AppGroup> Groups { get; init; } = Array.Empty<AppGroup>();
    public KernelTrend Trend { get; init; } = KernelTrend.Empty;
    public bool BackgroundLogging { get; init; }
    public int ProcessCount { get; init; }
    public string Os { get; init; } = "";
    public string Version { get; init; } = "";
}

/// <summary>
/// Diagnose-Steckbrief: alle wichtigen Zahlen kompakt, damit ein Foto der Übersicht oder der kopierte
/// Bericht für Rückfragen reicht.
/// </summary>
public static class FactSheet
{
    private const ulong MB = 1UL << 20, GB = 1UL << 30;

    public static IReadOnlyList<FactSection> Build(DiagnosisInput d)
    {
        var s = d.System;
        var h = d.History;
        var ins = d.Insights;
        var list = new List<FactSection>();
        Level slow = h is null ? Level.Gut : RamAnalyzer.SlowLevel(s, h);

        // Arbeitsspeicher
        var ram = new List<FactRow>
        {
            new("Eingebaut / nutzbar", $"{Fmt.Bytes(s.Installed)} / {Fmt.Bytes(s.Total)}"),
            new("In Verwendung", $"{Fmt.Bytes(s.InUse)} ({Fmt.Pct(s.InUseFraction)})"),
            new("Verfügbar", $"{Fmt.Bytes(s.Available)} ({Fmt.Pct(s.AvailableFraction)})", s.AvailableFraction < 0.10 ? Level.Warnung : s.AvailableFraction < 0.15 ? Level.Hinweis : Level.Gut),
            new("Standby / Frei", $"{Fmt.Bytes(s.Standby)} / {Fmt.Bytes(s.FreeZero)}"),
            new("Geändert / Komprimiert", $"{Fmt.Bytes(s.Modified)} / {Fmt.Bytes(s.Compressed)}", s.Compressed >= 2 * GB ? Level.Hinweis : Level.Gut),
            new("Dateicache aktiv", Fmt.Bytes(s.SystemCacheResident)),
            new("GPU geteilt", Fmt.Bytes(s.GpuShared)),
        };
        if (h?.PeakInUse is { } peak) ram.Add(new("Spitze (Sitzung)", $"{Fmt.Bytes(peak.InUse)} um {peak.Time:HH:mm}"));
        list.Add(new("Arbeitsspeicher", ram));

        // Tempo, Zusage, Auslagerung
        double input = h is null ? 0 : Nz(h.Average(RamAnalyzer.RecentWindow, x => x.PagesInputPerSec));
        double lat = h is null ? double.NaN : h.Average(RamAnalyzer.RecentWindow, x => x.DiskSecPerRead);
        var pf = d.Pagefile;
        var speed = new List<FactRow>
        {
            new("Bremst der RAM?", slow switch { Level.Gut => "nein", Level.Hinweis => "noch nicht, wird eng", Level.Warnung => "ja, spürbar", _ => "ja, stark" }, slow),
            new("Nachladen (60 s)", $"{Fmt.Num(input)} Seiten/s" + (double.IsNaN(lat) || lat <= 0 ? "" : $", {Fmt.Num(lat * 1000, "0.0")} ms/Lesen")),
            new("Zusage (Commit)", $"{Fmt.Bytes(s.Committed)} / {Fmt.Bytes(s.CommitLimit)} ({Fmt.Pct(s.CommitFraction)})", RamAnalyzer.CommitLevel(s)),
            new("Zusage-Spitze", Fmt.Bytes(s.CommitPeak)),
            new("Auslagerungsdatei", pf.Files.Count == 0 ? "keine" : $"{Fmt.Bytes(pf.Allocated)}, {(pf.AutomaticManaged ? "automatisch" : "feste Größe")}, belegt {Fmt.Bytes(pf.Used)}",
                pf.Files.Count == 0 ? Level.Warnung : Level.Gut),
        };
        if (h is not null)
        {
            speed.Add(new("RAM-Druck / Zusage > 90 %", $"{Fmt.Pct(h.PressureFraction)} / {Fmt.Pct(h.CommitRiskFraction)} von {Fmt.Duration(h.Measured)}"));
        }
        list.Add(new("Tempo & Zusage", speed));

        // Windows & Neustart
        var b = d.Boot;
        var win = new List<FactRow>();
        if (d.Os.Length > 0) win.Add(new("Windows", d.Os));
        win.Add(new("Letzter echter Neustart", b.LastFullBoot is DateTime lb ? $"{Fmt.Date(lb)} ({b.Value})" : "unbekannt", b.Level));
        win.Add(new("Seitdem", $"{b.FastBootsSince}× Schnellstart, {b.HibernateResumesSince}× Ruhezustand, {b.SleepResumesSince}× Energiesparen" +
                                  (b.UnexpectedSince > 0 ? $", {b.UnexpectedSince}× unerwartet aus" : ""), b.NotRealRestarts >= 5 ? Level.Hinweis : Level.Gut));
        win.Add(new("Schnellstart", b.FastStartupEnabled switch { true => "an", false => "aus", _ => "unbekannt" }));
        if (b.UpdateRestartPending) win.Add(new("Windows Update", "wartet auf Neustart", Level.Hinweis));
        win.Add(new("Rechte / Domäne", $"{(ins.IsAdmin ? "Administrator" : "ohne Admin")} / {(ins.Boot.DomainJoined ? "Firmen-PC (Domäne)" : "keine Domäne")}"));
        win.Add(new("Prozesse", d.ProcessCount.ToString(Fmt.De)));
        if (d.Version.Length > 0) win.Add(new("RamWächter", d.Version));
        list.Add(new("Windows & Neustart", win));

        // Kernel
        var k = new List<FactRow>
        {
            new("Nicht auslagerbar", Fmt.Bytes(s.NonPagedPool), s.NonPagedPool >= 2 * GB ? Level.Warnung : s.NonPagedPool >= GB ? Level.Hinweis : Level.Gut),
            new("Auslagerbar (im RAM)", $"{Fmt.Bytes(s.PagedPool)} ({Fmt.Bytes(s.PagedPoolResident)})"),
            new("Treiber- und Kernelcode", Fmt.Bytes(s.DriverResident + s.SystemCodeResident)),
        };
        foreach (var t in ins.PoolTags.OrderByDescending(t => t.Total).Take(6))
        {
            string owner = ShortOwner(t.Tag, ins);
            string trend = d.Trend.For(t.Tag) is { PerDay: double pd } ? $", {Fmt.Signed((long)pd)}/Tag" : "";
            k.Add(new($"Tag {t.Tag}", $"{Fmt.Bytes(t.Total)} ({(t.NonPaged >= t.Paged ? "NP" : "P")}) {owner}{trend}",
                t.NonPaged >= GB || d.Trend.For(t.Tag)?.LeakLikely == true ? Level.Warnung : t.NonPaged >= 512 * MB ? Level.Hinweis : Level.Gut));
        }
        k.Add(new("Verlauf gespeichert", $"{d.Trend.PointsTotal} Messungen, {d.Trend.Sessions.Count} Sitzung(en), Hintergrund {(d.BackgroundLogging ? "an" : "aus")}"));
        list.Add(new("Kernel & Treiber", k));

        // Seiten und Dateien
        var pages = new List<FactRow>();
        if (ins.Pages is { } pg)
        {
            foreach (var (use, bytes) in pg.Active.OrderByDescending(kv => kv.Value).Take(7))
                pages.Add(new(PageUsage.Label(use), Fmt.Bytes(bytes)));
            if (pg.StandbyPriority.Count == 8)
            {
                string prio = string.Join(" ", Enumerable.Range(0, 8).Reverse().Where(i => pg.StandbyPriority[i] >= 64 * MB)
                    .Select(i => $"P{i} {Fmt.Bytes(pg.StandbyPriority[i])}"));
                if (prio.Length > 0) pages.Add(new("Standby nach Priorität", prio));
            }
        }
        else pages.Add(new("Seiten-Analyse", ins.PagesError ?? "läuft"));
        if (ins.WorkingSets is { } ws)
        {
            pages.Add(new("Dateien in Programmen", $"{Fmt.Bytes(ws.UniqueFileBytes)} ({ws.Scanned} von {ws.Total} Prozessen lesbar)"));
            foreach (var f in ws.Files.Take(3)) pages.Add(new("  " + f.FileName, $"{Fmt.Bytes(f.Bytes)}, {f.Processes} Prozesse"));
            pages.Add(new("Gemeinsam ohne Datei", Fmt.Bytes(ws.SharedAnonBytes) + " (Summe je Prozess)"));
        }
        list.Add(new("Speicherseiten", pages));

        // Apps
        var apps = new List<FactRow>();
        foreach (var g in d.Groups.Where(g => g.Key != AppCatalog.CompressionKey).OrderByDescending(g => g.TotalRam).Take(10))
        {
            string norm = g.Norm.Range is { } r ? $"{g.Norm.Short} (bis {Fmt.Bytes(r.High)})" : g.Norm.Short;
            string extra = g.LimitLabel is { Length: > 0 } l ? $", {l}" : "";
            Level lv = g.LeakSuspect ? Level.Warnung : g.Norm.Verdict == NormVerdict.FarAbove || (g.MissingLimit && g.TotalRam >= CauseAnalyzer.MissingLimitMin) ? Level.Hinweis : Level.Gut;
            apps.Add(new(g.Name, $"{Fmt.Bytes(g.TotalRam)} · {g.Processes.Count} Proz. · {norm}{extra}".TrimEnd(' ', '·'), lv));
        }
        list.Add(new("Größte Apps", apps));

        // Hardware
        var hw = new List<FactRow>();
        if (d.Hardware is { } m)
        {
            var sizes = m.Modules.GroupBy(x => x.Capacity).Select(g => $"{g.Count()} × {Fmt.Bytes(g.Key)}");
            uint speedMt = m.Modules.Select(x => x.ConfiguredSpeed).DefaultIfEmpty(0u).Max();
            hw.Add(new("Riegel", m.Modules.Count == 0 ? "nicht lesbar" : $"{string.Join(" + ", sizes)} {m.TypeName}" + (speedMt > 0 ? $"-{speedMt}" : "")));
            hw.Add(new("Steckplätze", m.SlotCount > 0 ? $"{m.Modules.Count} von {m.SlotCount} belegt, max. {Fmt.Bytes(m.MaxCapacity)}" : "unbekannt"));
            if (m.Modules.Count > 0) hw.Add(new("Kanalmodus", Hardware.AnalyzeChannels(m).Mode));
            hw.Add(new("Gerät", $"{m.SystemName}{(m.IsLaptop ? " (Laptop)" : "")}"));
        }
        if (d.Upgrade is { } u) hw.Add(new("Upgrade", u.Headline, u.Need switch { UpgradeNeed.Dringend => Level.Warnung, UpgradeNeed.Empfohlen => Level.Hinweis, _ => Level.Gut }));
        if (hw.Count > 0) list.Add(new("Hardware", hw));

        return list;
    }

    private static string ShortOwner(string tag, Insights ins)
    {
        if (PoolTags.Lookup(tag) is { } known) return "→ " + known.Owner;
        if (ins.TagOwners.TryGetValue(tag, out var owners))
            return owners.Count switch
            {
                0 => "→ unbekannt",
                <= 3 => "→ " + string.Join("/", owners.Select(o => o.FileName)) + (owners[0].Company is { Length: > 0 } c ? $" ({c})" : ""),
                _ => $"→ {owners.Count} Treiber",
            };
        return "";
    }

    private static double Nz(double v) => double.IsNaN(v) ? 0 : v;

    public static string ToText(IReadOnlyList<FactSection> sections)
    {
        var sb = new StringBuilder();
        foreach (var sec in sections)
        {
            sb.AppendLine(sec.Title);
            foreach (var r in sec.Rows)
            {
                string mark = r.Level >= Level.Warnung ? " [!]" : r.Level == Level.Hinweis ? " [?]" : "";
                sb.AppendLine($"  {r.Label,-26} {r.Value}{mark}");
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
