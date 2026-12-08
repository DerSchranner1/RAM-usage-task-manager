using System.Text;

namespace RamWaechter.Core;

public enum CauseKind
{
    App,
    OtherApps,
    Kernel,
    Unassigned,
    Compression,
    Cache,
}

/// <summary>Eine Ursache für belegten RAM: was es ist, ob es normal ist, was gemessen wurde und was man tun kann.</summary>
public sealed record Cause
{
    public CauseKind Kind { get; init; }
    public string Title { get; init; } = "";
    public ulong Bytes { get; init; }
    public Level Level { get; init; }
    /// <summary>Kurzurteil, z. B. „normal“, „kein Limit gesetzt“, „nicht normal“.</summary>
    public string Tag { get; init; } = "";
    public string? What { get; init; }
    public IReadOnlyList<string> Facts { get; init; } = Array.Empty<string>();
    /// <summary>Handlungsschritte. Zeilen nach dem ersten Zeilenumbruch sind Befehle bzw. Code.</summary>
    public IReadOnlyList<string> Actions { get; init; } = Array.Empty<string>();
    /// <summary>Kurze Empfehlung für die Liste „Zuerst prüfen“.</summary>
    public string? Check { get; init; }
    /// <summary>App-Gruppe für die Detailansicht.</summary>
    public string? GroupKey { get; init; }
    /// <summary>Folge anderer Verbraucher (Komprimierung, Cache), keine eigene Ursache.</summary>
    public bool IsConsequence { get; init; }
    /// <summary>Üblicher Bereich (nur bekannte Apps).</summary>
    public NormResult? Norm { get; init; }
    /// <summary>Wer etwas daran ändern kann.</summary>
    public ActionOwner Owner { get; init; } = ActionOwner.Self;
    /// <summary>Hersteller, falls nur IT bzw. Hersteller helfen kann (z. B. „Sophos“).</summary>
    public string? Vendor { get; init; }
}

public sealed record CauseReport(
    string Headline,
    Level Level,
    IReadOnlyList<string> Checks,
    IReadOnlyList<Cause> Causes,
    IReadOnlyList<string> CommitLines,
    IReadOnlyList<string> AdminBenefits)
{
    public static CauseReport Empty { get; } = new("Wird gemessen …", Level.Gut, Array.Empty<string>(), Array.Empty<Cause>(), Array.Empty<string>(), Array.Empty<string>());

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Woher kommt die Auslastung?");
        sb.AppendLine(Headline);
        if (Checks.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Zuerst prüfen:");
            for (int i = 0; i < Checks.Count; i++) sb.AppendLine($"  {i + 1}. {Checks[i]}");
        }
        sb.AppendLine();
        foreach (var c in Causes)
        {
            string mark = c.Level switch { Level.Kritisch or Level.Warnung => "[!]", Level.Hinweis => "[?]", _ => "[ ]" };
            sb.AppendLine($"{mark} {c.Title}: {Fmt.Bytes(c.Bytes)} – {c.Tag}");
            if (c.What is { Length: > 0 } w) sb.AppendLine("      " + w);
            foreach (var f in c.Facts) sb.AppendLine("      • " + f);
            foreach (var a in c.Actions)
            {
                var lines = a.Split('\n');
                sb.AppendLine("      → " + lines[0]);
                foreach (var l in lines.Skip(1)) sb.AppendLine("          " + l);
            }
        }
        if (CommitLines.Count > 0)
        {
            sb.AppendLine();
            foreach (var l in CommitLines) sb.AppendLine(l);
        }
        return sb.ToString();
    }
}

/// <summary>Beantwortet „Woher kommt die Auslastung?“ mit konkreten Ursachen und Empfehlungen.</summary>
public static class CauseAnalyzer
{
    private const ulong MB = 1UL << 20, GB = 1UL << 30;
    public const int MaxApps = 8;
    /// <summary>Ein fehlendes Limit wird erst ab dieser Größe gemeldet.</summary>
    public const ulong MissingLimitMin = GB;

