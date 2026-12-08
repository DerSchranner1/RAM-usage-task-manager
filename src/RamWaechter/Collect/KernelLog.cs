using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using RamWaechter.Core;
using RamWaechter.Native;

namespace RamWaechter.Collect;

/// <summary>
/// Kernel-Verlauf auf der Platte (%LocalAppData%\RamWaechter\kernel-verlauf.json). Schreibt das Fenster
/// höchstens alle 10 Minuten und, falls eingeschaltet, das Hintergrund-Protokoll alle 30 Minuten.
/// </summary>
internal static class KernelLog
{
    public static string FilePath => Path.Combine(Program.DataDir, "kernel-verlauf.json");
    private const string MutexName = @"Local\RamWaechter-Kernelverlauf";

    public static KernelHistoryData Load()
    {
        using var m = Lock();
        return KernelHistory.Parse(ReadText());
    }

    /// <summary>Liest, ändert und schreibt den Verlauf unter einer Sperre (Fenster und Hintergrund-Protokoll gleichzeitig).</summary>
    public static KernelHistoryData Update(Func<KernelHistoryData, bool> change)
    {
        using var m = Lock();
        var d = KernelHistory.Parse(ReadText());
        if (change(d))
        {
            Directory.CreateDirectory(Program.DataDir);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, KernelHistory.Serialize(d), Encoding.UTF8);
            File.Move(tmp, FilePath, overwrite: true);
        }
        return d;
    }

    private static string? ReadText()
    {
        try
        {
            return File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed class Held : IDisposable
    {
        private readonly Mutex? _m;
        public Held(Mutex? m) => _m = m;
        public void Dispose()
        {
            try { _m?.ReleaseMutex(); } catch (Exception) { }
            _m?.Dispose();
        }
    }

    private static Held Lock()
    {
        try
        {
            var m = new Mutex(false, MutexName);
            try
            {
                return m.WaitOne(TimeSpan.FromSeconds(10)) ? new Held(m) : new Held(null);
            }
            catch (AbandonedMutexException)
            {
                return new Held(m);
            }
        }
        catch (Exception)
        {
            return new Held(null);
        }
    }

    public static KernelPoint Measure(IReadOnlyList<PoolTagUsage> tags, KernelHistoryData d, DateTime session, bool background)
    {
        var perf = NativeMethods.GetPerformance();
        ulong page = perf is { } p ? (ulong)p.PageSize : 4096;
        return new KernelPoint
        {
            Time = DateTime.Now,
            Session = session,
            NonPaged = perf is { } a ? (ulong)a.KernelNonpaged * page : 0,
            Paged = perf is { } b ? (ulong)b.KernelPaged * page : 0,
            Committed = perf is { } c ? (ulong)c.CommitTotal * page : 0,
            CommitLimit = perf is { } e ? (ulong)e.CommitLimit * page : 0,
            Available = perf is { } f ? (ulong)f.PhysicalAvailable * page : 0,
            Tags = KernelHistory.SelectTags(tags, d),
            Background = background,
        };
    }

    /// <summary>„--log“: eine Messung ohne Fenster (für die geplante Aufgabe).</summary>
    public static int RunBackground()
    {
        try
        {
            using (var self = Process.GetCurrentProcess()) self.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception)
        {
        }
        var tags = KernelInfo.ReadPoolTags();
        var session = NativeMethods.KernelBootTime() ?? DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        Update(d =>
        {
            var last = d.Points.LastOrDefault();
            // Läuft das Fenster gerade und hat eben gemessen, nicht doppelt schreiben.
            if (last is not null && KernelHistory.SameSession(last.Session, session) && DateTime.Now - last.Time < TimeSpan.FromMinutes(5)) return false;
            return KernelHistory.Add(d, Measure(tags, d, session, background: true));
        });
        return 0;
    }
}

/// <summary>Geplante Aufgabe für das Hintergrund-Protokoll (nur für den angemeldeten Benutzer, ohne Adminrechte).</summary>
internal static class BackgroundTask
{
    public const string TaskName = "RamWaechter Kernel-Protokoll";
    public static string InstalledExe => Path.Combine(Program.DataDir, "RamWaechter.exe");

    public sealed record State(bool Exists, string? Command, string? Error);

    public static State Query()
    {
        var (code, output) = Run("schtasks.exe", $"/Query /TN \"{TaskName}\" /XML");
        if (code != 0) return new State(false, null, null);
        try
        {
            var doc = XDocument.Parse(output.Trim());
            XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            string? cmd = doc.Descendants(ns + "Command").FirstOrDefault()?.Value.Trim('"');
            return new State(true, cmd, null);
        }
        catch (Exception ex)
        {
            return new State(true, null, ex.Message);
        }
    }

    /// <summary>Kopiert die EXE nach %LocalAppData%\RamWaechter und legt die Aufgabe an (alle 30 Minuten und bei Anmeldung).</summary>
    public static string Enable()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Programmpfad unbekannt");
        Directory.CreateDirectory(Program.DataDir);
        CopySelf(exe);

        string user = WindowsIdentity.GetCurrent().Name;
        string xmlPath = Path.Combine(Path.GetTempPath(), "RamWaechter-Aufgabe.xml");
        foreach (bool logon in new[] { true, false })
        {
            File.WriteAllText(xmlPath, TaskXml(InstalledExe, user, logon), Encoding.Unicode);
            var (code, output) = Run("schtasks.exe", $"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            if (code == 0)
            {
                TryDelete(xmlPath);
                return logon ? "eingerichtet (alle 30 Minuten und bei der Anmeldung)" : "eingerichtet (alle 30 Minuten)";
            }
            if (!logon)
            {
                TryDelete(xmlPath);
                throw new InvalidOperationException(output.Trim());
            }
        }
        return "";
    }

    public static string Disable()
    {
        var (code, output) = Run("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F");
        if (code != 0) throw new InvalidOperationException(output.Trim());
        return "ausgeschaltet";
    }

    /// <summary>Hält die Kopie aktuell, wenn eine neuere RamWaechter.exe läuft.</summary>
    public static void RefreshCopy()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is null || exe.Equals(InstalledExe, StringComparison.OrdinalIgnoreCase) || !File.Exists(InstalledExe)) return;
            var a = new FileInfo(exe);
            var b = new FileInfo(InstalledExe);
            string va = FileVersionInfo.GetVersionInfo(exe).FileVersion ?? "";
            string vb = FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion ?? "";
            if (a.Length == b.Length && va == vb) return;
            if (Version.TryParse(va, out var x) && Version.TryParse(vb, out var y) && x < y) return;
            CopySelf(exe);
        }
        catch (Exception)
        {
            // Kopie gerade in Benutzung: beim nächsten Start erneut.
        }
    }

    private static void CopySelf(string exe)
    {
        if (exe.Equals(InstalledExe, StringComparison.OrdinalIgnoreCase)) return;
        string tmp = InstalledExe + ".neu";
        File.Copy(exe, tmp, overwrite: true);
        File.Move(tmp, InstalledExe, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception) { }
    }

    public static string TaskXml(string exe, string user, bool logonTrigger)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var triggers = new XElement(ns + "Triggers",
            new XElement(ns + "TimeTrigger",
                new XElement(ns + "Repetition",
                    new XElement(ns + "Interval", "PT30M"),
                    new XElement(ns + "StopAtDurationEnd", "false")),
                new XElement(ns + "StartBoundary", DateTime.Now.AddMinutes(2).ToString("yyyy-MM-dd'T'HH:mm:ss")),
                new XElement(ns + "Enabled", "true")));
        if (logonTrigger)
            triggers.AddFirst(new XElement(ns + "LogonTrigger",
                new XElement(ns + "Enabled", "true"),
                new XElement(ns + "UserId", user),
                new XElement(ns + "Delay", "PT3M")));
        var doc = new XDocument(new XDeclaration("1.0", "UTF-16", null),
            new XElement(ns + "Task", new XAttribute("version", "1.2"),
                new XElement(ns + "RegistrationInfo",
                    new XElement(ns + "Description", "RamWächter: misst alle 30 Minuten den Kernel-Speicher je Treiber und schreibt ihn in %LocalAppData%\\RamWaechter\\kernel-verlauf.json. Liest nur, ändert nichts.")),
                triggers,
                new XElement(ns + "Principals",
                    new XElement(ns + "Principal", new XAttribute("id", "Author"),
                        new XElement(ns + "UserId", user),
                        new XElement(ns + "LogonType", "InteractiveToken"),
                        new XElement(ns + "RunLevel", "LeastPrivilege"))),
                new XElement(ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "AllowHardTerminate", "true"),
                    new XElement(ns + "StartWhenAvailable", "false"),
                    new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(ns + "IdleSettings",
                        new XElement(ns + "StopOnIdleEnd", "false"),
                        new XElement(ns + "RestartOnIdle", "false")),
                    new XElement(ns + "AllowStartOnDemand", "true"),
                    new XElement(ns + "Enabled", "true"),
                    new XElement(ns + "Hidden", "false"),
                    new XElement(ns + "RunOnlyIfIdle", "false"),
                    new XElement(ns + "WakeToRun", "false"),
                    new XElement(ns + "ExecutionTimeLimit", "PT5M"),
                    new XElement(ns + "Priority", "7")),
                new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                    new XElement(ns + "Exec",
                        new XElement(ns + "Command", $"\"{exe}\""),
                        new XElement(ns + "Arguments", "--log")))));
        var sb = new StringBuilder();
        using (var w = new Utf16Writer(sb)) doc.Save(w);
        return sb.ToString();
    }

    private sealed class Utf16Writer : StringWriter
    {
        public Utf16Writer(StringBuilder sb) : base(sb) { }
        public override Encoding Encoding => Encoding.Unicode;
    }

    /// <summary>Führt die Aufgabe sofort einmal aus (erste Messung, ohne 30 Minuten zu warten).</summary>
    public static bool Start() => Run("schtasks.exe", $"/Run /TN \"{TaskName}\"").Code == 0;

    private static (int Code, string Output) Run(string file, string args)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        if (!p.WaitForExit(30000))
        {
            try { p.Kill(); } catch (Exception) { }
            return (-1, "Zeitüberschreitung");
        }
        return (p.ExitCode, output);
    }
}
