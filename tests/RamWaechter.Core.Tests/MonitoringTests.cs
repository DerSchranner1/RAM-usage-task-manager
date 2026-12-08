using RamWaechter.Core;

namespace RamWaechter.Core.Tests;

public class BootTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 10, 0, 0);

    private static PowerEvent E(double daysAgo, PowerEventKind k, string? d = null) => new(Now.AddDays(-daysAgo), k, d);

    [Fact]
    public void ManyFastStartups_SinceRealRestart_IsWarning()
    {
        var events = new List<PowerEvent> { E(40, PowerEventKind.FullBoot), E(23, PowerEventKind.RestartRequest), E(23, PowerEventKind.FullBoot) };
        for (int i = 0; i < 14; i++)
        {
            events.Add(E(22 - i - 0.5, PowerEventKind.ShutdownRequest));
            events.Add(E(22 - i - 0.2, PowerEventKind.FastStartupBoot));
        }
        events.Add(E(1, PowerEventKind.SleepResume));
        var info = new BootInfo { Events = events, FastStartupEnabled = true, KernelStart = Now.AddDays(-23).AddSeconds(-20), LogStart = Now.AddDays(-60) };

        var b = BootAnalyzer.Analyze(info, Now);

        Assert.Equal(Level.Warnung, b.Level);
        Assert.Equal(14, b.FastBootsSince);
        Assert.Equal(1, b.SleepResumesSince);
        Assert.Equal("vor 23 Tagen", b.Value);
        Assert.Contains("14× eingeschaltet, aber nicht richtig neu gestartet", b.Headline);
        Assert.Contains(b.Facts, f => f.Contains("Schnellstart ist eingeschaltet"));
        Assert.Contains(b.Actions, a => a.Contains("„Neu starten“"));
        Assert.Contains(b.Actions, a => a.Contains("HiberbootEnabled"));
        Assert.Contains("14×", b.Sub);
    }

    [Fact]
    public void RecentRealRestart_IsFine()
    {
        var info = new BootInfo { Events = new[] { E(1, PowerEventKind.FullBoot) }, FastStartupEnabled = false, LogStart = Now.AddDays(-30) };
        var b = BootAnalyzer.Analyze(info, Now);
        Assert.Equal(Level.Gut, b.Level);
        Assert.Equal(0, b.NotRealRestarts);
        Assert.Empty(b.Actions);
        Assert.Contains(b.Facts, f => f.Contains("Schnellstart ist aus"));
    }

    [Fact]
    public void HighKernelMemory_MakesOldRestartMoreUrgent()
    {
        var info = new BootInfo { Events = new[] { E(3, PowerEventKind.FullBoot) }, LogStart = Now.AddDays(-30) };
        Assert.Equal(Level.Gut, BootAnalyzer.Analyze(info, Now).Level);
        Assert.Equal(Level.Hinweis, BootAnalyzer.Analyze(info, Now, kernelHigh: true).Level);
    }

    [Fact]
    public void WithoutColdBootEvent_UsesKernelStart_AsLowerBound()
    {
        var info = new BootInfo
        {
            KernelStart = Now.AddDays(-50),
            LogStart = Now.AddDays(-20),
            Events = new[] { E(10, PowerEventKind.FastStartupBoot), E(5, PowerEventKind.FastStartupBoot) },
        };
        var b = BootAnalyzer.Analyze(info, Now);
        Assert.True(b.AtLeast);
        Assert.Equal("vor über 50 Tagen", b.Value);
        Assert.Equal(2, b.FastBootsSince);
        Assert.Equal(Level.Warnung, b.Level);
    }

    [Fact]
    public void Normalize_DropsDuplicatesNextToBoots()
    {
        var raw = new[]
        {
            new PowerEvent(Now, PowerEventKind.FastStartupBoot),
            new PowerEvent(Now.AddSeconds(30), PowerEventKind.BootUnknown),
            new PowerEvent(Now.AddSeconds(40), PowerEventKind.SleepResume),
            new PowerEvent(Now.AddHours(5), PowerEventKind.SleepResume),
        };
        var n = BootAnalyzer.Normalize(raw);
        Assert.Equal(2, n.Count);
        Assert.Equal(PowerEventKind.SleepResume, n[1].Kind);
    }

    [Theory]
    [InlineData("restart", PowerEventKind.RestartRequest)]
    [InlineData("Neustart", PowerEventKind.RestartRequest)]
    [InlineData("power off", PowerEventKind.ShutdownRequest)]
    [InlineData("Ausschalten", PowerEventKind.ShutdownRequest)]
    public void ShutdownType(string text, PowerEventKind expected) => Assert.Equal(expected, BootAnalyzer.FromShutdownType(text));

    [Theory]
    [InlineData(@"C:\Windows\Explorer.EXE (PC1)", "über das Startmenü")]
    [InlineData(@"C:\Windows\servicing\TrustedInstaller.exe (PC1)", "Windows Update")]
    [InlineData(@"C:\Tools\foo.exe", "foo.exe")]
    public void Initiator(string path, string expected) => Assert.Equal(expected, BootAnalyzer.Initiator(path));
}