    public static CauseReport Analyze(
        SystemSample s,
        IReadOnlyList<AppGroup> groups,
        IReadOnlyList<BreakdownItem> breakdown,
        Insights ins,
        PoolTracker? pool = null,
        BootStatus? boot = null,
        KernelTrend? trend = null)
    {
        var real = new List<Cause>();
        var apps = groups.Where(g => g.Key != AppCatalog.CompressionKey).OrderByDescending(g => g.TotalRam).ToList();
        ulong appMin = Math.Max(400 * MB, (ulong)(s.Total * 0.015));
        var picked = apps.Where(g => g.TotalRam >= appMin).Take(MaxApps).ToList();
        foreach (var g in apps.Where(g => !picked.Contains(g) && g.TotalRam >= 200 * MB && (g.LeakSuspect || g.MissingLimit)))
            if (picked.Count < MaxApps + 2) picked.Add(g);

        foreach (var g in picked) real.Add(AppCause(g, s, ins));

        var others = apps.Except(picked).ToList();
        ulong otherBytes = (ulong)others.Sum(g => (decimal)g.TotalRam);

        real.Add(KernelCause(s, groups, ins, pool, boot, trend));
        ulong rest = breakdown.FirstOrDefault(b => b.Segment == Segment.Sonstiges)?.Bytes ?? 0;
        real.Add(UnassignedCause(s, groups, ins, rest));

        var ordered = real.OrderByDescending(c => c.Bytes).ToList();
        if (others.Count > 0)
            ordered.Add(new Cause
            {
                Kind = CauseKind.OtherApps,
                Title = $"Übrige Programme ({others.Count} Apps)",
                Bytes = otherBytes,
                Level = Level.Gut,
                Tag = "viele kleine, normal",
                What = "Kleinere Verbraucher zusammen. Einzeln im Tab „Apps“.",
                Owner = ActionOwner.Fine,
            });

        var consequences = new List<Cause>();
        if (s.Compressed >= 256 * MB) consequences.Add(CompressionCause(s, groups));
        ulong cache = s.SystemCacheResident + s.Modified;
        if (cache >= 256 * MB)
            consequences.Add(new Cause
            {
                Kind = CauseKind.Cache,
                Title = "Dateicache & Schreibpuffer",
                Bytes = cache,
                Level = Level.Gut,
                Tag = "normal",
                What = $"Aktiv genutzter Dateicache ({Fmt.Bytes(s.SystemCacheResident)}) und geänderte Seiten, die noch auf die Platte müssen ({Fmt.Bytes(s.Modified)}). Windows gibt das bei Bedarf frei.",
                IsConsequence = true,
                Owner = ActionOwner.Fine,
            });

        var all = ordered.Concat(consequences).ToList();
        var flagged = ordered.Where(c => c.Level >= Level.Hinweis).ToList();
        Level level = flagged.Count == 0 ? Level.Gut : flagged.Max(c => c.Level);

        var head = new StringBuilder($"{Fmt.Bytes(s.InUse)} von {Fmt.Bytes(s.Total)} sind in Verwendung ({Fmt.Pct(s.InUseFraction)}). ");
        if (flagged.Count > 0)
            head.Append("Auffällig: " + string.Join(", ", flagged.OrderByDescending(c => c.Level).ThenByDescending(c => c.Bytes).Take(3)
                .Select(c => $"{c.Title} {Fmt.Bytes(c.Bytes)} ({c.Tag})")) + ".");
        else
            head.Append("Nichts Auffälliges. Größte Posten: " + string.Join(", ", ordered.Where(c => c.Kind != CauseKind.OtherApps).Take(3)
                .Select(c => $"{c.Title} {Fmt.Bytes(c.Bytes)}")) + ", alle im normalen Rahmen.");

        var checks = flagged.OrderByDescending(c => c.Level).ThenByDescending(c => c.Bytes)
            .Select(c => c.Check).OfType<string>().Distinct().Take(5).ToList();

        return new CauseReport(head.ToString(), level, checks, all, CommitLines(s, groups), AdminBenefits(groups, ins));
    }

    // ---------------------------------------------------------------- Apps

