using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using RamWaechter.Core;

namespace RamWaechter.UI;

internal interface IHeightForWidth
{
    int HeightFor(int width);
}

/// <summary>
/// Stapelt Kinder untereinander in voller Breite und scrollt vertikal mit eigener Bildlaufleiste
/// (Mausrad, Ziehen, Bild auf/ab). Kein AutoScroll von WinForms: Das blendet die Leiste nur im
/// eingebauten Layout ein, und hier legt die Karten ein eigenes Layout an.
/// </summary>
internal sealed class StackPanel : Panel
{
    private readonly VScrollBar _bar = new() { Visible = false, TabStop = false };
    private bool _inLayout;
    private int _offset;
    public int Gap { get; set; } = 12;

    /// <summary>Gesamthöhe des Inhalts in Pixeln.</summary>
    public int ContentHeight { get; private set; }

    /// <summary>Wie weit nach unten gescrollt ist (0 = ganz oben).</summary>
    public int Offset => _offset;

    public int MaxOffset => Math.Max(0, ContentHeight - ClientSize.Height);

    public bool ScrollBarVisible => _bar.Visible;

    public StackPanel()
    {
        AutoScroll = false;
        BackColor = Theme.Page;
        DoubleBuffered = true;
        Controls.Add(_bar);
        _bar.ValueChanged += (_, _) =>
        {
            if (!_inLayout) ScrollTo(_bar.Value);
        };
    }

    private int D(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    public T Add<T>(T control) where T : Control
    {
        Controls.Add(control);
        PerformLayout();
        return control;
    }

    public void ScrollTo(int offset)
    {
        offset = Math.Clamp(offset, 0, MaxOffset);
        if (offset == _offset) return;
        _offset = offset;
        PerformLayout();
        Update();
    }

    public void ScrollBy(int delta) => ScrollTo(_offset + delta);

    /// <summary>Mausrad: wie in Windows eingestellt (Standard 3 Zeilen je Raste, hier ca. 60 Pixel).</summary>
    public void Wheel(int delta)
    {
        int lines = SystemInformation.MouseWheelScrollLines;
        int step = lines <= 0 ? Math.Max(D(40), ClientSize.Height - D(40)) : lines * D(20);
        ScrollBy(-delta * step / 120);
    }

    public void PageDown() => ScrollBy(Math.Max(D(40), ClientSize.Height - D(40)));
    public void PageUp() => ScrollBy(-Math.Max(D(40), ClientSize.Height - D(40)));

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        Wheel(e.Delta);
        if (e is HandledMouseEventArgs h) h.Handled = true;
        else base.OnMouseWheel(e);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_inLayout) return;
        _inLayout = true;
        try
        {
            int pad = D(16), gap = (int)Math.Round(Gap * DeviceDpi / 96.0);
            int viewH = ClientSize.Height;
            int barW = SystemInformation.VerticalScrollBarWidth;
            var kids = new List<Control>();
            foreach (Control c in Controls)
                if (c != _bar && c.Visible) kids.Add(c);

            int width = Math.Max(200, ClientSize.Width - 2 * pad);
            var heights = Heights(kids, width);
            int total = Total(heights, pad, gap);
            bool needBar = total > viewH && viewH > 0;
            if (needBar)
            {
                width = Math.Max(200, ClientSize.Width - barW - 2 * pad);
                heights = Heights(kids, width);
                total = Total(heights, pad, gap);
            }
            ContentHeight = total;
            _offset = Math.Clamp(_offset, 0, Math.Max(0, total - viewH));

            int y = pad - _offset;
            for (int i = 0; i < kids.Count; i++)
            {
                if (kids[i].Bounds != new Rectangle(pad, y, width, heights[i])) kids[i].SetBounds(pad, y, width, heights[i]);
                y += heights[i] + gap;
            }

            _bar.Visible = needBar;
            if (needBar)
            {
                _bar.SetBounds(ClientSize.Width - barW, 0, barW, viewH);
                _bar.Minimum = 0;
                _bar.LargeChange = Math.Max(1, viewH);
                _bar.SmallChange = D(40);
                _bar.Maximum = Math.Max(0, total - 1);
                if (_bar.Value != _offset) _bar.Value = Math.Min(_offset, _bar.Maximum);
            }
        }
        finally
        {
            _inLayout = false;
        }
    }

    private static List<int> Heights(List<Control> kids, int width) =>
        kids.Select(c => c is IHeightForWidth hw ? hw.HeightFor(width) : c.Height).ToList();

    private static int Total(List<int> heights, int pad, int gap) =>
        heights.Count == 0 ? 2 * pad : 2 * pad + heights.Sum() + (heights.Count - 1) * gap;

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        PerformLayout();
    }
}