public class KernelHistoryTests
{
    private static readonly DateTime Session = new(2026, 12, 1, 8, 0, 0);

    private static KernelPoint P(DateTime t, ulong sg01, DateTime? session = null, ulong np = 0) => new()
    {
        Time = t,
        Session = session ?? Session,
        NonPaged = np == 0 ? sg01 + Make.GB : np,
        Tags = new Dictionary<string, ulong> { ["Sg01"] = sg01, ["Ntfx"] = 300 * Make.MB },
    };

    [Fact]
    public void SteadyGrowth_SinceRestart_IsLeak()
    {
        var d = new KernelHistoryData();
        for (int i = 0; i <= 6; i++) KernelHistory.Add(d, P(Session.AddDays(i).AddHours(1), 200 * Make.MB + (ulong)i * 400 * Make.MB));
        var now = Session.AddDays(6).AddHours(2);
        var current = new[] { new PoolTagUsage("Sg01", 0, 2650 * Make.MB, 0, 0), new PoolTagUsage("Ntfx", 300 * Make.MB, 0, 0, 0) };

        var trend = KernelHistory.Analyze(d, Session.AddSeconds(30), now, current);

        var sg = trend.For("Sg01")!;
        Assert.True(sg.LeakLikely);
        Assert.InRange(sg.PerDay!.Value, 350.0 * Make.MB, 450.0 * Make.MB);
        Assert.Contains("Speicherleck wahrscheinlich", sg.Verdict);
        Assert.Contains("stabil", trend.For("Ntfx")!.Verdict);
        Assert.Equal(7, trend.PointsInSession);
    }

    [Fact]
    public void AfterRestart_ComparesWithPreviousSession()
    {
        var d = new KernelHistoryData();
        var old = Session.AddDays(-25);
        KernelHistory.Add(d, P(old.AddHours(2), 300 * Make.MB, old));
        KernelHistory.Add(d, P(old.AddDays(24), 2700 * Make.MB, old));
        var now = Session.AddHours(1);
        KernelHistory.Add(d, P(Session.AddMinutes(30), 250 * Make.MB));

        var trend = KernelHistory.Analyze(d, Session, now, new[] { new PoolTagUsage("Sg01", 0, 260 * Make.MB, 0, 0) });

        var sg = trend.For("Sg01")!;
        Assert.Equal(Level.Hinweis, sg.Level);
        Assert.Contains("vor dem letzten Neustart bis 2,6 GB", sg.Verdict);
        Assert.Equal(2, trend.Sessions.Count);
    }

    [Fact]
    public void Add_ThrottlesAndPrunes()
    {
        var d = new KernelHistoryData();
        Assert.True(KernelHistory.Add(d, P(Session.AddHours(1), Make.GB)));
        Assert.False(KernelHistory.Add(d, P(Session.AddHours(1).AddMinutes(5), Make.GB)));
        Assert.True(KernelHistory.Add(d, P(Session.AddHours(1).AddMinutes(11), Make.GB)));
        Assert.True(KernelHistory.Add(d, P(Session.AddDays(70), Make.GB, Session.AddDays(69))));
        Assert.Single(d.Points);
    }

    [Fact]
    public void Json_RoundTrip_AndSelectTags()
    {
        var d = new KernelHistoryData { Owners = { ["Sg01"] = "SophosED.sys" } };
        KernelHistory.Add(d, P(Session.AddHours(1), Make.GB));
        var back = KernelHistory.Parse(KernelHistory.Serialize(d));
        Assert.Equal(Make.GB, back.Points[0].Tags["Sg01"]);
        Assert.Equal("SophosED.sys", back.Owners["Sg01"]);
        Assert.Empty(KernelHistory.Parse("kaputt{").Points);

        // Sg01 war früher groß: auch klein (nach Neustart) weiter mitschreiben.
        var tags = Enumerable.Range(0, 20).Select(i => new PoolTagUsage($"T{i:00}", 0, (ulong)(100 + i) * Make.MB, 0, 0)).ToList();
        tags.Add(new PoolTagUsage("Sg01", 0, 2 * Make.MB, 0, 0));
        var sel = KernelHistory.SelectTags(tags, back);
        Assert.True(sel.ContainsKey("Sg01"));
        Assert.Equal(16, sel.Count);
    }
}