    private static Cause AppCause(AppGroup g, SystemSample s, Insights ins)
    {
        var known = g.Known;
        double share = s.Total == 0 ? 0 : (double)g.TotalRam / s.Total;
        Level level = Level.Gut;
        string tag = "normal";
        string? check = null;
        var actions = new List<string>();
        string? firstVm = ins.HyperV.RunningNames.FirstOrDefault();

        IEnumerable<string> Tips(int n) => (known?.Tips ?? Array.Empty<string>()).Take(n)
            .Select(t => firstVm is null ? t : t.Replace("'Name'", $"'{firstVm}'"));

        if (g.LeakSuspect)
        {
            level = Level.Warnung;
            tag = "wächst stetig, möglicher Leak";
            check = $"{g.Name}: wächst um ca. {Fmt.Num(g.GrowthMbPerMin)} MB/min – neu starten bzw. aktualisieren";
            actions.Add("Programm neu starten. Wächst es danach wieder stetig, ist es ein Speicherleck: Update installieren oder dem Hersteller melden.");
        }
        else if (g.MissingLimit && g.TotalRam < MissingLimitMin)
        {
            tag = "kein Limit gesetzt, derzeit klein";
            actions.Add("Kein Handlungsbedarf, solange es klein bleibt. Wächst es über 1 GB, lohnt sich ein Limit (Tipps im Tab „Apps“).");
        }
        else if (g.MissingLimit)
        {
            level = share >= 0.10 ? Level.Warnung : Level.Hinweis;
            tag = "kein Limit gesetzt";
            switch (g.Key)
            {
                case AppCatalog.SqlServerKey:
                    long mb = ConfigAnnotator.SuggestSqlLimitMb(s.Total);
                    check = $"SQL Server begrenzen: „max server memory“ auf {mb} MB setzen";
                    actions.Add($"In SSMS: Rechtsklick auf den Server → Eigenschaften → Arbeitsspeicher → „Maximaler Serverarbeitsspeicher (in MB)“ = {mb}.");
                    actions.Add("Oder per T-SQL, wirkt sofort und ohne Neustart:\n" +
                                "EXEC sp_configure 'show advanced options', 1; RECONFIGURE;\n" +
                                $"EXEC sp_configure 'max server memory (MB)', {mb}; RECONFIGURE;");
                    break;
                case AppCatalog.WslKey:
                    ulong gb = Math.Clamp(s.Total / 4 / GB, 2, 8);
                    check = $"WSL 2 begrenzen: in %UserProfile%\\.wslconfig memory={gb}GB setzen";
                    actions.Add($"%UserProfile%\\.wslconfig anlegen bzw. ergänzen:\n[wsl2]\nmemory={gb}GB\n[experimental]\nautoMemoryReclaim=gradual");
                    actions.Add("Danach WSL neu starten:\nwsl --shutdown");
                    break;
                default:
                    check = $"{g.Name}: Speicherlimit setzen";
                    actions.AddRange(Tips(2));
                    break;
            }
        }
        else
        {
            switch (g.Kind)
            {
                case AppKind.VirtualMachine:
                    level = share >= 0.10 ? Level.Hinweis : Level.Gut;
                    tag = "VM: RAM gehört dem Gast";
                    if (level >= Level.Hinweis)
                    {
                        check = $"{g.Name}: nicht benötigte VMs speichern oder herunterfahren";
                        actions.AddRange(Tips(2));
                    }
                    break;
                case AppKind.CacheGreedy:
                    bool limited = g.LimitLabel is { } l && !l.Contains('⚠');
                    level = !limited && g.TotalRam >= GB ? Level.Hinweis : Level.Gut;
                    tag = limited ? $"begrenzt ({g.LimitLabel})" : "reserviert absichtlich, begrenzbar";
                    if (level >= Level.Hinweis)
                    {
                        check = $"{g.Name}: Limit prüfen";
                        actions.AddRange(Tips(1));
                    }
                    break;
                case AppKind.Browser:
                    if (g.TotalRam >= 4 * GB)
                    {
                        level = Level.Hinweis;
                        tag = "groß, viele Tabs?";
                        check = $"{g.Name}: Tabs schließen bzw. Speicher-Sparmodus aktivieren";
                        actions.AddRange(Tips(1));
                    }
                    break;
                case AppKind.Development:
                    if (g.TotalRam >= 6 * GB)
                    {
                        level = Level.Hinweis;
                        tag = "groß";
                        check = $"{g.Name}: Speichereinstellungen prüfen";
                        actions.AddRange(Tips(1));
                    }
                    break;
                case AppKind.System:
                    if (g.TotalRam >= 2 * GB)
                    {
                        level = Level.Hinweis;
                        tag = "ungewöhnlich groß";
                        check = $"{g.Name}: ungewöhnlich groß ({Fmt.Bytes(g.TotalRam)})";
                        actions.AddRange(Tips(1));
                    }
                    break;
                default:
                    if (known is null && g.TotalRam >= AppGrouper.LargeUnknownThreshold)
                    {
                        level = Level.Hinweis;
                        tag = "groß, unbekannt";
                        check = $"{g.Name}: Was ist das? Trend beobachten, ggf. neu starten";
                        actions.Add("Wächst der Wert stetig (Tab „Apps“, Spalte Trend), ist es ein Leck: Programm neu starten oder aktualisieren. Bleibt er konstant, ist es vermutlich Absicht (Cache, geladene Daten).");
                    }
                    else if (known is not null && g.TotalRam >= 3 * GB)
                    {
                        level = Level.Hinweis;
                        tag = "groß";
                        check = $"{g.Name}: groß ({Fmt.Bytes(g.TotalRam)})";
                        actions.AddRange(Tips(1));
                    }
                    break;
            }
        }

        var norm = g.Norm;
        if (norm.Verdict == NormVerdict.FarAbove && norm.Range is { } nr && !g.LeakSuspect && !g.MissingLimit)
        {
            if (level == Level.Gut) level = Level.Hinweis;
            tag = "deutlich mehr als üblich";
            if (check is null || g.Kind is AppKind.System or AppKind.Normal)
                check = $"{g.Name}: {Fmt.Bytes(g.TotalRam)}, üblich bis {Fmt.Bytes(nr.High)}. Neu starten oder Einstellungen prüfen";
            if (actions.Count == 0) actions.AddRange(Tips(1));
        }
        else if (level == Level.Gut && tag == "normal" && norm.Verdict == NormVerdict.Above)
            tag = "etwas mehr als üblich, unkritisch";

        var facts = new List<string>();
        if (norm.Range is { } range)
            facts.Add($"Üblich: {Fmt.Bytes(range.Low)}–{Fmt.Bytes(range.High)} ({range.Basis}). Jetzt: {Fmt.Bytes(g.TotalRam)} → {norm.Short}.");
        if (g.HiddenBytes > 0) facts.Add($"Davon {Fmt.Bytes(g.HiddenBytes)} {g.HiddenLabel}.");
        facts.AddRange(g.Settings);
        if (level >= Level.Hinweis)
            facts.AddRange(g.Notes.Where(n => !n.StartsWith("Großer Verbraucher ohne bekannte Ursache", StringComparison.Ordinal)));
        else
            facts.AddRange(g.Notes.Where(n => n.StartsWith("VM „", StringComparison.Ordinal) || n.StartsWith("Instanz ", StringComparison.Ordinal)));

        string count = g.Processes.Count == 1 ? "1 Prozess" : $"{g.Processes.Count} Prozesse";
        string what = known is not null
            ? $"{count}. Üblich: {known.Normal}"
            : $"{count}." + (g.Processes.FirstOrDefault()?.Sample.Path is { } p ? $" Pfad: {p}" : "");

        return new Cause
        {
            Kind = CauseKind.App,
            Title = g.Name,
            Bytes = g.TotalRam,
            Level = level,
            Tag = tag,
            What = what,
            Facts = facts.Distinct().Take(6).ToList(),
            Actions = actions,
            Check = check,
            GroupKey = g.Key,
            Norm = norm,
            Owner = level == Level.Gut ? ActionOwner.Fine : ActionOwner.Self,
        };
    }

