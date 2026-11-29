using System.Windows.Media;
using System.Windows.Threading;
using PowerBaer.Core;
using PowerBaer.Hardware;
using PowerBaer.Profiles;

namespace PowerBaer.UI.ViewModels;

public sealed class ProfileItem : Observable
{
    private bool _isActive;

    public ProfileItem(PowerProfile profile) => Profile = profile;

    public PowerProfile Profile { get; }
    public string Name => Profile.Name;
    public string Summary => Profile.Summary;
    public string Kind => Profile.BuiltIn ? "Vorlage" : "Eigenes Profil";
    public ImageSource? Bear => BearImages.For(Profile.Mood);

    /// <summary>Symbol für den Windows-11-Stil, in dem keine Bären erscheinen.</summary>
    public string Glyph => Profile.Mood switch
    {
        ProfileMood.Eco => "",
        ProfileMood.Balanced => "",
        ProfileMood.Leistung => "",
        _ => ""
    };

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }
}

public sealed class MonitorItem : Observable
{
    private readonly MonitorService _service;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private int _selectedRate;
    private int _brightness;
    private int _currentRate;
    private string _message = "";

    public MonitorItem(MonitorInfo info, bool canWrite, MonitorService service, Func<MonitorItem, Task> applyRate)
    {
        Info = info;
        CanWrite = canWrite;
        _service = service;
        _currentRate = _selectedRate = info.RefreshRate;
        _brightness = info.Brightness ?? 0;
        ApplyRateCommand = new RelayCommand(() => applyRate(this), () => canWrite && SelectedRate != CurrentRate);

        // DDC/CI ist langsam; beim Ziehen wird nur der letzte Wert geschickt.
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            var value = _brightness;
            var ok = await Task.Run(() => _service.SetBrightness(Info, value));
            Message = ok ? "" : "Der Bildschirm hat die Helligkeit nicht übernommen.";
        };
    }

    public MonitorInfo Info { get; }
    public bool CanWrite { get; }
    public string Title => Info.IsPrimary ? $"{Info.Name} (Hauptbildschirm)" : Info.Name;
    public string Details => $"{Info.Width} × {Info.Height} · {(Info.IsInternal ? "integriert" : "extern")} · {Info.DeviceName.TrimStart('\\', '.')}";
    public IReadOnlyList<int> Rates => Info.SupportedRates;
    public bool HasBrightness => Info.BrightnessMethod != BrightnessMethod.None;
    public bool CanSetBrightness => CanWrite && HasBrightness;
    public bool ShowBrightnessHint => !HasBrightness;
    public string BrightnessSource => Info.BrightnessMethod switch
    {
        BrightnessMethod.Wmi => "über Windows (internes Display)",
        BrightnessMethod.DdcCi => "über DDC/CI",
        _ => ""
    };

    public int CurrentRate
    {
        get => _currentRate;
        set { if (Set(ref _currentRate, value)) Raise(nameof(CurrentRateText)); }
    }

    public string CurrentRateText => $"aktuell {CurrentRate} Hz";

    public int SelectedRate
    {
        get => _selectedRate;
        set => Set(ref _selectedRate, value);
    }

    public int Brightness
    {
        get => _brightness;
        set
        {
            if (!Set(ref _brightness, value) || !CanSetBrightness) return;
            _debounce.Stop();
            _debounce.Start();
        }
    }

    public string Message
    {
        get => _message;
        set => Set(ref _message, value);
    }

    public RelayCommand ApplyRateCommand { get; }
}

public sealed class GpuItem : Observable
{
    private NvidiaGpu _gpu;
    private int _target;
    private string _message = "";

    public GpuItem(NvidiaGpu gpu, bool canWrite, GpuService service, Func<Task> refresh)
    {
        _gpu = gpu;
        _target = (int)Math.Round(gpu.Limit ?? 0);
        CanSet = canWrite && gpu.CanSetPowerLimit;

        ApplyCommand = new RelayCommand(async () =>
        {
            var error = await service.SetPowerLimitAsync(_gpu, Target);
            Message = error ?? $"Power-Limit auf {Target} W gesetzt.";
            await refresh();
        }, () => CanSet);

        DefaultCommand = new RelayCommand(async () =>
        {
            Target = (int)Math.Round(_gpu.DefaultLimit!.Value);
            var error = await service.SetPowerLimitAsync(_gpu, _gpu.DefaultLimit!.Value);
            Message = error ?? "Standard-Limit wiederhergestellt.";
            await refresh();
        }, () => CanSet);
    }

