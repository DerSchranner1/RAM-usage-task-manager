using System.Drawing;
using System.Windows.Forms;
using RamWaechter.Core;

namespace RamWaechter.UI;

/// <summary>
/// Tab „Speicherseiten“: die eingebaute RAMMap-Funktion. Jede RAM-Seite nach Verwendung und Liste,
/// Standby nach Priorität, welche Dateien im RAM liegen und wie sich der Arbeitssatz jedes Prozesses aufteilt.
/// </summary>
internal sealed partial class MainForm
{
    private readonly TabPage _pagesTab = new("Speicherseiten");
    private readonly TextCard _pagesIntro = new("Was liegt wirklich im RAM? (eingebaute RAMMap-Funktion)");
    private readonly ListCard _matrixList = new("Jede RAM-Seite nach Verwendung", "wie RAMMap „Use Counts“ · nur als Administrator") { ListHeight = 330 };
    private readonly ListCard _priorityList = new("Standby-Cache nach Priorität", "wie RAMMap „Priority Summary“ · niedrige Priorität wird zuerst freigegeben") { ListHeight = 230 };
    private readonly ListCard _fileList = new("Dateien im RAM", "wie RAMMap „File Summary“ · Programme und Bibliotheken, die Prozesse gerade nutzen") { ListHeight = 330 };
    private readonly ListCard _procMemList = new("Arbeitssatz je Prozess", "wie RAMMap „Processes“ · was gehört dem Prozess allein, was teilt er") { ListHeight = 330 };

    private static readonly PageList[] MatrixLists = { PageList.Active, PageList.Standby, PageList.Modified, PageList.ModifiedNoWrite, PageList.Transition };

    private void BuildPages()
    {
        AddColumns(_matrixList.List, ("Verwendung", 260), ("Gesamt", 95), ("Aktiv", 95), ("Standby", 95), ("Geändert", 95), ("Geändert, nicht schreiben", 95),
            ("Übergang", 85), ("Bedeutung", 620));
        for (int i = 1; i <= 6; i++) _matrixList.List.Columns[i].TextAlign = HorizontalAlignment.Right;
        AddColumns(_priorityList.List, ("Priorität", 80), ("Größe", 100), ("Bedeutung", 700));
        _priorityList.List.Columns[1].TextAlign = HorizontalAlignment.Right;
        AddColumns(_fileList.List, ("Datei", 260), ("Im RAM", 95), ("Prozesse", 80), ("am meisten in", 200), ("Pfad", 700));
        foreach (int i in new[] { 1, 2 }) _fileList.List.Columns[i].TextAlign = HorizontalAlignment.Right;
        AddColumns(_procMemList.List, ("Prozess", 220), ("PID", 70), ("Im RAM gesamt", 110), ("Privat", 100), ("Dateien (geteilt)", 120),
            ("Geteilter Speicher", 125), ("Datei-Kopien", 100));
        for (int i = 1; i <= 6; i++) _procMemList.List.Columns[i].TextAlign = HorizontalAlignment.Right;

        var stack = new StackPanel { Dock = DockStyle.Fill };
        stack.Add(_pagesIntro);
        stack.Add(_matrixList);
        stack.Add(_priorityList);
        stack.Add(_fileList);
        stack.Add(_procMemList);
        _pagesTab.Controls.Add(stack);
        _pagesTab.BackColor = Theme.Page;
    }