    // ---------------------------------------------------------------- Kernel

    private static Cause KernelCause(SystemSample s, IReadOnlyList<AppGroup> groups, Insights ins, PoolTracker? pool, BootStatus? boot, KernelTrend? trend)
    {
        ulong np = s.NonPagedPool, paged = s.PagedPool;
        ulong bytes = np + s.PagedPoolResident + s.DriverResident + s.SystemCodeResident;
        Level level = np >= 2 * GB ? Level.Warnung : np >= GB || paged >= 4 * GB ? Level.Hinweis : Level.Gut;
        if (trend?.Tags.Any(t => t.LeakLikely && t.Now >= 256 * MB) == true && level < Level.Warnung) level = Level.Warnung;
        string tag = level switch
        {
            Level.Warnung => "nicht normal, vermutlich Treiber",
            Level.Hinweis => "erhöht",
            _ => "normal",
        };

        var facts = new List<string>();
        long npGrowth = pool?.NonPagedGrowth(np) ?? 0;
        facts.Add($"Nicht auslagerbarer Pool: {Fmt.Bytes(np)} (üblich 0,2–1 GB)" +
                  (Math.Abs(npGrowth) >= 100 * (long)MB ? $", seit Messbeginn {Signed(npGrowth)}." : "."));
        facts.Add($"Auslagerbarer Pool: {Fmt.Bytes(paged)}, davon im RAM {Fmt.Bytes(s.PagedPoolResident)}. Treiber- und Kernelcode: {Fmt.Bytes(s.DriverResident + s.SystemCodeResident)}.");

        string? check = null;
        var actions = new List<string>();
        DriverInfo? suspect = null;
        PoolTagUsage? suspectTag = null;

        var top = ins.PoolTags.Where(t => t.Total >= 32 * MB).OrderByDescending(t => t.Total).Take(5).ToList();
        foreach (var t in top)
        {
            string size = t.NonPaged >= t.Paged
                ? $"{Fmt.Bytes(t.NonPaged)} nicht auslagerbar" + (t.Paged >= 16 * MB ? $" + {Fmt.Bytes(t.Paged)} auslagerbar" : "")
                : $"{Fmt.Bytes(t.Paged)} auslagerbar" + (t.NonPaged >= 16 * MB ? $" + {Fmt.Bytes(t.NonPaged)} nicht auslagerbar" : "");
            string grow = "";
            if (trend?.For(t.Tag) is { } tt && (tt.PerDay is not null || tt.PreviousMax is not null)) grow = $". Verlauf: {tt.Verdict}";
            else if ((pool?.Growth(t) ?? 0) is var growth && Math.Abs(growth) >= 50 * (long)MB) grow = $", {Signed(growth)} seit Start";
            facts.Add($"Pool-Tag „{t.Tag}“: {size} → {OwnerText(t.Tag, ins, out var drivers)}{grow}");
            if (suspect is null && drivers is { Count: >= 1 and <= 3 })
            {
                suspect = drivers[0];
                suspectTag = t;
            }
        }
        if (ins.PoolError is { } err) facts.Add($"Pool-Tags nicht lesbar: {err}.");

        if (boot is { LastFullBoot: not null } b && (level >= Level.Hinweis || b.Level >= Level.Hinweis))
            facts.Add($"Letzter echter Neustart {b.Value}" + (b.NotRealRestarts > 0 ? $", seitdem {b.NotRealRestarts}× nur Schnellstart oder Ruhezustand" : "") +
                      ". Kernel-Speicher wird nur bei einem echten Neustart geleert.");

        bool zombies = ins.PoolTags.Any(t => (t.Tag == "Proc" || t.Tag == "Thre") && t.Total >= 64 * MB);
        AppGroup? handleHog = groups.Where(g => g.Handles >= 10_000).OrderByDescending(g => g.Handles).FirstOrDefault();
        if (zombies && handleHog is not null)
            facts.Add($"Meiste Handles: {handleHog.Name} ({Fmt.Num(handleHog.Handles)}). Hält dieses Programm beendete Prozesse fest, wächst „Proc“/„Thre“.");

        string? vendor = suspect is not null && suspectTag is not null && suspectTag.Total >= 512 * MB ? Vendors.Security(suspect) : null;
        var owner = level == Level.Gut ? ActionOwner.Fine : vendor is not null ? ActionOwner.Others : ActionOwner.Self;

        if (level >= Level.Hinweis)
        {
            if (suspect is not null && suspectTag is not null)
            {
                string company = suspect.Company is { Length: > 0 } c ? $" ({c})" : "";
                if (vendor is not null)
                {
                    check = $"{vendor} ({suspect.FileName}) belegt {Fmt.Bytes(suspectTag.Total)} Kernel-Speicher: IT bzw. {vendor}-Support informieren";
                    actions.Add($"{suspect.Label} ist Sicherheitssoftware{(ins.Boot.DomainJoined ? ", auf Firmen-PCs zentral verwaltet" : "")}. Selbst deinstallieren oder abschalten geht meist nicht und ist auch nicht ratsam. " +
                                $"Gib der IT bzw. dem {vendor}-Support Bescheid: Pool-Tag „{suspectTag.Tag}“ belegt {Fmt.Bytes(suspectTag.Total)}, normal sind für den ganzen Pool unter 1 GB. Mögliche Abhilfe dort: Version aktualisieren, Ausnahmen für Entwicklungsordner (Repos, bin/obj, NuGet-Cache, Datenbankdateien) einrichten.");
                }
                else
                {
                    check = $"Treiber {suspect.FileName}{company} prüfen: Pool-Tag „{suspectTag.Tag}“ belegt {Fmt.Bytes(suspectTag.Total)} Kernel-Speicher";
                    actions.Add($"Treiber {suspect.Label} aktualisieren oder das zugehörige Programm testweise deinstallieren bzw. deaktivieren (oft Virenscanner, VPN, Netzwerk-, Grafik- oder Hersteller-Tools).");
                }
            }
            if (zombies && handleHog is not null)
            {
                actions.Add($"{handleHog.Name} neu starten und beobachten, ob „Proc“/„Thre“ kleiner werden.");
                check ??= $"{handleHog.Name} neu starten: hält vermutlich beendete Prozesse fest";
            }
            actions.Add("Was du selbst tun kannst: Windows über „Neu starten“ neu starten, nicht „Herunterfahren“. Das gibt den Pool sofort frei. " +
                        "Danach im Tab „Neustarts & Verlauf“ beobachten, ob der Wert wieder stetig wächst. Dann ist es ein Speicherleck im Treiber.");
            if (ins.PoolTags.Count == 0)
                actions.Add("Treiber finden: RamWächter als Administrator starten.");
            check ??= $"Kernel-Pool {Fmt.Bytes(np)}: Treiber aktualisieren und nach einem echten Neustart beobachten";
        }

        return new Cause
        {
            Kind = CauseKind.Kernel,
            Title = "Kernel & Treiber",
            Bytes = bytes,
            Level = level,
            Tag = tag,
            What = "Speicher von Windows-Kern und Treibern. Kein Programm kann ihn freigeben, nur der Treiber selbst oder ein echter Neustart. Üblich sind 0,5–1,5 GB.",
            Facts = facts,
            Actions = actions,
            Check = check,
            Owner = owner,
            Vendor = vendor,
            Norm = new NormResult(level == Level.Gut ? NormVerdict.Normal : np >= 2 * GB ? NormVerdict.FarAbove : NormVerdict.Above,
                new NormRange(512 * MB, (ulong)(1.5 * GB), "Windows mit üblichen Treibern"), level == Level.Gut ? "normal" : "zu viel", ""),
        };
    }

