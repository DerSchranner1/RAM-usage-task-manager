using System.Buffers.Binary;
using System.Text;
using RamWaechter.Core;

namespace RamWaechter.Core.Tests;

public class PoolTagTests
{
    private static byte[] Buffer(params (string Tag, uint PA, uint PF, ulong PU, uint NA, uint NF, ulong NU)[] e)
    {
        var buf = new byte[PoolTags.ArrayOffset + e.Length * PoolTags.EntrySize];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, (uint)e.Length);
        for (int i = 0; i < e.Length; i++)
        {
            var s = buf.AsSpan(PoolTags.ArrayOffset + i * PoolTags.EntrySize);
            Encoding.ASCII.GetBytes(e[i].Tag).CopyTo(s);
            BinaryPrimitives.WriteUInt32LittleEndian(s[4..], e[i].PA);
            BinaryPrimitives.WriteUInt32LittleEndian(s[8..], e[i].PF);
            BinaryPrimitives.WriteUInt64LittleEndian(s[16..], e[i].PU);
            BinaryPrimitives.WriteUInt32LittleEndian(s[24..], e[i].NA);
            BinaryPrimitives.WriteUInt32LittleEndian(s[28..], e[i].NF);
            BinaryPrimitives.WriteUInt64LittleEndian(s[32..], e[i].NU);
        }
        return buf;
    }

    [Fact]
    public void Parse_ReadsX64Layout_AndSkipsEmptyTags()
    {
        var buf = Buffer(("Abcd", 10, 4, 1000, 7, 2, 5 * Make.GB), ("Proc", 0, 0, 0, 0, 0, 0), ("Ntfx", 5, 1, 300, 0, 0, 0));
        var tags = PoolTags.Parse(buf);
        Assert.Equal(2, tags.Count);
        Assert.Equal("Abcd", tags[0].Tag);
        Assert.Equal(1000UL, tags[0].Paged);
        Assert.Equal(5 * Make.GB, tags[0].NonPaged);
        Assert.Equal(6, tags[0].PagedAllocs);
        Assert.Equal(5, tags[0].NonPagedAllocs);
        Assert.Equal("Ntfx", tags[1].Tag);
    }

    [Fact]
    public void Lookup_KnowsWindowsTags_AndResolvesOnlyUnknownOnes()
    {
        Assert.True(PoolTags.Lookup("Proc")!.Windows);
        Assert.Contains("NTFS", PoolTags.Lookup("Ntfx")!.Owner);
        Assert.Contains("Filter", PoolTags.Lookup("FMfn")!.Owner);
        Assert.Null(PoolTags.Lookup("Xyz1"));

        var tags = new[]
        {
            new PoolTagUsage("Xyz1", 0, 3 * Make.GB, 0, 0),
            new PoolTagUsage("Proc", 0, 2 * Make.GB, 0, 0),
            new PoolTagUsage("Tiny", 0, 512 * 1024, 0, 0),
        };
        Assert.Equal(new[] { "Xyz1" }, PoolTags.TagsToResolve(tags));
    }

    [Fact]
    public void FindTags_LikeFindstr()
    {
        var file = Encoding.ASCII.GetBytes("MZ....code...Xyz1...data...Abc ...");
        var found = PoolTags.FindTags(file, new[] { "Xyz1", "Abc ", "Nope" }).ToList();
        Assert.Equal(new[] { "Xyz1", "Abc " }, found);
    }

    [Fact]
    public void Tracker_ReportsGrowth()
    {
        var t = new PoolTracker();
        t.Add(new[] { new PoolTagUsage("Xyz1", 0, Make.GB, 0, 0) }, 2 * Make.GB, DateTime.Now);
        Assert.Equal((long)Make.GB, t.Growth(new PoolTagUsage("Xyz1", 0, 2 * Make.GB, 0, 0)));
        Assert.Equal(-(long)Make.GB, t.NonPagedGrowth(Make.GB));
    }
}