    public int Index => _gpu.Index;
    public string Name => _gpu.Name;
    public bool CanSet { get; }
    public bool Supported => _gpu.CanSetPowerLimit;
    public bool Locked => !_gpu.CanSetPowerLimit;
    public int Min => (int)Math.Ceiling(_gpu.MinLimit ?? 0);
    public int Max => (int)Math.Floor(_gpu.MaxLimit ?? 0);
    public string Range => Supported ? $"Erlaubt: {Min} bis {Max} W, Standard {_gpu.DefaultLimit:0} W" : "";
    public string Live => string.Join(" · ", new[]
    {
        _gpu.Temperature is { } t ? $"{t:0} °C" : null,
        _gpu.Load is { } l ? $"{l:0} % Last" : null,
        _gpu.PowerDraw is { } p ? $"{p:0} W Verbrauch" : null,
        _gpu.Limit is { } m ? $"Limit {m:0} W" : null
    }.Where(s => s is not null));

    public int Target
    {
        get => _target;
        set => Set(ref _target, value);
    }

    public string Message
    {
        get => _message;
        set => Set(ref _message, value);
    }

    public RelayCommand ApplyCommand { get; }
    public RelayCommand DefaultCommand { get; }

    public void Update(NvidiaGpu gpu)
    {
        _gpu = gpu;
        Raise(nameof(Live));
    }
}

public sealed class FanItem : Observable
{
    private readonly SensorService _sensors;
    private bool _manual;
    private int _percent;
    private string _live = "";

    public FanItem(FanChannel channel, bool canWrite, SensorService sensors)
    {
        _sensors = sensors;
        Id = channel.Id;
        Title = channel.Name;
        Hardware = channel.Hardware;
        Min = channel.MinPercent;
        CanWrite = canWrite;
        _manual = channel.IsManual;
        _percent = Math.Clamp((int)Math.Round(channel.Percent ?? 50), Min, 100);
        Update(channel);
    }

    public string Id { get; }
    public string Title { get; }
    public string Hardware { get; }
    public int Min { get; }
    public bool CanWrite { get; }
    public bool SliderEnabled => CanWrite && IsManual;

    public string Live
    {
        get => _live;
        private set => Set(ref _live, value);
    }

    public bool IsManual
    {
        get => _manual;
        set
        {
            if (!CanWrite || !Set(ref _manual, value)) return;
            Raise(nameof(SliderEnabled));
            if (value) _sensors.SetFan(Id, Percent);
            else _sensors.SetFanAuto(Id);
        }
    }

    public int Percent
    {
        get => _percent;
        set
        {
            if (Set(ref _percent, value) && SliderEnabled) _sensors.SetFan(Id, value);
        }
    }

    public void Update(FanChannel channel)
    {
        var parts = new List<string>();
        if (channel.Rpm is { } rpm) parts.Add($"{rpm:0} U/min");
        if (channel.Percent is { } percent) parts.Add($"{percent:0} %");
        Live = parts.Count > 0 ? string.Join(" · ", parts) : "keine Rückmeldung";

        // Zustand übernehmen, wenn ein Profil oder die Schutzschaltung ihn geändert hat.
        if (channel.IsManual != _manual)
        {
            _manual = channel.IsManual;
            Raise(nameof(IsManual));
            Raise(nameof(SliderEnabled));
            if (_manual && channel.Percent is { } p)
            {
                _percent = Math.Clamp((int)Math.Round(p), Min, 100);
                Raise(nameof(Percent));
            }
        }
    }
}

public sealed class ReadingItem : Observable
{
    private string _value = "";

    public ReadingItem(string id, string hardware, string name)
    {
        Id = id;
        Hardware = hardware;
        Name = name;
    }

    public string Id { get; }
    public string Hardware { get; }
    public string Name { get; }

    public string Value
    {
        get => _value;
        set => Set(ref _value, value);
    }
}

public sealed class StatTile : Observable
{
    private string _value = "–";
    private string _hint = "";

    public StatTile(string title) => Title = title;

    public string Title { get; }

    public string Value
    {
        get => _value;
        set => Set(ref _value, value);
    }

    public string Hint
    {
        get => _hint;
        set => Set(ref _hint, value);
    }
}