    public static string OwnerText(string tag, Insights ins, out IReadOnlyList<DriverInfo>? drivers)
    {
        drivers = null;
        if (PoolTags.Lookup(tag) is { } k) return $"{k.Owner}: {k.Meaning}";
        if (!ins.TagOwners.TryGetValue(tag, out var owners))
            return ins.DriverCount == 0 ? "Treiberliste wird gelesen …" : "Besitzer wird gesucht …";
        drivers = owners;
        return owners.Count switch
        {
            0 => "in keinem geladenen Treiber gefunden, Besitzer unbekannt",
            <= 3 => "vermutlich " + string.Join(" oder ", owners.Select(o => o.Label)),
            _ => $"in {owners.Count} Treibern gefunden, nicht eindeutig (z. B. {string.Join(", ", owners.Take(3).Select(o => o.FileName))})",
        };
    }

    private static string Signed(long bytes) => (bytes >= 0 ? "+" : "−") + Fmt.Bytes((ulong)Math.Abs(bytes));

    // ---------------------------------------------------------------- Rest

    private static Cause UnassignedCause(SystemSample s, IReadOnlyList<AppGroup> groups, Insights ins, ulong rest)
    {
        var hv = ins.HyperV;
        ulong vmMeasured = groups.FirstOrDefault(g => g.Key == AppCatalog.HyperVKey)?.HiddenBytes ?? 0;
        bool vmUnmeasured = hv.ClassicRunning > 0 && vmMeasured == 0;
        var names = hv.RunningNames;

        string title = "Nicht zugeordnet";
        if (vmUnmeasured)
            title += names.Count > 0 ? $" – vermutlich Hyper-V-VM „{names[0]}“" + (names.Count > 1 ? " u. a." : "") : " – vermutlich Hyper-V-VM";

        ulong threshold = Math.Max(3 * GB, (ulong)(s.Total * 0.12));
        Level level = rest >= threshold || (vmUnmeasured && rest >= 2 * GB) ? Level.Hinweis : Level.Gut;
        string tag = level == Level.Gut ? "normal"
            : vmUnmeasured ? "VM-RAM, ohne Admin nicht messbar"
            : "ungewöhnlich groß";

        var facts = new List<string>();
        var actions = new List<string>();
        string? check = null;

        if (vmUnmeasured)
        {
            string list = names.Count > 0 ? $" ({string.Join(", ", names)})" : "";
            facts.Add($"{hv.ClassicRunning} klassische Hyper-V-VM(s) laufen{list}. Ihr Gast-RAM erscheint in keinem Prozess und ist ohne Adminrechte nicht messbar. Er steckt in diesem Rest.");
        }

        if (ins.Pages is { } pg)
        {
            ulong sqlHidden = groups.FirstOrDefault(g => g.Key == AppCatalog.SqlServerKey)?.HiddenBytes ?? 0;
            var parts = new List<(PageUse Use, ulong Bytes)>
            {
                (PageUse.DriverLocked, Sub(pg.Get(PageUse.DriverLocked), vmMeasured)),
                (PageUse.Awe, Sub(pg.Get(PageUse.Awe), sqlHidden)),
                (PageUse.MappedFile, Sub(pg.Get(PageUse.MappedFile), s.SystemCacheResident)),
                (PageUse.Shareable, pg.Get(PageUse.Shareable)),
                (PageUse.PageTable, pg.Get(PageUse.PageTable)),
                (PageUse.KernelStack, pg.Get(PageUse.KernelStack)),
                (PageUse.SessionPrivate, pg.Get(PageUse.SessionPrivate)),
                (PageUse.SystemPte, pg.Get(PageUse.SystemPte)),
            };
            var big = parts.Where(p => p.Bytes >= 64 * MB).OrderByDescending(p => p.Bytes).Take(4).ToList();
            foreach (var (use, b) in big)
                facts.Add($"Seiten-Analyse: {PageUsage.Label(use)} {Fmt.Bytes(b)}. {PageUsage.Meaning(use)}".TrimEnd());
            var dl = parts[0].Bytes;
            if (level >= Level.Hinweis && dl >= 2 * GB && hv.ClassicRunning == 0)
            {
                actions.Add("Viel treiber-gesperrter Speicher ohne laufende VM: meist Grafiktreiber, Virtualisierungs- oder Hersteller-Tools. Grafiktreiber aktualisieren und Tools nacheinander beenden.");
                check ??= $"Treiber-gesperrter Speicher {Fmt.Bytes(dl)}: Grafiktreiber und Tools prüfen";
            }
            if (level >= Level.Hinweis && parts[3].Bytes >= 2 * GB)
                actions.Add("Viel gemeinsamer Speicher (Shareable): oft Browser, Grafik oder Datenbanken. Programme nacheinander schließen und beobachten, wann der Wert fällt.");
        }
        else
        {
            ulong shared = (ulong)groups.Where(g => g.Key != AppCatalog.CompressionKey).Sum(g => (decimal)g.SharedWs);
            if (shared >= 256 * MB)
                facts.Add($"Gemeinsam genutzte DLLs und Dateien in Prozessen: bis zu {Fmt.Bytes(Math.Min(shared, rest))} (von mehreren Prozessen genutzt, genaue Zahl nur mit der Seiten-Analyse).");
            facts.Add("Außerdem: Seitentabellen und von Treibern gesperrter Speicher (z. B. Grafik). Beides zeigt Windows keinem Prozess an.");
        }

        if (s.GpuShared >= 512 * MB)
            facts.Add($"Gemeinsam genutzter Grafikspeicher (GPU): {Fmt.Bytes(s.GpuShared)}. Liegt im normalen RAM, vor allem bei integrierter Grafik.");
        if (ins.WorkingSets is { } ws)
        {
            if (ws.Files.Count > 0)
                facts.Add($"Dateien in Programmen zusammen {Fmt.Bytes(ws.UniqueFileBytes)}, am größten: " +
                          string.Join(", ", ws.Files.Take(4).Select(f => $"{f.FileName} {Fmt.Bytes(f.Bytes)} ({f.Processes} Prozesse)")) + ".");
            var anon = ws.Processes.Where(p => p.SharedAnon > 0).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                         .Select(g => (Name: g.Key, Bytes: (ulong)g.Sum(p => (decimal)p.SharedAnon))).Where(x => x.Bytes >= 64 * MB)
                         .OrderByDescending(x => x.Bytes).Take(4).ToList();
            if (anon.Count > 0)
                facts.Add("Gemeinsamen Speicher ohne Datei (Shareable) halten vor allem: " + string.Join(", ", anon.Select(a => $"{a.Name} {Fmt.Bytes(a.Bytes)}")) + " (mehrfach gezählt, wenn Prozesse ihn teilen).");
        }

        if (vmUnmeasured)
        {
            actions.Insert(0, "Hyper-V-Manager öffnen und nicht benötigte VMs speichern oder herunterfahren. Das gibt ihren RAM sofort frei. Überblick (PowerShell als Admin):\nGet-VM | Select Name, State, MemoryAssigned, DynamicMemoryEnabled");
            check = names.Count > 0
                ? $"Hyper-V-VM „{names[0]}“ speichern oder herunterfahren, wenn du sie gerade nicht brauchst"
                : "Laufende Hyper-V-VM(s) im Hyper-V-Manager prüfen";
        }
        if (level >= Level.Hinweis)
        {
            if (!ins.IsAdmin)
            {
                actions.Add("Als Administrator starten: Dann misst RamWächter den RAM jeder VM und schlüsselt diesen Rest Seite für Seite auf.");
                check ??= "Als Administrator starten, um „Nicht zugeordnet“ aufzuschlüsseln";
            }
            actions.Add("Aufschlüsselung im Tab „Speicherseiten“: jede RAM-Seite nach Verwendung, die größten Dateien im RAM und welche Prozesse gemeinsamen Speicher halten.");
        }

        return new Cause
        {
            Kind = CauseKind.Unassigned,
            Title = title,
            Bytes = rest,
            Level = level,
            Tag = tag,
            What = "RAM, den Windows keinem Prozess zuordnet: gemeinsam genutzte DLLs und Dateien, Seitentabellen, von Treibern gesperrter Speicher und der Gast-RAM klassischer Hyper-V-VMs. Üblich sind 1–3 GB.",
            Facts = facts,
            Actions = actions,
            Check = check,
            GroupKey = vmUnmeasured ? AppCatalog.HyperVKey : null,
            Owner = level == Level.Gut ? ActionOwner.Fine : ActionOwner.Self,
        };
    }

