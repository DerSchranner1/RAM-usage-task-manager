namespace RamWaechter.Core;

/// <summary>Ereignis aus dem Windows-Systemprotokoll rund um Start, Herunterfahren und Ruhezustand.</summary>
public enum PowerEventKind
{
    /// <summary>Kernel-Boot 27, Typ 0: Windows komplett neu gestartet (Kaltstart).</summary>
    FullBoot,
    /// <summary>Kernel-Boot 27, Typ 1: Hochgefahren mit Schnellstart (Kern aus der Ruhezustandsdatei).</summary>
    FastStartupBoot,
    /// <summary>Kernel-Boot 27, Typ 2: Aus dem Ruhezustand fortgesetzt.</summary>
    HibernateResume,
    /// <summary>Kernel-General 12 ohne passendes Kernel-Boot-Ereignis: Start unbekannter Art.</summary>
    BootUnknown,
    /// <summary>Kernel-Power 107: Aus dem Energiesparmodus aufgewacht.</summary>
    SleepResume,
    /// <summary>User32 1074: Neustart angefordert.</summary>
    RestartRequest,
    /// <summary>User32 1074: Herunterfahren angefordert.</summary>
    ShutdownRequest,
    /// <summary>Kernel-Power 41 bzw. EventLog 6008: unerwartet ausgegangen.</summary>
    Unexpected,
}

public sealed record PowerEvent(DateTime Time, PowerEventKind Kind, string? Detail = null)
{
    public string Label => Kind switch
    {
        PowerEventKind.FullBoot => "Echter Neustart (Windows komplett neu geladen)",
        PowerEventKind.FastStartupBoot => "Eingeschaltet mit Schnellstart (kein echter Neustart)",
        PowerEventKind.HibernateResume => "Aus dem Ruhezustand fortgesetzt",
        PowerEventKind.BootUnknown => "Gestartet",
        PowerEventKind.SleepResume => "Aus dem Energiesparmodus aufgewacht",
        PowerEventKind.RestartRequest => "„Neu starten“ ausgelöst",
        PowerEventKind.ShutdownRequest => "„Herunterfahren“ ausgelöst",
        PowerEventKind.Unexpected => "Unerwartet ausgegangen (Absturz, Strom weg oder Ausschalter gehalten)",
        _ => Kind.ToString(),
    };

    /// <summary>Startet einen neuen Windows-Kern (leert Kernel- und Treiberspeicher).</summary>
    public bool ClearsKernel => Kind == PowerEventKind.FullBoot;
}

/// <summary>Rohdaten zur Frage „Wann wurde zuletzt richtig neu gestartet?“.</summary>
public sealed record BootInfo
{
    public static BootInfo Empty { get; } = new();

    /// <summary>Startzeit des laufenden Windows-Kerns laut Windows (bleibt bei Schnellstart und Ruhezustand gleich).</summary>
    public DateTime? KernelStart { get; init; }
    /// <summary>Schnellstart eingeschaltet (HiberbootEnabled) und Ruhezustand verfügbar.</summary>
    public bool? FastStartupEnabled { get; init; }
    public bool UpdateRestartPending { get; init; }
    /// <summary>Ereignisse, älteste zuerst.</summary>
    public IReadOnlyList<PowerEvent> Events { get; init; } = Array.Empty<PowerEvent>();
    /// <summary>Ältestes gelesenes Ereignis im Systemprotokoll (so weit reicht der Blick zurück).</summary>
    public DateTime? LogStart { get; init; }
    public string? EventError { get; init; }
    /// <summary>PC ist Mitglied einer Domäne (Firmen-PC, Software wird meist zentral verwaltet).</summary>
    public bool DomainJoined { get; init; }
}

public sealed record BootStatus
{
    public static BootStatus Unknown { get; } = new();

