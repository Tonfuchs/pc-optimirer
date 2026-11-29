using System.IO;
using PowerBaer.Budget;
using PowerBaer.Core;
using PowerBaer.Hardware;

namespace PowerBaer.Profiles;

public sealed class HardwareContext : IDisposable
{
    public PowerService Power { get; } = new();
    public MonitorService Monitors { get; } = new();
    public GpuService Gpu { get; } = new();
    public SensorService Sensors { get; } = new();
    public FpsLimitService Fps { get; } = new();
    public bool ReadOnly { get; init; }

    public void Dispose() => Sensors.Dispose();
}

public enum StepState { Ok, Uebersprungen, Fehler }

public sealed record StepResult(StepState State, string Text)
{
    public string Icon => State switch { StepState.Ok => "✔", StepState.Uebersprungen => "–", _ => "✖" };
    public override string ToString() => $"{Icon} {Text}";
}

/// <summary>Wendet ein Profil Schritt für Schritt an. Ein gescheiterter Schritt stoppt die übrigen nicht.</summary>
public sealed class ProfileApplier
{
    private readonly HardwareContext _hardware;
    private readonly AppSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProfileApplier(HardwareContext hardware, AppSettings settings)
    {
        _hardware = hardware;
        _settings = settings;
        Budget = new BudgetApplier(hardware, settings);
    }

    public BudgetApplier Budget { get; }

    public async Task<IReadOnlyList<StepResult>> ApplyAsync(PowerProfile profile)
    {
        var log = new List<StepResult>();
        if (_hardware.ReadOnly)
        {
            log.Add(new(StepState.Uebersprungen, "Nur-Lesen-Modus: Es wurde nichts verändert."));
            return log;
        }

        var cpuExternal = ControlPolicy.IsExternal(_settings, profile, ControlArea.CpuLeistung);
        var gpuExternal = ControlPolicy.IsExternal(_settings, profile, ControlArea.GpuLimit);
        var fansExternal = ControlPolicy.IsExternal(_settings, profile, ControlArea.Luefter);

        await _gate.WaitAsync();
        try
        {
            // Ein Profil ersetzt das Gesamtbudget. Erst zurückstellen, sonst bliebe der Deckel im alten Plan.
            log.AddRange(await Budget.LiftAsync(cpuExternal, gpuExternal));

            if (!cpuExternal) await Task.Run(() => ApplyPower(profile, log));
            else if (profile.PowerPlan is not null || profile.Cpu is not null)
                log.Add(new(StepState.Uebersprungen, "Energieplan und CPU: externes Tool hat Vorrang."));

            if (!gpuExternal) await ApplyGpuAsync(profile, log);
            else if (profile.GpuPowerPercent is not null)
                log.Add(new(StepState.Uebersprungen, "GPU-Limit: externes Tool hat Vorrang."));

            await Task.Run(() =>
            {
                ApplyMonitors(profile, log);
                ApplyFps(profile, log);
                if (!fansExternal) ApplyFans(profile, log);
                else
                {
                    // Gibt nur Ausgänge frei, die PowerBär selbst festgesetzt hatte.
                    _hardware.Sensors.RestoreAllFans();
                    log.Add(new(StepState.Uebersprungen, "Lüfter: externes Tool hat Vorrang."));
                }
            });
        }
        finally
        {
            _gate.Release();
        }
        foreach (var step in log) Log.Info($"[{profile.Name}] {step}");
        return log;
    }

    // Budget und Profilwechsel dürfen sich nicht überlappen.
    public async Task<IReadOnlyList<StepResult>> ApplyBudgetAsync(BudgetSplit split, bool cpuExternal, bool gpuExternal)
    {
        await _gate.WaitAsync();
        try { return await Budget.ApplyAsync(split, cpuExternal, gpuExternal); }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<StepResult>> LiftBudgetAsync(bool cpuExternal, bool gpuExternal)
    {
        await _gate.WaitAsync();
        try { return await Budget.LiftAsync(cpuExternal, gpuExternal); }
        finally { _gate.Release(); }
    }

    private static void Guard(List<StepResult> log, string label, Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            Log.Error(label, ex);
            log.Add(new(StepState.Fehler, $"{label}: {ex.Message}"));
        }
    }