public class NormTests
{
    private static AppGroup Group(string name, ulong bytes, int processes = 1)
    {
        var procs = Enumerable.Range(0, processes).Select(i => Make.Proc(name, bytes / (ulong)processes, 100 + i)).ToArray();
        var g = AppGrouper.Build(procs, Array.Empty<VmSample>(), Array.Empty<SqlSample>(), 32 * Make.GB).Single();
        ConfigAnnotator.Apply(new[] { g }, Insights.Empty, 32 * Make.GB);
        return g;
    }

    [Fact]
    public void Chrome_2GB_WithManyTabs_IsNormal()
    {
        var g = Group("chrome", 1700 * Make.MB, 25);
        Assert.Equal(NormVerdict.Normal, g.Norm.Verdict);
        Assert.Contains("Tabs", g.Norm.Range!.Basis);
    }

    [Fact]
    public void Explorer_2GB_IsFarAbove_AndFlagged()
    {
        var g = Group("explorer", 2 * Make.GB);
        Assert.Equal(NormVerdict.FarAbove, g.Norm.Verdict);
        var s = new SystemSample { Total = 32 * Make.GB, Installed = 32 * Make.GB, Available = 20 * Make.GB, NonPagedPool = 300 * Make.MB };
        var r = CauseAnalyzer.Analyze(s, new List<AppGroup> { g }, Breakdown.Compute(s, new List<AppGroup> { g }), Insights.Empty);
        var c = Assert.Single(r.Causes, c => c.GroupKey == "explorer");
        Assert.Equal(Level.Hinweis, c.Level);
        Assert.Equal("deutlich mehr als üblich", c.Tag);
        Assert.Contains(r.Checks, x => x.Contains("üblich bis"));
    }

    [Fact]
    public void UnknownApp_HasNoRange()
    {
        var g = Group("foobar", Make.GB);
        Assert.Equal(NormVerdict.Unknown, g.Norm.Verdict);
        Assert.Null(g.Norm.Range);
    }

    [Fact]
    public void SmallWsl_WithoutLimit_IsNotACheck()
    {
        var s = new SystemSample { Total = 32 * Make.GB, Installed = 32 * Make.GB, Available = 20 * Make.GB, NonPagedPool = 300 * Make.MB };
        var groups = AppGrouper.Build(new[] { Make.Proc("vmmemWSL", 358 * Make.MB, 30) }, Array.Empty<VmSample>(), Array.Empty<SqlSample>(), s.Total);
        var ins = new Insights { Wsl = ConfigParsers.ParseWslConfig(null, @"C:\Users\x\.wslconfig") };
        ConfigAnnotator.Apply(groups, ins, s.Total);
        var r = CauseAnalyzer.Analyze(s, groups, Breakdown.Compute(s, groups), ins);
        var wsl = Assert.Single(r.Causes, c => c.GroupKey == AppCatalog.WslKey);
        Assert.Equal(Level.Gut, wsl.Level);
        Assert.Equal("kein Limit gesetzt, derzeit klein", wsl.Tag);
        Assert.DoesNotContain(r.Checks, c => c.Contains("WSL"));
    }
}

public class WorkingSetTests
{
    private static ulong Entry(ulong va, bool shared) => (va & ~0xFFFUL) | (shared ? 1UL << 8 : 0);

