using System.Drawing;
using System.Windows.Forms;
using RamWaechter.Collect;
using RamWaechter.Core;

namespace RamWaechter.UI;

/// <summary>
/// Tab „Neustarts & Verlauf“: Wann wurde zuletzt richtig neu gestartet, wie oft nur Schnellstart/Ruhezustand,
/// und wächst der Kernel-Speicher eines Treibers seit dem Neustart stetig?
/// </summary>
internal sealed partial class MainForm
{
    private readonly TabPage _bootTab = new("Neustarts & Verlauf");
    private readonly DetailCard _bootCard = new("Wann wurde zuletzt richtig neu gestartet?");
    private readonly ButtonCard _taskCard = new("Kernel-Speicher auch messen, wenn RamWächter nicht läuft");
    private readonly TimeChart _kernelChart = new("Kernel-Speicher über die Tage (gestrichelt = echter Neustart)", v => Fmt.Bytes((ulong)Math.Max(0, v)));
    private readonly ListCard _tagTrendList = new("Treiber-Speicher seit dem letzten echten Neustart", "wächst etwas stetig? · Spaltenkopf anklicken = sortieren") { ListHeight = 300 };
    private readonly ListCard _sessionList = new("Windows-Sitzungen im Verlauf", "eine Sitzung = Zeit zwischen zwei echten Neustarts") { ListHeight = 150 };
    private readonly ListCard _eventList = new("Ein- und Ausschalten laut Windows-Protokoll", "neueste zuerst") { ListHeight = 300 };
    private bool _taskBusy;

    private static readonly Color[] TagColors =
    {
        Color.FromArgb(220, 38, 38), Color.FromArgb(234, 88, 12), Color.FromArgb(124, 58, 237), Color.FromArgb(8, 145, 178),
    };

    private void BuildBoot()
    {
        AddColumns(_tagTrendList.List, ("Tag", 70), ("Jetzt", 95), ("Nach Neustart", 110), ("Zuwachs pro Tag", 120), ("Messungen", 85),
            ("Vor letztem Neustart", 145), ("Urteil", 420), ("Wem gehört das?", 420));
        foreach (int i in new[] { 1, 2, 3, 4, 5 }) _tagTrendList.List.Columns[i].TextAlign = HorizontalAlignment.Right;
        AddColumns(_sessionList.List, ("Echter Neustart", 140), ("Gemessen bis", 140), ("Dauer", 110), ("Messungen", 85), ("Nicht ausl. Pool höchstens", 180), ("zuletzt", 110));
        foreach (int i in new[] { 3, 4, 5 }) _sessionList.List.Columns[i].TextAlign = HorizontalAlignment.Right;
        AddColumns(_eventList.List, ("Zeit", 140), ("Ereignis", 330), ("Leert Kernel-Speicher?", 160), ("Ausgelöst von / Details", 520));

        _taskCard.Button.Click += async (_, _) => await ToggleBackgroundTask();

        var stack = new StackPanel { Dock = DockStyle.Fill };
        stack.Add(_bootCard);
        stack.Add(_taskCard);
        stack.Add(_kernelChart);
        stack.Add(_tagTrendList);
        stack.Add(_sessionList);
        stack.Add(_eventList);
        _bootTab.Controls.Add(stack);
        _bootTab.BackColor = Theme.Page;
    }

    private void UpdateBoot()
    {
        var b = _boot;
        var facts = new List<string>(b.Facts);
        if (b.LastFullBoot is DateTime lf) facts.Insert(0, $"Letzter echter Neustart: {Fmt.Date(lf)}{(b.AtLeast ? " oder früher" : "")}.");
        facts.Add("Warum wichtig? Beim „Herunterfahren“ mit Schnellstart (Standard bei Windows 10/11) wird der Windows-Kern nur in den Ruhezustand geschickt. " +
                  "Speicher, den Treiber belegen und nicht mehr freigeben, bleibt dann erhalten und wächst über Tage weiter. Nur „Neu starten“ leert ihn.");
        _bootCard.Set(b.Level, b.Headline, facts, b.Actions);

        UpdateTaskCard();
        UpdateKernelChart();
        UpdateTagTrends();
        UpdateSessions();
        UpdateEvents();
    }

    private void UpdateTaskCard()
    {
        string file = KernelLog.FilePath;
        var st = _taskState;
        string text;
        string button;
        if (st is null)
        {
            text = "Wird geprüft …";
            button = "Einschalten";
        }
        else if (st.Exists)
        {
            text = "Eingeschaltet: Windows startet alle 30 Minuten und bei der Anmeldung kurz eine unsichtbare Kopie von RamWächter " +
                   "(ohne Fenster, ohne Adminrechte, ca. 1 Sekunde), die den Kernel-Speicher misst. So zeigt der Verlauf auch Tage, an denen RamWächter nicht offen war.";
            if (st.Command is { } cmd) text += $"\nProgramm: {cmd}";
            button = "Ausschalten";
        }
        else
        {
            text = "Aus: Gemessen wird nur, solange dieses Fenster offen ist (alle 10 Minuten). Einschalten legt eine geplante Aufgabe „" + BackgroundTask.TaskName +
                   "“ an (nur für dein Benutzerkonto, keine Adminrechte nötig). Damit erkennt RamWächter auch über Tage, ob ein Treiber wie Sophos stetig wächst.";
            button = "Einschalten";
        }
        text += $"\nGespeichert: {_kernelData.Points.Count} Messungen in {file}";
        if (_kernelData.Points.Count > 0) text += $" (seit {Fmt.Date(_kernelData.Points[0].Time)})";
        if (_kernelLogError is { } e) text += $"\nSpeichern fehlgeschlagen: {e}";
        if (_taskMessage is { } m) text += $"\n{m}";
        _taskCard.SetText(text, _taskBusy ? "Bitte warten …" : button);
        _taskCard.Button.Enabled = !_taskBusy && st is not null;
    }

