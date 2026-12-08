namespace RamWaechter.Core;

/// <summary>Wer etwas tun kann.</summary>
public enum ActionOwner
{
    /// <summary>Du selbst.</summary>
    Self,
    /// <summary>Nur IT oder Hersteller (z. B. zentral verwaltete Sicherheitssoftware).</summary>
    Others,
    /// <summary>Nichts zu tun, ist normal.</summary>
    Fine,
}

/// <summary>Ein Punkt der Übersicht „Was tun?“.</summary>
/// <param name="Effect">Wirkung auf das System, z. B. „bremst nicht“, „Absturzrisiko“.</param>
/// <param name="Target">Tab, der Details zeigt: apps, drivers, boot, pages, paging, hardware.</param>
public sealed record ActionItem(ActionOwner Owner, Level Level, string Title, string Detail, string Effect, string? Target = null, string? GroupKey = null);

public sealed record ActionPlan(IReadOnlyList<ActionItem> Items)
{
    public static ActionPlan Empty { get; } = new(Array.Empty<ActionItem>());
    public IEnumerable<ActionItem> Of(ActionOwner o) => Items.Where(i => i.Owner == o);
}

/// <summary>Sicherheitssoftware erkennen: Deren Treiber kann man meist nicht selbst ändern.</summary>
public static class Vendors
{
    private static readonly string[] SecurityNames =
    {
        // Nur eindeutige Namen: „Broadcom“ oder „Cisco“ allein wären auch Speicher- und Netzwerktreiber.
        "Sophos", "CrowdStrike", "McAfee", "Trellix", "Symantec", "Trend Micro", "ESET", "Kaspersky", "Bitdefender",
        "SentinelOne", "Sentinel Labs", "Carbon Black", "Cisco Secure", "Cisco AMP", "Palo Alto Networks", "Zscaler", "Netskope", "Forcepoint",
        "Check Point", "Fortinet", "Cylance", "Malwarebytes", "F-Secure", "WithSecure", "G DATA", "Avast", "AVG Technologies", "Norton",
        "Gen Digital", "Webroot", "Cybereason", "Elasticsearch", "Elastic Endpoint", "Tanium", "Ivanti", "Absolute Software", "Panda Security",
        "Avira", "Acronis", "Rapid7", "Qualys", "Tenable", "Varonis", "Digital Guardian", "Proofpoint", "Code42", "ThreatLocker", "Huntress",
        "Arctic Wolf",
    };

