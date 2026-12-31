using PowerBaer.Hardware;

namespace PowerBaer.Budget;

public enum BudgetLevel { Gruen, Gelb, Rot }

public sealed record Assessment(BudgetLevel Level, string Headline, string Text, int Recommended, int Minimum);

/// <summary>Momentaner Verbrauch. Estimated nennt die Teile, die nicht gemessen sind.</summary>
public sealed record LiveDraw(double Cpu, double Gpu, double Rest, bool CpuEstimated, bool GpuEstimated)
{
    public double Total => Cpu + Gpu + Rest;

    /// <summary>Nur gesetzt, wenn CPU und GPU gemessen sind. Eine Schätzung darf die Ampel nicht verschieben.</summary>
    public double? MeasuredTotal => CpuEstimated || GpuEstimated ? null : Total;
}

public static class BudgetAdvisor
{
    private static double CpuIdle(CpuClass cpu) => Math.Max(5, cpu.MaxWatts * 0.1);

    public static LiveDraw Measure(BudgetHardware hardware, double? cpuPower, double? cpuLoad, double? gpuPower, double? gpuLoad,
        double? gpuFallback = null)
    {
        var idle = CpuIdle(hardware.Cpu);
        var cpu = cpuPower ?? idle + Math.Clamp(cpuLoad ?? 5, 0, 100) / 100 * Math.Max(0, hardware.Cpu.MaxWatts * 0.75 - idle);
        var full = hardware.GpuFull;
        var ceiling = GpuCeiling(hardware);
        var measured = gpuPower <= ceiling ? gpuPower : gpuFallback <= ceiling ? gpuFallback : null;
        var gpu = measured ?? (full <= 0 ? 0 : 15 + Math.Clamp(gpuLoad ?? 0, 0, 100) / 100 * Math.Max(0, full * 0.9 - 15));
        return new LiveDraw(cpu, gpu, hardware.RestWatts, cpuPower is null, measured is null && full > 0);
    }

    /// <summary>
    /// Mehr als das anderthalbfache Maximal-Limit ist ein Messfehler. Geht nur, wenn jede Karte ein
    /// Limit meldet; die Wattzahl anderer Grafikkarten ist geschätzt und taugt nicht als Grenze.
    /// </summary>
    private static double GpuCeiling(BudgetHardware hardware) =>
        hardware.FixedGpuWatts == 0 && hardware.Gpus.Count > 0 && hardware.Gpus.All(g => g.MaxLimit is > 0)
            ? hardware.Gpus.Sum(g => g.MaxLimit!.Value) * 1.5
            : double.MaxValue;

    /// <summary>Geschätzter Bedarf: ab "Recommended" läuft es flüssig, unter "Minimum" wird stark gedrosselt.</summary>
    public static (int Recommended, int Minimum) Demand(BudgetHardware hardware, Activity activity)
    {
        double cpu = hardware.Cpu.MaxWatts, gpu = hardware.GpuFull;
        var idleCpu = CpuIdle(hardware.Cpu);
        double idleGpu = gpu > 0 ? 15 : 0;
        double rec, min;

        if (activity.Gaming)
        {
            // Ohne eigene Grafikkarte steckt die Grafik im CPU-Paket.
            (rec, min) = gpu > 0 ? (0.45 * cpu + 0.85 * gpu, 0.3 * cpu + 0.65 * gpu) : (0.8 * cpu, 0.5 * cpu);
            if (activity.Streaming) { rec += 0.15 * cpu; min += 0.1 * cpu; }
        }
        else if (activity.Rendering)
            (rec, min) = (0.85 * cpu + 0.7 * gpu, 0.5 * cpu + 0.4 * gpu);
        else if (activity.Streaming)
            (rec, min) = (0.5 * cpu + Math.Max(idleGpu, 0.35 * gpu), 0.35 * cpu + Math.Max(idleGpu, 0.25 * gpu));
        else if (activity.Browsing)
            (rec, min) = (0.18 * cpu + idleGpu + 5, idleCpu + idleGpu);
        else
            (rec, min) = (idleCpu + idleGpu + 10, idleCpu + idleGpu);

        return (PowerModel.RoundUp(rec + hardware.RestWatts), PowerModel.RoundUp(min + hardware.RestWatts));
    }

