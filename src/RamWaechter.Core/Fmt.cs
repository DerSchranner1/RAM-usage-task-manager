using System.Globalization;

namespace RamWaechter.Core;

/// <summary>Formatierung wie im Windows-Task-Manager (1 GB = 1024³ Bytes).</summary>
public static class Fmt
{
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    public const double KiB = 1024, MiB = KiB * 1024, GiB = MiB * 1024;

    public static string Bytes(ulong bytes) => Bytes((double)bytes);

    public static string Bytes(double bytes)
    {
        if (double.IsNaN(bytes)) return "–";
        double abs = Math.Abs(bytes);
        if (abs >= GiB) return (bytes / GiB).ToString(abs >= 100 * GiB ? "0" : "0.0", De) + " GB";
        if (abs >= MiB) return (bytes / MiB).ToString("0", De) + " MB";
        if (abs >= KiB) return (bytes / KiB).ToString("0", De) + " KB";
        return bytes.ToString("0", De) + " B";
    }

    public static string Gb(double gb) => gb.ToString(gb >= 10 ? "0" : "0.#", De) + " GB";

    public static string Pct(double fraction) => (fraction * 100).ToString("0", De) + " %";

    public static string Num(double v, string format = "0") => double.IsNaN(v) ? "–" : v.ToString(format, De);

    /// <summary>„23 Tagen“, „5 Stunden“, „12 Minuten“ (für „vor …“).</summary>
    public static string AgoShort(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return "weniger als 1 Minute";
        if (t.TotalHours < 1) return Plural((int)t.TotalMinutes, "Minute", "Minuten");
        if (t.TotalHours < 48) return Plural((int)t.TotalHours, "Stunde", "Stunden");
        return Plural((int)t.TotalDays, "Tag", "Tagen");
    }

    public static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    /// <summary>„+120 MB“ bzw. „−1,2 GB“.</summary>
    public static string Signed(long bytes) => (bytes >= 0 ? "+" : "−") + Bytes((ulong)Math.Abs(bytes));

    /// <summary>Dateiname aus einem Windows-Pfad (auch auf Linux, wo „\“ kein Trenner ist).</summary>
    public static string FileName(string path)
    {
        int i = path.LastIndexOfAny(new[] { '\\', '/' });
        return i >= 0 ? path[(i + 1)..] : path;
    }

    public static string Date(DateTime t) => t.ToString("dd.MM.yyyy HH:mm", De);

    public static string Duration(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return $"{(int)t.TotalSeconds} s";
        if (t.TotalHours < 1) return $"{(int)t.TotalMinutes} min";
        if (t.TotalDays < 1) return $"{(int)t.TotalHours} h {t.Minutes} min";
        return $"{(int)t.TotalDays} Tage {t.Hours} h";
    }
}