    private async Task ToggleBackgroundTask()
    {
        if (_taskBusy || _taskState is null) return;
        bool enable = !_taskState.Exists;
        _taskBusy = true;
        UpdateTaskCard();
        try
        {
            string result = await Task.Run(() => enable ? BackgroundTask.Enable() : BackgroundTask.Disable());
            _taskMessage = "Hintergrund-Protokoll " + result + ".";
            if (enable) _ = Task.Run(BackgroundTask.Start);
        }
        catch (Exception ex)
        {
            _taskMessage = (enable ? "Einschalten" : "Ausschalten") + " fehlgeschlagen: " + ex.Message;
        }
        _taskState = await Task.Run(SafeQueryTask);
        _taskBusy = false;
        UpdateTaskCard();
    }

    private void UpdateKernelChart()
    {
        var pts = _kernelData.Points;
        var series = new List<TimeSeries>
        {
            new("Nicht auslagerbarer Pool", Theme.SegmentColor(Segment.KernelTreiber), pts.Select(p => (p.Time, (double)p.NonPaged)).ToList()),
        };
        // Die größten Tags der aktuellen Sitzung einzeln zeigen.
        var topTags = _trend.Tags.OrderByDescending(t => t.Now).Take(TagColors.Length).ToList();
        for (int i = 0; i < topTags.Count; i++)
        {
            string tag = topTags[i].Tag;
            series.Add(new TimeSeries($"Tag {tag}", TagColors[i],
                pts.Where(p => p.Tags.ContainsKey(tag)).Select(p => (p.Time, (double)p.Tags[tag])).ToList()));
        }
        var markers = new List<(DateTime, string)>();
        foreach (var e in _insights.Boot.Events.Where(e => e.Kind == PowerEventKind.FullBoot))
            markers.Add((e.Time, "Neustart"));
        if (markers.Count == 0)
            foreach (var s in KernelHistory.Sessions(_kernelData))
                markers.Add((s.Start, "Neustart"));
        _kernelChart.Set(series, markers,
            pts.Count == 0 ? "Noch keine Messungen gespeichert. Die erste entsteht wenige Sekunden nach dem Start, dann alle 10 Minuten." : null);
    }

    private void UpdateTagTrends()
    {
        var rows = new List<(string, string[])>();
        foreach (var t in _trend.Tags)
        {
            string owner = _kernelData.Owners.TryGetValue(t.Tag, out var o) ? o : CauseAnalyzer.OwnerText(t.Tag, _insights, out _);
            rows.Add(("t:" + t.Tag, new[]
            {
                t.Tag,
                Fmt.Bytes(t.Now),
                t.First is ulong f ? Fmt.Bytes(f) : "",
                t.PerDay is double pd ? Fmt.Signed((long)pd) : "",
                t.Points.ToString(Fmt.De),
                t.PreviousMax is ulong pm ? Fmt.Bytes(pm) : "",
                t.Verdict,
                owner,
            }));
        }
        if (rows.Count == 0)
            rows.Add(("none", new[] { "–", "", "", "", "", "", _insights.PoolTags.Count == 0 ? "Pool-Tags werden gelesen …" : "Noch keine gespeicherten Messungen.", "" }));
        _tagTrendList.List.Fill(rows, key => _trend.Tags.FirstOrDefault(t => "t:" + t.Tag == key) is { } tt
            ? tt.Level >= Level.Warnung ? Color.FromArgb(254, 226, 226) : tt.Level == Level.Hinweis ? Color.FromArgb(254, 243, 199) : Color.White
            : Color.White);
    }

    private void UpdateSessions()
    {
        var rows = new List<(string, string[])>();
        foreach (var s in KernelHistory.Sessions(_kernelData).OrderByDescending(s => s.Start))
            rows.Add(("s:" + s.Start.Ticks, new[]
            {
                Fmt.Date(s.Start),
                Fmt.Date(s.LastPoint),
                Fmt.Duration(s.LastPoint - s.Start),
                s.Points.ToString(Fmt.De),
                Fmt.Bytes(s.MaxNonPaged),
                Fmt.Bytes(s.LastNonPaged),
            }));
        if (rows.Count == 0) rows.Add(("none", new[] { "Noch keine gespeicherten Messungen", "", "", "", "", "" }));
        _sessionList.List.Fill(rows);
    }

    private void UpdateEvents()
    {
        var rows = new List<(string, string[])>();
        var boot = _insights.Boot;
        foreach (var e in boot.Events.OrderByDescending(e => e.Time).Take(200))
        {
            string clears = e.Kind switch
            {
                PowerEventKind.FullBoot => "ja",
                PowerEventKind.FastStartupBoot or PowerEventKind.HibernateResume or PowerEventKind.SleepResume => "nein",
                PowerEventKind.Unexpected => "ja (Absturz/Strom weg)",
                _ => "",
            };
            rows.Add(($"e:{e.Time.Ticks}:{(int)e.Kind}", new[] { Fmt.Date(e.Time), e.Label, clears, e.Detail ?? "" }));
        }
        if (rows.Count == 0)
            rows.Add(("none", new[] { "", boot.EventError is { } err ? "Systemprotokoll nicht lesbar" : "Wird gelesen …", "", boot.EventError ?? "" }));
        _eventList.List.Fill(rows, key => key.EndsWith(":" + (int)PowerEventKind.FullBoot) ? Color.FromArgb(220, 252, 231)
            : key.EndsWith(":" + (int)PowerEventKind.Unexpected) ? Color.FromArgb(254, 226, 226) : Color.White);
    }
}