    public static Assessment Assess(int budget, BudgetHardware hardware, Activity activity, double? liveTotal)
    {
        var (recommended, minimum) = Demand(hardware, activity);
        // Verbraucht der PC gerade mehr als geschätzt, zählt die Messung.
        if (liveTotal is { } live) recommended = Math.Max(recommended, PowerModel.RoundUp(live * 1.05));

        var now = activity.Description;
        if (budget >= recommended)
        {
            var heavy = activity.Gaming || activity.Rendering || activity.Streaming;
            return new Assessment(BudgetLevel.Gruen, "Läuft flüssig",
                heavy
                    ? $"Für deinen aktuellen Betrieb ({now}) sollten {budget} W reichen. Geschätzt nötig sind ab {recommended} W."
                    : $"Für deinen aktuellen Betrieb ({now}) reichen {budget} W problemlos aus.",
                recommended, minimum);
        }
        if (budget >= minimum)
            return new Assessment(BudgetLevel.Gelb, "Kann knapp werden",
                $"Aktuell: {now}. Mit {budget} W läuft es voraussichtlich, bei Lastspitzen drosselt der PC aber. " +
                $"Empfohlen sind mindestens {recommended} W.",
                recommended, minimum);

        var heavyNow = activity.Gaming ? "ein Spiel oder eine 3D-Last" : activity.Rendering ? "eine rechenintensive Aufgabe"
            : activity.Streaming ? "ein Streaming-Programm" : null;
        return new Assessment(BudgetLevel.Rot, "Hier wird es haken!",
            (heavyNow is null ? $"Aktuell: {now}." : $"Es läuft gerade {heavyNow} ({now}),") +
            (heavyNow is null ? $" Selbst dafür sind {budget} W zu wenig" : $" aber das Gesamt-Limit steht auf {budget} W. Hier wird es ruckeln oder stark drosseln") +
            $" (Empfehlung: mind. {recommended} W).",
            recommended, minimum);
    }

    public static string Describe(BudgetSplit split, BudgetHardware hardware, bool cpuExternal, bool gpuExternal)
    {
        var lines = new List<string>();
        if (split.CpuPercent is { } percent)
            lines.Add($"CPU: ca. {split.CpuWatts} W, umgesetzt als maximaler Leistungszustand {percent} %");
        else if (cpuExternal)
            lines.Add($"CPU: externes Tool, PowerBär rechnet mit {split.CpuReserve} W");

        foreach (var gpu in split.Gpus) lines.Add($"{gpu.Name}: Power-Limit {gpu.Watts:0} W");
        if (split.Gpus.Count == 0)
        {
            if (gpuExternal && hardware.Gpus.Count > 0)
                lines.Add($"GPU: externes Tool, PowerBär rechnet mit dem dort gesetzten Limit ({split.GpuReserve} W)");
            else if (hardware.FixedGpuWatts > 0)
                lines.Add($"GPU: nicht einstellbar, angenommen sind {hardware.FixedGpuWatts} W");
        }
        else if (hardware.FixedGpuWatts > 0)
            lines.Add($"Weitere GPU ohne Regler: angenommen sind {hardware.FixedGpuWatts} W");

        lines.Add($"Rest (Mainboard, RAM, Laufwerke, Lüfter): geschätzt {hardware.RestWatts} W");
        if (!split.Reachable)
            lines.Add($"Als Obergrenze unter Volllast sind hier nur etwa {split.LowestReachable} W erreichbar. " +
                      "Darunter stellt PowerBär alles Regelbare auf das Minimum.");
        return string.Join("\n", lines);
    }
}