    public Level Level { get; init; }
    /// <summary>Kurzwert für Kacheln, z. B. „vor 23 Tagen“.</summary>
    public string Value { get; init; } = "unbekannt";
    public string Headline { get; init; } = "Noch nicht gelesen";
    /// <summary>Unterzeile für Kacheln, z. B. „seitdem 14× Schnellstart“.</summary>
    public string Sub { get; init; } = "";
    public IReadOnlyList<string> Facts { get; init; } = Array.Empty<string>();
    /// <summary>Schritte. Zeilen nach dem ersten Zeilenumbruch sind Befehle.</summary>
    public IReadOnlyList<string> Actions { get; init; } = Array.Empty<string>();
    public DateTime? LastFullBoot { get; init; }
    public TimeSpan? SessionAge { get; init; }
    public int FastBootsSince { get; init; }
    public int HibernateResumesSince { get; init; }
    public int SleepResumesSince { get; init; }
    public int UnexpectedSince { get; init; }
    /// <summary>Anzahl Einschaltvorgänge ohne echten Neustart (Schnellstart + Ruhezustand).</summary>
    public int NotRealRestarts => FastBootsSince + HibernateResumesSince;
    public bool? FastStartupEnabled { get; init; }
    public bool UpdateRestartPending { get; init; }
    /// <summary>Die Startzeit ist nur geschätzt, weil das Protokoll nicht weit genug zurückreicht.</summary>
    public bool AtLeast { get; init; }
}

/// <summary>Wertet aus, wann Windows zuletzt wirklich neu gestartet wurde und wie oft seitdem nur „aufgeweckt“.</summary>
public static class BootAnalyzer
{
    /// <summary>Ein Kaltstart wird erst einige Sekunden nach dem Kernstart protokolliert.</summary>
    private static readonly TimeSpan BootSlack = TimeSpan.FromMinutes(10);

    public const string FastStartupOffSteps =
        "Schnellstart dauerhaft ausschalten (Adminrechte): Systemsteuerung → Energieoptionen → „Auswählen, was beim Drücken des Netzschalters geschehen soll“ → " +
        "„Einige Einstellungen sind momentan nicht verfügbar“ → Haken bei „Schnellstart aktivieren“ entfernen → Speichern. Oder in einer Eingabeaufforderung als Administrator:\n" +
        "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Power\" /v HiberbootEnabled /t REG_DWORD /d 0 /f";