    private void ApplyPower(PowerProfile profile, List<StepResult> log)
    {
        var power = _hardware.Power;
        if (profile.PowerPlan is { } wanted)
        {
            Guard(log, "Energieplan", () =>
            {
                var plans = power.GetPlans();
                // Viele Laptops mit Modern Standby kennen nur "Ausbalanciert".
                var target = plans.FirstOrDefault(p => p.Id == wanted) ?? plans.FirstOrDefault(p => p.Id == PowerService.Balanced);
                if (target is null)
                {
                    log.Add(new(StepState.Uebersprungen, "Kein passender Energieplan vorhanden, aktiver Plan bleibt."));
                    return;
                }
                power.SetActive(target.Id);
                var note = target.Id == wanted ? "" : " (Ersatz, der vorgesehene Plan fehlt)";
                log.Add(new(StepState.Ok, $"Energieplan „{target.Name}“{note}"));
            });
        }

        if (profile.Cpu is { } cpu)
        {
            Guard(log, "CPU-Leistungszustand", () =>
            {
                if (power.GetActiveId() is not { } active) throw new InvalidOperationException("Aktiver Energieplan unbekannt.");
                power.SetCpuLimits(active, cpu);
                log.Add(new(StepState.Ok, $"CPU Netz {cpu.MinAc}–{cpu.MaxAc} %, Akku {cpu.MinDc}–{cpu.MaxDc} %"));
            });
        }
    }

    private async Task ApplyGpuAsync(PowerProfile profile, List<StepResult> log)
    {
        if (profile.GpuPowerPercent is not { } percent) return;
        try
        {
            var gpus = await _hardware.Gpu.QueryNvidiaAsync();
            if (gpus.Count == 0)
            {
                log.Add(new(StepState.Uebersprungen, "GPU-Limit: keine steuerbare NVIDIA-GPU gefunden."));
                return;
            }
            foreach (var gpu in gpus)
            {
                if (!gpu.CanSetPowerLimit)
                {
                    log.Add(new(StepState.Uebersprungen, $"{gpu.Name}: Power-Limit vom Hersteller gesperrt."));
                    continue;
                }
                var watts = PowerProfile.ResolveGpuWatts(percent, gpu.MinLimit!.Value, gpu.MaxLimit!.Value, gpu.DefaultLimit!.Value);
                var error = await _hardware.Gpu.SetPowerLimitAsync(gpu, watts);
                log.Add(error is null
                    ? new(StepState.Ok, $"{gpu.Name}: Power-Limit {watts:0} W")
                    : new(StepState.Fehler, $"{gpu.Name}: {error}"));
            }
        }
        catch (Exception ex)
        {
            Log.Error("GPU-Limit", ex);
            log.Add(new(StepState.Fehler, $"GPU-Limit: {ex.Message}"));
        }
    }

    private void ApplyMonitors(PowerProfile profile, List<StepResult> log)
    {
        if (profile.RefreshMode == RefreshMode.Unveraendert && profile.Brightness is null && profile.Monitors.Count == 0) return;

        foreach (var monitor in _hardware.Monitors.Scan())
        {
            Guard(log, monitor.Name, () =>
            {
                var own = profile.Monitors.FirstOrDefault(m => m.MonitorId == monitor.StableId);

                var rate = own?.RefreshRate is { } r
                    ? PowerProfile.ResolveRefreshRate(monitor.SupportedRates, RefreshMode.Fest, r)
                    : PowerProfile.ResolveRefreshRate(monitor.SupportedRates, profile.RefreshMode, profile.RefreshRate);
                if (rate is { } hz && hz != monitor.RefreshRate)
                {
                    var error = _hardware.Monitors.SetRefreshRate(monitor.DeviceName, hz);
                    log.Add(error is null
                        ? new(StepState.Ok, $"{monitor.Name}: {hz} Hz")
                        : new(StepState.Fehler, $"{monitor.Name}: {error}"));
                }

                if ((own?.Brightness ?? profile.Brightness) is { } brightness)
                {
                    if (monitor.BrightnessMethod == BrightnessMethod.None)
                        log.Add(new(StepState.Uebersprungen, $"{monitor.Name}: Helligkeit nicht steuerbar (kein DDC/CI)."));
                    else
                    {
                        var ok = _hardware.Monitors.SetBrightness(monitor, brightness);
                        if (!ok)
                        {
                            // Nach einem Hz-Wechsel braucht der Monitor manchmal kurz.
                            Thread.Sleep(1500);
                            ok = _hardware.Monitors.SetBrightness(monitor, brightness);
                        }
                        log.Add(ok
                            ? new(StepState.Ok, $"{monitor.Name}: Helligkeit {brightness} %")
                            : new(StepState.Fehler, $"{monitor.Name}: Helligkeit wurde nicht übernommen."));
                    }
                }
            });
        }
    }

