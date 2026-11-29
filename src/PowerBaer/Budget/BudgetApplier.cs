using PowerBaer.Core;
using PowerBaer.Hardware;
using PowerBaer.Profiles;

namespace PowerBaer.Budget;

/// <summary>Werte von vor dem Budget.</summary>
public sealed class BudgetRestore
{
    public Guid? PlanId { get; set; }
    public CpuLimits? Cpu { get; set; }
    /// <summary>GPU-Index auf Watt.</summary>
    public Dictionary<int, double> Gpus { get; set; } = new();
}

/// <summary>Schreibt eine Budget-Aufteilung auf die Hardware und nimmt sie wieder zurück.</summary>
public sealed class BudgetApplier
{
    private readonly HardwareContext _hardware;
    private readonly AppSettings _settings;

    public BudgetApplier(HardwareContext hardware, AppSettings settings)
    {
        _hardware = hardware;
        _settings = settings;
    }

    /// <summary>
    /// Der CPU-Wert deckelt nur: War vorher schon weniger eingestellt, bleibt es dabei.
    /// Das Minimum wird gesenkt, sonst hielte z. B. "100/100" die CPU oben fest.
    /// </summary>
    internal static CpuLimits CapCpu(CpuLimits before, int percent)
    {
        var maxAc = Math.Min(before.MaxAc, percent);
        var maxDc = Math.Min(before.MaxDc, percent);
        return new CpuLimits(Math.Min(before.MinAc, 5), maxAc, Math.Min(before.MinDc, 5), maxDc);
    }

    public async Task<IReadOnlyList<StepResult>> ApplyAsync(BudgetSplit split, bool cpuExternal, bool gpuExternal)
    {
        var log = new List<StepResult>();
        if (_hardware.ReadOnly)
        {
            log.Add(new(StepState.Uebersprungen, "Nur-Lesen-Modus: Es wurde nichts verändert."));
            return log;
        }

        var restore = _settings.BudgetRestore ?? new BudgetRestore();

        if (split.CpuPercent is { } percent && !cpuExternal)
        {
            try
            {
                var plan = _hardware.Power.GetActiveId() ?? throw new InvalidOperationException("Aktiver Energieplan unbekannt.");
                // Wurde der Plan gewechselt, bekommt der alte zuerst seine Werte zurück.
                if (restore is { PlanId: { } old, Cpu: { } oldCpu } && old != plan)
                {
                    _hardware.Power.SetCpuLimits(old, oldCpu);
                    (restore.PlanId, restore.Cpu) = (null, null);
                }
                if (restore.Cpu is null)
                {
                    restore.Cpu = _hardware.Power.GetCpuLimits(plan)
                                  ?? throw new InvalidOperationException("CPU-Werte des Plans sind nicht lesbar.");
                    restore.PlanId = plan;
                    // Vor dem Schreiben sichern, damit auch nach einem Absturz zurückgestellt werden kann.
                    Remember(restore, split.Budget);
                }
                var limits = CapCpu(restore.Cpu, percent);
                _hardware.Power.SetCpuLimits(plan, limits);
                var note = limits.MaxAc < percent
                    ? $". Der Plan war schon vorher auf {restore.Cpu.MaxAc} % begrenzt, das Budget hebt nichts an"
                    : "";
                log.Add(new(StepState.Ok, $"CPU maximal {limits.MaxAc} % (Netz){note}"));
            }
            catch (Exception ex)
            {
                Log.Error("Budget CPU", ex);
                log.Add(new(StepState.Fehler, "CPU: " + ex.Message));
            }
        }
        else if (cpuExternal)
            log.Add(new(StepState.Uebersprungen, "CPU: externes Tool hat Vorrang."));

        if (!gpuExternal && split.Gpus.Count > 0)
        {
            var current = await _hardware.Gpu.QueryNvidiaAsync();
            foreach (var target in split.Gpus)
            {
                var gpu = current.FirstOrDefault(g => g.Index == target.Index);
                if (gpu is null)
                {
                    log.Add(new(StepState.Fehler, $"{target.Name}: nicht mehr erreichbar."));
                    continue;
                }
                if (!restore.Gpus.ContainsKey(gpu.Index) && gpu.Limit is { } before)
                {
                    restore.Gpus[gpu.Index] = before;
                    Remember(restore, split.Budget);
                }
                var error = await _hardware.Gpu.SetPowerLimitAsync(gpu, target.Watts);
                log.Add(error is null
                    ? new(StepState.Ok, $"{gpu.Name}: Power-Limit {target.Watts:0} W")
                    : new(StepState.Fehler, $"{gpu.Name}: {error}"));
            }
        }
        else if (gpuExternal)
            log.Add(new(StepState.Uebersprungen, "GPU: externes Tool hat Vorrang."));

        if (log.Any(r => r.State == StepState.Ok)) Remember(restore, split.Budget);
        foreach (var step in log) Log.Info($"[Budget {split.Budget} W] {step}");
        return log;
    }

