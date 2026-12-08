using System.Text.Json;
using System.Text.Json.Serialization;

namespace RamWaechter.Core;

/// <summary>Eine Messung des Kernel-Speichers, gespeichert über Neustarts hinweg.</summary>
public sealed class KernelPoint
{
    public DateTime Time { get; set; }
    /// <summary>Start der Windows-Sitzung (letzter echter Neustart). Gleich = dieselbe Sitzung.</summary>
    public DateTime Session { get; set; }
    public ulong NonPaged { get; set; }
    public ulong Paged { get; set; }
    public ulong Committed { get; set; }
    public ulong CommitLimit { get; set; }
    public ulong Available { get; set; }
    /// <summary>Pool-Tag → belegte Bytes (auslagerbar + nicht auslagerbar).</summary>
    public Dictionary<string, ulong> Tags { get; set; } = new();
    /// <summary>Vom Hintergrund-Protokoll (ohne Fenster) gemessen.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Background { get; set; }
}

public sealed class KernelHistoryData
{
    public List<KernelPoint> Points { get; set; } = new();
    /// <summary>Pool-Tag → Treiber bzw. Bedeutung, damit das Protokoll ohne Fenster lesbar bleibt.</summary>
    public Dictionary<string, string> Owners { get; set; } = new();
}

/// <summary>Verlauf eines Pool-Tags in der laufenden Windows-Sitzung.</summary>
public sealed record TagTrend(
    string Tag,
    ulong Now,
    ulong? First,
    DateTime? FirstTime,
    double? PerDay,
    TimeSpan Observed,
    int Points,
    ulong? PreviousMax,
    TimeSpan? PreviousLength,
    Level Level,
    string Verdict)
{
    public bool LeakLikely => Level >= Level.Warnung;
}

public sealed record KernelSession(DateTime Start, DateTime FirstPoint, DateTime LastPoint, int Points, ulong MaxNonPaged, ulong LastNonPaged);

public sealed record KernelTrend(IReadOnlyList<TagTrend> Tags, IReadOnlyList<KernelSession> Sessions, int PointsTotal, int PointsInSession, bool BackgroundSeen)
{
    public static KernelTrend Empty { get; } = new(Array.Empty<TagTrend>(), Array.Empty<KernelSession>(), 0, 0, false);
    public TagTrend? For(string tag) => Tags.FirstOrDefault(t => t.Tag == tag);
}

