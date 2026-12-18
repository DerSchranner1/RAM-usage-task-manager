using System.Diagnostics;
using System.Drawing;
using System.Security.Principal;
using System.Windows.Forms;
using RamWaechter.Collect;
using RamWaechter.Core;

namespace RamWaechter.UI;

internal sealed partial class MainForm : Form
{
    private static readonly TimeSpan PagefileInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(1);

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private SystemCollector? _collector;
    private InsightCollector? _insightCollector;
    private Insights _insights = Insights.Empty;
    private readonly PoolTracker _poolTracker = new();
    private CauseReport _causes = CauseReport.Empty;
    private IReadOnlyList<VmSample> _lastVms = Array.Empty<VmSample>();
    private readonly ProcessTracker _tracker = new();
    private readonly History _history = new();
    private readonly PeakStore _peaks;
    private PagefileInfo _pagefile = PagefileInfo.Empty;
    private DateTime _lastPagefile = DateTime.MinValue;
    private DateTime _lastSave = DateTime.Now;
    private MemoryHardware? _hardware;
    private bool _busy;
    private readonly bool _isAdmin;

    private SystemSample? _sys;
    private List<AppGroup> _groups = new();
    private IReadOnlyList<BreakdownItem> _breakdown = Array.Empty<BreakdownItem>();
    private Verdict? _ramVerdict, _pagingVerdict;
    private UpgradeAdvice? _upgrade;

    // Neustart-Überwachung, Kernel-Verlauf und „Was tun?“
    private static readonly TimeSpan KernelLogInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan TrendInterval = TimeSpan.FromSeconds(30);
    private BootStatus _boot = BootStatus.Unknown;
    private KernelTrend _trend = KernelTrend.Empty;
    private ActionPlan _plan = ActionPlan.Empty;
    private KernelHistoryData _kernelData = new();
    private DateTime _lastKernelLog = DateTime.MinValue, _lastTrend = DateTime.MinValue;
    private bool _kernelLogBusy;
    private string? _kernelLogError;
    private BackgroundTask.State? _taskState;
    private string? _taskMessage;
    private string _osText = "";

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage _overviewTab = new("Übersicht");
    private readonly TabPage _appsTab = new("Apps");
    private readonly TabPage _pagingTab = new("Auslagerung");
    private readonly TabPage _hardwareTab = new("Hardware & Upgrade");
    private readonly Label _status = new() { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Base };

    public MainForm()
    {
        _isAdmin = IsAdministrator();
        _peaks = new PeakStore(Path.Combine(Program.DataDir, "tageswerte.json"));

        Text = "RamWächter – Arbeitsspeicher verstehen";
        AutoScaleMode = AutoScaleMode.None;
        Font = Theme.Base;
        BackColor = Theme.Page;
        Size = new Size(D(1320), D(900));
        MinimumSize = new Size(D(900), D(600));
        StartPosition = FormStartPosition.CenterScreen;

        BuildOverview();
        BuildApps();
        BuildSystem();
        BuildBoot();
        BuildPages();
        BuildPaging();
        BuildHardware();
        _tabs.TabPages.AddRange(new[] { _overviewTab, _appsTab, _systemTab, _bootTab, _pagesTab, _pagingTab, _hardwareTab });
        _tabs.Font = Theme.Bold;
        _tabs.Padding = new Point(D(14), D(6));
        _tabs.SelectedIndexChanged += (_, _) => RefreshVisibleTab();

        Controls.Add(_tabs);
        Controls.Add(BuildHeader());

        _timer.Tick += OnTick;
        Load += OnLoad;
        FormClosing += (_, _) =>
        {
            _timer.Stop();
            _peaks.Save();
            _collector?.Dispose();
        };
    }