public class PageAnalysisTests
{
    [Fact]
    public void Request_RoundTrip_CountsByUseAndList()
    {
        int pages = 6;
        var buf = new byte[PageAnalysis.RequestSize(pages)];
        PageAnalysis.WriteRequest(buf, 1000, pages);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(buf));
        Assert.Equal((ulong)pages, BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(8)));
        Assert.Equal(1005UL, BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(PageAnalysis.RequestHeaderSize + 5 * PageAnalysis.IdentitySize + 8)));

        // Antwort simulieren: (Verwendung, Liste)
        var answer = new (int Use, int List)[] { (10, 6), (10, 6), (0, 6), (1, 2), (0, 3), (0, 0) };
        for (int i = 0; i < pages; i++)
        {
            ulong info = (ulong)answer[i].Use | ((ulong)answer[i].List << 4) | (1UL << 8) | (5UL << 57);
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(PageAnalysis.RequestHeaderSize + i * PageAnalysis.IdentitySize), info);
        }
        var c = new PageCounter();
        PageAnalysis.Accumulate(buf, pages, c);
        var u = c.ToUsage(4096, TimeSpan.Zero);
        Assert.Equal(2 * 4096UL, u.Get(PageUse.DriverLocked));
        Assert.Equal(4096UL, u.Get(PageUse.ProcessPrivate));
        Assert.Equal(4096UL, u.Standby);
        Assert.Equal(4096UL, u.Modified);
        Assert.Equal(4096UL, u.Free);
        Assert.Equal(6UL, u.TotalPages);
    }

    [Fact]
    public void ParseRanges_V1AndV2()
    {
        var v1 = new byte[8 + 2 * 16];
        BinaryPrimitives.WriteUInt32LittleEndian(v1, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(v1.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt64LittleEndian(v1.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(v1.AsSpan(16), 100);
        BinaryPrimitives.WriteUInt64LittleEndian(v1.AsSpan(24), 4096);
        BinaryPrimitives.WriteUInt64LittleEndian(v1.AsSpan(32), 200);
        Assert.Equal(new[] { (1UL, 100UL), (4096UL, 200UL) }, PageAnalysis.ParseRanges(v1, 1));

        var v2 = new byte[16 + 16];
        BinaryPrimitives.WriteUInt32LittleEndian(v2, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(v2.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(v2.AsSpan(16), 7);
        BinaryPrimitives.WriteUInt64LittleEndian(v2.AsSpan(24), 9);
        Assert.Equal(new[] { (7UL, 9UL) }, PageAnalysis.ParseRanges(v2, 2));
    }

    [Fact]
    public void Info_HasMagicAndVersion()
    {
        var info = new byte[PageAnalysis.InfoSize];
        PageAnalysis.WriteInfo(info, PageAnalysis.SuperfetchPfnQuery, 0x1234, 99);
        Assert.Equal(45u, BinaryPrimitives.ReadUInt32LittleEndian(info));
        Assert.Equal("Chuk", Encoding.ASCII.GetString(info, 4, 4));
        Assert.Equal(6, BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(8)));
        Assert.Equal(0x1234, BinaryPrimitives.ReadInt64LittleEndian(info.AsSpan(16)));
        Assert.Equal(99, BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(24)));
    }
}

public class ConfigParserTests
{
    [Theory]
    [InlineData("8GB", 8UL << 30)]
    [InlineData("4096MB", 4096UL << 20)]
    [InlineData("1.5GB", 3UL << 29)]
    [InlineData("512m", 512UL << 20)]
    [InlineData(" 2 GB ", 2UL << 30)]
    [InlineData("1024", 1024UL)]
    public void ParseSize(string text, ulong expected) => Assert.Equal(expected, ConfigParsers.ParseSize(text));

    [Fact]
    public void ParseSize_RejectsGarbage() => Assert.Null(ConfigParsers.ParseSize("viel"));

    [Fact]
    public void WslConfig_ReadsSections_AndIgnoresComments()
    {
        var w = ConfigParsers.ParseWslConfig("# Kommentar\r\n[wsl2]\r\nmemory = 6GB # Limit\r\nswap=0\r\nprocessors=4\r\n[experimental]\r\nautoMemoryReclaim=gradual\r\n", "x");
        Assert.True(w.FileExists);
        Assert.Equal(6UL << 30, w.Memory);
        Assert.Equal(0UL, w.Swap);
        Assert.Equal("gradual", w.AutoMemoryReclaim);

        var none = ConfigParsers.ParseWslConfig("[experimental]\nsparseVhd=true\n", "x");
        Assert.Null(none.Memory);
        Assert.False(ConfigParsers.ParseWslConfig(null, "x").FileExists);
    }

    [Fact]
    public void DockerSettings_BothCasings()
    {
        var a = ConfigParsers.ParseDockerSettings("{\"memoryMiB\": 8192, \"wslEngineEnabled\": false}", "a")!;
        Assert.Equal(8192UL << 20, a.Memory);
        Assert.False(a.WslEngine);
        var b = ConfigParsers.ParseDockerSettings("{\"MemoryMiB\": 2048, \"WslEngineEnabled\": true}", "b")!;
        Assert.True(b.WslEngine);
        Assert.Null(ConfigParsers.ParseDockerSettings("kaputt", "c"));
    }

    [Fact]
    public void Xmx_LastOneWins()
    {
        Assert.Equal(2048UL << 20, ConfigParsers.ParseXmx("-Xms128m\n-Xmx750m\n-XX:ReservedCodeCacheSize=512m\n-Xmx2048m\n"));
        Assert.Equal(4UL << 30, ConfigParsers.ParseXmx("java -Xmx4g -jar app.jar"));
        Assert.Null(ConfigParsers.ParseXmx("-Xms1g"));
    }

    [Theory]
    [InlineData(@"\SystemRoot\System32\drivers\abc.sys", @"C:\Windows\System32\drivers\abc.sys")]
    [InlineData(@"System32\drivers\abc.sys", @"C:\Windows\System32\drivers\abc.sys")]
    [InlineData(@"\??\C:\Program Files\X\x.sys", @"C:\Program Files\X\x.sys")]
    [InlineData(@"C:\WINDOWS\system32\drivers\y.sys", @"C:\WINDOWS\system32\drivers\y.sys")]
    public void DriverPath(string raw, string expected) => Assert.Equal(expected, ConfigParsers.NormalizeDriverPath(raw, @"C:\Windows"));

    [Theory]
    [InlineData("Dev auf PC1 - Verbindung mit virtuellem Computer", "Dev")]
    [InlineData("Win 11 Test on PC1 - Virtual Machine Connection", "Win 11 Test")]
    [InlineData("Build-VM auf localhost - Verbindung mit virtuellem Computer", "Build-VM")]
    public void VmConnectTitle(string title, string expected) => Assert.Equal(expected, ConfigParsers.ParseVmConnectTitle(title, "pc1"));
}

public class CauseTests
{
    private static SystemSample Sys32() => new()
    {
        Time = new DateTime(2026, 12, 8, 10, 0, 0),
        Installed = 32 * Make.GB,
        Total = 32 * Make.GB,
        Available = 7 * Make.GB,
        Standby = 6 * Make.GB,
        FreeZero = Make.GB,
        Modified = 300 * Make.MB,
        Committed = 40 * Make.GB,
        CommitLimit = 44 * Make.GB,
        NonPagedPool = 5 * Make.GB,
        PagedPool = Make.GB,
        PagedPoolResident = 800 * Make.MB,
        DriverResident = 200 * Make.MB,
        SystemCodeResident = 200 * Make.MB,
        SystemCacheResident = 700 * Make.MB,
        Compressed = 3 * Make.GB,
    };

    private static List<AppGroup> Groups(params TrackedProcess[] p) =>
        AppGrouper.Build(p, Array.Empty<VmSample>(), Array.Empty<SqlSample>(), 32 * Make.GB);

    private static CauseReport Run(SystemSample s, List<AppGroup> groups, Insights ins)
    {
        ConfigAnnotator.Apply(groups, ins, s.Total);
        return CauseAnalyzer.Analyze(s, groups, Breakdown.Compute(s, groups), ins);
    }

    /// <summary>Der Fall aus dem Feedback: 25 GB belegt, Programme klein, 5 GB Pool, VM ohne Admin nicht messbar.</summary>
    [Fact]
    public void UserCase_NamesKernelAndVm_NotCompression()
    {
        var s = Sys32();
        var groups = Groups(
            Make.Proc("chrome", 2 * Make.GB, 10),
            Make.Proc("rider64", 1500 * Make.MB, 11),
            Make.Proc("Memory Compression", 3 * Make.GB, 12),
            Make.Proc("vmwp", 40 * Make.MB, 13),
            Make.Proc("vmconnect", 60 * Make.MB, 14),
            Make.Proc("teams", 900 * Make.MB, 15));
        var ins = new Insights
        {
            HyperV = new HyperVStatus { WorkerProcesses = 1, VmmemProcesses = 0, ConnectedNames = new[] { "Dev" } },
            PoolTags = new[] { new PoolTagUsage("Xyz1", 0, 4 * Make.GB, 0, 100), new PoolTagUsage("Ntfx", 300 * Make.MB, 0, 0, 0) },
            TagOwners = new Dictionary<string, IReadOnlyList<DriverInfo>>
            {
                ["Xyz1"] = new[] { new DriverInfo("xyzflt", "XYZ Filter", @"C:\Windows\System32\drivers\xyzflt.sys", "Beispiel GmbH", "XYZ Netzwerkfilter") },
            },
        };

        var r = Run(s, groups, ins);

        var first = r.Causes[0];
        Assert.NotEqual(CauseKind.Compression, first.Kind);
        var compression = Assert.Single(r.Causes, c => c.Kind == CauseKind.Compression);
        Assert.True(compression.IsConsequence);
        Assert.Equal("Folge, keine Ursache", compression.Tag);

        var kernel = Assert.Single(r.Causes, c => c.Kind == CauseKind.Kernel);
        Assert.Equal(Level.Warnung, kernel.Level);
        Assert.Contains(kernel.Facts, f => f.Contains("xyzflt.sys") && f.Contains("Beispiel GmbH"));
        Assert.Contains(kernel.Facts, f => f.Contains("„Ntfx“") && f.Contains("NTFS"));

        var rest = Assert.Single(r.Causes, c => c.Kind == CauseKind.Unassigned);
        Assert.Contains("Hyper-V-VM „Dev“", rest.Title);
        Assert.True(rest.Level >= Level.Hinweis);
        Assert.Contains(rest.Actions, a => a.Contains("Als Administrator"));

        var chrome = Assert.Single(r.Causes, c => c.GroupKey == "chrome");
        Assert.Equal(Level.Gut, chrome.Level);
        Assert.Equal("normal", chrome.Tag);

        Assert.Contains(r.Checks, c => c.Contains("xyzflt.sys"));
        Assert.Contains(r.Checks, c => c.Contains("„Dev“"));
        Assert.Contains("Kernel & Treiber", r.Headline);
        Assert.Contains(r.AdminBenefits, a => a.StartsWith("Hyper-V"));
        Assert.Contains("Zuerst prüfen", r.ToText());
    }

    [Fact]
    public void Sql_WithoutLimit_GivesConcreteValue()
    {
        var s = Sys32() with { NonPagedPool = 400 * Make.MB };
        var groups = Groups(Make.Proc("sqlservr", 6 * Make.GB, 20));
        var ins = new Insights
        {
            Sql = new[] { new SqlConfig { Instance = "MSSQLSERVER", MaxServerMemoryMb = SqlConfig.Unlimited, PhysicalInUse = 6 * Make.GB } },
        };
        var r = Run(s, groups, ins);
        var sql = Assert.Single(r.Causes, c => c.GroupKey == AppCatalog.SqlServerKey);
        Assert.Equal(Level.Warnung, sql.Level);
        Assert.Equal("kein Limit gesetzt", sql.Tag);
        Assert.Contains(sql.Facts, f => f.Contains("kein Limit"));
        Assert.Contains(sql.Actions, a => a.Contains("'max server memory (MB)', 4096"));
        Assert.Equal("SQL Server begrenzen: „max server memory“ auf 4096 MB setzen", r.Checks[0]);
        Assert.Equal("⚠ kein Limit", groups.Single(g => g.Key == AppCatalog.SqlServerKey).LimitLabel);
    }

    [Fact]
    public void Sql_WithLimit_IsFine()
    {
        var s = Sys32() with { NonPagedPool = 400 * Make.MB };
        var groups = Groups(Make.Proc("sqlservr", 3 * Make.GB, 20));
        var ins = new Insights { Sql = new[] { new SqlConfig { Instance = "MSSQLSERVER", MaxServerMemoryMb = 4096 } } };
        var r = Run(s, groups, ins);
        var sql = Assert.Single(r.Causes, c => c.GroupKey == AppCatalog.SqlServerKey);
        Assert.Equal(Level.Gut, sql.Level);
        Assert.StartsWith("begrenzt", sql.Tag);
    }

    [Fact]
    public void Wsl_WithoutConfig_SuggestsWslconfig()
    {
        var s = Sys32() with { NonPagedPool = 400 * Make.MB };
        var groups = Groups(Make.Proc("vmmemWSL", 9 * Make.GB, 30));
        var ins = new Insights { Wsl = ConfigParsers.ParseWslConfig(null, @"C:\Users\x\.wslconfig") };
        var r = Run(s, groups, ins);
        var wsl = Assert.Single(r.Causes, c => c.GroupKey == AppCatalog.WslKey);
        Assert.Equal("kein Limit gesetzt", wsl.Tag);
        Assert.Contains(wsl.Actions, a => a.Contains("memory=8GB"));
        Assert.Contains(wsl.Facts, f => f.Contains("Keine .wslconfig"));
    }

    [Fact]
    public void Admin_PageAnalysis_ExplainsRest()
    {
        var s = Sys32() with { NonPagedPool = 400 * Make.MB };
        var groups = Groups(Make.Proc("chrome", 2 * Make.GB, 10));
        var pages = new PageUsage(new Dictionary<PageUse, ulong>
        {
            [PageUse.DriverLocked] = 9 * Make.GB,
            [PageUse.MappedFile] = 1500 * Make.MB,
            [PageUse.PageTable] = 300 * Make.MB,
        }, 0, 0, 0, 0, TimeSpan.Zero);
        var r = Run(s, groups, new Insights { IsAdmin = true, Pages = pages });
        var rest = Assert.Single(r.Causes, c => c.Kind == CauseKind.Unassigned);
        Assert.Contains(rest.Facts, f => f.StartsWith("Seiten-Analyse: Von Treibern gesperrt (Driver Locked) 9,0 GB"));
        Assert.DoesNotContain(rest.Actions, a => a.Contains("Als Administrator"));
        Assert.Empty(r.AdminBenefits);
    }

    [Fact]
    public void QuietSystem_SaysNothingUnusual()
    {
        var s = Sys32() with { NonPagedPool = 400 * Make.MB, Available = 25 * Make.GB, Compressed = 0 };
        var groups = Groups(Make.Proc("chrome", 2 * Make.GB, 10), Make.Proc("code", Make.GB, 11));
        var r = Run(s, groups, Insights.Empty);
        Assert.Equal(Level.Gut, r.Level);
        Assert.Contains("Nichts Auffälliges", r.Headline);
        Assert.Empty(r.Checks);
    }

    [Fact]
    public void ZombieProcesses_PointToHandleHolder()
    {
        var s = Sys32();
        var p = Make.Proc("leaky", 300 * Make.MB, 40);
        var leaky = p with { Sample = p.Sample with { HandleCount = 250_000 } };
        var groups = Groups(leaky);
        var ins = new Insights { PoolTags = new[] { new PoolTagUsage("Proc", 0, 2 * Make.GB, 0, 0) } };
        var r = Run(s, groups, ins);
        var kernel = r.Causes.Single(c => c.Kind == CauseKind.Kernel);
        Assert.Contains(kernel.Facts, f => f.Contains("Meiste Handles") && f.Contains("leaky"));
        Assert.Contains(r.Checks, c => c.Contains("leaky neu starten"));
    }

    [Fact]
    public void CommitLines_ExplainCommitWithoutCallingItSlow()
    {
        var s = Sys32();
        var groups = Groups(Make.Proc("chrome", 2 * Make.GB, 10, privateBytes: 5 * Make.GB));
        var lines = CauseAnalyzer.CommitLines(s, groups);
        Assert.Contains("Davon Programme 5,0 GB, Kernel-Pools 6,0 GB", lines[0]);
        Assert.Contains("bremst nicht", lines[1]);
    }

    [Fact]
    public void Pressure_IsOnlyRealSlowdown_NotHighCommit()
    {
        Assert.False(History.IsPressure(Make.Sys(16, 6, commitFrac: 0.97)));
        Assert.True(History.IsPressure(Make.Sys(16, 1, pagesIn: 500)));
        var h = Make.Steady(t => Make.Sys(16, 6, commitFrac: 0.97, time: t));
        Assert.Equal(0, h.PressureFraction);
        Assert.True(h.CommitRiskFraction > 0.9);
    }

    [Fact]
    public void Services_NameUnknownProcesses_AndSvchost()
    {
        var procs = new[]
        {
            Make.Proc("esrv_svc", 400 * Make.MB, 50),
            Make.Proc("svchost", 900 * Make.MB, 51),
        };
        var services = new Dictionary<int, IReadOnlyList<ServiceInfo>>
        {
            [50] = new[] { new ServiceInfo(50, "ESRV_SVC", "Energy Server Service", "Sammelt Energiedaten.", null) },
            [51] = new[] { new ServiceInfo(51, "wuauserv", "Windows Update", null, null), new ServiceInfo(51, "BITS", "Intelligenter Hintergrundübertragungsdienst", null, null) },
        };
        var groups = AppGrouper.Build(procs, Array.Empty<VmSample>(), Array.Empty<SqlSample>(), 32 * Make.GB, services);
        var esrv = groups.Single(g => g.Key == "proc:esrv_svc");
        Assert.Equal("Energy Server Service (esrv_svc)", esrv.Name);
        Assert.Contains(esrv.Notes, n => n.Contains("Sammelt Energiedaten"));
        var svchost = groups.Single(g => g.Key == "svchost");
        Assert.Contains(svchost.Notes, n => n.Contains("Windows Update (wuauserv)"));
    }

    [Fact]
    public void HighCommitWithFreeRam_IsNotCalledSlow()
    {
        var h = Make.Steady(t => Make.Sys(32, 8, standbyGb: 6, commitFrac: 0.92, time: t));
        var v = RamAnalyzer.Evaluate(h.Samples[^1], h, Array.Empty<AppGroup>());
        Assert.Equal(Level.Warnung, v.Level);
        Assert.StartsWith("Bremst nicht", v.Headline);
    }

    [Theory]
    [InlineData(8, 2048)]
    [InlineData(32, 4096)]
    [InlineData(64, 8192)]
    [InlineData(256, 8192)]
    public void SqlSuggestion(int ramGb, long mb) => Assert.Equal(mb, ConfigAnnotator.SuggestSqlLimitMb((ulong)ramGb << 30));
}