    // Merkt sich, ob die aktuelle RTSS-Grenze von uns stammt, damit eigene RTSS-Werte erhalten bleiben.
    private static string FpsMarker => AppPaths.File("fps-gesetzt");

    private void ApplyFps(PowerProfile profile, List<StepResult> log)
    {
        var wanted = profile.FpsLimit ?? (File.Exists(FpsMarker) ? 0 : (int?)null);
        if (wanted is not { } fps) return;
        Guard(log, "FPS-Grenze", () =>
        {
            if (!_hardware.Fps.CanControl)
            {
                if (fps > 0) log.Add(new(StepState.Uebersprungen, "FPS-Grenze: " + _hardware.Fps.StatusText));
                return;
            }
            var error = _hardware.Fps.SetLimit(fps);
            if (error is not null)
            {
                log.Add(new(StepState.Fehler, "FPS-Grenze: " + error));
                return;
            }
            if (fps > 0)
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                File.WriteAllText(FpsMarker, "");
            }
            else File.Delete(FpsMarker);

            var note = _hardware.Fps.IsRunning ? "" : " (greift, sobald RTSS läuft)";
            log.Add(new(StepState.Ok, (fps > 0 ? $"FPS-Grenze {fps} über RTSS" : "FPS-Grenze aufgehoben") + note));
        });
    }

    private void ApplyFans(PowerProfile profile, List<StepResult> log)
    {
        Guard(log, "Lüfter", () =>
        {
            var sensors = _hardware.Sensors;
            sensors.RestoreAllFans();
            if (profile.FanPercent is null && profile.Fans.Count == 0) return;

            var channels = sensors.Read().Fans;
            var count = 0;
            foreach (var fan in channels)
            {
                int? percent = profile.Fans.TryGetValue(fan.Id, out var own) ? own : profile.FanPercent;
                if (percent is { } value && sensors.SetFan(fan.Id, value)) count++;
            }
            log.Add(count > 0
                ? new(StepState.Ok, $"{count} Lüfterausgänge fest eingestellt")
                : new(StepState.Uebersprungen, "Lüfter: Dieses Gerät gibt keine Steuerung frei."));
        });
    }

    /// <summary>Hält den momentanen Zustand des PCs als neues Profil fest.</summary>
    public async Task<PowerProfile> CaptureAsync(string name)
    {
        var profile = new PowerProfile { Name = name };
        var gpus = await _hardware.Gpu.QueryNvidiaAsync();
        if (gpus.FirstOrDefault(g => g.CanSetPowerLimit && g.Limit is not null) is { } gpu)
            profile.GpuPowerPercent = (int)Math.Round(gpu.Limit!.Value / gpu.DefaultLimit!.Value * 100);

        await Task.Run(() =>
        {
            if (_hardware.Power.GetActiveId() is { } active)
            {
                profile.PowerPlan = active;
                profile.Cpu = _hardware.Power.GetCpuLimits(active);
            }
            profile.Monitors = _hardware.Monitors.Scan()
                .Select(m => new MonitorSetting { MonitorId = m.StableId, RefreshRate = m.RefreshRate, Brightness = m.Brightness })
                .ToList();
            profile.Fans = _hardware.Sensors.Read().Fans
                .Where(f => f.IsManual && f.Percent is not null)
                .ToDictionary(f => f.Id, f => (int)Math.Round(f.Percent!.Value));
        });
        profile.Sanitize();
        return profile;
    }
}