/// <summary>Speichert und bewertet den Verlauf des Kernel-Speichers: Wächst ein Treiber seit dem Neustart stetig?</summary>
public static class KernelHistory
{
    private const ulong MB = 1UL << 20;
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(60);
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(10);
    /// <summary>Kernstartzeiten können um Sekunden bis Minuten schwanken (Zeitsynchronisierung).</summary>
    public static readonly TimeSpan SessionTolerance = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static KernelHistoryData Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new KernelHistoryData();
        try
        {
            var d = JsonSerializer.Deserialize<KernelHistoryData>(json, Json) ?? new KernelHistoryData();
            d.Points ??= new List<KernelPoint>();
            d.Owners ??= new Dictionary<string, string>();
            foreach (var p in d.Points) p.Tags ??= new Dictionary<string, ulong>();
            d.Points.Sort((a, b) => a.Time.CompareTo(b.Time));
            return d;
        }
        catch (JsonException)
        {
            return new KernelHistoryData();
        }
    }

    public static string Serialize(KernelHistoryData d) => JsonSerializer.Serialize(d, Json);

    public static bool SameSession(DateTime a, DateTime b) => (a - b).Duration() <= SessionTolerance;

    /// <summary>
    /// Welche Tags gespeichert werden: die 15 größten und alle, die früher einmal groß waren
    /// (damit ein Leck nach dem Neustart auch mit kleinem Startwert erfasst wird).
    /// </summary>
    public static Dictionary<string, ulong> SelectTags(IReadOnlyList<PoolTagUsage> tags, KernelHistoryData d)
    {
        var watch = new HashSet<string>(d.Points.SelectMany(p => p.Tags.Where(kv => kv.Value >= 64 * MB).Select(kv => kv.Key)));
        var result = new Dictionary<string, ulong>();
        foreach (var t in tags.OrderByDescending(t => t.Total).Take(15).Where(t => t.Total >= 4 * MB)) result[t.Tag] = t.Total;
        foreach (var t in tags.Where(t => watch.Contains(t.Tag)).OrderByDescending(t => t.Total).Take(30)) result[t.Tag] = t.Total;
        return result;
    }

    /// <summary>Fügt eine Messung hinzu (höchstens alle 10 Minuten je Sitzung) und entfernt Messungen älter als 60 Tage.</summary>
    public static bool Add(KernelHistoryData d, KernelPoint p)
    {
        var last = d.Points.LastOrDefault();
        if (last is not null && SameSession(last.Session, p.Session) && p.Time - last.Time < MinInterval && p.Time >= last.Time)
            return false;
        d.Points.Add(p);
        d.Points.Sort((a, b) => a.Time.CompareTo(b.Time));
        d.Points.RemoveAll(x => p.Time - x.Time > MaxAge);
        return true;
    }

    public static List<KernelSession> Sessions(KernelHistoryData d)
    {
        var list = new List<KernelSession>();
        foreach (var grp in Group(d.Points))
            list.Add(new KernelSession(grp[0].Session, grp[0].Time, grp[^1].Time, grp.Count, grp.Max(p => p.NonPaged), grp[^1].NonPaged));
        return list;
    }

    private static List<List<KernelPoint>> Group(IEnumerable<KernelPoint> points)
    {
        var groups = new List<List<KernelPoint>>();
        foreach (var p in points.OrderBy(p => p.Time))
        {
            var last = groups.Count > 0 ? groups[^1] : null;
            if (last is null || !SameSession(last[0].Session, p.Session)) groups.Add(last = new List<KernelPoint>());
            last.Add(p);
        }
        return groups;
    }

    /// <summary>Bewertet die Tags der laufenden Sitzung.</summary>
    /// <param name="sessionStart">Start der laufenden Windows-Sitzung (letzter echter Neustart).</param>
    /// <param name="current">Aktuelle Pool-Tags.</param>
    public static KernelTrend Analyze(KernelHistoryData d, DateTime sessionStart, DateTime now, IReadOnlyList<PoolTagUsage> current)
    {
        var sessions = Sessions(d);
        var inSession = d.Points.Where(p => SameSession(p.Session, sessionStart)).OrderBy(p => p.Time).ToList();
        var previous = Group(d.Points.Where(p => !SameSession(p.Session, sessionStart) && p.Time < sessionStart)).LastOrDefault();
        var age = now - sessionStart;

        var tags = new List<TagTrend>();
        foreach (var t in current.Where(t => t.Total >= 32 * MB).OrderByDescending(t => t.Total).Take(12))
            tags.Add(Trend(t.Tag, t.Total, inSession, previous, sessionStart, now, age));

        return new KernelTrend(tags, sessions, d.Points.Count, inSession.Count, d.Points.Any(p => p.Background));
    }

    private static TagTrend Trend(string tag, ulong nowBytes, List<KernelPoint> inSession, List<KernelPoint>? previous, DateTime sessionStart, DateTime now, TimeSpan age)
    {
        var pts = inSession.Where(p => p.Tags.ContainsKey(tag)).Select(p => (p.Time, Bytes: (double)p.Tags[tag])).ToList();
        pts.Add((now, nowBytes));
        pts = pts.OrderBy(p => p.Time).ToList();

        ulong? prevMax = null;
        TimeSpan? prevLen = null;
        if (previous is { Count: > 0 })
        {
            var vals = previous.Where(p => p.Tags.ContainsKey(tag)).ToList();
            if (vals.Count > 0)
            {
                prevMax = vals.Max(p => p.Tags[tag]);
                prevLen = previous[^1].Time - previous[0].Session;
            }
        }

        var first = pts[0];
        TimeSpan observed = pts[^1].Time - first.Time;
        double growth = nowBytes - first.Bytes;
        double? perDay = null;
        Level level = Level.Gut;
        string verdict;

        if (observed >= TimeSpan.FromHours(6) && pts.Count >= 3)
        {
            perDay = Slope(pts) * 86400;
            double threshold = Math.Max(30 * MB, nowBytes * 0.05);
            bool steady = Monotone(pts) >= 0.7;
            if (perDay >= threshold && growth >= 100 * MB && steady)
            {
                level = Level.Warnung;
                verdict = $"wächst seit dem Neustart um ca. {Fmt.Bytes(perDay.Value)} pro Tag ({Fmt.Bytes(first.Bytes)} → {Fmt.Bytes(nowBytes)}): Speicherleck wahrscheinlich";
            }
            else if (perDay >= threshold && growth >= 100 * MB)
            {
                level = Level.Hinweis;
                verdict = $"wächst im Mittel um {Fmt.Bytes(perDay.Value)} pro Tag, aber schwankend ({Fmt.Bytes(first.Bytes)} → {Fmt.Bytes(nowBytes)}). Weiter beobachten";
            }
            else if (Math.Abs(growth) <= Math.Max(50 * MB, nowBytes * 0.10))
                verdict = $"stabil seit {Fmt.AgoShort(observed)} ({Fmt.Bytes(first.Bytes)} → {Fmt.Bytes(nowBytes)})";
            else
                verdict = growth > 0
                    ? $"leicht gewachsen in {Fmt.AgoShort(observed)} ({Fmt.Bytes(first.Bytes)} → {Fmt.Bytes(nowBytes)}), kein klares Leck"
                    : $"kleiner geworden in {Fmt.AgoShort(observed)} ({Fmt.Bytes(first.Bytes)} → {Fmt.Bytes(nowBytes)})";
        }
        else if (prevMax is ulong pm && pm >= 2 * nowBytes && pm >= nowBytes + 200 * MB)
        {
            level = Level.Hinweis;
            verdict = $"vor dem letzten Neustart bis {Fmt.Bytes(pm)} (nach {Fmt.AgoShort(prevLen ?? TimeSpan.Zero)}), jetzt {Fmt.Bytes(nowBytes)}: wächst vermutlich mit der Zeit. Weiter beobachten";
        }
        else if (age.TotalDays >= 1)
        {
            double avg = nowBytes / age.TotalDays;
            verdict = $"noch zu wenig Messungen. Seit dem Neustart vor {Fmt.AgoShort(age)} im Schnitt höchstens {Fmt.Bytes(avg)} pro Tag";
        }
        else
            verdict = "noch zu wenig Messungen";

        return new TagTrend(tag, nowBytes, (ulong)first.Bytes, first.Time, perDay, observed, pts.Count, prevMax, prevLen, level, verdict);
    }

    /// <summary>Steigung in Bytes pro Sekunde (kleinste Quadrate).</summary>
    public static double Slope(IReadOnlyList<(DateTime Time, double Bytes)> pts)
    {
        if (pts.Count < 2) return 0;
        var t0 = pts[0].Time;
        double n = pts.Count, sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var (time, y) in pts)
        {
            double x = (time - t0).TotalSeconds;
            sx += x; sy += y; sxx += x * x; sxy += x * y;
        }
        double den = n * sxx - sx * sx;
        return den <= 0 ? 0 : (n * sxy - sx * sy) / den;
    }

    /// <summary>Anteil der Schritte, die nicht deutlich fallen (1 = steigt nur).</summary>
    public static double Monotone(IReadOnlyList<(DateTime Time, double Bytes)> pts)
    {
        if (pts.Count < 2) return 1;
        int up = 0;
        for (int i = 1; i < pts.Count; i++)
            if (pts[i].Bytes >= pts[i - 1].Bytes * 0.97) up++;
        return (double)up / (pts.Count - 1);
    }
}
