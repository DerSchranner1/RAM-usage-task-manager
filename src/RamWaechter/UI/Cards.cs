using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using RamWaechter.Core;

namespace RamWaechter.UI;

internal sealed record Tile(string Caption, string Value, string Sub, Level Level, string? Target);

/// <summary>Große Statuskacheln oben in der Übersicht: Bremst es? Zusage? Neustart? Kernel? Apps? Upgrade?</summary>
internal sealed class StatusTiles : CardControl
{
    private IReadOnlyList<Tile> _tiles = Array.Empty<Tile>();
    private readonly List<(Rectangle Rect, Tile Tile)> _hits = new();
    public event Action<string>? TileClicked;

    private int MinTile => D(190);
    private int Gap => D(10);

    public StatusTiles() => Cursor = Cursors.Hand;

    public void Set(IReadOnlyList<Tile> tiles)
    {
        _tiles = tiles;
        Relayout();
    }

    /// <summary>So viele Spalten wie passen, aber gleichmäßig verteilt (6 Kacheln: 6, 3 oder 2 je Zeile, nie 4 + 2).</summary>
    private int Cols(int width)
    {
        int n = Math.Max(1, _tiles.Count);
        int fit = Math.Clamp((width + Gap) / (MinTile + Gap), 1, n);
        int rows = (n + fit - 1) / fit;
        return (n + rows - 1) / rows;
    }

    private int TileWidth(int width) => (width - (Cols(width) - 1) * Gap) / Cols(width);

    private int TileHeight(int width)
    {
        int w = TileWidth(width) - 2 * D(14);
        int sub = _tiles.Count == 0 ? 0 : _tiles.Max(t => Measure(t.Sub, Theme.Small, w));
        return D(12) + D(18) + D(34) + Math.Min(sub, D(60)) + D(14);
    }

