using System.Drawing;
using System.Windows.Forms;
using RamWaechter.Core;

namespace RamWaechter.UI;

/// <summary>Tab „Treiber & VMs“: RAM, den der Task-Manager keinem Prozess zuordnet.</summary>
internal sealed partial class MainForm
{
    private readonly TabPage _systemTab = new("Treiber & VMs");
    private readonly TextCard _systemIntro = new("Was der Task-Manager nicht zeigt");
    private readonly ListCard _vmList = new("Virtuelle Maschinen", "Hyper-V, WSL 2, Docker, Sandbox") { ListHeight = 150 };
    private readonly ListCard _poolList = new("Kernel-Pool nach Tag", "wem der Speicher gehört · Spaltenkopf anklicken = sortieren") { ListHeight = 380 };
    private readonly ListCard _driverList = new("Geladene Treiber", "Hersteller und Datei · Sicherheitssoftware markiert") { ListHeight = 260 };

    private void BuildSystem()
    {
        AddColumns(_vmList.List, ("Name", 240), ("Art", 150), ("Status", 110), ("RAM jetzt", 100), ("Einstellung", 520));
        AddColumns(_poolList.List, ("Tag", 70), ("Nicht auslagerbar", 125), ("Auslagerbar", 105), ("Seit Neustart", 105), ("pro Tag", 90),
            ("In diesem Fenster", 120), ("Belegungen", 95), ("Wem gehört das?", 600));
        foreach (int i in new[] { 1, 2, 3, 4, 5, 6 }) _poolList.List.Columns[i].TextAlign = HorizontalAlignment.Right;
        AddColumns(_driverList.List, ("Datei", 190), ("Hersteller", 230), ("Beschreibung", 330), ("Sicherheitssoftware", 140), ("Pfad", 420));
        _vmList.List.Columns[3].TextAlign = HorizontalAlignment.Right;

        var stack = new StackPanel { Dock = DockStyle.Fill };
        stack.Add(_systemIntro);
        stack.Add(_vmList);
        stack.Add(_poolList);
        stack.Add(_driverList);
        _systemTab.Controls.Add(stack);
        _systemTab.BackColor = Theme.Page;
    }

    private void AddColumns(ListView lv, params (string Title, int Width)[] cols)
    {
        foreach (var (t, w) in cols) lv.Columns.Add(t, D(w));
    }

