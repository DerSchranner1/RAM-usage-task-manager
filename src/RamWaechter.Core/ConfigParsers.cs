using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RamWaechter.Core;

/// <summary>Liest Speicher-Einstellungen aus Konfigurationsdateien (WSL, Docker, JetBrains) und Windows-Texten.</summary>
public static class ConfigParsers
{
    private static readonly Regex SizeRx = new(@"^\s*([0-9]+(?:[.,][0-9]+)?)\s*([KMGT]?)i?B?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex XmxRx = new(@"(?:^|\s)-Xmx([0-9]+)([kKmMgGtT]?)(?=\s|$)", RegexOptions.Compiled);

    /// <summary>„8GB“, „4096MB“, „1.5 GB“, „512m“ → Bytes. Reine Zahl = Bytes.</summary>
    public static ulong? ParseSize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = SizeRx.Match(text.Trim().Trim('"'));
        if (!m.Success) return null;
        double v = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        double mul = m.Groups[2].Value.ToUpperInvariant() switch
        {
            "K" => 1UL << 10,
            "M" => 1UL << 20,
            "G" => 1UL << 30,
            "T" => 1UL << 40,
            _ => 1,
        };
        return (ulong)(v * mul);
    }

    /// <summary>%UserProfile%\.wslconfig (INI-Format).</summary>
    public static WslSettings ParseWslConfig(string? text, string path)
    {
        if (text is null) return new WslSettings(false, path, null, null, null);
        ulong? memory = null, swap = null;
        string? reclaim = null;
        string section = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim().ToLowerInvariant();
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq].Trim().ToLowerInvariant();
            string value = line[(eq + 1)..].Trim();
            int hash = value.IndexOf('#');
            if (hash >= 0) value = value[..hash].Trim();
            if (section == "wsl2" && key == "memory") memory = ParseSize(value);
            else if (section == "wsl2" && key == "swap") swap = ParseSize(value) ?? (value == "0" ? 0 : null);
            else if (key == "automemoryreclaim" && section is "experimental" or "wsl2") reclaim = value;
        }
        return new WslSettings(true, path, memory, swap, reclaim);
    }

    /// <summary>Docker Desktop: settings-store.json (neu) oder settings.json (alt).</summary>
    public static DockerSettings? ParseDockerSettings(string? json, string path)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            ulong? memory = null;
            bool? wsl = null;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Name.Equals("memoryMiB", StringComparison.OrdinalIgnoreCase) && p.Value.TryGetInt64(out long mib) && mib > 0)
                    memory = (ulong)mib << 20;
                else if (p.Name.Equals("wslEngineEnabled", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    wsl = p.Value.GetBoolean();
            }
            return new DockerSettings(path, memory, wsl);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Letztes -Xmx in einer .vmoptions-Datei oder Befehlszeile.</summary>
    public static ulong? ParseXmx(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        ulong? result = null;
        foreach (Match m in XmxRx.Matches(text))
        {
            ulong v = ulong.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            result = m.Groups[2].Value.ToLowerInvariant() switch
            {
                "k" => v << 10,
                "m" => v << 20,
                "g" => v << 30,
                "t" => v << 40,
                _ => v,
            };
        }
        return result;
    }

    /// <summary>
    /// Pfad eines Treibers aus Win32_SystemDriver.PathName in einen normalen Pfad umwandeln
    /// („\SystemRoot\System32\…“, „System32\drivers\…“, „\??\C:\…“).
    /// </summary>
    public static string NormalizeDriverPath(string raw, string systemRoot)
    {
        string p = raw.Trim().Trim('"');
        if (p.StartsWith(@"\??\", StringComparison.Ordinal)) p = p[4..];
        if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(systemRoot, p[12..]);
        else if (p.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase) || p.StartsWith(@"SysWOW64\", StringComparison.OrdinalIgnoreCase))
            p = systemRoot.TrimEnd('\\') + "\\" + p;
        return p.Replace('/', '\\');
    }

    /// <summary>
    /// VM-Name aus dem Titel eines vmconnect-Fensters, z. B. „Dev auf PC1 - Verbindung mit virtuellem Computer“
    /// oder „Dev on PC1 - Virtual Machine Connection“.
    /// </summary>
    public static string? ParseVmConnectTitle(string? title, string machineName)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        int dash = title.LastIndexOf(" - ", StringComparison.Ordinal);
        string left = (dash > 0 ? title[..dash] : title).Trim();
        foreach (var host in new[] { machineName, "localhost", "." })
        {
            if (string.IsNullOrEmpty(host)) continue;
            if (!left.EndsWith(" " + host, StringComparison.OrdinalIgnoreCase)) continue;
            string rest = left[..^(host.Length + 1)].TrimEnd();
            int space = rest.LastIndexOf(' ');
            if (space > 0) return rest[..space].Trim();
        }
        return left.Length > 0 ? left : null;
    }
}