    /// <param name="kernelHigh">Kernel-Speicher ist auffällig hoch (dann zählt ein Neustart mehr).</param>
    public static BootStatus Analyze(BootInfo info, DateTime now, bool kernelHigh = false)
    {
        var events = info.Events.OrderBy(e => e.Time).ToList();
        var lastFullEvent = events.LastOrDefault(e => e.Kind == PowerEventKind.FullBoot);

        // Kaltstart-Ereignis gewinnt (genau das ist gemeint). Ohne eines: Kernstart laut Windows.
        DateTime? start = lastFullEvent?.Time ?? info.KernelStart;
        bool atLeast = false;
        if (lastFullEvent is null && info.KernelStart is DateTime ks && info.LogStart is DateTime ls && ks < ls)
            atLeast = true; // Neustart liegt vor dem ältesten Protokolleintrag

        if (start is null)
            return BootStatus.Unknown with
            {
                Headline = "Letzter Neustart unbekannt",
                Facts = info.EventError is { } err ? new[] { "Systemprotokoll nicht lesbar: " + err } : Array.Empty<string>(),
                FastStartupEnabled = info.FastStartupEnabled,
                UpdateRestartPending = info.UpdateRestartPending,
            };

        DateTime since = start.Value + (lastFullEvent is not null ? TimeSpan.FromSeconds(1) : BootSlack);
        var after = events.Where(e => e.Time >= since).ToList();
        int fast = after.Count(e => e.Kind == PowerEventKind.FastStartupBoot);
        int hib = after.Count(e => e.Kind == PowerEventKind.HibernateResume);
        int sleeps = after.Count(e => e.Kind == PowerEventKind.SleepResume);
        int unexpected = after.Count(e => e.Kind == PowerEventKind.Unexpected);
        int notReal = fast + hib;

        var age = now - start.Value;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;
        double days = age.TotalDays;

        Level level = days >= 14 || notReal >= 10 ? Level.Warnung
            : days >= 7 || notReal >= 5 ? Level.Hinweis
            : Level.Gut;
        if (kernelHigh && days >= 2 && level < Level.Hinweis) level = Level.Hinweis;
        if (kernelHigh && (days >= 7 || notReal >= 5)) level = Level.Warnung;
        if (info.UpdateRestartPending && level < Level.Hinweis) level = Level.Hinweis;

        string ago = (atLeast ? "vor über " : "vor ") + Fmt.AgoShort(age);
        string headline = notReal >= 5
            ? $"Achtung: {notReal}× eingeschaltet, aber nicht richtig neu gestartet"
            : days >= 7
                ? $"Windows läuft seit {Fmt.Num(Math.Floor(days))} Tagen ohne echten Neustart"
                : info.UpdateRestartPending
                    ? "Windows wartet auf einen Neustart für Updates"
                    : "In Ordnung: Windows wurde vor kurzem richtig neu gestartet";

        var sub = new List<string>();
        if (notReal > 0) sub.Add($"seitdem {notReal}× nur Schnellstart/Ruhezustand");
        if (sleeps > 0) sub.Add($"{sleeps}× Energiesparmodus");
        if (info.UpdateRestartPending) sub.Add("Update wartet auf Neustart");
        else if (info.FastStartupEnabled == true && notReal == 0) sub.Add("Schnellstart ist an");

        var facts = new List<string>
        {
            $"Letzter echter Neustart: {(atLeast ? "vor " : "")}{start.Value.ToString("ddd dd.MM.yyyy, HH:mm", Fmt.De)} ({ago})." +
            (atLeast ? " Das Systemprotokoll reicht nicht weiter zurück." : ""),
        };
        if (notReal > 0 || sleeps > 0)
        {
            var parts = new List<string>();
            if (fast > 0) parts.Add($"{fast}× mit Schnellstart eingeschaltet");
            if (hib > 0) parts.Add($"{hib}× aus dem Ruhezustand fortgesetzt");
            if (sleeps > 0) parts.Add($"{sleeps}× aus dem Energiesparmodus aufgewacht");
            facts.Add("Seitdem " + string.Join(", ", parts) + ". Dabei läuft derselbe Windows-Kern weiter. Speicher von Treibern (Kernel-Pool) wird dabei nicht geleert.");
        }
        if (unexpected > 0)
            facts.Add($"{unexpected}× unerwartet ausgegangen (Absturz, Strom weg oder Ausschalter gehalten).");

        if (info.FastStartupEnabled == true)
            facts.Add("Schnellstart ist eingeschaltet: „Herunterfahren“ speichert den Windows-Kern samt Treiberspeicher auf die SSD und lädt ihn beim Einschalten wieder. Nur „Neu starten“ startet Windows wirklich neu.");
        else if (info.FastStartupEnabled == false)
            facts.Add("Schnellstart ist aus: „Herunterfahren“ und „Neu starten“ leeren beide den Kernel-Speicher.");

        var last30 = events.Where(e => e.Time >= now - TimeSpan.FromDays(30)).ToList();
        int full30 = last30.Count(e => e.Kind == PowerEventKind.FullBoot);
        int fast30 = last30.Count(e => e.Kind is PowerEventKind.FastStartupBoot or PowerEventKind.HibernateResume);
        if (full30 + fast30 > 0 && info.LogStart is DateTime logStart && logStart <= now - TimeSpan.FromDays(7))
            facts.Add($"Letzte 30 Tage: {full30}× echt neu gestartet, {fast30}× nur mit Schnellstart oder aus dem Ruhezustand eingeschaltet.");

        if (info.UpdateRestartPending)
            facts.Add("Windows Update wartet auf einen Neustart, um Updates fertig zu installieren.");

        var actions = new List<string>();
        if (level >= Level.Hinweis || info.UpdateRestartPending)
            actions.Add("Start → Ein/Aus → „Neu starten“ wählen, nicht „Herunterfahren“. Nur das lädt Windows und alle Treiber frisch und gibt deren Speicher frei.");
        if (info.FastStartupEnabled != false && (notReal >= 3 || level >= Level.Hinweis))
        {
            actions.Add("Einmalig richtig herunterfahren: Umschalttaste gedrückt halten und auf „Herunterfahren“ klicken.");
            actions.Add(FastStartupOffSteps);
        }

        return new BootStatus
        {
            Level = level,
            Value = ago,
            Headline = headline,
            Sub = string.Join(" · ", sub.Where(x => x.Length > 0)),
            Facts = facts,
            Actions = actions,
            LastFullBoot = start,
            SessionAge = age,
            FastBootsSince = fast,
            HibernateResumesSince = hib,
            SleepResumesSince = sleeps,
            UnexpectedSince = unexpected,
            FastStartupEnabled = info.FastStartupEnabled,
            UpdateRestartPending = info.UpdateRestartPending,
            AtLeast = atLeast,
        };
    }