    /// <summary>Stellt die alten Werte wieder her. Abgegebene Bereiche bleiben unangetastet.</summary>
    public async Task<IReadOnlyList<StepResult>> LiftAsync(bool cpuExternal, bool gpuExternal)
    {
        var log = new List<StepResult>();
        if (_hardware.ReadOnly || _settings.BudgetRestore is not { } restore) return log;
        var failed = false;

        if (!cpuExternal && restore is { PlanId: { } plan, Cpu: { } cpu })
        {
            try
            {
                _hardware.Power.SetCpuLimits(plan, cpu);
                (restore.PlanId, restore.Cpu) = (null, null);
                log.Add(new(StepState.Ok, "Budget aufgehoben: CPU-Werte wiederhergestellt"));
            }
            catch (Exception ex)
            {
                Log.Error("Budget CPU aufheben", ex);
                log.Add(new(StepState.Fehler, "CPU: " + ex.Message));
                failed = true;
            }
        }

        if (!gpuExternal && restore.Gpus.Count > 0)
        {
            var current = await _hardware.Gpu.QueryNvidiaAsync();
            foreach (var (index, watts) in restore.Gpus.ToList())
            {
                var gpu = current.FirstOrDefault(g => g.Index == index);
                var error = gpu is null ? "GPU nicht erreichbar" : await _hardware.Gpu.SetPowerLimitAsync(gpu, watts);
                if (error is null)
                {
                    restore.Gpus.Remove(index);
                    log.Add(new(StepState.Ok, $"Budget aufgehoben: GPU-Limit wieder {watts:0} W"));
                }
                else
                {
                    log.Add(new(StepState.Fehler, "GPU: " + error));
                    failed = true;
                }
            }
        }

        // Nur nach einem Fehler bleiben die Altwerte für einen zweiten Versuch stehen.
        if (!failed) _settings.BudgetRestore = null;
        _settings.PowerBudgetWatts = null;
        _settings.Save();
        foreach (var step in log) Log.Info($"[Budget] {step}");
        return log;
    }

    /// <summary>Nach einer Abgabe gehören diese Werte dem anderen Programm und werden nicht zurückgeschrieben.</summary>
    public void Forget(ControlArea area)
    {
        if (_settings.BudgetRestore is not { } restore) return;
        if (area == ControlArea.CpuLeistung) (restore.PlanId, restore.Cpu) = (null, null);
        else if (area == ControlArea.GpuLimit) restore.Gpus.Clear();
        if (restore.Cpu is null && restore.Gpus.Count == 0)
        {
            _settings.BudgetRestore = null;
            _settings.PowerBudgetWatts = null;
        }
        _settings.Save();
    }

    private void Remember(BudgetRestore restore, int budget)
    {
        _settings.BudgetRestore = restore;
        _settings.PowerBudgetWatts = budget;
        _settings.Save();
    }
}
