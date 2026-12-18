using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Windows.Forms;
using RamWaechter.Collect;
using RamWaechter.Core;

namespace RamWaechter.UI;

/// <summary>Selbsttest für den Build: misst einige Runden und speichert Bericht und Bilder aller Tabs.</summary>
internal sealed partial class MainForm
{
    private const int SelfTestSamples = 8;
    private bool _selfTestDone;
    private readonly DateTime _started = DateTime.Now;

    public string? SelfTestDir { get; init; }
    public int ExitCode { get; private set; }

    private void CheckSelfTest()
    {
        if (SelfTestDir is null || _selfTestDone) return;
        bool timeout = DateTime.Now - _started > TimeSpan.FromSeconds(120);
        bool insightsReady = _insightCollector?.FirstRoundDone ?? false;
        bool kernelReady = _kernelData.Points.Count > 0 && _taskState is not null;
        if (!timeout && (_history.Samples.Count < SelfTestSamples || _hardware is null || !insightsReady || !kernelReady)) return;
        _selfTestDone = true;
        BeginInvoke(RunSelfTest);
    }

    private void RunSelfTest()
    {
        string dir = SelfTestDir!;
        var problems = new List<string>();
        try
        {
            if (_sys is null) problems.Add("Keine Messung erhalten.");
            else
            {
                if (_sys.Total == 0) problems.Add("Gesamt-RAM ist 0 (GetPerformanceInfo).");
                if (_sys.Standby == 0 && _sys.FreeZero == 0) problems.Add("Standby/Frei sind 0 (PDH-Zähler).");
                if (_groups.Sum(g => g.Processes.Count) < 30) problems.Add("Zu wenige Prozesse gefunden (NtQuerySystemInformation).");
                if (_groups.All(g => g.PrivateWs == 0)) problems.Add("Privater Arbeitssatz überall 0.");
            }
            if (_hardware is null || _hardware.Modules.Count == 0) problems.Add("Hinweis: keine RAM-Riegel per WMI (auf VMs normal).");
            if (!(_insightCollector?.FirstRoundDone ?? false)) problems.Add("Hinweis: Zusatzabfragen nach 120 s noch nicht fertig.");
            if (_insights.PoolTags.Count == 0) problems.Add($"Hinweis: keine Pool-Tags ({_insights.PoolError ?? "?"}).");
            if (_isAdmin && _insights.Pages is null) problems.Add($"Hinweis: Seiten-Analyse fehlt ({_insights.PagesError ?? "?"}).");
            if (_insights.Services.Count == 0) problems.Add("Hinweis: keine Dienste per WMI.");
            if (_causes.Causes.Count == 0) problems.Add("Keine Ursachen ermittelt.");
            if (_insights.Boot.KernelStart is null) problems.Add("Kernel-Startzeit fehlt (NtQuerySystemInformation).");
            if (_insights.Boot.Events.Count == 0) problems.Add($"Hinweis: keine Ein-/Ausschalt-Ereignisse ({_insights.Boot.EventError ?? "leer"}).");
            if (_kernelData.Points.Count == 0) problems.Add($"Kernel-Verlauf nicht gespeichert ({_kernelLogError ?? "?"}).");
            if (_insights.WorkingSets is null) problems.Add($"Hinweis: Arbeitssätze fehlen ({_insights.WorkingSetsError ?? "?"}).");
            if (_plan.Items.Count == 0) problems.Add("Kein Maßnahmenplan.");
            string taskTest = TestBackgroundTask(problems);

            var shots = new (TabPage Tab, string Name)[]
            {
                (_overviewTab, "1-uebersicht"), (_appsTab, "2-apps"), (_systemTab, "3-treiber-vms"), (_bootTab, "4-neustarts"),
                (_pagesTab, "5-speicherseiten"), (_pagingTab, "6-auslagerung"), (_hardwareTab, "7-hardware"),
            };
            var scrollTest = new StringBuilder("Scrollen:\n");
            foreach (var (tab, name) in shots)
            {
                _tabs.SelectedTab = tab;
                RefreshVisibleTab();
                if (tab == _appsTab)
                {
                    var pick = _groups.FirstOrDefault(g => g.Known is { Kind: not AppKind.System }) ?? _groups.FirstOrDefault();
                    if (pick is not null) SelectApp(pick.Key);
                    File.WriteAllText(Path.Combine(dir, "2-apps-details.txt"), _appDetail.Text, Encoding.UTF8);
                }
                Application.DoEvents();
                using var bmp = Render(tab);
                bmp.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
                scrollTest.AppendLine(TestScrolling(tab, name, dir, problems));
            }

            File.WriteAllText(Path.Combine(dir, "bericht.txt"), BuildReport() ?? "(kein Bericht)", Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, "ursachen.txt"), _causes.ToText() + "\n\nAdmin:\n" + string.Join("\n", _causes.AdminBenefits), Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, "steckbrief.txt"), FactSheet.ToText(BuildFacts()), Encoding.UTF8);
            File.WriteAllText(Path.Combine(dir, "diagnose.txt"), Diagnose(problems) + "\n" + taskTest + "\n" + scrollTest, Encoding.UTF8);
            ExitCode = problems.Any(p => !p.StartsWith("Hinweis")) ? 1 : 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(dir, "fehler.log"), ex.ToString());
            ExitCode = 2;
        }
        Close();
    }

    /// <summary>Hintergrund-Protokoll einmal ein- und wieder ausschalten (nur wenn es vorher aus war).</summary>
    private string TestBackgroundTask(List<string> problems)
    {
        var sb = new StringBuilder("Hintergrund-Protokoll:\n");
        try
        {
            var before = BackgroundTask.Query();
            sb.AppendLine($"  vorher: {(before.Exists ? "an" : "aus")} {before.Command} {before.Error}");
            if (before.Exists) return sb.ToString();
            sb.AppendLine("  Einschalten: " + BackgroundTask.Enable());
            var on = BackgroundTask.Query();
            sb.AppendLine($"  danach: {(on.Exists ? "an" : "aus")}, Befehl {on.Command}");
            if (!on.Exists) problems.Add("Hintergrund-Protokoll ließ sich nicht einschalten.");
            int before2 = Collect.KernelLog.Load().Points.Count;
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(BackgroundTask.InstalledExe, "--log") { UseShellExecute = false });
            bool exited = p?.WaitForExit(60000) ?? false;
            int after = Collect.KernelLog.Load().Points.Count;
            sb.AppendLine($"  „--log“ beendet: {exited}, Code {(exited ? p!.ExitCode : -1)}, Messungen {before2} → {after} (gleich ist ok, wenn das Fenster eben gemessen hat)");
            sb.AppendLine("  Ausschalten: " + BackgroundTask.Disable());
            if (BackgroundTask.Query().Exists) problems.Add("Hintergrund-Protokoll ließ sich nicht ausschalten.");
        }
        catch (Exception ex)
        {
            problems.Add("Hintergrund-Protokoll: " + ex.Message);
            sb.AppendLine("  Fehler: " + ex);
        }
        return sb.ToString();
    }

    private string Diagnose(List<string> problems)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Selbsttest {DateTime.Now:yyyy-MM-dd HH:mm:ss}, DPI {DeviceDpi}, Admin: {_isAdmin}");
        sb.AppendLine($"Messungen: {_history.Samples.Count}, Prozesse: {_groups.Sum(g => g.Processes.Count)}, App-Gruppen: {_groups.Count}");
        sb.AppendLine(_collector?.Diagnose() ?? "kein Collector");
        sb.Append(_insightCollector?.Diagnose() ?? "kein InsightCollector\n");
        if (_sys is { } gs) sb.AppendLine($"GPU geteilt: {Fmt.Bytes(gs.GpuShared)}");
        if (_hardware is { } hw)
            sb.AppendLine($"WMI: {hw.Modules.Count} Riegel, {hw.SlotCount} Slots, max {Fmt.Bytes(hw.MaxCapacity)}, System „{hw.SystemName}“, Board „{hw.Board}“, Laptop {hw.IsLaptop}");
        sb.AppendLine($"Auslagerungsdatei: {_pagefile.Files.Count} Datei(en), {Fmt.Bytes(_pagefile.Used)} von {Fmt.Bytes(_pagefile.Allocated)}, automatisch {_pagefile.AutomaticManaged}");
        if (_sys is { } s)
            sb.AppendLine($"System: Total {Fmt.Bytes(s.Total)}, verfügbar {Fmt.Bytes(s.Available)}, Standby {Fmt.Bytes(s.Standby)}, Frei {Fmt.Bytes(s.FreeZero)}, " +
                          $"Geändert {Fmt.Bytes(s.Modified)}, Commit {Fmt.Bytes(s.Committed)}/{Fmt.Bytes(s.CommitLimit)}, komprimiert {Fmt.Bytes(s.Compressed)}, " +
                          $"Cache {Fmt.Bytes(s.SystemCacheResident)}, NP-Pool {Fmt.Bytes(s.NonPagedPool)}, Lesezeit {s.DiskSecPerRead}");
        sb.AppendLine($"Neustart: {_boot.Value} · {_boot.Headline} · Schnellstart an: {_boot.FastStartupEnabled} · nicht echt: {_boot.NotRealRestarts}");
        sb.AppendLine($"Kernel-Verlauf: {_kernelData.Points.Count} Punkte in {Collect.KernelLog.FilePath}, Tags im Trend: {_trend.Tags.Count}, Sitzungen: {_trend.Sessions.Count}");
        foreach (var t in _trend.Tags.Take(5)) sb.AppendLine($"  {t.Tag}: {Fmt.Bytes(t.Now)} · {t.Verdict}");
        sb.AppendLine($"Maßnahmen: {_plan.Items.Count} ({string.Join(" | ", _plan.Items.Select(i => $"{i.Owner}: {i.Title}"))})");
        sb.AppendLine("Top-Gruppen:");
        foreach (var g in _groups.Take(12))
            sb.AppendLine($"  {Fmt.Bytes(g.TotalRam),10}  {g.Processes.Count,3}×  {g.Name}  [{g.Norm.Text}]");
        sb.AppendLine(problems.Count == 0 ? "OK" : "Probleme:\n  " + string.Join("\n  ", problems));
        return sb.ToString();
    }

    /// <summary>Zeichnet einen Tab vollständig, auch den nicht sichtbaren, gescrollten Teil.</summary>
    /// <summary>
    /// Prüft das Scrollen wie ein Nutzer: Mausrad über einer Karte, ganz nach unten (letzte Karte sichtbar),
    /// und speichert ein Bild des echten Fensters nach dem Scrollen.
    /// </summary>
    private string TestScrolling(TabPage tab, string name, string dir, List<string> problems)
    {
        if (tab.Controls.OfType<StackPanel>().FirstOrDefault() is not { } sp) return $"  {name}: kein Stapel";
        try
        {
            sp.ScrollTo(0);
            Application.DoEvents();
            var info = $"  {name}: Inhalt {sp.ContentHeight} px, sichtbar {sp.ClientSize.Height} px, Leiste {(sp.ScrollBarVisible ? "ja" : "nein")}";
            if (sp.ContentHeight <= sp.ClientSize.Height) return info + " (passt ohne Scrollen)";
            if (!sp.ScrollBarVisible) problems.Add($"{name}: Inhalt höher als das Fenster, aber keine Bildlaufleiste.");

            // Mausrad über der ersten Karte (wie ein Nutzer, der über einer Karte dreht).
            var target = sp.Controls.Cast<Control>().FirstOrDefault(c => c is not VScrollBar && c.Visible) ?? sp;
            var screen = target.PointToScreen(new Point(target.Width / 2, Math.Min(target.Height / 2, sp.ClientSize.Height / 2)));
            IntPtr wParam = (IntPtr)unchecked((int)((uint)(ushort)(short)-120 << 16));
            IntPtr lParam = (IntPtr)unchecked((int)(((uint)(ushort)screen.Y << 16) | (ushort)screen.X));
            Native.NativeMethods.SendMessage(target.Handle, Native.NativeMethods.WmMouseWheel, wParam, lParam);
            Application.DoEvents();
            int afterWheel = sp.Offset;
            info += $", Mausrad → {afterWheel} px";
            if (afterWheel <= 0) problems.Add($"{name}: Mausrad über einer Karte scrollt nicht.");

            sp.ScrollTo(sp.MaxOffset);
            Application.DoEvents();
            var last = sp.Controls.Cast<Control>().Where(c => c is not VScrollBar && c.Visible).OrderBy(c => c.Top).Last();
            info += $", ganz unten: Offset {sp.Offset}, letzte Karte {last.Top}–{last.Bottom}";
            if (last.Bottom > sp.ClientSize.Height + 2 || last.Bottom < sp.ClientSize.Height - DeviceDpi / 3)
                problems.Add($"{name}: ganz unten gescrollt, aber letzte Karte nicht am unteren Rand ({last.Top}–{last.Bottom}, Fenster {sp.ClientSize.Height}).");

            using (var shot = new Bitmap(ClientSize.Width, ClientSize.Height))
            {
                DrawToBitmap(shot, new Rectangle(Point.Empty, ClientSize));
                shot.Save(Path.Combine(dir, name + "-fenster-unten.png"), ImageFormat.Png);
            }
            sp.ScrollTo(0);
            return info;
        }
        catch (Exception ex)
        {
            problems.Add($"{name}: Scrolltest fehlgeschlagen: {ex.Message}");
            return $"  {name}: Fehler {ex}";
        }
    }

    private Bitmap Render(TabPage tab)
    {
        if (tab.Controls.OfType<StackPanel>().FirstOrDefault() is { } sp)
        {
            int width = sp.ClientSize.Width;
            int height = Math.Max(sp.ClientSize.Height, sp.ContentHeight);
            var bmp = new Bitmap(width, height);
            using (var g = Graphics.FromImage(bmp)) g.Clear(Theme.Page);
            int offset = sp.Offset;
            foreach (Control c in sp.Controls)
            {
                if (c is VScrollBar || !c.Visible || c.Width <= 0 || c.Height <= 0) continue;
                c.DrawToBitmap(bmp, new Rectangle(c.Left, c.Top + offset, c.Width, c.Height));
            }
            return bmp;
        }
        var shot = new Bitmap(ClientSize.Width, ClientSize.Height);
        DrawToBitmap(shot, new Rectangle(Point.Empty, ClientSize));
        return shot;
    }
}