    private void UpdateSystem()
    {
        var s = _sys!;
        var ins = _insights;
        ulong rest = _breakdown.FirstOrDefault(b => b.Segment == Segment.Sonstiges)?.Bytes ?? 0;
        var intro = new List<string>
        {
            $"Der Task-Manager zählt nur, was einzelnen Prozessen gehört. Hier fehlen gerade: Kernel & Treiber {Fmt.Bytes(s.NonPagedPool + s.PagedPoolResident + s.DriverResident + s.SystemCodeResident)} " +
            $"und „Nicht zugeordnet“ {Fmt.Bytes(rest)} (geteilte Dateien, Seitentabellen, von Treibern gesperrter Speicher, Gast-RAM klassischer Hyper-V-VMs).",
            "Kernel-Pool: Treiber fordern Speicher mit einem 4-stelligen Kennzeichen (Tag) an. Unbekannte Tags sucht RamWächter in den Dateien aller geladenen Treiber, wie es Microsoft mit „findstr“ empfiehlt. Ein Treffer heißt „vermutlich“, nicht „sicher“.",
            "„Seit Neustart“ und „pro Tag“ stammen aus dem gespeicherten Verlauf (Tab „Neustarts & Verlauf“): Wächst ein Tag Tag für Tag, gibt ein Treiber Speicher nicht mehr frei. Das löst nur ein echter Neustart oder ein Treiber-Update.",
        };
        if (!_isAdmin)
            intro.Add("Ohne Adminrechte fehlen: RAM der Hyper-V-VMs und die Seiten-Analyse (Tab „Speicherseiten“). Oben rechts „Als Administrator neu starten“. RamWächter liest nur und ändert nichts.");
        _systemIntro.Set(intro);

        // VMs
        var vmRows = new List<(string, string[])>();
        var hv = ins.HyperV;
        foreach (var v in hv.Vms)
            vmRows.Add(("hv:" + v.Name, new[] { v.Name, "Hyper-V", v.State, v.AssignedBytes is ulong a ? Fmt.Bytes(a) : v.State == "läuft" ? "?" : "–", v.ConfigText }));
        foreach (var v in AppGrouper.ClassicVms(_lastVms, _groups.Any(g => g.Key == AppCatalog.WslKey))
                     .Where(v => hv.Vms.All(x => !x.Name.Equals(v.Name, StringComparison.OrdinalIgnoreCase))))
            vmRows.Add(("vid:" + v.Name, new[] { v.Name, "Hyper-V", "läuft", Fmt.Bytes(v.Bytes), "" }));
        if (hv.Vms.Count == 0 && hv.ClassicRunning > 0 && _lastVms.Count == 0)
        {
            string names = hv.ConnectedNames.Count > 0 ? string.Join(", ", hv.ConnectedNames) : $"{hv.ClassicRunning} VM(s)";
            vmRows.Add(("hv:?", new[] { names, "Hyper-V", "läuft", "nur als Admin", hv.WmiError ?? "RAM und Einstellungen nur als Administrator lesbar" }));
        }
        if (_groups.FirstOrDefault(g => g.Key == AppCatalog.WslKey) is { } wsl)
            vmRows.Add(("wsl", new[] { "WSL 2 / Docker / Sandbox (vmmem)", "Leicht-VM", "läuft", Fmt.Bytes(wsl.PrivateWs), wsl.LimitLabel ?? "" }));
        foreach (var g in _groups.Where(g => g.Key is "vmware" or "virtualbox"))
            vmRows.Add((g.Key, new[] { g.Name, g.Key == "vmware" ? "VMware" : "VirtualBox", "läuft", Fmt.Bytes(g.PrivateWs), $"{g.Processes.Count} Prozess(e)" }));
        if (vmRows.Count == 0) vmRows.Add(("none", new[] { "Keine laufende VM erkannt", "", "", "", "" }));
        _vmList.List.Fill(vmRows);

        // Pool-Tags
        var poolRows = new List<(string, string[])>();
        if (ins.PoolTags.Count == 0)
            poolRows.Add(("err", new[] { "–", "", "", "", "", "", "", ins.PoolError is { } e ? "Nicht lesbar: " + e : "Wird gelesen …" }));
        foreach (var t in ins.PoolTags.OrderByDescending(t => t.Total).Take(60))
        {
            long growth = _poolTracker.Growth(t);
            var tr = _trend.For(t.Tag);
            long sinceBoot = tr?.First is ulong first ? (long)tr.Now - (long)first : 0;
            poolRows.Add(("t:" + t.Tag, new[]
            {
                t.Tag,
                Fmt.Bytes(t.NonPaged),
                Fmt.Bytes(t.Paged),
                tr?.First is not null && Math.Abs(sinceBoot) >= 1 << 20 ? Fmt.Signed(sinceBoot) : "",
                tr?.PerDay is double pd && Math.Abs(pd) >= 1 << 20 ? Fmt.Signed((long)pd) : "",
                Math.Abs(growth) >= 1 << 20 ? Fmt.Signed(growth) : "",
                Fmt.Num(t.NonPagedAllocs + t.PagedAllocs, "#,0"),
                CauseAnalyzer.OwnerText(t.Tag, ins, out _),
            }));
        }
        _poolList.List.Fill(poolRows, key =>
        {
            if (!key.StartsWith("t:")) return Color.White;
            string tag = key[2..];
            if (_trend.For(tag) is { LeakLikely: true }) return Color.FromArgb(254, 226, 226);
            return ins.PoolTags.FirstOrDefault(t => t.Tag == tag) is { NonPaged: >= 1UL << 30 } ? Color.FromArgb(254, 226, 226) : Color.White;
        });

        // Treiber
        var drvRows = new List<(string, string[])>();
        foreach (var d in ins.Drivers.OrderBy(d => Vendors.Security(d) is null).ThenBy(d => d.FileName, StringComparer.OrdinalIgnoreCase))
            drvRows.Add(("d:" + d.Path, new[] { d.FileName, d.Company ?? "", d.Description ?? "", Vendors.Security(d) ?? "", d.Path }));
        if (drvRows.Count == 0) drvRows.Add(("none", new[] { "Wird gelesen …", "", "", "", "" }));
        _driverList.List.Fill(drvRows, key => key.StartsWith("d:") && ins.Drivers.FirstOrDefault(d => "d:" + d.Path == key) is { } dd && Vendors.Security(dd) is not null
            ? Color.FromArgb(255, 247, 237) : Color.White);
    }
}
