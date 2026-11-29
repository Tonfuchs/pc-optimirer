using System.Windows.Media;
using PowerBaer.Budget;
using PowerBaer.Core;
using PowerBaer.Profiles;

namespace PowerBaer.UI.ViewModels;

/// <summary>Regler für das Gesamtbudget. Ziehen zeigt nur eine Vorschau, geschrieben wird erst per Knopf.</summary>
public sealed class BudgetViewModel : Observable
{
    private readonly AppSettings _settings;
    private BudgetHardware? _hardware;
    private Activity _activity = Activity.Idle;
    private LiveDraw? _live;
    private BudgetSplit? _split;
    private bool _cpuExternal;
    private bool _gpuExternal;
    private bool _positioned;
    private int _watts;
    private string _message = "";
    private BudgetLevel _level = BudgetLevel.Gruen;
    private string _headline = "Wird berechnet …";
    private string _advice = "";
    private string _splitText = "";
    private string _totalText = "–";
    private string _partsText = "";

    public BudgetViewModel(AppSettings settings, bool canWrite,
        Func<BudgetSplit, Task<IReadOnlyList<StepResult>>> apply, Func<Task<IReadOnlyList<StepResult>>> lift)
    {
        _settings = settings;
        ApplyCommand = new RelayCommand(async () => Show(await apply(_split!)),
            () => canWrite && _split is { HasAnything: true });
        LiftCommand = new RelayCommand(async () => Show(await lift()),
            () => canWrite && _settings.BudgetRestore is not null);
    }

    public RelayCommand ApplyCommand { get; }
    public RelayCommand LiftCommand { get; }

    public int SliderMin => _hardware?.SliderMin ?? 50;
    public int SliderMax => _hardware?.SliderMax ?? 500;

    public int Watts
    {
        get => _watts;
        set
        {
            if (!Set(ref _watts, value)) return;
            Message = "";
            Recalculate();
        }
    }

    public string TotalText { get => _totalText; private set => Set(ref _totalText, value); }
    public string PartsText { get => _partsText; private set => Set(ref _partsText, value); }
    public string Headline { get => _headline; private set => Set(ref _headline, value); }
    public string Advice { get => _advice; private set => Set(ref _advice, value); }
    public string SplitText { get => _splitText; private set => Set(ref _splitText, value); }
    public string Message { get => _message; private set => Set(ref _message, value); }

    public BudgetLevel Level
    {
        get => _level;
        private set { Set(ref _level, value); Raise(nameof(Bear)); }
    }

    public ImageSource? Bear => BearImages.For(Level switch
    {
        BudgetLevel.Gruen => ProfileMood.Balanced,
        BudgetLevel.Gelb => ProfileMood.Eigen,
        _ => ProfileMood.Leistung
    });

    public string ActiveText => _settings is { BudgetRestore: not null, PowerBudgetWatts: { } watts }
        ? $"Aktives Budget: {watts} W"
        : "Zurzeit ist kein Budget angewendet. Der Regler zeigt eine Vorschau.";

    public void Update(BudgetHardware hardware, LiveDraw live, Activity activity, bool cpuExternal, bool gpuExternal)
    {
        var rangeChanged = _hardware is null || _hardware.SliderMax != hardware.SliderMax || _hardware.SliderMin != hardware.SliderMin;
        (_hardware, _live, _activity, _cpuExternal, _gpuExternal) = (hardware, live, activity, cpuExternal, gpuExternal);
        if (rangeChanged)
        {
            // Erst die Grenzen, dann der Wert, sonst schneidet der Slider ihn ab.
            Raise(nameof(SliderMin));
            Raise(nameof(SliderMax));
        }
        if (!_positioned)
        {
            _positioned = true;
            _watts = Math.Clamp(_settings.PowerBudgetWatts ?? hardware.SliderMax, hardware.SliderMin, hardware.SliderMax);
            Raise(nameof(Watts));
        }

        var estimated = (live.CpuEstimated, live.GpuEstimated) switch
        {
            (false, false) => "",
            (true, false) => " · CPU geschätzt",
            (false, true) => " · GPU geschätzt",
            _ => " · CPU und GPU geschätzt"
        };
        TotalText = $"ca. {live.Total:0} W";
        PartsText = $"CPU {live.Cpu:0} W + GPU {live.Gpu:0} W + Rest ~{live.Rest:0} W{estimated}. " +
                    "Ohne Netzteilverluste und externe Bildschirme.";
        Recalculate();
    }

    /// <summary>Nach Anwenden oder Aufheben.</summary>
    public void RefreshState() => Raise(nameof(ActiveText));

    private void Recalculate()
    {
        if (_hardware is null) return;
        var assessment = BudgetAdvisor.Assess(Watts, _hardware, _activity, _live?.MeasuredTotal);
        Level = assessment.Level;
        Headline = assessment.Headline;
        Advice = assessment.Text;
        _split = PowerModel.Split(Watts, _hardware, _cpuExternal, _gpuExternal, _activity.Gaming);
        SplitText = _split.HasAnything
            ? BudgetAdvisor.Describe(_split, _hardware, _cpuExternal, _gpuExternal)
            : "PowerBär kann hier gerade nichts begrenzen: CPU und GPU sind abgegeben oder nicht einstellbar.\n" +
              BudgetAdvisor.Describe(_split, _hardware, _cpuExternal, _gpuExternal);
    }

    private void Show(IReadOnlyList<StepResult> results)
    {
        Message = results.Count == 0 ? "Nichts zu tun." : string.Join("\n", results);
        RefreshState();
    }
}