    [Fact]
    public void SharedDllPages_CountOnce_AcrossProcesses()
    {
        var agg = new WorkingSetAggregator();
        var dllA = new MappedRegion(0x7FF0_0000_0000, 0x10000, 0x7FF0_0000_0000, @"C:\Windows\System32\ntdll.dll");
        var bigA = new MappedRegion(0x7FF1_0000_0000, 0x100000, 0x7FF1_0000_0000, @"C:\App\chrome.dll");
        var regions = new[] { dllA, bigA };

        // Prozess 1: 2 DLL-Seiten, 3 chrome.dll-Seiten, 4 private, 1 gemeinsam ohne Datei, 1 Kopie
        var p1 = new[]
        {
            Entry(0x7FF0_0000_0000, true), Entry(0x7FF0_0000_1000, true),
            Entry(0x7FF1_0000_0000, true), Entry(0x7FF1_0000_1000, true), Entry(0x7FF1_0000_2000, true),
            Entry(0x1000, false), Entry(0x2000, false), Entry(0x3000, false), Entry(0x4000, false),
            Entry(0x9000_0000, true),
            Entry(0x7FF1_0000_3000, false),
        };
        // Prozess 2: dieselben DLL-Seiten plus eine weitere chrome.dll-Seite
        var p2 = new[] { Entry(0x7FF0_0000_0000, true), Entry(0x7FF0_0000_1000, true), Entry(0x7FF1_0000_4000, true) };
        agg.AddProcess(1, "chrome", regions, p1);
        agg.AddProcess(2, "chrome", regions, p2);
        var r = agg.Result(total: 3, TimeSpan.FromSeconds(1));

        var chromeDll = r.Files.Single(f => f.FileName == "chrome.dll");
        Assert.Equal(4UL * 4096, chromeDll.Bytes);
        Assert.Equal(2, chromeDll.Processes);
        var ntdll = r.Files.Single(f => f.FileName == "ntdll.dll");
        Assert.Equal(2UL * 4096, ntdll.Bytes);
        Assert.Equal(6UL * 4096, r.UniqueFileBytes);

        var d1 = r.Processes.Single(p => p.Pid == 1);
        Assert.Equal(4UL * 4096, d1.Private);
        Assert.Equal(4096UL, d1.SharedAnon);
        Assert.Equal(4096UL, d1.FileCopies);
        Assert.Equal(5UL * 4096, d1.SharedFile);
        Assert.Equal(2, r.Scanned);
        Assert.Equal(3, r.Total);
    }
}

public class PageMatrixTests
{
    [Fact]
    public void Matrix_AndStandbyPriority()
    {
        var c = new PageCounter();
        c.Add((int)PageUse.MappedFile, (int)PageList.Standby, 5);
        c.Add((int)PageUse.MappedFile, (int)PageList.Standby, 5);
        c.Add((int)PageUse.MappedFile, (int)PageList.Active, 5);
        c.Add((int)PageUse.ProcessPrivate, (int)PageList.Modified, 0);
        c.Add((int)PageUse.ProcessPrivate, (int)PageList.Standby, 1);
        var u = c.ToUsage(4096, TimeSpan.Zero);
        Assert.Equal(2UL * 4096, u.Cell(PageUse.MappedFile, PageList.Standby));
        Assert.Equal(3UL * 4096, u.RowTotal(PageUse.MappedFile));
        Assert.Equal(2UL * 4096, u.StandbyPriority[5]);
        Assert.Equal(4096UL, u.StandbyPriority[1]);
        Assert.Equal(4096UL, u.Get(PageUse.MappedFile));

        Assert.Equal(5, (int)((PageAnalysis.MakeInfo(1, 2, 5) >> 57) & 7));
    }

    [Fact]
    public void FreePages_DoNotCountTowardsUse()
    {
        var c = new PageCounter();
        c.Add((int)PageUse.ProcessPrivate, (int)PageList.Active);
        c.Add((int)PageUse.ProcessPrivate, (int)PageList.Free);
        c.Add((int)PageUse.ProcessPrivate, (int)PageList.Zeroed);
        var u = c.ToUsage(4096, TimeSpan.Zero);
        Assert.Equal(4096UL, u.RowTotal(PageUse.ProcessPrivate));
    }
}

public class VendorTests
{
    [Theory]
    [InlineData("Sophos Limited", "Sophos Endpoint Defense", "Sophos")]
    [InlineData("CrowdStrike, Inc.", "CrowdStrike Falcon", "CrowdStrike")]
    [InlineData("ESET", "ESET File System Filter", "ESET")]
    [InlineData("Broadcom Inc", "MEGASAS RAID Controller Driver for Windows", null)]
    [InlineData("Microsoft Corporation", "Reset driver", null)]
    [InlineData("Amazon Inc.", "Elastic Network Adapter", null)]
    public void SecurityVendors_WholeWordsOnly(string company, string description, string? expected)
    {
        var d = new DriverInfo("x", "x", @"C:\Windows\System32\drivers\x.sys", company, description);
        Assert.Equal(expected, Vendors.Security(d));
    }
}

