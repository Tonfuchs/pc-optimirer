using PowerBaer.Core;
using PowerBaer.Hardware;
using PowerBaer.Profiles;

namespace PowerBaer.UI.ViewModels;

public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Arbeitskopie eines Profils. Jeder Abschnitt hat einen Schalter "ändern ja/nein".</summary>
public sealed class ProfileEditor : Observable
{
    private readonly PowerProfile _source;

    public ProfileEditor(PowerProfile profile, IEnumerable<PowerPlan> plans)
    {
        _source = profile;
        Name = profile.Name;
        Mood = Moods.First(m => m.Value == profile.Mood);

        var planOptions = new List<Option<Guid?>> { new(null, "nicht ändern") };
        planOptions.AddRange(plans.Select(p => new Option<Guid?>(p.Id, p.Name)));
        if (profile.PowerPlan is { } id && planOptions.All(o => o.Value != id))
            planOptions.Add(new(id, "auf diesem PC nicht vorhanden"));
        Plans = planOptions;
        Plan = planOptions.First(o => o.Value == profile.PowerPlan);

        SetCpu = profile.Cpu is not null;
        var cpu = profile.Cpu ?? new CpuLimits(5, 100, 5, 100);
        (MinAc, MaxAc, MinDc, MaxDc) = (cpu.MinAc, cpu.MaxAc, cpu.MinDc, cpu.MaxDc);

        SetGpu = profile.GpuPowerPercent is not null;
        GpuMaximum = profile.GpuPowerPercent >= PowerProfile.GpuMaximum;
        GpuPercent = GpuMaximum ? 100 : profile.GpuPowerPercent ?? 100;

        Refresh = RefreshModes.First(m => m.Value == profile.RefreshMode);
        RefreshRate = profile.RefreshRate;

        SetBrightness = profile.Brightness is not null;
        Brightness = profile.Brightness ?? 70;

        SetFps = profile.FpsLimit is not null;
        Fps = profile.FpsLimit ?? 60;

        SetFan = profile.FanPercent is not null;
        FanPercent = profile.FanPercent ?? 50;

        KeepMonitorValues = profile.Monitors.Count > 0;
        KeepFanValues = profile.Fans.Count > 0;

        FanOwner = Owners.First(o => o.Value == profile.FansExternal);
        GpuOwner = Owners.First(o => o.Value == profile.GpuExternal);
        CpuOwner = Owners.First(o => o.Value == profile.CpuExternal);
    }

    /// <summary>true = externes Tool hat Vorrang.</summary>
    public static IReadOnlyList<Option<bool>> Owners { get; } = new Option<bool>[]
    {
        new(false, "wie global eingestellt"),
        new(true, "externes Tool hat Vorrang")
    };

    public Option<bool> FanOwner { get; set; }
    public Option<bool> GpuOwner { get; set; }
    public Option<bool> CpuOwner { get; set; }

    public static IReadOnlyList<Option<ProfileMood>> Moods { get; } = new Option<ProfileMood>[]
    {
        new(ProfileMood.Eigen, "Bastelbär"),
        new(ProfileMood.Eco, "Schlafbär (Eco)"),
        new(ProfileMood.Balanced, "Teebär (Balanced)"),
        new(ProfileMood.Leistung, "Kraftbär (Leistung)")
    };

    public static IReadOnlyList<Option<RefreshMode>> RefreshModes { get; } = new Option<RefreshMode>[]
    {
        new(RefreshMode.Unveraendert, "nicht ändern"),
        new(RefreshMode.Hoechste, "höchste verfügbare"),
        new(RefreshMode.Fest, "fester Wert (nächstmöglicher)")
    };

    public IReadOnlyList<Option<Guid?>> Plans { get; }
    public string Name { get; set; }
    public Option<ProfileMood> Mood { get; set; }
    public Option<Guid?> Plan { get; set; }
    public bool SetCpu { get; set; }
    public int MinAc { get; set; }
    public int MaxAc { get; set; }
    public int MinDc { get; set; }
    public int MaxDc { get; set; }
    public bool SetGpu { get; set; }
    public bool GpuMaximum { get; set; }
    public int GpuPercent { get; set; }
    public Option<RefreshMode> Refresh { get; set; }
    public int RefreshRate { get; set; }
    public bool SetBrightness { get; set; }
    public int Brightness { get; set; }
    public bool SetFps { get; set; }
    public int Fps { get; set; }
    public bool SetFan { get; set; }
    public int FanPercent { get; set; }
    public bool KeepMonitorValues { get; set; }
    public bool KeepFanValues { get; set; }
    public bool HasMonitorValues => _source.Monitors.Count > 0;
    public bool HasFanValues => _source.Fans.Count > 0;

    public PowerProfile Build() => new()
    {
        Id = _source.Id,
        Name = Name,
        Mood = Mood.Value,
        PowerPlan = Plan.Value,
        Cpu = SetCpu ? new CpuLimits(MinAc, MaxAc, MinDc, MaxDc) : null,
        GpuPowerPercent = SetGpu ? (GpuMaximum ? PowerProfile.GpuMaximum : GpuPercent) : null,
        RefreshMode = Refresh.Value,
        RefreshRate = RefreshRate,
        Brightness = SetBrightness ? Brightness : null,
        FpsLimit = SetFps ? Fps : null,
        FanPercent = SetFan ? FanPercent : null,
        Monitors = KeepMonitorValues ? _source.Monitors : new(),
        Fans = KeepFanValues ? _source.Fans : new(),
        FansExternal = FanOwner.Value,
        GpuExternal = GpuOwner.Value,
        CpuExternal = CpuOwner.Value
    };
}