    private static readonly System.Text.RegularExpressions.Regex SecurityPattern = new(
        @"\b(" + string.Join("|", SecurityNames.Select(System.Text.RegularExpressions.Regex.Escape)) + @")\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Herstellername, wenn der Treiber zu Sicherheitssoftware gehört, sonst null (ganze Wörter, „Reset“ ist nicht ESET).</summary>
    public static string? Security(DriverInfo d)
    {
        var m = SecurityPattern.Match($"{d.Company} {d.Description} {d.DisplayName}");
        if (!m.Success) return null;
        return SecurityNames.First(n => n.Equals(m.Value, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Leitet aus Ursachen, Neustart-Status und Zusage ab, was du tun kannst, was nur die IT kann und was normal ist.</summary>
public static class ActionPlanner
{
    private const ulong MB = 1UL << 20, GB = 1UL << 30;

    public static ActionPlan Build(
        SystemSample s,
        Level slowLevel,
        CauseReport causes,
        BootStatus boot,
        PagefileInfo pf,
        UpgradeAdvice? upgrade = null)
    {
        var items = new List<ActionItem>();
        bool slow = slowLevel >= Level.Warnung;
        string effect = slow ? "bremst gerade mit" : "bremst nicht, belegt aber RAM";

        // --- Selbst machen
        var kernel = causes.Causes.FirstOrDefault(c => c.Kind == CauseKind.Kernel);
        bool kernelHigh = kernel is not null && kernel.Level >= Level.Hinweis;
        if (boot.Level >= Level.Hinweis || boot.UpdateRestartPending || (kernelHigh && boot.LastFullBoot is not null))
        {
            string why = boot.NotRealRestarts >= 3
                ? $"Letzter echter Neustart {boot.Value}, seitdem {boot.NotRealRestarts}× nur Schnellstart/Ruhezustand."
                : $"Letzter echter Neustart {boot.Value}.";
            if (kernelHigh) why += $" Gibt die {Fmt.Bytes(kernel!.Bytes)} Kernel-Speicher frei, zumindest bis der Treiber wieder wächst.";
            if (boot.UpdateRestartPending) why += " Außerdem warten Updates darauf.";
            items.Add(new ActionItem(ActionOwner.Self, Max(boot.Level, kernelHigh ? Level.Hinweis : Level.Gut), "Richtig neu starten",
                "Start → Ein/Aus → „Neu starten“, nicht „Herunterfahren“. " + why, "gibt Kernel-Speicher frei", "boot"));
        }

        if (s.CommitFraction > 0.80)
        {
            Level l = s.CommitFraction > 0.95 ? Level.Kritisch : s.CommitFraction > 0.90 ? Level.Warnung : Level.Hinweis;
            string detail = pf.Files.Count == 0
                ? "Es gibt keine Auslagerungsdatei. Einschalten: sysdm.cpl → Erweitert → Leistung → Einstellungen → Erweitert → Ändern → „Automatisch verwalten“."
                : pf.AutomaticManaged
                    ? $"Zusage {Fmt.Pct(s.CommitFraction)} ({Fmt.Bytes(s.Committed)} von {Fmt.Bytes(s.CommitLimit)}). Windows verwaltet die Auslagerungsdatei, braucht dafür aber Platz auf C:. Mindestens 20 GB frei halten oder größte Verbraucher schließen."
                    : $"Zusage {Fmt.Pct(s.CommitFraction)} ({Fmt.Bytes(s.Committed)} von {Fmt.Bytes(s.CommitLimit)}). Auslagerungsdatei ist fest auf {Fmt.Bytes(pf.Allocated)} eingestellt: sysdm.cpl → Erweitert → Leistung → Einstellungen → Erweitert → Ändern → „Automatisch verwalten“ oder 16 GB, dann neu starten.";
            items.Add(new ActionItem(ActionOwner.Self, l, "Zusagegrenze anheben", detail, "bremst nicht, aber am Limit stürzen Programme ab", "paging"));
        }

        foreach (var c in causes.Causes.Where(c => c.Level >= Level.Hinweis && c.Check is not null))
        {
            var owner = c.Owner == ActionOwner.Others ? ActionOwner.Others : ActionOwner.Self;
            string target = c.Kind switch { CauseKind.Kernel => "drivers", CauseKind.Unassigned => c.GroupKey is null ? "pages" : "apps", _ => "apps" };
            string eff = c.Kind == CauseKind.Kernel ? "bremst nicht, belegt aber RAM fest" : effect;
            string title = owner == ActionOwner.Others && c.Vendor is { } v ? $"{v}: zu viel Kernel-Speicher" : $"{c.Title} ({Fmt.Bytes(c.Bytes)})";
            items.Add(new ActionItem(owner, c.Level, title, c.Check!, eff, target, c.GroupKey));
        }

        if (upgrade is { Need: UpgradeNeed.Empfohlen or UpgradeNeed.Dringend })
            items.Add(new ActionItem(ActionOwner.Self, upgrade.Need == UpgradeNeed.Dringend ? Level.Warnung : Level.Hinweis, "RAM aufrüsten",
                upgrade.Headline, "hilft dauerhaft", "hardware"));

        // --- Nur IT/Hersteller: wenn ein Kernel-Treiber zu Sicherheitssoftware gehört, zusätzlich die Selbsthilfe nennen.
        if (kernel is { Owner: ActionOwner.Others, Vendor: { } vendor })
            items.Add(new ActionItem(ActionOwner.Others, Level.Hinweis, "Text für die IT",
                $"Rechtsklick auf „Woher kommt die Auslastung?“ → „Text kopieren“ oder oben „Bericht kopieren“. Darin stehen Treiber, Pool-Tag und Größe von {vendor}.", "", "drivers"));

        // --- Normal, nichts tun
        foreach (var c in causes.Causes.Where(c => c.Level == Level.Gut && c.Bytes >= 200 * MB))
        {
            string detail = c.Kind switch
            {
                CauseKind.App when c.Norm?.Range is { } r => $"Üblich {Fmt.Bytes(r.Low)}–{Fmt.Bytes(r.High)} ({r.Basis}).",
                CauseKind.Kernel => "Windows und Treiber im üblichen Rahmen.",
                CauseKind.Unassigned => "Geteilte DLLs, Seitentabellen, Treiber-Speicher. Aufgeschlüsselt im Tab „Speicherseiten“.",
                CauseKind.OtherApps => "Viele kleine Programme, keines auffällig.",
                CauseKind.Cache => "Beschleunigt Dateizugriffe und wird bei Bedarf freigegeben.",
                CauseKind.Compression => "Folge von RAM-Druck, keine eigene Ursache.",
                _ => c.Tag.Length > 0 ? char.ToUpper(c.Tag[0]) + c.Tag[1..] + "." : "",
            };
            items.Add(new ActionItem(ActionOwner.Fine, Level.Gut, $"{c.Title} {Fmt.Bytes(c.Bytes)}", detail,
                "", c.Kind == CauseKind.Kernel ? "drivers" : c.Kind is CauseKind.Unassigned or CauseKind.Cache ? "pages" : "apps", c.GroupKey));
        }
        if (s.Standby >= GB)
            items.Add(new ActionItem(ActionOwner.Fine, Level.Gut, $"Standby-Cache {Fmt.Bytes(s.Standby)}",
                "Zählt als verfügbar. Windows gibt ihn sofort frei, wenn ein Programm RAM braucht.", "beschleunigt", "pages"));
        if (!slow && s.InUseFraction >= 0.70)
            items.Add(new ActionItem(ActionOwner.Fine, Level.Gut, $"Auslastung {Fmt.Pct(s.InUseFraction)}",
                $"Hohe Auslastung allein bremst nicht. Entscheidend: verfügbar {Fmt.Bytes(s.Available)} und kaum Nachladen von der SSD.", "bremst nicht"));
        items.Add(new ActionItem(ActionOwner.Fine, Level.Gut, "RAM-Cleaner, „Standby leeren“",
            "Nicht nötig. Windows verwaltet den Cache selbst. Danach lädt alles neu von der SSD und wird eher langsamer.", ""));

        var ordered = items.OrderBy(i => i.Owner).ThenByDescending(i => i.Level).ToList();
        return new ActionPlan(ordered);
    }

    private static Level Max(Level a, Level b) => a > b ? a : b;
}