    /// <summary>Ordnet ein Kernel-Boot-27-Ereignis zu (BootType 0, 1, 2).</summary>
    public static PowerEventKind FromBootType(uint bootType) => bootType switch
    {
        0 => PowerEventKind.FullBoot,
        1 => PowerEventKind.FastStartupBoot,
        2 => PowerEventKind.HibernateResume,
        _ => PowerEventKind.BootUnknown,
    };

    /// <summary>User32 1074: Art (Neustart/Herunterfahren) aus dem Text „restart“, „power off“, „Neustart“ …</summary>
    public static PowerEventKind FromShutdownType(string? type) =>
        type is not null && (type.Contains("restart", StringComparison.OrdinalIgnoreCase) ||
                             type.Contains("neustart", StringComparison.OrdinalIgnoreCase) ||
                             type.Contains("neu starten", StringComparison.OrdinalIgnoreCase))
            ? PowerEventKind.RestartRequest
            : PowerEventKind.ShutdownRequest;

    /// <summary>Wer das Herunterfahren ausgelöst hat, verständlich benannt.</summary>
    public static string Initiator(string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath)) return "";
        string file = processPath.Trim();
        int paren = file.IndexOf(" (", StringComparison.Ordinal);
        if (paren > 0) file = file[..paren];
        file = Fmt.FileName(file).ToLowerInvariant();
        return file switch
        {
            "explorer.exe" or "startmenuexperiencehost.exe" or "shellexperiencehost.exe" or "winlogon.exe" or "logonui.exe" => "über das Startmenü",
            "trustedinstaller.exe" or "mousocoreworker.exe" or "usoclient.exe" or "wuauclt.exe" or "musnotification.exe" or "musnotificationux.exe" or "tiworker.exe" => "Windows Update",
            "shutdown.exe" => "Befehl „shutdown“",
            "" => "",
            _ => file,
        };
    }

    /// <summary>
    /// Fasst Rohereignisse zusammen: Kernel-General 12 nur, wenn kein Kernel-Boot-Ereignis in der Nähe liegt;
    /// Energiesparmodus-Ereignisse direkt neben einem Start nicht doppelt zählen.
    /// </summary>
    public static List<PowerEvent> Normalize(IEnumerable<PowerEvent> raw)
    {
        var list = raw.OrderBy(e => e.Time).ToList();
        var boots = list.Where(e => e.Kind is PowerEventKind.FullBoot or PowerEventKind.FastStartupBoot or PowerEventKind.HibernateResume).ToList();
        bool Near(PowerEvent e) => boots.Any(b => Math.Abs((b.Time - e.Time).TotalMinutes) <= 3);
        return list.Where(e => e.Kind switch
        {
            PowerEventKind.BootUnknown => !Near(e),
            PowerEventKind.SleepResume => !Near(e),
            _ => true,
        }).ToList();
    }
}
