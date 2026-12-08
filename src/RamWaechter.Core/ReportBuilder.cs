using System.Text;

namespace RamWaechter.Core;

/// <summary>Textbericht zum Kopieren/Speichern (z. B. für ein Forum oder den Kollegen von der IT).</summary>
public static class ReportBuilder
{
    public static string Build(
        SystemSample s,
        Verdict ram,
        Verdict paging,
        IReadOnlyList<BreakdownItem> breakdown,
        IReadOnlyList<AppGroup> groups,
        MemoryHardware? hw,
        UpgradeAdvice? upgrade,
        PagefileInfo pf,
        CauseReport? causes = null,
        BootStatus? boot = null,
        ActionPlan? plan = null,
        IReadOnlyList<FactSection>? facts = null,
        KernelTrend? trend = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"RamWächter-Bericht vom {s.Time.ToString("dd.MM.yyyy HH:mm", Fmt.De)}");
        sb.AppendLine(new string('=', 50));
        sb.AppendLine();

        sb.AppendLine("Bremst der RAM?  " + ram.Headline);
        foreach (var r in ram.Reasons) sb.AppendLine("  - " + r);
        sb.AppendLine();

        if (plan is not null && plan.Items.Count > 0)
        {
            sb.AppendLine("Was tun?");
            foreach (var (owner, title) in new[] { (ActionOwner.Self, "Das kannst du tun"), (ActionOwner.Others, "Nur IT / Hersteller"), (ActionOwner.Fine, "Ist normal, nichts tun") })
            {
                var items = plan.Of(owner).ToList();
                if (items.Count == 0) continue;
                sb.AppendLine("  " + title + ":");
                foreach (var i in items)
                    sb.AppendLine($"    - {i.Title}: {i.Detail}" + (i.Effect.Length > 0 ? $" [{i.Effect}]" : ""));
            }
            sb.AppendLine();
        }

        if (boot is not null)
        {
            sb.AppendLine("Neustart: " + boot.Headline);
            foreach (var f in boot.Facts) sb.AppendLine("  - " + f);
            sb.AppendLine();
        }

        if (causes is not null && causes.Causes.Count > 0)
        {
            sb.Append(causes.ToText());
            sb.AppendLine();
        }

        if (trend is not null && trend.Tags.Count > 0)
        {
            sb.AppendLine($"Kernel-Verlauf ({trend.PointsTotal} Messungen, {trend.Sessions.Count} Windows-Sitzung(en))");
            foreach (var t in trend.Tags.Take(8)) sb.AppendLine($"  {t.Tag}: {Fmt.Bytes(t.Now)}, {t.Verdict}");
            foreach (var se in trend.Sessions.TakeLast(5))
                sb.AppendLine($"  Sitzung ab {Fmt.Date(se.Start)}: {se.Points} Messungen bis {Fmt.Date(se.LastPoint)}, nicht auslagerbar max. {Fmt.Bytes(se.MaxNonPaged)}");
            sb.AppendLine();
        }

        sb.AppendLine("Aufteilung des RAM");
        foreach (var b in breakdown.Where(b => b.Bytes > 0))
            sb.AppendLine($"  {b.Label,-24} {Fmt.Bytes(b.Bytes),10}");
        sb.AppendLine();

        sb.AppendLine("Größte Verbraucher");
        foreach (var g in groups.Take(15))
        {
            string kind = g.Known?.KindLabel is { Length: > 0 } k ? $"  [{k}]" : "";
            string hidden = g.HiddenBytes > 0 ? $" (davon {Fmt.Bytes(g.HiddenBytes)} {g.HiddenLabel})" : "";
            sb.AppendLine($"  {Fmt.Bytes(g.TotalRam),10}  {g.Name}{hidden}{kind}");
            foreach (var n in g.Notes) sb.AppendLine("              · " + n);
        }
        sb.AppendLine();

        sb.AppendLine("Auslagerung: " + paging.Headline);
        foreach (var r in paging.Reasons) sb.AppendLine("  - " + r);
        foreach (var f in pf.Files)
            sb.AppendLine($"  {f.Path}: {Fmt.Bytes(f.CurrentUsageBytes)} belegt von {Fmt.Bytes(f.AllocatedBytes)}, Spitze {Fmt.Bytes(f.PeakUsageBytes)}");
        sb.AppendLine();

        if (hw is not null)
        {
            sb.AppendLine($"Hardware: {hw.SystemName} / {hw.Board}");
            sb.AppendLine($"  Steckplätze: {hw.Modules.Count} belegt von {hw.SlotCount}, max. {Fmt.Bytes(hw.MaxCapacity)}");
            foreach (var m in hw.Modules)
                sb.AppendLine($"  {m.Slot} ({m.Bank}): {Fmt.Bytes(m.Capacity)} {m.TypeName} {m.FormFactorName}, {m.ConfiguredSpeed}/{m.Speed} MT/s, {m.Manufacturer.Trim()} {m.PartNumber.Trim()}");
            var ch = Hardware.AnalyzeChannels(hw);
            sb.AppendLine($"  Kanalmodus: {ch.Mode}");
            foreach (var n in ch.Notes) sb.AppendLine("  - " + n);
            sb.AppendLine();
        }

        if (upgrade is not null)
        {
            sb.AppendLine("Upgrade: " + upgrade.Headline);
            foreach (var r in upgrade.Reasons) sb.AppendLine("  - " + r);
            foreach (var o in upgrade.Options) sb.AppendLine("  > " + o);
            foreach (var c in upgrade.Caveats) sb.AppendLine("  ! " + c);
        }

        if (facts is not null && facts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Steckbrief (alle Zahlen)");
            sb.AppendLine(new string('-', 50));
            sb.Append(FactSheet.ToText(facts));
        }
        return sb.ToString();
    }
}
