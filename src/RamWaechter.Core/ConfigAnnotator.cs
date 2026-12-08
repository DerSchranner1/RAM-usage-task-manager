namespace RamWaechter.Core;

/// <summary>Trägt gelesene Einstellungen (Limits) in die App-Gruppen ein.</summary>
public static class ConfigAnnotator
{
    /// <summary>Vorschlag für „max server memory“ auf einem Arbeitsplatz-PC: 1/8 des RAM, 2–8 GB.</summary>
    public static long SuggestSqlLimitMb(ulong totalRam)
    {
        double gb = Math.Clamp(Math.Floor(totalRam / (double)(1UL << 30) / 8), 2, 8);
        return (long)gb * 1024;
    }

    public static void Apply(IReadOnlyList<AppGroup> groups, Insights ins, ulong totalRam)
    {
        foreach (var g in groups)
        {
            switch (g.Key)
            {
                case AppCatalog.SqlServerKey: Sql(g, ins); break;
                case AppCatalog.WslKey: Wsl(g, ins, totalRam); break;
                case "docker": Docker(g, ins); break;
                case AppCatalog.HyperVKey: HyperV(g, ins); break;
            }
            var jvm = ins.Jvm.Where(j => j.AppKey == g.Key).ToList();
            foreach (var j in jvm)
                g.Settings.Add($"Java-Obergrenze von {j.Process}: -Xmx {Fmt.Bytes(j.Xmx)} (aus {j.Source}).");
            if (jvm.Count > 0 && g.LimitLabel is null)
                g.LimitLabel = "Xmx " + string.Join(" / ", jvm.Select(j => Fmt.Bytes(j.Xmx)).Distinct());
            g.Norm = AppNorms.Evaluate(g, totalRam, ins);
        }
    }

    private static void Sql(AppGroup g, Insights ins)
    {
        foreach (var c in ins.Sql)
        {
            if (c.Error is not null)
            {
                g.Settings.Add($"Instanz {c.Instance}: Limit nicht lesbar ({c.Error}).");
                continue;
            }
            if (c.MaxServerMemoryMb is long max)
            {
                if (c.HasLimit)
                    g.Settings.Add($"Instanz {c.Instance}: „max server memory“ = {Fmt.Num(max)} MB ({Fmt.Bytes((ulong)max << 20)}).");
                else
                {
                    g.Settings.Add($"Instanz {c.Instance}: „max server memory“ = {Fmt.Num(max)} MB, also kein Limit (Standard). SQL Server darf fast den ganzen RAM nehmen.");
                    g.MissingLimit = true;
                }
            }
            if (c.MinServerMemoryMb is long min && min > 0)
                g.Settings.Add($"Instanz {c.Instance}: „min server memory“ = {Fmt.Num(min)} MB. So viel gibt SQL Server nie wieder her.");
            if (c.PhysicalInUse is ulong used)
                g.Settings.Add($"Instanz {c.Instance}: belegt laut SQL Server selbst {Fmt.Bytes(used)} physischen RAM.");
            if (c.LockedPages is ulong locked && locked > 0)
                g.Settings.Add($"Instanz {c.Instance}: {Fmt.Bytes(locked)} davon sind gesperrte Seiten („Lock Pages in Memory“), im Task-Manager unsichtbar.");
        }

        var readable = ins.Sql.Where(c => c.Error is null && c.MaxServerMemoryMb is not null).ToList();
        if (readable.Count > 0)
            g.LimitLabel = string.Join(" / ", readable.Select(c => c.HasLimit ? "max " + Fmt.Bytes((ulong)c.MaxServerMemoryMb!.Value << 20) : "⚠ kein Limit"));
        else if (g.Notes.Any(n => n.Contains("kein Limit")))
        {
            g.LimitLabel = "⚠ vermutlich kein Limit";
            g.MissingLimit = true;
        }
    }

    private static void Wsl(AppGroup g, Insights ins, ulong totalRam)
    {
        if (ins.Wsl is not { } w) return;
        if (w.Memory is ulong m)
        {
            g.Settings.Add($".wslconfig: memory={Fmt.Bytes(m)} (Obergrenze für WSL 2).");
            g.LimitLabel = "max " + Fmt.Bytes(m);
        }
        else
        {
            g.Settings.Add((w.FileExists ? ".wslconfig ohne „memory=“" : "Keine .wslconfig") +
                           $": WSL 2 darf bis zu 50 % des RAM nehmen, hier {Fmt.Bytes(totalRam / 2)}.");
            g.LimitLabel = "⚠ kein Limit (50 %)";
            g.MissingLimit = true;
        }
        if (w.Swap is ulong s) g.Settings.Add($".wslconfig: swap={Fmt.Bytes(s)}.");
        g.Settings.Add(w.AutoMemoryReclaim is { Length: > 0 } r
            ? $".wslconfig: autoMemoryReclaim={r} (gibt ungenutzten Linux-Cache an Windows zurück)."
            : "autoMemoryReclaim ist nicht gesetzt: Linux behält seinen Dateicache, vmmem schrumpft kaum.");
    }

    private static void Docker(AppGroup g, Insights ins)
    {
        if (ins.Docker is not { } d) return;
        if (d.WslEngine == true)
        {
            g.Settings.Add("Docker nutzt WSL 2. Das Speicherlimit kommt aus .wslconfig, die Container zählen bei „WSL 2 / Docker“ (vmmem).");
            g.LimitLabel = "über .wslconfig";
        }
        else if (d.Memory is ulong m)
        {
            g.Settings.Add($"Docker-VM (Hyper-V-Backend): Speicher {Fmt.Bytes(m)} (Settings → Resources).");
            g.LimitLabel = "VM " + Fmt.Bytes(m);
        }
    }

    private static void HyperV(AppGroup g, Insights ins)
    {
        var vms = ins.HyperV.Vms.Where(v => v.State == "läuft").ToList();
        foreach (var v in vms)
            g.Settings.Add($"VM „{v.Name}“: {v.ConfigText}" + (v.AssignedBytes is ulong a ? $", gerade zugewiesen {Fmt.Bytes(a)}." : "."));
        if (vms.Count > 0)
        {
            int stat = vms.Count(v => v.DynamicMemory == false);
            g.LimitLabel = $"{vms.Count} VM(s)" + (stat > 0 ? $", {stat} statisch" : ", dynamisch");
        }
        else if (ins.HyperV.ClassicRunning > 0 && g.HiddenBytes == 0)
            g.LimitLabel = "RAM nur als Admin lesbar";
    }
}