    private void UpdatePages()
    {
        var ins = _insights;
        var intro = new List<string>
        {
            "Was früher nur das Microsoft-Werkzeug RAMMap zeigte, liest RamWächter hier selbst aus: Windows führt für jede 4-KB-Seite des RAMs Buch, wofür sie benutzt wird und auf welcher Liste sie liegt. " +
            "Aktiv = gerade in Benutzung · Standby = Cache, sofort freigebbar · Geändert = wartet aufs Schreiben auf die Platte · Übergang = wird gerade gelesen/geschrieben.",
        };
        if (ins.Pages is { } pg)
            intro.Add($"Letzte Zählung: {Fmt.Num(pg.TotalPages, "#,0")} Seiten in {Fmt.Num(pg.Duration.TotalMilliseconds, "0")} ms, jede Minute neu.");
        else if (!_isAdmin)
            intro.Add("Die Seiten-Zählung braucht Adminrechte (oben rechts „Als Administrator neu starten“). Die Listen „Dateien im RAM“ und „Arbeitssatz je Prozess“ funktionieren auch ohne, zeigen dann aber nur deine eigenen Prozesse.");
        if (ins.WorkingSets is { } ws)
            intro.Add($"Arbeitssätze: {ws.Scanned} von {ws.Total} Prozessen gelesen in {Fmt.Num(ws.Duration.TotalSeconds, "0.0")} s, alle 5 Minuten neu. " +
                      $"Dateien im RAM zusammen {Fmt.Bytes(ws.UniqueFileBytes)} (jede Seite nur einmal gezählt, auch wenn 50 Prozesse dieselbe DLL nutzen).");
        else if (ins.WorkingSetsError is { } err)
            intro.Add("Arbeitssätze nicht lesbar: " + err);
        else
            intro.Add("Arbeitssätze werden gelesen … (dauert beim ersten Mal bis zu einer Minute)");
        _pagesIntro.Set(intro);

        // Matrix
        var rows = new List<(string, string[])>();
        if (ins.Pages is { } p)
        {
            foreach (var use in Enum.GetValues<PageUse>().OrderByDescending(p.RowTotal))
            {
                ulong total = p.RowTotal(use);
                if (total == 0) continue;
                var cells = new List<string> { PageUsage.Label(use), Fmt.Bytes(total) };
                cells.AddRange(MatrixLists.Select(l => p.Matrix.Count > 0 ? Cell(p.Cell(use, l)) : l == PageList.Active ? Cell(p.Get(use)) : ""));
                cells.Add(PageUsage.Meaning(use));
                rows.Add(("u:" + use, cells.ToArray()));
            }
            rows.Add(("free", new[] { "Frei und genullt", Fmt.Bytes(p.Free), "", "", "", "", "", "Gar nicht benutzt. Wenig davon ist normal: Windows nutzt freien RAM als Cache." }));
        }
        else
            rows.Add(("none", new[] { _isAdmin ? "Wird gelesen …" : "Nur als Administrator", "", "", "", "", "", "", ins.PagesError ?? "" }));
        _matrixList.List.Fill(rows, key => key is "u:NonPagedPool" or "u:DriverLocked" && ins.Pages is { } pp &&
                                           pp.RowTotal(key == "u:NonPagedPool" ? PageUse.NonPagedPool : PageUse.DriverLocked) >= 2UL << 30
            ? Color.FromArgb(254, 226, 226) : Color.White);

        // Standby-Prioritäten
        var prio = new List<(string, string[])>();
        if (ins.Pages is { StandbyPriority.Count: 8 } sp)
        {
            for (int i = 7; i >= 0; i--)
                prio.Add(("p:" + i, new[] { i.ToString(Fmt.De), Fmt.Bytes(sp.StandbyPriority[i]), PageUsage.PriorityMeaning(i) }));
        }
        else
            prio.Add(("none", new[] { "", "", _isAdmin ? "Wird gelesen …" : "Nur als Administrator" }));
        _priorityList.List.Fill(prio);

        // Dateien
        var files = new List<(string, string[])>();
        if (ins.WorkingSets is { } w)
        {
            foreach (var f in w.Files.Take(150))
                files.Add(("f:" + f.Path, new[] { f.FileName, Fmt.Bytes(f.Bytes), f.Processes.ToString(Fmt.De), f.ExampleProcess, f.Path }));
            if (files.Count == 0) files.Add(("none", new[] { "Keine Dateien gefunden", "", "", "", "" }));
        }
        else
            files.Add(("none", new[] { ins.WorkingSetsError is null ? "Wird gelesen …" : "Nicht lesbar", "", "", "", ins.WorkingSetsError ?? "" }));
        _fileList.List.Fill(files);

        // Prozesse
        var procs = new List<(string, string[])>();
        if (ins.WorkingSets is { } w2)
        {
            foreach (var pr in w2.Processes.Take(150))
                procs.Add(("p:" + pr.Pid, new[]
                {
                    pr.Name, pr.Pid.ToString(Fmt.De), Fmt.Bytes(pr.Total), Fmt.Bytes(pr.Private), Fmt.Bytes(pr.SharedFile), Fmt.Bytes(pr.SharedAnon), Fmt.Bytes(pr.FileCopies),
                }));
        }
        else
            procs.Add(("none", new[] { "Wird gelesen …", "", "", "", "", "", "" }));
        _procMemList.List.Fill(procs);
    }

    private static string Cell(ulong bytes) => bytes == 0 ? "" : Fmt.Bytes(bytes);
}