/// <summary>Grundlage für selbst gezeichnete Karten mit Rahmen.</summary>
internal abstract class CardControl : Control, IHeightForWidth
{
    /// <summary>Rechnet 96-DPI-Pixel in Gerätepixel um (125 %, 150 % … Skalierung).</summary>
    protected int D(int px) => (int)Math.Round(px * DeviceDpi / 96.0);
    protected int Pad => D(16);

    protected CardControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        ForeColor = Theme.Text;
        Font = Theme.Base;
    }

    public abstract int HeightFor(int width);

    protected void Relayout()
    {
        Parent?.PerformLayout();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Page);
        using var bg = new SolidBrush(BackColor);
        using var pen = new Pen(Theme.Border);
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        g.FillRectangle(bg, r);
        g.DrawRectangle(pen, r);
        PaintContent(g);
    }

    protected abstract void PaintContent(Graphics g);

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Relayout();
    }

    protected static int Measure(string text, Font font, int width) =>
        string.IsNullOrEmpty(text) ? 0 : TextRenderer.MeasureText(text, font, new Size(Math.Max(10, width), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Height;

    protected static int Draw(Graphics g, string text, Font font, Color color, int x, int y, int width)
    {
        int h = Measure(text, font, width);
        TextRenderer.DrawText(g, text, font, new Rectangle(x, y, width, h + 2), color, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        return h;
    }
}

/// <summary>Bewertung mit farbigem Streifen: Überschrift, Kurzurteil und Begründungen.</summary>
internal sealed class VerdictView : CardControl
{
    private string _title = "";
    private Verdict _verdict = new(Level.Gut, "Wird gemessen …", Array.Empty<string>());
    private IReadOnlyList<string> _extra = Array.Empty<string>();

    public VerdictView(string title) => _title = title;

    public void Set(Verdict v, IReadOnlyList<string>? extra = null)
    {
        _verdict = v;
        _extra = extra ?? Array.Empty<string>();
        Relayout();
    }

    private IEnumerable<(string Text, Font Font, Color Color)> Lines()
    {
        foreach (var r in _verdict.Reasons) yield return ("•  " + r, Theme.Base, Theme.Text);
        foreach (var r in _extra) yield return (r, Theme.Base, Theme.Text);
    }

    public override int HeightFor(int width)
    {
        int w = width - 2 * Pad - D(8);
        int h = Pad + Measure(_title, Theme.Small, w) + D(4) + Measure(_verdict.Headline, Theme.Headline, w) + D(10);
        foreach (var (t, f, _) in Lines()) h += Measure(t, f, w) + D(6);
        return h + Pad - D(6);
    }

    protected override void PaintContent(Graphics g)
    {
        using (var stripe = new SolidBrush(Theme.LevelColor(_verdict.Level)))
            g.FillRectangle(stripe, 0, 0, D(6), Height);
        int x = Pad + D(8), w = Width - 2 * Pad - D(8), y = Pad;
        y += Draw(g, _title.ToUpperInvariant(), Theme.Small, Theme.Muted, x, y, w) + D(4);
        y += Draw(g, _verdict.Headline, Theme.Headline, Theme.LevelColor(_verdict.Level), x, y, w) + D(10);
        foreach (var (t, f, c) in Lines()) y += Draw(g, t, f, c, x, y, w) + D(6);
    }
}

/// <summary>Freier Text mit Überschrift (Erklärungen „Was ist normal?“).</summary>
internal sealed class TextCard : CardControl
{
    private readonly string _title;
    private IReadOnlyList<string> _paragraphs;

    public TextCard(string title, params string[] paragraphs)
    {
        _title = title;
        _paragraphs = paragraphs;
    }

    public void Set(IReadOnlyList<string> paragraphs)
    {
        _paragraphs = paragraphs;
        Relayout();
    }

    public override int HeightFor(int width)
    {
        int w = width - 2 * Pad;
        int h = Pad + Measure(_title, Theme.Bold, w) + D(8);
        foreach (var p in _paragraphs) h += Measure(p, Theme.Base, w) + D(8);
        return h + Pad - D(8);
    }

    protected override void PaintContent(Graphics g)
    {
        int w = Width - 2 * Pad, y = Pad;
        y += Draw(g, _title, Theme.Bold, Theme.Text, Pad, y, w) + D(8);
        foreach (var p in _paragraphs) y += Draw(g, p, Theme.Base, Theme.Text, Pad, y, w) + D(8);
    }
}

/// <summary>Kennzahlen in Spalten: kleine Beschriftung, darunter der Wert.</summary>
internal sealed class MetricsGrid : CardControl
{
    private readonly string _title;
    private IReadOnlyList<(string Label, string Value, string? Tip)> _items = Array.Empty<(string, string, string?)>();
    private readonly ToolTip _tip = new() { AutoPopDelay = 20000, InitialDelay = 300 };
    private readonly List<(Rectangle Rect, string Tip)> _hits = new();
    private string? _shownTip;
    private int ColWidth => D(230);
    private int RowHeight => D(46);

    public MetricsGrid(string title) => _title = title;

    public void Set(IReadOnlyList<(string Label, string Value, string? Tip)> items)
    {
        bool sameShape = items.Count == _items.Count;
        _items = items;
        if (sameShape) Invalidate(); else Relayout();
    }

    private int Columns(int width) => Math.Max(1, (width - 2 * Pad) / ColWidth);

    public override int HeightFor(int width)
    {
        int rows = (_items.Count + Columns(width) - 1) / Columns(width);
        return Pad + D(22) + rows * RowHeight + Pad - D(8);
    }

    protected override void PaintContent(Graphics g)
    {
        _hits.Clear();
        TextRenderer.DrawText(g, _title, Theme.Bold, new Point(Pad, Pad), Theme.Text, TextFormatFlags.NoPrefix);
        int cols = Columns(Width);
        int colW = (Width - 2 * Pad) / cols;
        for (int i = 0; i < _items.Count; i++)
        {
            var (label, value, tip) = _items[i];
            int x = Pad + (i % cols) * colW, y = Pad + D(22) + (i / cols) * RowHeight;
            var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(g, label + (tip is null ? "" : "  ⓘ"), Theme.Small, new Rectangle(x, y, colW - D(8), D(18)), Theme.Muted, flags);
            TextRenderer.DrawText(g, value, Theme.Value, new Rectangle(x, y + D(17), colW - D(8), D(24)), Theme.Text, flags);
            if (tip is not null) _hits.Add((new Rectangle(x, y, colW - D(8), RowHeight - D(4)), tip));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = _hits.FirstOrDefault(h => h.Rect.Contains(e.Location)).Tip;
        if (hit == _shownTip) return;
        _shownTip = hit;
        if (hit is null) _tip.Hide(this); else _tip.Show(hit, this, e.X + 12, e.Y + 18, 20000);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _shownTip = null;
        _tip.Hide(this);
    }
}

/// <summary>Gestapelter Balken „Wohin geht der RAM?“ mit Legende und Erklärungen als Tooltip.</summary>
internal sealed class RamBar : CardControl
{
    private IReadOnlyList<BreakdownItem> _items = Array.Empty<BreakdownItem>();
    private ulong _total;
    private readonly ToolTip _tip = new() { AutoPopDelay = 30000, InitialDelay = 200 };
    private readonly List<(Rectangle Rect, BreakdownItem Item)> _hits = new();
    private BreakdownItem? _shown;
    private int BarHeight => D(30);
    private int LegendCol => D(250);
    private int LegendRow => D(24);

    public void Set(IReadOnlyList<BreakdownItem> items)
    {
        bool reshape = items.Count(i => i.Bytes > 0) != _items.Count(i => i.Bytes > 0);
        _items = items;
        _total = (ulong)items.Sum(i => (decimal)i.Bytes);
        if (reshape) Relayout(); else Invalidate();
    }

    private IEnumerable<BreakdownItem> NonEmpty => _items.Where(i => i.Bytes > 0);

    private int Cols(int width) => Math.Max(1, (width - 2 * Pad) / LegendCol);

    public override int HeightFor(int width)
    {
        int n = NonEmpty.Count();
        int rows = (n + Cols(width) - 1) / Cols(width);
        return Pad + D(40) + BarHeight + D(14) + rows * LegendRow + Pad;
    }

    protected override void PaintContent(Graphics g)
    {
        _hits.Clear();
        int w = Width - 2 * Pad;
        TextRenderer.DrawText(g, "Wohin geht der RAM?", Theme.Bold, new Point(Pad, Pad), Theme.Text, TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, "Maus über einen Bereich: Erklärung", Theme.Small, new Rectangle(Pad, Pad, w, D(18)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        if (_total == 0) return;

        int barY = Pad + D(40);
        double x = Pad;
        ulong inUse = 0;
        foreach (var it in NonEmpty) if (!it.IsAvailable && it.Segment != Segment.Hardware) inUse += it.Bytes;

        // Markierung „In Verwendung | Verfügbar“
        double inUseWidth = (double)inUse / _total * w;
        TextRenderer.DrawText(g, $"In Verwendung {Fmt.Bytes(inUse)}", Theme.Small, new Point(Pad, barY - D(18)), Theme.Text, TextFormatFlags.NoPrefix);
        string availLabel = $"Verfügbar {Fmt.Bytes(NonEmpty.Where(i => i.IsAvailable).Aggregate(0UL, (s, i) => s + i.Bytes))}";
        var availSize = TextRenderer.MeasureText(availLabel, Theme.Small, Size.Empty, TextFormatFlags.NoPrefix);
        int availX = Math.Min(Pad + (int)inUseWidth + D(6), Width - Pad - availSize.Width);
        TextRenderer.DrawText(g, availLabel, Theme.Small, new Point(availX, barY - D(18)), Theme.Text, TextFormatFlags.NoPrefix);

        g.SmoothingMode = SmoothingMode.None;
        foreach (var it in NonEmpty)
        {
            double segW = (double)it.Bytes / _total * w;
            var rect = new Rectangle((int)Math.Round(x), barY, Math.Max(1, (int)Math.Round(x + segW) - (int)Math.Round(x)), BarHeight);
            using (var b = new SolidBrush(Theme.SegmentColor(it.Segment))) g.FillRectangle(b, rect);
            if (it.Segment == Segment.Hardware)
                using (var hb = new HatchBrush(HatchStyle.BackwardDiagonal, Color.FromArgb(150, 150, 160), Color.Transparent)) g.FillRectangle(hb, rect);
            _hits.Add((rect, it));
            x += segW;
        }
        using (var pen = new Pen(Theme.Text, D(2))) g.DrawLine(pen, Pad + (int)inUseWidth, barY - D(4), Pad + (int)inUseWidth, barY + BarHeight + D(4));

        int cols = Cols(Width), colW = w / cols, i = 0;
        int ly = barY + BarHeight + D(14);
        foreach (var it in NonEmpty)
        {
            int lx = Pad + (i % cols) * colW, yy = ly + (i / cols) * LegendRow;
            using (var b = new SolidBrush(Theme.SegmentColor(it.Segment))) g.FillRectangle(b, lx, yy + D(3), D(12), D(12));
            string label = $"{it.Label}";
            string value = $"{Fmt.Bytes(it.Bytes)}  ({Fmt.Pct((double)it.Bytes / _total)})";
            TextRenderer.DrawText(g, label, Theme.Base, new Rectangle(lx + D(18), yy, colW - D(120), D(20)), Theme.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, value, Theme.Small, new Rectangle(lx + D(18), yy + D(1), colW - D(26), D(20)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            _hits.Add((new Rectangle(lx, yy, colW - D(8), LegendRow), it));
            i++;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = _hits.FirstOrDefault(h => h.Rect.Contains(e.Location)).Item;
        if (hit == _shown) return;
        _shown = hit;
        if (hit is null) _tip.Hide(this);
        else _tip.Show($"{hit.Label}: {Fmt.Bytes(hit.Bytes)}\n{Wrap(hit.Explanation, 70)}", this, e.X + 12, e.Y + 18, 30000);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _shown = null;
        _tip.Hide(this);
    }

    internal static string Wrap(string text, int max)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split(' '))
        {
            if (line.Length + word.Length + 1 > max && line.Length > 0)
            {
                lines.Add(line);
                line = word;
            }
            else line = line.Length == 0 ? word : line + " " + word;
        }
        if (line.Length > 0) lines.Add(line);
        return string.Join("\n", lines);
    }
}

internal sealed record ChartSeries(string Name, Color Color, Func<SystemSample, double> Value);

/// <summary>Liniendiagramm über den Verlauf der letzten Minuten.</summary>
internal sealed class LineChart : CardControl
{
    private readonly string _title;
    private readonly IReadOnlyList<ChartSeries> _series;
    private readonly Func<double, string> _format;
    private readonly double? _fixedMax;
    private IReadOnlyList<SystemSample> _samples = Array.Empty<SystemSample>();
    public TimeSpan Span { get; set; } = TimeSpan.FromMinutes(10);

    public LineChart(string title, Func<double, string> format, double? fixedMax, params ChartSeries[] series)
    {
        _title = title;
        _format = format;
        _fixedMax = fixedMax;
        _series = series;
    }

    public void Set(IReadOnlyList<SystemSample> samples)
    {
        _samples = samples;
        Invalidate();
    }

    public override int HeightFor(int width) => D(210);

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

        var plot = new Rectangle(Pad + D(56), Pad + D(30), Width - 2 * Pad - D(56), Height - 2 * Pad - D(48));
        if (plot.Width < 20 || plot.Height < 20) return;

        DateTime end = _samples.Count > 0 ? _samples[^1].Time : DateTime.Now;
        DateTime start = end - Span;
        var pts = _samples.Where(s => s.Time >= start).ToList();

        double max = _fixedMax ?? Math.Max(1, _series.SelectMany(s => pts.Select(p => Safe(s.Value(p)))).DefaultIfEmpty(1).Max() * 1.15);
        max = NiceCeiling(max);

        using var gridPen = new Pen(Theme.Grid);
        for (int i = 0; i <= 4; i++)
        {
            int y = plot.Bottom - i * plot.Height / 4;
            g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
            TextRenderer.DrawText(g, _format(max * i / 4), Theme.Small, new Rectangle(Pad, y - D(8), D(52), D(16)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        }
        TextRenderer.DrawText(g, $"−{(int)Span.TotalMinutes} min", Theme.Small, new Point(plot.Left, plot.Bottom + D(4)), Theme.Muted, TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, "jetzt", Theme.Small, new Rectangle(plot.Left, plot.Bottom + D(4), plot.Width, D(16)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPrefix);

        if (pts.Count < 2) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (var s in _series)
        {
            var poly = pts.Select(p => new PointF(
                plot.Left + (float)((p.Time - start).TotalSeconds / Span.TotalSeconds * plot.Width),
                plot.Bottom - (float)(Math.Min(max, Safe(s.Value(p))) / max * plot.Height))).ToArray();
            using var pen = new Pen(s.Color, D(2));
            g.DrawLines(pen, poly);
        }
    }

    private static double Safe(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : Math.Max(0, v);

    private static double NiceCeiling(double v)
    {
        if (v <= 0) return 1;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 })
            if (m * mag >= v) return m * mag;
        return 10 * mag;
    }
}

/// <summary>
/// „Woher kommt die Auslastung?“: Kurzurteil, was zuerst zu prüfen ist, und jede Ursache mit
/// Bewertung, Messwerten und konkreten Schritten.
/// </summary>
internal sealed class CauseList : CardControl
{
    private CauseReport _report = CauseReport.Empty;
    private readonly List<(Rectangle Rect, Cause Cause)> _hits = new();
    public event Action<Cause>? CauseClicked;

    private static readonly Color CodeColor = Color.FromArgb(17, 94, 89);
    private static readonly Color NormalBar = Color.FromArgb(147, 197, 253);
    private static readonly Color ConsequenceBar = Color.FromArgb(203, 213, 225);

    public CauseList()
    {
        Cursor = Cursors.Hand;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Text kopieren", null, (_, _) =>
        {
            try { Clipboard.SetText(_report.ToText()); }
            catch (Exception) { }
        });
        ContextMenuStrip = menu;
    }

    public CauseReport Report => _report;

    /// <summary>„Zuerst prüfen“-Liste zeigen (in der Übersicht übernimmt das die Karte „Was tun?“).</summary>
    public bool ShowChecks { get; set; } = true;

    /// <summary>Unauffällige Ursachen nur als eine Zeile zeigen.</summary>
    public bool CompactNormal { get; set; }

    public void Set(CauseReport report)
    {
        _report = report;
        Relayout();
    }

    public override int HeightFor(int width) => Render(null, width);

    protected override void PaintContent(Graphics g)
    {
        _hits.Clear();
        Render(g, Width);
    }

    /// <summary>Misst (g == null) oder zeichnet. Beides nutzt dieselbe Rechnung, damit die Höhe stimmt.</summary>
    private int Render(Graphics? g, int width)
    {
        int pad = Pad, w = width - 2 * pad, y = pad;

        int T(string text, Font font, Color color, int x, int tw)
        {
            int h = g is null ? Measure(text, font, tw) : Draw(g, text, font, color, x, y, tw);
            y += h;
            return h;
        }

        if (g is not null)
            TextRenderer.DrawText(g, "Klick: Details · Rechtsklick: Text kopieren", Theme.Small, new Rectangle(pad, y + D(2), w, D(18)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        T("Woher kommt die Auslastung?", Theme.Bold, Theme.Text, pad, w - D(260));
        y += D(6);
        T(_report.Headline, Theme.Value, Theme.LevelColor(_report.Level), pad, w);
        y += D(8);

        if (ShowChecks && _report.Checks.Count > 0)
        {
            T("Zuerst prüfen:", Theme.Bold, Theme.Text, pad, w);
            y += D(2);
            for (int i = 0; i < _report.Checks.Count; i++)
            {
                T($"{i + 1}.  {_report.Checks[i]}", Theme.Base, Theme.Text, pad + D(8), w - D(8));
                y += D(2);
            }
            y += D(8);
        }

        ulong max = Math.Max(1, _report.Causes.Count == 0 ? 1 : _report.Causes.Max(c => c.Bytes));
        bool consequenceHeader = false;
        foreach (var c in _report.Causes)
        {
            if (c.IsConsequence && !consequenceHeader)
            {
                consequenceHeader = true;
                y += D(4);
                T("Folgen, keine eigenen Ursachen", Theme.Small, Theme.Muted, pad, w);
                y += D(4);
            }

            int top = y;
            bool flagged = c.Level >= Level.Hinweis;
            Color levelColor = Theme.LevelColor(c.Level);
            int stripe = D(4), x = pad + stripe + D(10), iw = w - stripe - D(20), valueW = D(100);

            if (CompactNormal && !flagged)
            {
                // Eine Zeile: Titel · Bewertung · Größe, darunter der Balken.
                y += D(6);
                string tag = "✓ " + c.Tag;
                int tagW = Math.Min(iw / 2, TextRenderer.MeasureText(tag, Theme.Small, Size.Empty, TextFormatFlags.NoPrefix).Width + D(8));
                if (g is not null)
                {
                    var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                    TextRenderer.DrawText(g, c.Title, Theme.Base, new Rectangle(x, y, iw - valueW - tagW - D(8), D(20)), Theme.Text, flags);
                    TextRenderer.DrawText(g, tag, Theme.Small, new Rectangle(x + iw - valueW - tagW, y + D(2), tagW, D(18)),
                        c.IsConsequence ? Theme.Muted : Theme.LevelColor(Level.Gut), flags | TextFormatFlags.Right);
                    TextRenderer.DrawText(g, Fmt.Bytes(c.Bytes), Theme.Bold, new Rectangle(x + iw - valueW, y, valueW, D(20)), Theme.Text, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
                    using var bg = new SolidBrush(Theme.Grid);
                    using var fg = new SolidBrush(c.IsConsequence ? ConsequenceBar : NormalBar);
                    g.FillRectangle(bg, x, y + D(22), iw, D(4));
                    g.FillRectangle(fg, x, y + D(22), Math.Max(2, (int)((double)c.Bytes / max * iw)), D(4));
                }
                y += D(32);
                var crect = new Rectangle(pad, top, w, y - top);
                if (g is not null)
                {
                    using (var sb = new SolidBrush(c.IsConsequence ? ConsequenceBar : NormalBar))
                        g.FillRectangle(sb, crect.X, crect.Y, stripe, crect.Height);
                    using var pen = new Pen(Theme.Border);
                    g.DrawLine(pen, crect.X, crect.Bottom, crect.Right, crect.Bottom);
                    _hits.Add((crect, c));
                }
                y += D(2);
                continue;
            }
            y += D(8);

            // Titel und Größe
            int titleTop = y;
            int th = g is null ? Measure(c.Title, Theme.Bold, iw - valueW) : Draw(g, c.Title, Theme.Bold, Theme.Text, x, y, iw - valueW);
            if (g is not null)
                TextRenderer.DrawText(g, Fmt.Bytes(c.Bytes), Theme.Bold, new Rectangle(x + iw - valueW, titleTop, valueW, D(20)), Theme.Text, TextFormatFlags.Right | TextFormatFlags.NoPrefix);
            y += th + D(4);

            // Balken
            if (g is not null)
            {
                using var bg = new SolidBrush(Theme.Grid);
                using var fg = new SolidBrush(c.IsConsequence ? ConsequenceBar : flagged ? levelColor : NormalBar);
                g.FillRectangle(bg, x, y, iw, D(6));
                g.FillRectangle(fg, x, y, Math.Max(2, (int)((double)c.Bytes / max * iw)), D(6));
            }
            y += D(10);

            T(c.Tag, Theme.Bold, flagged ? levelColor : c.IsConsequence ? Theme.Muted : Theme.LevelColor(Level.Gut), x, iw);
            if (c.Norm?.Range is { } range)
            {
                y += D(4);
                y += NormBar(g, range, c.Bytes, x, y, Math.Min(iw, D(520)));
            }
            if (c.What is { Length: > 0 } what)
            {
                y += D(2);
                T(what, Theme.Small, Theme.Muted, x, iw);
            }
            foreach (var f in c.Facts)
            {
                y += D(3);
                T("•  " + f, Theme.Base, Theme.Text, x, iw);
            }
            foreach (var a in c.Actions)
            {
                var lines = a.Split('\n');
                y += D(4);
                T("→  " + lines[0], Theme.Base, Theme.Accent, x, iw);
                foreach (var code in lines.Skip(1))
                    T(code, Theme.Mono, CodeColor, x + D(24), iw - D(24));
            }
            y += D(8);

            var rect = new Rectangle(pad, top, w, y - top);
            if (g is not null)
            {
                using (var s = new SolidBrush(flagged ? levelColor : c.IsConsequence ? ConsequenceBar : NormalBar))
                    g.FillRectangle(s, rect.X, rect.Y, stripe, rect.Height);
                using var pen = new Pen(Theme.Border);
                g.DrawLine(pen, rect.X, rect.Bottom, rect.Right, rect.Bottom);
                _hits.Add((rect, c));
            }
            y += D(2);
        }

        if (_report.CommitLines.Count > 0)
        {
            y += D(10);
            foreach (var l in _report.CommitLines)
            {
                T(l, Theme.Small, Theme.Muted, pad, w);
                y += D(4);
            }
        }
        return y + pad;
    }

    /// <summary>
    /// Kleiner Balken „Ist das normal?“: grüner Bereich = üblich, Strich = jetzt. Liefert die Höhe.
    /// </summary>
    private int NormBar(Graphics? g, NormRange range, ulong now, int x, int y, int width)
    {
        int h = D(34);
        if (g is null) return h;
        double scale = Math.Max(now, range.High) * 1.25;
        if (scale <= 0) return h;
        int X(double v) => x + (int)Math.Round(Math.Min(1, v / scale) * width);
        int barY = y + D(16);
        using (var track = new SolidBrush(Theme.Grid)) g.FillRectangle(track, x, barY, width, D(8));
        using (var ok = new SolidBrush(Color.FromArgb(187, 247, 208))) g.FillRectangle(ok, X(range.Low), barY, Math.Max(2, X(range.High) - X(range.Low)), D(8));
        var color = now <= range.High ? Theme.LevelColor(Level.Gut) : now <= range.High * 1.5 ? Theme.LevelColor(Level.Hinweis) : Theme.LevelColor(Level.Warnung);
        int nx = X(now);
        using (var marker = new SolidBrush(color)) g.FillRectangle(marker, nx - D(2), barY - D(4), D(4), D(16));
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(g, $"üblich {Fmt.Bytes(range.Low)}–{Fmt.Bytes(range.High)}", Theme.Small, new Point(X(range.Low), y), Theme.Muted, flags);
        string label = "jetzt " + Fmt.Bytes(now);
        int lw = TextRenderer.MeasureText(label, Theme.SmallBold, Size.Empty, flags).Width;
        int lx = Math.Clamp(nx - lw / 2, x, x + width - lw);
        int usualRight = X(range.Low) + TextRenderer.MeasureText($"üblich {Fmt.Bytes(range.Low)}–{Fmt.Bytes(range.High)}", Theme.Small, Size.Empty, flags).Width;
        if (lx < usualRight + D(8)) lx = Math.Max(lx, usualRight + D(8));
        if (lx + lw <= x + width + D(120))
            TextRenderer.DrawText(g, label, Theme.SmallBold, new Point(lx, y), color, flags);
        return h;
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        var hit = _hits.FirstOrDefault(h => h.Rect.Contains(e.Location)).Cause;
        if (hit is not null) CauseClicked?.Invoke(hit);
    }
}

internal static class ListViewExt
{
    /// <summary>
    /// Aktualisiert Zeilen an Ort und Stelle (kein Springen der Auswahl oder Scrollposition).
    /// Ist die Liste per Spaltenklick sortiert, bleibt diese Sortierung erhalten.
    /// </summary>
    public static void Fill(this ListView lv, IReadOnlyList<(string Key, string[] Cells)> rows, Func<string, Color>? back = null)
    {
        bool sorted = lv.ListViewItemSorter is not null;
        lv.BeginUpdate();
        try
        {
            var keys = new HashSet<string>(rows.Select(r => r.Key));
            for (int i = lv.Items.Count - 1; i >= 0; i--)
                if (!keys.Contains(lv.Items[i].Name)) lv.Items.RemoveAt(i);
            for (int idx = 0; idx < rows.Count; idx++)
            {
                var (key, cells) = rows[idx];
                var item = lv.Items[key];
                if (item is null)
                {
                    item = new ListViewItem(cells) { Name = key };
                    if (sorted) lv.Items.Add(item);
                    else lv.Items.Insert(Math.Min(idx, lv.Items.Count), item);
                }
                else
                {
                    for (int c = 0; c < cells.Length && c < item.SubItems.Count; c++)
                        if (item.SubItems[c].Text != cells[c]) item.SubItems[c].Text = cells[c];
                    if (!sorted && item.Index != idx)
                    {
                        bool selected = item.Selected;
                        lv.Items.Remove(item);
                        lv.Items.Insert(Math.Min(idx, lv.Items.Count), item);
                        item.Selected = selected;
                    }
                }
                if (back is not null)
                {
                    var color = back(key);
                    if (item.BackColor != color) item.BackColor = color;
                }
            }
            if (sorted) lv.Sort();
        }
        finally
        {
            lv.EndUpdate();
        }
    }
}

/// <summary>
/// Vergleicht Zellen so, wie man es erwartet: „1,2 GB“ &gt; „900 MB“, Zahlen numerisch, Datumsangaben zeitlich,
/// leere Zellen immer unten.
/// </summary>
internal sealed class SmartComparer : System.Collections.IComparer
{
    private readonly int _col;
    private readonly bool _desc;

    public SmartComparer(int col, bool desc)
    {
        _col = col;
        _desc = desc;
    }

    public int Compare(object? x, object? y)
    {
        string a = Cell(x), b = Cell(y);
        bool ea = a.Length == 0, eb = b.Length == 0;
        if (ea || eb) return ea == eb ? 0 : ea ? 1 : -1;
        int c;
        var ka = Key(a);
        var kb = Key(b);
        if (ka is double da && kb is double db) c = da.CompareTo(db);
        else c = string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
        return _desc ? -c : c;
    }

    private string Cell(object? o) => o is ListViewItem i && _col < i.SubItems.Count ? i.SubItems[_col].Text.Trim() : "";

    private static readonly System.Text.RegularExpressions.Regex Number =
        new(@"^(?<sign>[+\-−])?(?<num>\d[\d.]*(?:,\d+)?)\s*(?<unit>B|KB|MB|GB|TB|%)?", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Zahl (Bytes in Bytes umgerechnet) oder Zeitpunkt in Ticks; sonst null.</summary>
    public static double? Key(string text)
    {
        if (DateTime.TryParseExact(text.Length >= 16 ? text[..16] : text, new[] { "dd.MM.yyyy HH:mm", "dd.MM.yyyy" }, Fmt.De, System.Globalization.DateTimeStyles.None, out var t))
            return t.Ticks;
        var m = Number.Match(text);
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups["num"].Value, System.Globalization.NumberStyles.Number, Fmt.De, out double v)) return null;
        v *= m.Groups["unit"].Value switch { "KB" => 1024, "MB" => 1024 * 1024, "GB" => 1024.0 * 1024 * 1024, "TB" => 1024.0 * 1024 * 1024 * 1024, _ => 1 };
        if (m.Groups["sign"].Value is "-" or "−") v = -v;
        return v;
    }
}

/// <summary>ListView ohne Flackern bei häufigen Aktualisierungen.</summary>
internal sealed class SmoothListView : ListView
{
    public SmoothListView()
    {
        DoubleBuffered = true;
        View = View.Details;
        FullRowSelect = true;
        HideSelection = false;
        MultiSelect = false;
        ShowItemToolTips = true;
        Font = Theme.Base;
        BorderStyle = BorderStyle.FixedSingle;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int FixedHeight { get; set; } = 260;

    /// <summary>
    /// Kann die Liste nicht weiter scrollen (alles sichtbar, oder schon ganz oben/unten), scrollt das Mausrad die Seite.
    /// Sonst bliebe man über einer Liste hängen.
    /// </summary>
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (!CanScroll(e.Delta > 0) && FindStack() is { } stack)
        {
            stack.Wheel(e.Delta);
            if (e is HandledMouseEventArgs h)
            {
                h.Handled = true;
                return;
            }
        }
        base.OnMouseWheel(e);
    }

    private bool CanScroll(bool up)
    {
        if (Items.Count == 0) return false;
        try
        {
            if (up) return TopItem is { Index: > 0 };
            return Items[Items.Count - 1].Bounds.Bottom > ClientSize.Height;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private StackPanel? FindStack()
    {
        for (var p = Parent; p is not null; p = p.Parent)
            if (p is StackPanel sp) return sp;
        return null;
    }

    private int _sortColumn = -1;
    private bool _sortDesc;

    /// <summary>Spaltenklick sortiert (erneuter Klick dreht die Richtung um), Pfeil in der Überschrift.</summary>
    public void EnableSorting()
    {
        ColumnClick += (_, e) =>
        {
            if (_sortColumn == e.Column) _sortDesc = !_sortDesc;
            else
            {
                _sortColumn = e.Column;
                // Zahlenspalten zuerst absteigend (größte oben), Text aufsteigend.
                _sortDesc = Items.Cast<ListViewItem>().Take(20).Any(i => e.Column < i.SubItems.Count && SmartComparer.Key(i.SubItems[e.Column].Text.Trim()) is not null);
            }
            foreach (ColumnHeader c in Columns)
            {
                c.Tag ??= c.Text;
                c.Text = (string)c.Tag + (c.Index == _sortColumn ? (_sortDesc ? "  ▼" : "  ▲") : "");
            }
            ListViewItemSorter = new SmartComparer(_sortColumn, _sortDesc);
            Sort();
        };
    }
}

/// <summary>Hält eine ListView fester Höhe innerhalb des StackPanels.</summary>
internal sealed class ListCard : Panel, IHeightForWidth
{
    private readonly Label _title;
    public SmoothListView List { get; } = new() { Dock = DockStyle.Fill };
    /// <summary>Höhe der Liste in 96-DPI-Pixeln.</summary>
    public int ListHeight { get; set; } = 260;

    public ListCard(string title, string? hint = null)
    {
        BackColor = Theme.Card;
        Padding = new Padding(1);
        _title = new Label
        {
            Text = hint is null ? title : $"{title}   —   {hint}",
            Dock = DockStyle.Top,
            AutoSize = true,
            UseMnemonic = false,
            Font = Theme.Bold,
            ForeColor = Theme.Text,
            Padding = new Padding(12, 8, 0, 6),
        };
        Controls.Add(List);
        Controls.Add(_title);
        List.EnableSorting();
    }

    public int HeightFor(int width) => (int)Math.Round(ListHeight * DeviceDpi / 96.0) + _title.PreferredHeight + 2;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}