    private static ulong Sub(ulong a, ulong b) => a > b ? a - b : 0;

    // ---------------------------------------------------------------- Folgen

    private static Cause CompressionCause(SystemSample s, IReadOnlyList<AppGroup> groups)
    {
        var outside = groups.Where(g => g.Key != AppCatalog.CompressionKey && g.NotResident >= 128 * MB)
                            .OrderByDescending(g => g.NotResident).Take(4).ToList();
        var facts = new List<string>();
        if (outside.Count > 0)
            facts.Add("Am meisten nicht im RAM (komprimiert oder ausgelagert): " +
                      string.Join(", ", outside.Select(g => $"{g.Name} {Fmt.Bytes(g.NotResident)}")) + ".");
        return new Cause
        {
            Kind = CauseKind.Compression,
            Title = "Speicherkomprimierung",
            Bytes = s.Compressed,
            Level = Level.Gut,
            Tag = "Folge, keine Ursache",
            What = "Hier liegen komprimierte Seiten anderer Programme. Windows komprimiert, statt auf die SSD auszulagern, wenn RAM knapp wird. Die Ursache sind die Verbraucher oben.",
            Facts = facts,
            IsConsequence = true,
            GroupKey = AppCatalog.CompressionKey,
            Owner = ActionOwner.Fine,
        };
    }