public class ActionPlanTests
{
    [Fact]
    public void SophosDriver_GoesToIt_AndRestartToSelf()
    {
        var s = new SystemSample
        {
            Time = new DateTime(2026, 12, 8, 10, 0, 0),
            Total = 31 * Make.GB + Make.GB / 2,
            Installed = 32 * Make.GB,
            Available = 7 * Make.GB,
            Standby = 5 * Make.GB,
            Committed = 32 * Make.GB + Make.GB / 2,
            CommitLimit = 35 * Make.GB + Make.GB / 2,
            NonPagedPool = 4900 * Make.MB,
            PagedPool = Make.GB,
        };
        var groups = AppGrouper.Build(new[] { Make.Proc("chrome", 1700 * Make.MB, 10) }, Array.Empty<VmSample>(), Array.Empty<SqlSample>(), s.Total);
        var sophos = new DriverInfo("SophosED", "Sophos Endpoint Defense", @"C:\Windows\System32\drivers\SophosED.sys", "Sophos Limited", "Sophos Endpoint Defense Mini-Filter Driver");
        var ins = new Insights
        {
            PoolTags = new[] { new PoolTagUsage("Sg01", 0, 2700 * Make.MB, 0, 10), new PoolTagUsage("Sg03", 0, 836 * Make.MB, 0, 10) },
            TagOwners = new Dictionary<string, IReadOnlyList<DriverInfo>> { ["Sg01"] = new[] { sophos }, ["Sg03"] = new[] { sophos } },
            Boot = new BootInfo { DomainJoined = true },
        };
        ConfigAnnotator.Apply(groups, ins, s.Total);
        var bootInfo = new BootInfo
        {
            Events = new[] { new PowerEvent(s.Time.AddDays(-23), PowerEventKind.FullBoot) }
                .Concat(Enumerable.Range(1, 12).Select(i => new PowerEvent(s.Time.AddDays(-23 + i), PowerEventKind.FastStartupBoot))).ToList(),
            FastStartupEnabled = true,
            LogStart = s.Time.AddDays(-60),
        };
        var boot = BootAnalyzer.Analyze(bootInfo, s.Time, kernelHigh: true);
        var causes = CauseAnalyzer.Analyze(s, groups, Breakdown.Compute(s, groups), ins, boot: boot);
        var pf = new PagefileInfo(new[] { new PagefileEntry(@"C:\pagefile.sys", 4 * Make.GB, Make.GB, Make.GB) }, false);

        var plan = ActionPlanner.Build(s, Level.Gut, causes, boot, pf);

        var kernel = causes.Causes.Single(c => c.Kind == CauseKind.Kernel);
        Assert.Equal(ActionOwner.Others, kernel.Owner);
        Assert.Equal("Sophos", kernel.Vendor);
        Assert.Contains(kernel.Facts, f => f.Contains("Letzter echter Neustart vor 23 Tagen") && f.Contains("12×"));

        var it = plan.Of(ActionOwner.Others).ToList();
        Assert.Contains(it, i => i.Title.StartsWith("Sophos"));
        var self = plan.Of(ActionOwner.Self).ToList();
        Assert.Equal("Richtig neu starten", self[0].Title);
        Assert.Contains(self, i => i.Title == "Zusagegrenze anheben" && i.Detail.Contains("fest auf 4,0 GB"));
        var fine = plan.Of(ActionOwner.Fine).ToList();
        Assert.Contains(fine, i => i.Title.StartsWith("Google Chrome"));
        Assert.Contains(fine, i => i.Title.StartsWith("RAM-Cleaner"));
    }

    [Fact]
    public void FactSheet_ContainsEverythingImportant()
    {
        var s = new SystemSample { Time = DateTime.Now, Total = 16 * Make.GB, Installed = 16 * Make.GB, Available = 8 * Make.GB, NonPagedPool = 300 * Make.MB, CommitLimit = 20 * Make.GB, Committed = 10 * Make.GB };
        var groups = AppGrouper.Build(new[] { Make.Proc("chrome", Make.GB, 10, parent: 0) }, Array.Empty<VmSample>(), Array.Empty<SqlSample>(), s.Total);
        ConfigAnnotator.Apply(groups, Insights.Empty, s.Total);
        var sheet = FactSheet.Build(new DiagnosisInput { System = s, Groups = groups, Os = "Windows 11 Pro 24H2", Version = "1.0.42", ProcessCount = 1 });
        string text = FactSheet.ToText(sheet);
        Assert.Contains("Windows 11 Pro 24H2", text);
        Assert.Contains("Google Chrome", text);
        Assert.Contains("Zusage (Commit)", text);
        Assert.Contains("Letzter echter Neustart", text);
    }
}