    private int D(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    /// <summary>Bild auf/ab und Strg+Pos1/Ende scrollen die aktuelle Seite (außer in Listen und Textfeldern).</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.PageDown or Keys.PageUp or (Keys.Control | Keys.Home) or (Keys.Control | Keys.End)
            && ActiveControl is not ListView and not TextBoxBase
            && _tabs.SelectedTab?.Controls.OfType<StackPanel>().FirstOrDefault() is { } sp)
        {
            switch (keyData)
            {
                case Keys.PageDown: sp.PageDown(); break;
                case Keys.PageUp: sp.PageUp(); break;
                case Keys.Control | Keys.Home: sp.ScrollTo(0); break;
                default: sp.ScrollTo(sp.MaxOffset); break;
            }
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private Control BuildHeader()
    {
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            BackColor = Theme.Card,
            Padding = new Padding(D(16), D(10), D(16), D(10)),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        left.Controls.Add(new Label { Text = "RamWächter", Font = Theme.Title, ForeColor = Theme.Text, AutoSize = true, Margin = Padding.Empty });
        _status.Text = "Messung startet …";
        left.Controls.Add(_status);

        var right = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        right.Controls.Add(MakeButton("Bericht kopieren", (_, _) => CopyReport()));
        right.Controls.Add(MakeButton("Bericht speichern …", (_, _) => SaveReport()));
        if (!_isAdmin)
            right.Controls.Add(MakeButton("Als Administrator neu starten", (_, _) => RestartAsAdmin()));

        header.Controls.Add(left, 0, 0);
        header.Controls.Add(right, 1, 0);
        return header;
    }

    private Button MakeButton(string text, EventHandler click)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.System,
            Padding = new Padding(D(8), D(4), D(8), D(4)),
            Margin = new Padding(D(6), D(8), 0, D(8)),
        };
        b.Click += click;
        return b;
    }

    private async void OnLoad(object? sender, EventArgs e)
    {
        try
        {
            _collector = await Task.Run(() => new SystemCollector());
            var sqlSource = _collector;
            _insightCollector = new InsightCollector(_isAdmin, () => sqlSource.SqlInstances);
            _pagefile = await Task.Run(WmiCollector.ReadPagefile);
            _lastPagefile = DateTime.Now;
            _ = Task.Run(() =>
            {
                string os = "";
                try { os = BootCollector.OsText(); } catch (Exception) { }
                BackgroundTask.RefreshCopy();
                var state = SafeQueryTask();
                BeginInvoke(() =>
                {
                    _osText = os;
                    _taskState = state;
                    RefreshVisibleTab();
                });
            });
        }
        catch (Exception ex)
        {
            _status.Text = "Fehler beim Start der Messung: " + ex.Message;
            return;
        }
        _timer.Start();
        OnTick(null, EventArgs.Empty);

        try
        {
            _hardware = await Task.Run(WmiCollector.ReadHardware);
        }
        catch (Exception)
        {
            _hardware = new MemoryHardware();
        }
        RefreshVisibleTab();
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_busy || _collector is null) return;
        _busy = true;
        try
        {
            var collector = _collector;
            var insightCollector = _insightCollector!;
            var pagefile = _pagefile;
            bool refreshPagefile = DateTime.Now - _lastPagefile > PagefileInterval;
            var (snap, groups, pf, ins) = await Task.Run(() =>
            {
                if (refreshPagefile) pagefile = WmiCollector.ReadPagefile();
                var s = collector.Collect(pagefile);
                insightCollector.Poll(s);
                var insights = insightCollector.Current;
                var tracked = _tracker.Update(s.Processes, s.System.Time);
                var g = AppGrouper.Build(tracked, s.Vms, s.Sql, s.System.Total, insights.Services);
                ConfigAnnotator.Apply(g, insights, s.System.Total);
                return (s, g, pagefile, insights);
            });
            if (refreshPagefile) _lastPagefile = DateTime.Now;
            _pagefile = pf;

            _sys = snap.System;
            _groups = groups;
            _insights = ins;
            _lastVms = snap.Vms;
            _history.Add(_sys);
            _peaks.Add(_sys);
            _poolTracker.Add(ins.PoolTags, _sys.NonPagedPool, _sys.Time);
            _breakdown = Breakdown.Compute(_sys, _groups);
            UpdateRestartAndKernel(ins);
            _causes = CauseAnalyzer.Analyze(_sys, _groups, _breakdown, _insights, _poolTracker, _boot, _trend);
            _ramVerdict = RamAnalyzer.Evaluate(_sys, _history, _groups);
            _pagingVerdict = PagingAnalyzer.Evaluate(_sys, _history, _pagefile, _groups);
            if (_hardware is not null)
            {
                ulong installed = _sys.Installed;
                var profile = new UsageProfile(
                    installed,
                    Math.Max(_history.PeakDemand?.Demand ?? 0, _peaks.PeakDemand(installed)),
                    _peaks.PressureFraction(installed),
                    _peaks.Measured(installed),
                    Breakdown.Limitable(_groups));
                _upgrade = UpgradeAdvisor.Advise(_hardware, profile);
            }
            _plan = ActionPlanner.Build(_sys, RamAnalyzer.SlowLevel(_sys, _history), _causes, _boot, _pagefile, _upgrade);

            if (DateTime.Now - _lastSave > SaveInterval)
            {
                _lastSave = DateTime.Now;
                _peaks.Save();
            }

            _status.Text = StatusText(snap);
            RefreshVisibleTab();
        }
        catch (Exception ex)
        {
            _status.Text = "Messfehler: " + ex.Message;
        }
        finally
        {
            _busy = false;
        }
        CheckSelfTest();
    }

    private string StatusText(Snapshot snap)
    {
        string since = _history.Start is DateTime t ? Fmt.Duration(DateTime.Now - t) : "–";
        string admin = _isAdmin ? "als Administrator" : "ohne Adminrechte (was das ändert: siehe Übersicht)";
        string boot = _boot.LastFullBoot is null && _boot.SessionAge is null ? "" : $" · letzter echter Neustart {_boot.Value}";
        if (_boot.NotRealRestarts >= 3) boot += $" ({_boot.NotRealRestarts}× nur Schnellstart/Ruhezustand)";
        return $"Misst seit {since} alle 2 s · {snap.Processes.Count} Prozesse · {admin}{boot}";
    }

    /// <summary>
    /// Neustart-Status, Kernel-Verlauf auf der Platte (alle 10 min) und dessen Bewertung (alle 30 s).
    /// Das Schreiben läuft im Hintergrund, damit das Fenster nie hängt.
    /// </summary>
    private void UpdateRestartAndKernel(Insights ins)
    {
        var now = DateTime.Now;
        bool kernelHigh = _causes.Causes.Any(c => c.Kind == CauseKind.Kernel && c.Level >= Level.Hinweis);
        if (ins.Boot.KernelStart is not null || ins.Boot.Events.Count > 0 || ins.Boot.EventError is not null)
            _boot = BootAnalyzer.Analyze(ins.Boot, now, kernelHigh);

        DateTime? session = ins.Boot.KernelStart;
        if (session is null) return;

        if (!_kernelLogBusy && ins.PoolTags.Count > 0 && now - _lastKernelLog >= KernelLogInterval)
        {
            _kernelLogBusy = true;
            _lastKernelLog = now;
            var tags = ins.PoolTags;
            var owners = tags.Where(t => t.NonPaged + t.Paged >= 4UL << 20)
                .Select(t => (t.Tag, Text: CauseAnalyzer.OwnerText(t.Tag, ins, out _)))
                .Where(o => !o.Text.Contains("wird gesucht") && !o.Text.Contains("wird gelesen"))
                .ToList();
            var start = session.Value;
            Task.Run(() =>
            {
                try
                {
                    var d = KernelLog.Update(d =>
                    {
                        bool changed = KernelHistory.Add(d, KernelLog.Measure(tags, d, start, background: false));
                        foreach (var (tag, text) in owners)
                        {
                            if (!d.Owners.TryGetValue(tag, out var old) || old != text)
                            {
                                d.Owners[tag] = text;
                                changed = true;
                            }
                        }
                        return changed;
                    });
                    BeginInvoke(() =>
                    {
                        _kernelData = d;
                        _kernelLogError = null;
                        _kernelLogBusy = false;
                        _lastTrend = DateTime.MinValue;
                    });
                }
                catch (Exception ex)
                {
                    BeginInvoke(() =>
                    {
                        _kernelLogError = ex.Message;
                        _kernelLogBusy = false;
                    });
                }
            });
        }

        if (now - _lastTrend >= TrendInterval && ins.PoolTags.Count > 0)
        {
            _lastTrend = now;
            _trend = KernelHistory.Analyze(_kernelData, session.Value, now, ins.PoolTags);
        }
    }

    private static BackgroundTask.State SafeQueryTask()
    {
        try { return BackgroundTask.Query(); }
        catch (Exception ex) { return new BackgroundTask.State(false, null, ex.Message); }
    }

    private IReadOnlyList<FactSection> BuildFacts() =>
        _sys is null
            ? Array.Empty<FactSection>()
            : FactSheet.Build(new DiagnosisInput
            {
                System = _sys,
                History = _history,
                Pagefile = _pagefile,
                Hardware = _hardware,
                Upgrade = _upgrade,
                Boot = _boot,
                Insights = _insights,
                Groups = _groups,
                Trend = _trend,
                BackgroundLogging = _taskState?.Exists ?? false,
                ProcessCount = _groups.Sum(g => g.Processes.Count),
                Os = _osText,
                Version = typeof(MainForm).Assembly.GetName().Version?.ToString(3) ?? "",
            });

    private void RefreshVisibleTab()
    {
        if (_sys is null) return;
        var tab = _tabs.SelectedTab;
        if (tab == _overviewTab) UpdateOverview();
        else if (tab == _appsTab) UpdateApps();
        else if (tab == _systemTab) UpdateSystem();
        else if (tab == _bootTab) UpdateBoot();
        else if (tab == _pagesTab) UpdatePages();
        else if (tab == _pagingTab) UpdatePaging();
        else if (tab == _hardwareTab) UpdateHardware();
    }

    private void ShowGroup(AppGroup g)
    {
        _tabs.SelectedTab = _appsTab;
        SelectApp(g.Key);
    }

    private void ShowCause(Cause c)
    {
        if (c.Kind is CauseKind.Kernel)
        {
            _tabs.SelectedTab = _systemTab;
            return;
        }
        if ((c.Kind is CauseKind.Unassigned && c.GroupKey is null) || c.Kind is CauseKind.Cache)
        {
            _tabs.SelectedTab = _pagesTab;
            return;
        }
        _tabs.SelectedTab = _appsTab;
        if (c.GroupKey is { } key && _groups.Any(g => g.Key == key)) SelectApp(key);
    }

    private void ShowAction(ActionItem a)
    {
        if (a.GroupKey is { } key && _groups.Any(g => g.Key == key))
        {
            _tabs.SelectedTab = _appsTab;
            SelectApp(key);
            return;
        }
        if (a.Target is { } t) Navigate(t);
    }

    private void Navigate(string target)
    {
        var tab = target switch
        {
            "apps" => _appsTab,
            "drivers" => _systemTab,
            "boot" => _bootTab,
            "pages" => _pagesTab,
            "paging" => _pagingTab,
            "hardware" => _hardwareTab,
            _ => _overviewTab,
        };
        _tabs.SelectedTab = tab;
    }

    private string? BuildReport() =>
        _sys is null || _ramVerdict is null || _pagingVerdict is null
            ? null
            : ReportBuilder.Build(_sys, _ramVerdict, _pagingVerdict, _breakdown, _groups, _hardware, _upgrade, _pagefile, _causes,
                _boot, _plan, BuildFacts(), _trend);

    private void CopyReport()
    {
        var text = BuildReport();
        if (text is null) return;
        Clipboard.SetText(text);
        _status.Text = "Bericht in die Zwischenablage kopiert.";
    }

    private void SaveReport()
    {
        var text = BuildReport();
        if (text is null) return;
        using var dlg = new SaveFileDialog
        {
            Filter = "Textdatei (*.txt)|*.txt",
            FileName = $"RamWaechter-Bericht-{DateTime.Now:yyyy-MM-dd-HHmm}.txt",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            File.WriteAllText(dlg.FileName, text, System.Text.Encoding.UTF8);
    }

    private void RestartAsAdmin()
    {
        try
        {
            _peaks.Save();
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Benutzer hat die UAC-Abfrage abgebrochen.
        }
    }

    private static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