    // ---------------------------------------------------------------- Commit

    public static IReadOnlyList<string> CommitLines(SystemSample s, IReadOnlyList<AppGroup> groups)
    {
        if (s.CommitLimit == 0) return Array.Empty<string>();
        ulong procs = (ulong)groups.Sum(g => (decimal)g.PrivateBytes);
        ulong pools = s.PagedPool + s.NonPagedPool;
        ulong rest = Sub(s.Committed, procs + pools);
        var lines = new List<string>
        {
            $"Zugesagt (Commit): {Fmt.Bytes(s.Committed)} von {Fmt.Bytes(s.CommitLimit)} ({Fmt.Pct(s.CommitFraction)}). " +
            $"Davon Programme {Fmt.Bytes(Math.Min(procs, s.Committed))}, Kernel-Pools {Fmt.Bytes(pools)}, Rest {Fmt.Bytes(rest)} (VMs, gemeinsam genutzter Speicher, Treiber).",
        };
        if (s.CommitFraction > 0.80)
        {
            var top = groups.Where(g => g.PrivateBytes >= 512 * MB).OrderByDescending(g => g.PrivateBytes).Take(4)
                            .Select(g => $"{g.Name} {Fmt.Bytes(g.PrivateBytes)}");
            lines.Add("Eine hohe Zusage bremst nicht, solange RAM verfügbar ist. Am Limit können aber Programme abstürzen, oder Windows vergrößert die Auslagerungsdatei. " +
                      "Größte Zusagen: " + string.Join(", ", top) + ".");
        }
        return lines;
    }

