using System.Runtime.InteropServices;
using System.Text;

namespace RamWaechter.Native;

internal static class NativeMethods
{
    public const int SystemProcessInformation = 5;
    public const int SystemPoolTagInformation = 22;
    public const int SystemTimeOfDayInformation = 3;
    public const uint ProcessQueryInformation = 0x400, ProcessVmRead = 0x10;
    public const uint MemCommit = 0x1000, MemImage = 0x1000000, MemMapped = 0x40000;
    public const int ErrorBadLength = 24;
    public const uint StatusInfoLengthMismatch = 0xC0000004;
    public const uint StatusBufferTooSmall = 0xC0000023;
    public const uint StatusAccessDenied = 0xC0000022;
    public const uint StatusPrivilegeNotHeld = 0xC0000061;
    public const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("ntdll.dll")]
    public static extern uint NtQuerySystemInformation(int systemInformationClass, IntPtr systemInformation, int length, out int returnLength);

    [StructLayout(LayoutKind.Sequential)]
    public struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public UIntPtr CommitTotal;
        public UIntPtr CommitLimit;
        public UIntPtr CommitPeak;
        public UIntPtr PhysicalTotal;
        public UIntPtr PhysicalAvailable;
        public UIntPtr SystemCache;
        public UIntPtr KernelTotal;
        public UIntPtr KernelPaged;
        public UIntPtr KernelNonpaged;
        public UIntPtr PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);

    private const uint TokenAdjustPrivileges = 0x20, TokenQuery = 0x8, SePrivilegeEnabled = 0x2;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public long Luid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, ref TOKEN_PRIVILEGES newState, int length, IntPtr previous, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <summary>Schaltet ein Recht im eigenen Token ein (z. B. für die Seiten-Analyse). Nur als Admin vorhanden.</summary>
    public static bool EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token)) return false;
        try
        {
            if (!LookupPrivilegeValueW(null, name, out long luid)) return false;
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SePrivilegeEnabled };
            if (!AdjustTokenPrivileges(token, false, ref tp, Marshal.SizeOf<TOKEN_PRIVILEGES>(), IntPtr.Zero, IntPtr.Zero)) return false;
            return Marshal.GetLastWin32Error() == 0; // ERROR_NOT_ALL_ASSIGNED = 1300
        }
        finally
        {
            CloseHandle(token);
        }
    }

    public static string StatusText(uint status) => status switch
    {
        StatusAccessDenied => "Zugriff verweigert, nur als Administrator",
        StatusPrivilegeNotHeld => "Recht fehlt, nur als Administrator",
        _ => $"Fehlercode 0x{status:X8}",
    };

    public const int EmGetScrollPos = 0x0400 + 221;
    public const int EmSetScrollPos = 0x0400 + 222;

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref System.Drawing.Point lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    public const int WmMouseWheel = 0x020A;

    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORY_BASIC_INFORMATION
    {
        public UIntPtr BaseAddress;
        public UIntPtr AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public UIntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern UIntPtr VirtualQueryEx(IntPtr process, UIntPtr address, out MEMORY_BASIC_INFORMATION info, UIntPtr length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint K32GetMappedFileNameW(IntPtr process, UIntPtr address, char[] name, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool K32QueryWorkingSet(IntPtr process, IntPtr buffer, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint QueryDosDeviceW(string device, char[] target, uint size);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);

    [DllImport("netapi32.dll")]
    public static extern int NetApiBufferFree(IntPtr buffer);

    /// <summary>Startzeit des laufenden Windows-Kerns (bleibt bei Schnellstart und Ruhezustand gleich).</summary>
    public static unsafe DateTime? KernelBootTime()
    {
        const int size = 48;
        byte* buf = stackalloc byte[size];
        if (NtQuerySystemInformation(SystemTimeOfDayInformation, (IntPtr)buf, size, out _) != 0) return null;
        long ft = *(long*)buf;
        return ft > 0 ? DateTime.FromFileTimeUtc(ft).ToLocalTime() : null;
    }

    /// <summary>Gerätename → Laufwerk, z. B. „\Device\HarddiskVolume3“ → „C:“.</summary>
    public static Dictionary<string, string> DeviceMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var buf = new char[1024];
        for (char c = 'A'; c <= 'Z'; c++)
        {
            string drive = c + ":";
            uint n = QueryDosDeviceW(drive, buf, (uint)buf.Length);
            if (n == 0) continue;
            string target = new string(buf, 0, (int)n).Split('\0')[0];
            if (target.Length > 0) map.TryAdd(target, drive);
        }
        return map;
    }

    public static PERFORMANCE_INFORMATION? GetPerformance()
    {
        var size = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>();
        return GetPerformanceInfo(out var info, size) ? info : null;
    }

    public static string? GetProcessPath(int pid)
    {
        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }
}