    public override int HeightFor(int width)
    {
        if (_tiles.Count == 0) return D(10);
        int rows = (_tiles.Count + Cols(width) - 1) / Cols(width);
        return rows * TileHeight(width) + (rows - 1) * Gap;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Page);
        _hits.Clear();
        if (_tiles.Count == 0) return;
        int cols = Cols(Width), tw = TileWidth(Width), th = TileHeight(Width);
        using var pen = new Pen(Theme.Border);
        for (int i = 0; i < _tiles.Count; i++)
        {
            var t = _tiles[i];
            int x = (i % cols) * (tw + Gap), y = (i / cols) * (th + Gap);
            var r = new Rectangle(x, y, tw - 1, th - 1);
            g.FillRectangle(Brushes.White, r);
            g.DrawRectangle(pen, r);
            using (var b = new SolidBrush(Theme.LevelColor(t.Level))) g.FillRectangle(b, x, y, tw, D(4));
            int ix = x + D(14), iw = tw - 2 * D(14), iy = y + D(12);
            TextRenderer.DrawText(g, t.Caption.ToUpperInvariant(), Theme.Small, new Rectangle(ix, iy, iw, D(18)), Theme.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            iy += D(18);
            TextRenderer.DrawText(g, t.Value, Theme.Big, new Rectangle(ix, iy, iw, D(34)), Theme.LevelColor(t.Level), TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            iy += D(34);
            TextRenderer.DrawText(g, t.Sub, Theme.Small, new Rectangle(ix, iy, iw, Math.Min(D(60), y + th - iy - D(6))), Theme.Text,
                TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            _hits.Add((r, t));
        }
    }

    protected override void PaintContent(Graphics g)
    {
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var hit = _hits.FirstOrDefault(h => h.Rect.Contains(e.Location)).Tile;
        if (hit?.Target is { } target) TileClicked?.Invoke(target);
    }
}

/// <summary>„Was tun?“ in drei Spalten: selbst machen, nur IT/Hersteller, ist normal.</summary>
internal sealed class ActionBoard : CardControl
{
    private ActionPlan _plan = ActionPlan.Empty;
    private readonly List<(Rectangle Rect, ActionItem Item)> _hits = new();
    public event Action<ActionItem>? ItemClicked;

    private static readonly (ActionOwner Owner, string Title, string Empty, Color Color, Color Tint)[] Columns =
    {
        (ActionOwner.Self, "Das kannst du tun", "Gerade nichts. Alles im grünen Bereich.", Color.FromArgb(37, 99, 235), Color.FromArgb(239, 246, 255)),
        (ActionOwner.Others, "Nur IT / Hersteller", "Nichts, was nur die IT lösen kann.", Color.FromArgb(194, 65, 12), Color.FromArgb(255, 247, 237)),
        (ActionOwner.Fine, "Ist normal – nichts tun", "", Color.FromArgb(21, 128, 61), Color.FromArgb(240, 253, 244)),
    };

    public ActionBoard()
    {
        Cursor = Cursors.Hand;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Text kopieren", null, (_, _) =>
        {
            try { Clipboard.SetText(ToText()); }
            catch (Exception) { }
        });
        ContextMenuStrip = menu;
    }

    public void Set(ActionPlan plan)
    {
        _plan = plan;
        Relayout();
    }

    private string ToText() => string.Join("\n\n", Columns.Select(c => c.Title + ":\n" +
        string.Join("\n", _plan.Of(c.Owner).Select(i => $"- {i.Title}: {i.Detail}" + (i.Effect.Length > 0 ? $" [{i.Effect}]" : "")))));

    public override int HeightFor(int width) => Render(null, width);

    protected override void PaintContent(Graphics g)
    {
        _hits.Clear();
        Render(g, Width);
    }

    private int Render(Graphics? g, int width)
    {
        int pad = Pad, w = width - 2 * pad, top = pad;
        if (g is not null)
        {
            TextRenderer.DrawText(g, "Was tun?", Theme.Bold, new Point(pad, top), Theme.Text, TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "Klick: Details · Rechtsklick: Text kopieren", Theme.Small, new Rectangle(pad, top + D(2), w, D(18)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        }
        top += D(28);

        bool wide = w >= D(880);
        int gap = D(12);
        int colW = wide ? (w - 2 * gap) / 3 : w;
        int maxBottom = top, y = top;
        for (int ci = 0; ci < Columns.Length; ci++)
        {
            var (owner, title, empty, color, tint) = Columns[ci];
            var items = _plan.Of(owner).ToList();
            if (!wide && items.Count == 0 && owner == ActionOwner.Others) continue;
            int x = wide ? pad + ci * (colW + gap) : pad;
            if (wide) y = top;
            int colTop = y;
            int inner = colW - 2 * D(12);

            // Kopf
            int headH = D(26);
            if (g is not null)
            {
                using var tb = new SolidBrush(tint);
                g.FillRectangle(tb, x, y, colW, headH);
                using var cb = new SolidBrush(color);
                g.FillRectangle(cb, x, y, D(4), headH);
                TextRenderer.DrawText(g, title + (items.Count > 0 && owner != ActionOwner.Fine ? $"  ({items.Count})" : ""), Theme.Bold,
                    new Rectangle(x + D(12), y, inner, headH), color, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            y += headH + D(8);

            if (items.Count == 0 && empty.Length > 0)
            {
                y += g is null ? Measure(empty, Theme.Small, inner) : Draw(g, empty, Theme.Small, Theme.Muted, x + D(12), y, inner);
                y += D(8);
            }
            foreach (var it in items)
            {
                int itemTop = y;
                int tx = x + D(28), tw2 = colW - D(28) - D(8);
                if (g is not null)
                {
                    var lc = owner == ActionOwner.Fine ? Theme.LevelColor(Level.Gut) : Theme.LevelColor(it.Level == Level.Gut ? Level.Hinweis : it.Level);
                    if (owner == ActionOwner.Fine)
                        TextRenderer.DrawText(g, "✓", Theme.Bold, new Point(x + D(10), y - D(1)), lc, TextFormatFlags.NoPrefix);
                    else
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using var db = new SolidBrush(lc);
                        g.FillEllipse(db, x + D(11), y + D(4), D(9), D(9));
                        g.SmoothingMode = SmoothingMode.None;
                    }
                }
                y += g is null ? Measure(it.Title, Theme.Bold, tw2) : Draw(g, it.Title, Theme.Bold, Theme.Text, tx, y, tw2);
                if (it.Detail.Length > 0)
                {
                    y += D(1);
                    y += g is null ? Measure(it.Detail, Theme.Small, tw2) : Draw(g, it.Detail, Theme.Small, Theme.Text, tx, y, tw2);
                }
                if (it.Effect.Length > 0)
                {
                    y += D(1);
                    string eff = "→ " + it.Effect;
                    y += g is null ? Measure(eff, Theme.Small, tw2) : Draw(g, eff, Theme.Small, Theme.Muted, tx, y, tw2);
                }
                y += D(9);
                if (g is not null) _hits.Add((new Rectangle(x, itemTop - D(3), colW, y - itemTop), it));
            }
            maxBottom = Math.Max(maxBottom, y);
            if (!wide) y += D(6);
            _ = colTop;
        }
        return (wide ? maxBottom : y) + pad - D(6);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        var hit = _hits.FirstOrDefault(h => h.Rect.Contains(e.Location)).Item;
        if (hit is not null) ItemClicked?.Invoke(hit);
    }
}

/// <summary>Steckbrief: alle Zahlen kompakt in Spalten (für Fotos und Rückfragen).</summary>
internal sealed class FactSheetView : CardControl
{
    private IReadOnlyList<FactSection> _sections = Array.Empty<FactSection>();
    private readonly string _title;
    private readonly string _hint;

    public FactSheetView(string title, string hint)
    {
        _title = title;
        _hint = hint;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Text kopieren", null, (_, _) =>
        {
            try { Clipboard.SetText(FactSheet.ToText(_sections)); }
            catch (Exception) { }
        });
        ContextMenuStrip = menu;
    }

    public void Set(IReadOnlyList<FactSection> sections)
    {
        _sections = sections;
        Relayout();
    }

    private int ColCount(int width) => Math.Clamp((width - 2 * Pad) / D(400), 1, 3);

    public override int HeightFor(int width) => Render(null, width);

    protected override void PaintContent(Graphics g) => Render(g, Width);

    private int Render(Graphics? g, int width)
    {
        int pad = Pad, w = width - 2 * pad;
        if (g is not null)
        {
            TextRenderer.DrawText(g, _title, Theme.Bold, new Point(pad, pad), Theme.Text, TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, _hint, Theme.Small, new Rectangle(pad, pad + D(2), w, D(18)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        }
        int top = pad + D(28);
        int cols = ColCount(width), gap = D(20);
        int colW = (w - (cols - 1) * gap) / cols;
        var heights = new int[cols];
        int labelW = (int)(colW * 0.42), valueW = colW - labelW - D(6);
        foreach (var sec in _sections)
        {
            int c = Array.IndexOf(heights, heights.Min());
            int x = pad + c * (colW + gap), y = top + heights[c];
            int y0 = y;
            if (g is not null)
            {
                TextRenderer.DrawText(g, sec.Title.ToUpperInvariant(), Theme.SmallBold, new Rectangle(x, y, colW, D(18)), Theme.Accent, TextFormatFlags.NoPrefix);
                using var pen = new Pen(Theme.Border);
                g.DrawLine(pen, x, y + D(18), x + colW, y + D(18));
            }
            y += D(22);
            foreach (var r in sec.Rows)
            {
                var font = r.Level >= Level.Hinweis ? Theme.SmallBold : Theme.Small;
                var color = r.Level >= Level.Hinweis ? Theme.LevelColor(r.Level) : Theme.Text;
                int hl = Measure(r.Label, Theme.Small, labelW), hv = Measure(r.Value, font, valueW);
                if (g is not null)
                {
                    Draw(g, r.Label, Theme.Small, Theme.Muted, x, y, labelW);
                    Draw(g, r.Value, font, color, x + labelW + D(6), y, valueW);
                }
                y += Math.Max(hl, hv) + D(3);
            }
            heights[c] += y - y0 + D(12);
        }
        return top + (heights.Length == 0 ? 0 : heights.Max()) + pad - D(12);
    }
}

internal sealed record TimeSeries(string Name, Color Color, IReadOnlyList<(DateTime Time, double Value)> Points);

/// <summary>Verlauf über Stunden bis Wochen mit Markierungen (z. B. echte Neustarts).</summary>
internal sealed class TimeChart : CardControl
{
    private readonly string _title;
    private readonly Func<double, string> _format;
    private IReadOnlyList<TimeSeries> _series = Array.Empty<TimeSeries>();
    private IReadOnlyList<(DateTime Time, string Label)> _markers = Array.Empty<(DateTime, string)>();
    private string _empty = "Noch keine Messungen gespeichert.";
    /// <summary>Werte sind Bytes: Achse in runden MB/GB statt runden Byte-Zahlen.</summary>
    public bool Bytes { get; init; }

    public TimeChart(string title, Func<double, string> format)
    {
        _title = title;
        _format = format;
    }

    public void Set(IReadOnlyList<TimeSeries> series, IReadOnlyList<(DateTime, string)> markers, string? empty = null)
    {
        _series = series;
        _markers = markers;
        if (empty is not null) _empty = empty;
        Invalidate();
    }

    public override int HeightFor(int width) => D(260);

    protected override void PaintContent(Graphics g)
    {
        TextRenderer.DrawText(g, _title, Theme.Bold, new Point(Pad, Pad), Theme.Text, TextFormatFlags.NoPrefix);
        int lx = Width - Pad;
        foreach (var s in _series.Reverse())
        {
            var size = TextRenderer.MeasureText(s.Name, Theme.Small, Size.Empty, TextFormatFlags.NoPrefix);
            lx -= size.Width;
            TextRenderer.DrawText(g, s.Name, Theme.Small, new Point(lx, Pad + D(2)), Theme.Muted, TextFormatFlags.NoPrefix);
            using var b = new SolidBrush(s.Color);
            g.FillRectangle(b, lx - D(16), Pad + D(8), D(12), D(3));
            lx -= D(28);
        }

        var plot = new Rectangle(Pad + D(60), Pad + D(32), Width - 2 * Pad - D(60), Height - 2 * Pad - D(52));
        if (plot.Width < 40 || plot.Height < 30) return;
        var all = _series.SelectMany(s => s.Points).ToList();
        if (all.Count < 1)
        {
            TextRenderer.DrawText(g, _empty, Theme.Base, plot, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }
        DateTime start = all.Min(p => p.Time), end = all.Max(p => p.Time);
        // Den Neustart direkt vor der ersten Messung mit zeigen (Beginn der Sitzung), ältere nicht.
        var before = _markers.Where(m => m.Time < start && m.Time >= start - TimeSpan.FromDays(2)).Select(m => m.Time).DefaultIfEmpty().Max();
        if (before != default) start = before;
        if (end - start < TimeSpan.FromMinutes(20)) start = end - TimeSpan.FromMinutes(20);
        double span = (end - start).TotalSeconds;
        double peak = Math.Max(1, all.Max(p => p.Value) * 1.15);
        double unit = Bytes ? (peak >= 1 << 30 ? 1 << 30 : 1 << 20) : 1;
        double max = NiceCeiling(peak / unit) * unit;

        using var grid = new Pen(Theme.Grid);
        for (int i = 0; i <= 4; i++)
        {
            int y = plot.Bottom - i * plot.Height / 4;
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            TextRenderer.DrawText(g, _format(max * i / 4), Theme.Small, new Rectangle(Pad, y - D(8), D(56), D(16)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        }
        float X(DateTime t) => plot.Left + (float)((t - start).TotalSeconds / span * plot.Width);
        float Y(double v) => plot.Bottom - (float)(Math.Min(max, Math.Max(0, v)) / max * plot.Height);

        string fmt = span > 3 * 86400 ? "dd.MM." : "dd.MM. HH:mm";
        for (int i = 0; i <= 4; i++)
        {
            var t = start + TimeSpan.FromSeconds(span * i / 4);
            var flags = i == 0 ? TextFormatFlags.Left : i == 4 ? TextFormatFlags.Right : TextFormatFlags.HorizontalCenter;
            int x = (int)X(t);
            var rect = i == 0 ? new Rectangle(x, plot.Bottom + D(4), D(100), D(16)) : i == 4 ? new Rectangle(x - D(100), plot.Bottom + D(4), D(100), D(16)) : new Rectangle(x - D(50), plot.Bottom + D(4), D(100), D(16));
            TextRenderer.DrawText(g, t.ToString(fmt, Fmt.De), Theme.Small, rect, Theme.Muted, flags | TextFormatFlags.NoPrefix);
        }

        using (var mp = new Pen(Color.FromArgb(220, 38, 38), D(1)) { DashStyle = DashStyle.Dash })
        {
            foreach (var (t, label) in _markers.Where(m => m.Time >= start && m.Time <= end + TimeSpan.FromHours(1)))
            {
                float x = X(t);
                g.DrawLine(mp, x, plot.Top, x, plot.Bottom);
                TextRenderer.DrawText(g, label, Theme.Small, new Point((int)x + D(3), plot.Top), Color.FromArgb(185, 28, 28), TextFormatFlags.NoPrefix);
            }
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (var s in _series)
        {
            var pts = s.Points.OrderBy(p => p.Time).ToList();
            using var pen = new Pen(s.Color, D(2));
            using var dot = new SolidBrush(s.Color);
            for (int i = 0; i < pts.Count; i++)
            {
                var p = new PointF(X(pts[i].Time), Y(pts[i].Value));
                if (pts.Count < 60) g.FillEllipse(dot, p.X - D(2), p.Y - D(2), D(4), D(4));
                if (i > 0 && pts[i].Time - pts[i - 1].Time <= TimeSpan.FromHours(3))
                    g.DrawLine(pen, X(pts[i - 1].Time), Y(pts[i - 1].Value), p.X, p.Y);
            }
        }
        g.SmoothingMode = SmoothingMode.None;
    }

    private static double NiceCeiling(double v)
    {
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 })
            if (m * mag >= v) return m * mag;
        return 10 * mag;
    }
}

/// <summary>Bewertung mit Streifen, Überschrift, Fakten und Schritten (Befehle in Monospace).</summary>
internal sealed class DetailCard : CardControl
{
    private readonly string _title;
    private Level _level;
    private string _headline = "Wird gelesen …";
    private IReadOnlyList<string> _facts = Array.Empty<string>();
    private IReadOnlyList<string> _actions = Array.Empty<string>();
    private static readonly Color CodeColor = Color.FromArgb(17, 94, 89);

    public DetailCard(string title)
    {
        _title = title;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Text kopieren", null, (_, _) =>
        {
            try { Clipboard.SetText(_headline + "\n" + string.Join("\n", _facts.Select(f => "- " + f)) + "\n" + string.Join("\n", _actions.Select(a => "→ " + a))); }
            catch (Exception) { }
        });
        ContextMenuStrip = menu;
    }

    public void Set(Level level, string headline, IReadOnlyList<string> facts, IReadOnlyList<string> actions)
    {
        _level = level;
        _headline = headline;
        _facts = facts;
        _actions = actions;
        Relayout();
    }

    public override int HeightFor(int width) => Render(null, width);

    protected override void PaintContent(Graphics g) => Render(g, Width);

    private int Render(Graphics? g, int width)
    {
        int x = Pad + D(8), w = width - 2 * Pad - D(8), y = Pad;
        int T(string text, Font f, Color c, int xx, int ww) => g is null ? Measure(text, f, ww) : Draw(g, text, f, c, xx, y, ww);
        if (g is not null)
            using (var stripe = new SolidBrush(Theme.LevelColor(_level))) g.FillRectangle(stripe, 0, 0, D(6), Height);
        y += T(_title.ToUpperInvariant(), Theme.Small, Theme.Muted, x, w) + D(4);
        y += T(_headline, Theme.Headline, Theme.LevelColor(_level), x, w) + D(10);
        foreach (var f in _facts) y += T("•  " + f, Theme.Base, Theme.Text, x, w) + D(5);
        foreach (var a in _actions)
        {
            var lines = a.Split('\n');
            y += D(4);
            y += T("→  " + lines[0], Theme.Base, Theme.Accent, x, w);
            foreach (var code in lines.Skip(1)) y += T(code, Theme.Mono, CodeColor, x + D(24), w - D(24));
        }
        return y + Pad;
    }
}

/// <summary>Karte mit Text und Knopf (z. B. Hintergrund-Protokoll ein/aus).</summary>
internal sealed class ButtonCard : Panel, IHeightForWidth
{
    private readonly Label _title = new() { AutoSize = false, Font = Theme.Bold, ForeColor = Theme.Text, UseMnemonic = false };
    private readonly Label _text = new() { AutoSize = false, Font = Theme.Base, ForeColor = Theme.Text, UseMnemonic = false };
    public Button Button { get; } = new() { AutoSize = false, FlatStyle = FlatStyle.System };

    public ButtonCard(string title)
    {
        BackColor = Theme.Card;
        _title.Text = title;
        Controls.Add(_title);
        Controls.Add(_text);
        Controls.Add(Button);
    }

    private int D(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    public void SetText(string text, string button)
    {
        if (_text.Text != text) _text.Text = text;
        if (Button.Text != button) Button.Text = button;
        PerformLayout();
        Parent?.PerformLayout();
    }

    private Size ButtonSize()
    {
        var t = TextRenderer.MeasureText(Button.Text.Length > 0 ? Button.Text : "Einschalten", Button.Font);
        return new Size(Math.Max(D(120), t.Width + D(32)), t.Height + D(14));
    }

    public int HeightFor(int width)
    {
        int bw = ButtonSize().Width + D(24);
        int tw = width - 2 * D(16) - bw;
        int th = TextRenderer.MeasureText(_text.Text, _text.Font, new Size(Math.Max(10, tw), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
        return D(14) + D(22) + th + D(16);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        var bs = ButtonSize();
        int bw = bs.Width;
        int tw = Width - 2 * D(16) - bw - D(16);
        _title.SetBounds(D(16), D(14), tw, D(22));
        int th = TextRenderer.MeasureText(_text.Text, _text.Font, new Size(Math.Max(10, tw), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
        _text.SetBounds(D(16), D(36), tw, th + D(4));
        Button.SetBounds(Width - D(16) - bw, D(14), bw, bs.Height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}
