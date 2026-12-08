using System.Drawing;
using System.Windows.Forms;
using RamWaechter.Core;

namespace RamWaechter.UI;

/// <summary>
/// Übersicht: oben die Antworten auf einen Blick (Kacheln), dann „Was tun?“ getrennt nach selbst / IT / normal,
/// dann woher die Auslastung kommt, wohin der RAM geht und der Steckbrief mit allen Zahlen.
/// </summary>
internal sealed partial class MainForm
{
    private readonly StatusTiles _tiles = new();
    private readonly ActionBoard _actions = new();
    private readonly RamBar _bar = new();
    private readonly CauseList _causeList = new() { ShowChecks = false, CompactNormal = true };
    private readonly TextCard _adminCard = new("Wofür als Administrator starten?");
    private readonly FactSheetView _factView = new("Steckbrief", "alle Zahlen auf einen Blick · Rechtsklick: Text kopieren");
    private LineChart _usageChart = null!;

    private void BuildOverview()
    {
        _usageChart = new LineChart("Verlauf der letzten 10 Minuten", v => Fmt.Num(v) + " %", 100,
            new ChartSeries("In Verwendung (% RAM)", Theme.SegmentColor(Segment.Programme), s => s.InUseFraction * 100),
            new ChartSeries("Zugesichert (% vom Limit)", Theme.SegmentColor(Segment.Geaendert), s => s.CommitFraction * 100),
            new ChartSeries("Standby (% RAM)", Color.FromArgb(22, 163, 74), s => s.Total == 0 ? 0 : (double)s.Standby / s.Total * 100));

        var stack = new StackPanel { Dock = DockStyle.Fill };
        stack.Add(_tiles);
        stack.Add(_actions);
        stack.Add(_causeList);
        stack.Add(_bar);
        stack.Add(_adminCard);
        stack.Add(_factView);
        stack.Add(_usageChart);
        _tiles.TileClicked += Navigate;
        _actions.ItemClicked += ShowAction;
        _causeList.CauseClicked += ShowCause;
        _adminCard.Visible = !_isAdmin;
        _overviewTab.Controls.Add(stack);
        _overviewTab.BackColor = Theme.Page;
    }

    private void UpdateOverview()
    {
        _tiles.Set(BuildTiles());
        _actions.Set(_plan);
        _bar.Set(_breakdown);
        _causeList.Set(_causes);
        if (!_isAdmin && _causes.AdminBenefits.Count > 0)
            _adminCard.Set(_causes.AdminBenefits.Take(_causes.AdminBenefits.Count - 1).Select(b => "•  " + b)
                .Append(_causes.AdminBenefits[^1] + " Neustart über den Knopf „Als Administrator neu starten“ oben rechts.").ToList());
        _factView.Set(BuildFacts());
        _usageChart.Set(_history.Samples);
    }

    private IReadOnlyList<Tile> BuildTiles()
    {
        var s = _sys!;
        var tiles = new List<Tile>();

        // 1. Bremst der RAM?
        var slow = RamAnalyzer.SlowLevel(s, _history);
        double input = _history.Average(RamAnalyzer.RecentWindow, x => x.PagesInputPerSec);
        tiles.Add(new Tile("Bremst der RAM?",
            slow switch { Level.Gut => "Nein", Level.Hinweis => "Noch nicht", Level.Warnung => "Ja", _ => "Ja, stark" },
            $"{Fmt.Bytes(s.Available)} verfügbar ({Fmt.Pct(s.AvailableFraction)}) · {Fmt.Num(double.IsNaN(input) ? 0 : input)} Seiten/s von der Platte nachgeladen" +
            (slow == Level.Gut && input >= 100 ? " (unkritisch: genug RAM frei, das ist normales Laden von Programmen)" : ""),
            slow, "paging"));

        // 2. Zusage
        var commit = RamAnalyzer.CommitLevel(s);
        tiles.Add(new Tile("Zusage (Commit)", Fmt.Pct(s.CommitFraction),
            $"{Fmt.Bytes(s.Committed)} von {Fmt.Bytes(s.CommitLimit)} zugesagt. " +
            (commit >= Level.Warnung ? "Am Limit stürzen Programme ab." : commit == Level.Hinweis ? "Noch Luft, aber eng." : "Genug Luft."),
            commit, "paging"));

        // 3. Letzter echter Neustart
        string bootSub = _boot.Sub.Length > 0 ? _boot.Sub : _boot.Headline;
        tiles.Add(new Tile("Letzter echter Neustart", _boot.Value, bootSub, _boot.Level, "boot"));

        // 4. Kernel & Treiber
        if (_causes.Causes.FirstOrDefault(c => c.Kind == CauseKind.Kernel) is { } k)
        {
            string sub = $"nicht auslagerbar {Fmt.Bytes(s.NonPagedPool)} (üblich bis 1,5 GB)";
            if (k.Vendor is { } v) sub += $" · größter Verbraucher: {v}";
            else if (_trend.Tags.FirstOrDefault(t => t.LeakLikely) is { } leak) sub += $" · Tag {leak.Tag} wächst";
            tiles.Add(new Tile("Kernel & Treiber", Fmt.Bytes(k.Bytes), sub, k.Level, "drivers"));
        }

        // 5. Größte App mit Einordnung
        var apps = _groups.Where(g => g.Key != AppCatalog.CompressionKey).OrderByDescending(g => g.TotalRam).ToList();
        if (apps.FirstOrDefault() is { } top)
        {
            var unusual = apps.Take(10).Where(g => g.Norm.Verdict == NormVerdict.FarAbove || g.LeakSuspect).ToList();
            Level lvl = unusual.Any(g => g.LeakSuspect) ? Level.Warnung : unusual.Count > 0 ? Level.Hinweis : Level.Gut;
            string sub = top.Norm.Verdict switch
            {
                NormVerdict.Normal => $"{top.Name}: normal (üblich bis {Fmt.Bytes(top.Norm.Range!.High)})",
                NormVerdict.Above => $"{top.Name}: etwas mehr als üblich (bis {Fmt.Bytes(top.Norm.Range!.High)})",
                NormVerdict.FarAbove => $"{top.Name}: deutlich mehr als üblich (bis {Fmt.Bytes(top.Norm.Range!.High)})",
                _ => top.Name,
            };
            if (unusual.Count > 0 && unusual[0] != top) sub += $" · auffällig: {string.Join(", ", unusual.Take(2).Select(g => g.Name))}";
            else if (unusual.Count == 0) sub += " · keine App auffällig";
            tiles.Add(new Tile("Größte App", Fmt.Bytes(top.TotalRam), sub, lvl, "apps"));
        }

        // 6. Aufrüsten?
        if (_upgrade is { } up)
        {
            var (val, lvl) = up.Need switch
            {
                UpgradeNeed.KeinBedarf => ("Nicht nötig", Level.Gut),
                UpgradeNeed.Optional => ("Optional", Level.Gut),
                UpgradeNeed.Empfohlen => ($"Ja, {up.TargetGb} GB", Level.Hinweis),
                _ => ($"Ja, {up.TargetGb} GB", Level.Warnung),
            };
            tiles.Add(new Tile("RAM aufrüsten?", val, up.Headline, lvl, "hardware"));
        }
        return tiles;
    }
}
