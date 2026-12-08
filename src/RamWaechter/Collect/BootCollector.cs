using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using RamWaechter.Core;
using RamWaechter.Native;

namespace RamWaechter.Collect;

/// <summary>Liest Start, Herunterfahren, Ruhezustand und Schnellstart aus Systemprotokoll und Registry. Nur lesen.</summary>
internal static class BootCollector
{
    private static readonly TimeSpan LookBack = TimeSpan.FromDays(120);

    public static BootInfo Read()
    {
        var info = new BootInfo
        {
            KernelStart = NativeMethods.KernelBootTime(),
            FastStartupEnabled = FastStartup(),
            UpdateRestartPending = UpdatePending(),
            DomainJoined = DomainJoined(),
        };
        try
        {
            var events = new List<PowerEvent>();
            long ms = (long)LookBack.TotalMilliseconds;
            foreach (var rec in Query("Microsoft-Windows-Kernel-Boot", "EventID=27", ms))
                using (rec) events.Add(new PowerEvent(Time(rec), BootAnalyzer.FromBootType(BootType(rec))));
            foreach (var rec in Query("Microsoft-Windows-Kernel-General", "EventID=12", ms))
                using (rec) events.Add(new PowerEvent(Time(rec), PowerEventKind.BootUnknown));
            foreach (var rec in Query("Microsoft-Windows-Kernel-Power", "EventID=41 or EventID=107", ms))
                using (rec) events.Add(new PowerEvent(Time(rec), rec.Id == 41 ? PowerEventKind.Unexpected : PowerEventKind.SleepResume));
            foreach (var rec in Query("EventLog", "EventID=6008", ms))
                using (rec) events.Add(new PowerEvent(Time(rec), PowerEventKind.Unexpected));
            foreach (var rec in Query("User32", "EventID=1074", ms))
                using (rec)
                {
                    string? process = Prop(rec, 0), type = Prop(rec, 4);
                    events.Add(new PowerEvent(Time(rec), BootAnalyzer.FromShutdownType(type), BootAnalyzer.Initiator(process)));
                }
            // Kernel-Power 41 und EventLog 6008 melden oft denselben Ausfall: zusammenfassen.
            var unexpected = events.Where(e => e.Kind == PowerEventKind.Unexpected).OrderBy(e => e.Time).ToList();
            for (int i = 1; i < unexpected.Count; i++)
                if (unexpected[i].Time - unexpected[i - 1].Time < TimeSpan.FromMinutes(10)) events.Remove(unexpected[i]);
            info = info with { Events = BootAnalyzer.Normalize(events), LogStart = OldestEntry() };
        }
        catch (Exception ex)
        {
            info = info with { EventError = ex.Message };
        }
        return info;
    }

    private static List<EventRecord> Query(string provider, string ids, long ms)
    {
        string xpath = $"*[System[Provider[@Name='{provider}'] and ({ids}) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        var list = new List<EventRecord>();
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true });
            for (int i = 0; i < 1000; i++)
            {
                var r = reader.ReadEvent();
                if (r is null) break;
                list.Add(r);
            }
        }
        catch (EventLogNotFoundException)
        {
        }
        return list;
    }

    private static DateTime Time(EventRecord r) => r.TimeCreated ?? DateTime.MinValue;

    private static string? Prop(EventRecord r, int i)
    {
        try
        {
            return r.Properties.Count > i ? r.Properties[i].Value?.ToString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static uint BootType(EventRecord r)
    {
        try
        {
            if (r.Properties.Count > 0 && r.Properties[0].Value is { } v) return Convert.ToUInt32(v);
        }
        catch (Exception)
        {
        }
        return 99;
    }

    private static DateTime? OldestEntry()
    {
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, "*"));
            using var first = reader.ReadEvent();
            return first?.TimeCreated;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool? FastStartup()
    {
        try
        {
            using var power = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
            if (power?.GetValue("HibernateEnabled") is int hib && hib == 0) return false;
            using var sm = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
            return sm?.GetValue("HiberbootEnabled") is int v ? v != 0 : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool UpdatePending()
    {
        try
        {
            using var a = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            if (a is not null) return true;
            using var b = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            return b is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool DomainJoined()
    {
        if (Environment.UserDomainName.Equals("AzureAD", StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            if (NativeMethods.NetGetJoinInformation(null, out var name, out int status) == 0)
            {
                NativeMethods.NetApiBufferFree(name);
                return status == 3; // NetSetupDomainName
            }
        }
        catch (Exception)
        {
        }
        return false;
    }

    /// <summary>„Windows 11 Pro 24H2 (Build 26100.2605)“.</summary>
    public static string OsText()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string product = k?.GetValue("ProductName") as string ?? "Windows";
            string display = k?.GetValue("DisplayVersion") as string ?? "";
            string build = k?.GetValue("CurrentBuild") as string ?? Environment.OSVersion.Version.Build.ToString();
            int ubr = k?.GetValue("UBR") is int u ? u : 0;
            if (int.TryParse(build, out int b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");
            return $"{product} {display} (Build {build}{(ubr > 0 ? "." + ubr : "")})".Replace("  ", " ");
        }
        catch (Exception)
        {
            return RuntimeInformation.OSDescription;
        }
    }
}