    // ---------------------------------------------------------------- Admin

    public static IReadOnlyList<string> AdminBenefits(IReadOnlyList<AppGroup> groups, Insights ins)
    {
        if (ins.IsAdmin) return Array.Empty<string>();
        var list = new List<string>();
        var hv = ins.HyperV;
        bool vmMeasured = (groups.FirstOrDefault(g => g.Key == AppCatalog.HyperVKey)?.HiddenBytes ?? 0) > 0;
        if (hv.ClassicRunning > 0 && !vmMeasured)
            list.Add($"Hyper-V: RAM und Einstellungen jeder VM (statisch oder dynamisch, Minimum/Maximum). Gerade laufen {hv.ClassicRunning} VM(s), deren RAM ohne Adminrechte nicht lesbar ist.");
        else if (hv.WorkerProcesses > 0 && hv.Vms.Count == 0)
            list.Add("Hyper-V: Einstellungen der VMs (statisch oder dynamisch, Minimum/Maximum).");
        list.Add("„Nicht zugeordnet“ aufschlüsseln: jede RAM-Seite nach Verwendung (von Treibern gesperrt, geteilte Dateien, Seitentabellen, AWE) und Standby nach Priorität, im Tab „Speicherseiten“.");
        if (ins.PoolError is not null)
            list.Add("Kernel-Pool nach Treiber (Pool-Tags). Ist gerade nicht lesbar.");
        var unknown = groups.Where(g => g.Known is null && g.Services.Count == 0 && g.TotalRam >= 50 * MB &&
                                        g.Processes.All(p => p.Sample.Path is null)).OrderByDescending(g => g.TotalRam).ToList();
        if (unknown.Count > 0)
            list.Add($"Pfad, Hersteller und Beschreibung von {unknown.Count} Systemprozess(en) ohne Angaben, z. B. {string.Join(", ", unknown.Take(3).Select(g => g.Name))}.");
        if (ins.Sql.Any(c => c.Error is not null))
            list.Add("SQL Server: Speicherlimit auslesen, falls dein Windows-Konto nur als Administrator Zugriff auf die Instanz hat.");
        list.Add("RamWächter liest nur. Es ändert nichts am System, auch nicht als Administrator.");
        return list;
    }
}
