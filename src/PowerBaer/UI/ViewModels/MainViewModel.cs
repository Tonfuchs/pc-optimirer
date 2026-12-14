using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PowerBaer.Budget;
using PowerBaer.Core;
using PowerBaer.Hardware;
using PowerBaer.Profiles;
using PowerBaer.Themes;

namespace PowerBaer.UI.ViewModels;

public sealed class MainViewModel : Observable, IDisposable
{
    private readonly HardwareContext _hardware;
    private readonly ProfileApplier _applier;
    private readonly ProfileStore _store = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _polling;
    private bool _scanning;
    private int _tick;
    private bool _disposed;

    private string _status = "Hardware wird erkannt …";
    private string _sensorNotice = "";
    private string _monitorNotice = "";
    private string _safetyNotice = "";
    private string _batteryText = "";
    private string _fanSummary = "";
    private ProfileItem? _selectedProfile;
    private ProfileEditor? _editor;
    private PowerPlan? _selectedPlan;
    private int _minAc = 5, _maxAc = 100, _minDc = 5, _maxDc = 100;
    private bool _hasCpuLimits;
    private bool _hasCpuBackup;
    private bool _rescanRequested;
    private int _fpsValue = 60;
    private string _powerMessage = "";
    private string _fpsMessage = "";

    private PawnIoStatus _pawnIo = new(PawnIoState.Unbekannt, null);
    private string _pawnIoMessage = "";
    private IReadOnlyList<RunningProcess> _processes = Array.Empty<RunningProcess>();
    private IReadOnlyList<ExternalTool> _tools = Array.Empty<ExternalTool>();
    private IReadOnlyList<GpuAdapter> _adapters = Array.Empty<GpuAdapter>();
    private IReadOnlyList<NvidiaGpu> _nvidia = Array.Empty<NvidiaGpu>();
    private SensorSnapshot _snapshot = SensorSnapshot.Empty;
    private double? _gpuLoadAverage;
    private double? _cpuLoadAverage;
    private int _scanTick;
    private bool _previewing;

    public MainViewModel(HardwareContext hardware, AppSettings settings)
    {
        _hardware = hardware;
        _applier = new ProfileApplier(hardware, settings);
        Settings = settings;
        System = SystemInfo.Detect();
        Update = new UpdateViewModel(settings, text => Status = text);

        Budget = new BudgetViewModel(settings, !hardware.ReadOnly, ApplyBudgetAsync, LiftBudgetAsync);
        FanOwnership = new OwnershipItem(ControlArea.Luefter, ChooseOwner);
        GpuOwnership = new OwnershipItem(ControlArea.GpuLimit, ChooseOwner);
        CpuOwnership = new OwnershipItem(ControlArea.CpuLeistung, ChooseOwner);
        DownloadPawnIoCommand = new RelayCommand(() =>
        {
            PawnIoMessage = Links.Open(PawnIoService.DownloadUrl)
                ? "Die Seite öffnet sich im Browser. Nach der Installation auf „Erneut prüfen“ klicken."
                : "Der Browser ließ sich nicht öffnen. Adresse: " + PawnIoService.DownloadUrl;
        });
        RecheckPawnIoCommand = new RelayCommand(() => RefreshPawnIoAsync(manual: true));
        ShowInfoCommand = new RelayCommand(() => InfoDialog.Show(Application.Current.MainWindow));

        ApplyProfileCommand = new RelayCommand(
            async p => { if (p is ProfileItem item) await ApplyProfileAsync(item.Profile); },
            _ => CanWrite);
        RestartElevatedCommand = new RelayCommand(RestartElevated);
        RescanCommand = new RelayCommand(RefreshMonitorsAsync);

        ActivatePlanCommand = new RelayCommand(() => RunPower(() =>
        {
            _hardware.Power.SetActive(SelectedPlan!.Id);
            return $"„{SelectedPlan.Name}“ ist jetzt aktiv.";
        }), () => CanControlCpu && SelectedPlan is { IsActive: false });
        ApplyCpuCommand = new RelayCommand(() => RunPower(() =>
        {
            var active = ActivePlanId();
            _hardware.Power.SetCpuLimits(active, new CpuLimits(MinAc, MaxAc, MinDc, MaxDc));
            return "CPU-Leistungszustand im aktiven Plan gespeichert.";
        }), () => CanEditCpu);
        RestoreCpuCommand = new RelayCommand(() => RunPower(() =>
            _hardware.Power.RestoreBackup(ActivePlanId())
                ? "Die Werte von vor der ersten Änderung gelten wieder."
                : "Für diesen Plan gibt es keine Sicherung."),
            () => CanControlCpu && _hasCpuBackup);

        ApplyFpsCommand = new RelayCommand(() => SetFps(FpsValue), () => CanWrite && _hardware.Fps.CanControl);
        ClearFpsCommand = new RelayCommand(() => SetFps(0), () => CanWrite && _hardware.Fps.CanControl);
        AllFansAutoCommand = new RelayCommand(async () =>
        {
            await Task.Run(_hardware.Sensors.RestoreAllFans);
            Status = "Alle Lüfter laufen wieder automatisch.";
        }, () => CanWrite);

        NewFromCurrentCommand = new RelayCommand(SaveCurrentAsProfileAsync);
        DuplicateCommand = new RelayCommand(Duplicate, () => SelectedProfile is not null);
        SaveProfileCommand = new RelayCommand(SaveEditor, () => Editor is not null);
        DeleteProfileCommand = new RelayCommand(DeleteSelected, () => SelectedProfile is { Profile.BuiltIn: false });

        ReloadProfiles(settings.LastProfile);
        UpdateOwnershipItems();
        _hardware.Sensors.SafetyTriggered += OnSafetyTriggered;
    }

    // ---------- Zuständigkeit ----------

    public OwnershipItem FanOwnership { get; }
    public OwnershipItem GpuOwnership { get; }
    public OwnershipItem CpuOwnership { get; }

    private PowerProfile? OwnershipProfile => _store.Find(Settings.LastProfile);

    private bool IsExternal(ControlArea area) => ControlPolicy.IsExternal(Settings, OwnershipProfile, area);

    public bool CanControlCpu => CanWrite && !IsExternal(ControlArea.CpuLeistung);

    private void ChooseOwner(ControlArea area, ControlOwner owner)
    {
        Settings.SetOwner(area, owner);
        Settings.Save();
        Status = owner == ControlOwner.Extern
            ? $"{ControlPolicy.Label(area)}: externes Tool hat Vorrang, PowerBär liest nur aus."
            : $"{ControlPolicy.Label(area)}: PowerBär übernimmt.";
        ApplyOwnership();
    }

    /// <summary>Setzt die Zuständigkeiten durch, nachdem sich Einstellung oder aktives Profil geändert haben.</summary>
    private void ApplyOwnership()
    {
        // Nur selbst festgesetzte Ausgänge gehen zurück an die Automatik, fremde bleiben unberührt.
        if (IsExternal(ControlArea.Luefter)) _hardware.Sensors.RestoreAllFans();
        foreach (var area in new[] { ControlArea.CpuLeistung, ControlArea.GpuLimit })
            if (IsExternal(area)) _applier.Budget.Forget(area);

        // Die Regler werden mit den neuen Rechten neu aufgebaut.
        Fans.Clear();
        NvidiaGpus.Clear();
        Raise(nameof(CanControlCpu));
        Raise(nameof(CanEditCpu));
        UpdateOwnershipItems();
        // Sofort neu aufteilen, damit der Knopf nie mit alten Zuständigkeiten rechnet.
        UpdateBudget();
        Budget.RefreshState();
        CommandManager.InvalidateRequerySuggested();
        _ = RebuildControlsAsync();
    }

    private async Task RebuildControlsAsync()
    {
        try
        {
            await RefreshGpusAsync();
            await PollAsync(force: true);
        }
        catch (Exception ex)
        {
            Log.Error("Regler neu aufbauen", ex);
        }
    }

    private void UpdateOwnershipItems()
    {
        var profile = OwnershipProfile;
        foreach (var item in new[] { FanOwnership, GpuOwnership, CpuOwnership })
            item.Update(Settings.OwnerOf(item.Area),
                profile?.IsExternal(item.Area) == true ? profile.Name : null,
                _tools, CanWrite);
    }

    // ---------- Gesamtbudget ----------

    public BudgetViewModel Budget { get; }

    private void UpdateBudget()
    {
        // Ohne Adapterliste wäre der Reglerbereich noch falsch.
        if (_adapters.Count == 0 && _nvidia.Count == 0) return;

        var hardware = PowerModel.Describe(System.Cpu, System.IsLaptop, _adapters, _nvidia);
        var nvidiaDraw = _nvidia.Any(g => g.PowerDraw is not null) ? _nvidia.Sum(g => g.PowerDraw ?? 0) : (double?)null;
        var live = BudgetAdvisor.Measure(hardware, _snapshot.CpuPower, _snapshot.CpuLoad,
            _snapshot.GpuPower ?? nvidiaDraw, _gpuLoadAverage);
        var activity = ActivityDetector.Detect(_processes, _gpuLoadAverage, _cpuLoadAverage);
        Budget.Update(hardware, live, activity,
            IsExternal(ControlArea.CpuLeistung), IsExternal(ControlArea.GpuLimit));
    }

    // Gleitender Mittelwert, damit die Ampel nicht bei jeder Lastspitze springt.
    private static double? Smooth(double? average, double? value) =>
        value is null ? average : average is null ? value : average * 0.6 + value * 0.4;

    private Task<IReadOnlyList<StepResult>> ApplyBudgetAsync(BudgetSplit split) =>
        RunBudgetAsync(() => _applier.ApplyBudgetAsync(split,
            IsExternal(ControlArea.CpuLeistung), IsExternal(ControlArea.GpuLimit)));

    private Task<IReadOnlyList<StepResult>> LiftBudgetAsync() =>
        RunBudgetAsync(() => _applier.LiftBudgetAsync(
            IsExternal(ControlArea.CpuLeistung), IsExternal(ControlArea.GpuLimit)));

    private async Task<IReadOnlyList<StepResult>> RunBudgetAsync(Func<Task<IReadOnlyList<StepResult>>> action)
    {
        var results = await action();
        RefreshPower();
        await RefreshGpusAsync();
        UpdateBudget();
        return results;
    }

    // ---------- Fremdprogramme ----------

    private async Task ScanProcessesAsync()
    {
        _processes = await Task.Run(ProcessScanner.Scan);
        if (_previewing) return;
        var tools = ExternalTools.Detect(_processes);
        if (tools.Select(t => t.Name).SequenceEqual(_tools.Select(t => t.Name))) return;
        _tools = tools;
        UpdateOwnershipItems();
        Raise(nameof(DetectedToolsText));
        CommandManager.InvalidateRequerySuggested();
    }

    public string DetectedToolsText => _tools.Count == 0
        ? "Keine bekannten Steuerprogramme erkannt (geprüft: Fan Control, MSI Afterburner, RivaTuner, Armoury Crate, iCUE, L-Connect, NZXT CAM und weitere)."
        : "Erkannte Programme: " + string.Join(", ", _tools.Select(t => t.Areas.Count == 0 ? $"{t.Name} (nur FPS-Grenze)" : t.Name));

    // ---------- PawnIO ----------

    public bool ShowPawnIoBanner => _pawnIo.NeedsAttention;
    public string PawnIoHeadline => _pawnIo.Text;
    public string PawnIoMessage { get => _pawnIoMessage; private set => Set(ref _pawnIoMessage, value); }
    public RelayCommand DownloadPawnIoCommand { get; }
    public RelayCommand RecheckPawnIoCommand { get; }
    public RelayCommand ShowInfoCommand { get; }

    private void SetPawnIo(PawnIoStatus status)
    {
        _pawnIo = status;
        Raise(nameof(ShowPawnIoBanner));
        Raise(nameof(PawnIoHeadline));
    }

    public async Task RefreshPawnIoAsync(bool manual = false)
    {
        if (_previewing) return;
        var before = _pawnIo;
        var status = await Task.Run(PawnIoService.Query);
        SetPawnIo(status);

        if (before.NeedsAttention && status.State == PawnIoState.Aktiv && _hardware.Sensors.IsAvailable)
        {
            Status = "PawnIO ist jetzt aktiv. Sensoren werden neu eingelesen …";
            await Task.Run(_hardware.Sensors.Reopen);
            Fans.Clear();
            await PollAsync(force: true);
            Status = "Sensoren neu eingelesen. Falls noch Werte fehlen, PowerBär einmal neu starten.";
            PawnIoMessage = "";
        }
        else if (manual)
        {
            PawnIoMessage = status.NeedsAttention
                ? $"Geprüft um {DateTime.Now:HH:mm:ss}: unverändert. Ist die Installation abgeschlossen? Manchmal hilft ein Neustart des PCs."
                : "";
            Status = status.Text;
        }
    }

    /// <summary>Nur für den Screenshot-Modus: zeigt alle Warnungen, ohne etwas am PC oder in den Einstellungen zu ändern.</summary>
    internal void PreviewWarnings(int budgetWatts)
    {
        _previewing = true;
        _timer.Stop();
        SetPawnIo(new PawnIoStatus(PawnIoState.Fehlt, null));
        _tools = ExternalTools.Detect(new[] { new RunningProcess("FanControl"), new RunningProcess("MSIAfterburner"), new RunningProcess("RTSS") });
        foreach (var item in new[] { FanOwnership, GpuOwnership, CpuOwnership })
            item.Update(ControlOwner.PowerBaer, null, _tools, writes: true);
        _processes = new[] { new RunningProcess("cs2"), new RunningProcess("obs64") };
        Raise(nameof(DetectedToolsText));
        UpdateBudget();
        Budget.Watts = Math.Clamp(budgetWatts, Budget.SliderMin, Budget.SliderMax);
        CommandManager.InvalidateRequerySuggested();
    }

    public AppSettings Settings { get; }
    public UpdateViewModel Update { get; }
    public SystemInfo System { get; }

    public bool CanWrite => !_hardware.ReadOnly;
    public bool IsReadOnly => _hardware.ReadOnly;
    public bool OfferElevation => !Admin.IsElevated;
    public string ReadOnlyText => Admin.IsElevated
        ? "Nur-Lesen-Modus: Werte werden angezeigt, am PC wird nichts verändert."
        : "Nur-Lesen-Modus ohne Adminrechte: Es wird nichts verändert, und einige Sensoren fehlen.";
    public string ModeBadge => IsReadOnly ? "Nur lesen" : "Administrator";
    public string SystemLine => $"{System.FormFactor} · {System.Cpu}";
    public string SystemDetails => $"{System.Computer}\nMainboard: {System.Mainboard}";
    public bool HasBattery => System.HasBattery;

    // ---------- Darstellung ----------

    public event Action? ThemeChanged;

    public bool IsWindowsStyle
    {
        get => Settings.Style == AppStyle.Windows11;
        set { if (value) SetTheme(AppStyle.Windows11, Settings.Mode); }
    }

    public bool IsBearStyle
    {
        get => Settings.Style == AppStyle.TuerkisBaer;
        set { if (value) SetTheme(AppStyle.TuerkisBaer, Settings.Mode); }
    }

    public IReadOnlyList<Option<ColorMode>> ColorModes { get; } = new Option<ColorMode>[]
    {
        new(ColorMode.System, "Wie Windows"), new(ColorMode.Hell, "Hell"), new(ColorMode.Dunkel, "Dunkel")
    };

    public Option<ColorMode> SelectedColorMode
    {
        get => ColorModes.First(m => m.Value == Settings.Mode);
        set => SetTheme(Settings.Style, value.Value);
    }

    private void SetTheme(AppStyle style, ColorMode mode)
    {
        Settings.Style = style;
        Settings.Mode = mode;
        ThemeManager.Apply(style, mode);
        Settings.Save();
        Raise(nameof(IsWindowsStyle));
        Raise(nameof(IsBearStyle));
        Raise(nameof(SelectedColorMode));
        ThemeChanged?.Invoke();
    }

    public bool MinimizeToTray
    {
        get => Settings.MinimizeToTray;
        set { Settings.MinimizeToTray = value; Settings.Save(); Raise(); }
    }

    public bool CloseToTray
    {
        get => Settings.CloseToTray;
        set { Settings.CloseToTray = value; Settings.Save(); Raise(); }
    }

    private bool _startWithWindows;

    /// <summary>Anlegen und Entfernen der Aufgabe braucht Adminrechte, Nachsehen nicht.</summary>
    public bool CanChangeAutostart => Admin.IsElevated;

    public string AutostartTip => Admin.IsElevated
        ? "PowerBär startet bei der Anmeldung mit Adminrechten im Infobereich, ohne Rückfrage."
        : "Zum Ändern PowerBär als Administrator starten. Der Autostart braucht die Aufgabenplanung.";

    public bool StartWithWindows => _startWithWindows;

    public async Task LoadAutostartAsync()
    {
        _startWithWindows = await Autostart.IsEnabledAsync();
        Raise(nameof(StartWithWindows));
        await Autostart.RepairAsync();
    }

    public async Task SetAutostartAsync(bool enable)
    {
        if (enable == _startWithWindows) return;
        var ok = enable ? await Autostart.EnableAsync() : await Autostart.DisableAsync();
        if (ok)
        {
            _startWithWindows = enable;
            Status = enable ? "PowerBär startet jetzt mit Windows." : "Der Autostart ist aus.";
        }
        else Status = "Der Autostart ließ sich nicht ändern. Details stehen im Protokoll.";
        // Bei einem Fehler springt das Kästchen zurück.
        Raise(nameof(StartWithWindows));
    }

    // ---------- Status ----------

    public ImageSource? Logo => BearImages.Logo;
    public ImageSource? MoodBear => BearImages.For(ActiveProfile?.Profile.Mood ?? ProfileMood.Balanced);
    public ProfileItem? ActiveProfile => Profiles.FirstOrDefault(p => p.IsActive);
    public string ActiveProfileText => ActiveProfile is { } p ? $"Zuletzt angewendet: {p.Name}" : "Noch kein Profil angewendet";

    public string Status { get => _status; set => Set(ref _status, value); }
    public string SensorNotice { get => _sensorNotice; private set { Set(ref _sensorNotice, value); Raise(nameof(HasSensorNotice)); } }
    public bool HasSensorNotice => SensorNotice.Length > 0;
    public string MonitorNotice { get => _monitorNotice; private set { Set(ref _monitorNotice, value); Raise(nameof(HasMonitorNotice)); } }
    public bool HasMonitorNotice => MonitorNotice.Length > 0;
    public string SafetyNotice { get => _safetyNotice; private set { Set(ref _safetyNotice, value); Raise(nameof(HasSafetyNotice)); } }
    public bool HasSafetyNotice => SafetyNotice.Length > 0;
    public string BatteryText { get => _batteryText; private set => Set(ref _batteryText, value); }

    public event Action<string>? Notify;

    public ObservableCollection<StepResult> LastResults { get; } = new();
    public bool HasResults => LastResults.Count > 0;

    // ---------- Sammlungen ----------

    public ObservableCollection<ProfileItem> Profiles { get; } = new();
    public ObservableCollection<MonitorItem> Monitors { get; } = new();
    public ObservableCollection<GpuItem> NvidiaGpus { get; } = new();
    public ObservableCollection<string> GpuAdapters { get; } = new();
    public ObservableCollection<PowerPlan> Plans { get; } = new();
    public ObservableCollection<FanItem> Fans { get; } = new();
    public ObservableCollection<ReadingItem> Temperatures { get; } = new();
    public ObservableCollection<ReadingItem> FanSpeeds { get; } = new();

    public StatTile CpuTile { get; } = new("CPU-Temperatur");
    public StatTile GpuTile { get; } = new("GPU-Temperatur");
    public StatTile LoadTile { get; } = new("CPU-Auslastung");
    public StatTile CpuPowerTile { get; } = new("CPU-Verbrauch");
    public StatTile GpuPowerTile { get; } = new("GPU-Verbrauch");

    // ---------- Befehle ----------

    public RelayCommand ApplyProfileCommand { get; }
    public RelayCommand RestartElevatedCommand { get; }
    public RelayCommand RescanCommand { get; }
    public RelayCommand ActivatePlanCommand { get; }
    public RelayCommand ApplyCpuCommand { get; }
    public RelayCommand RestoreCpuCommand { get; }
    public RelayCommand ApplyFpsCommand { get; }
    public RelayCommand ClearFpsCommand { get; }
    public RelayCommand AllFansAutoCommand { get; }
    public RelayCommand NewFromCurrentCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand SaveProfileCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }

    public event Action? RestartRequested;

    private void RestartElevated() => RestartRequested?.Invoke();

    // ---------- Start und Abfrage ----------

    public async Task InitializeAsync()
    {
        await RefreshPawnIoAsync();
        await ScanProcessesAsync();
        RefreshPower();
        Raise(nameof(FpsStatus));
        await RefreshMonitorsAsync();
        await RefreshGpusAsync();

        Status = "Sensoren werden geladen …";
        await Task.Run(_hardware.Sensors.Open);
        // Gibt das zuletzt aktive Profil Lüfter ab, ist hier noch nichts festgesetzt.
        await PollAsync(force: true);

        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
        Status = $"Bereit. {Monitors.Count} Bildschirm(e) erkannt.";
    }

    /// <summary>Im Tray wird nur gemessen, solange feste Lüfterwerte überwacht werden müssen.</summary>
    public bool IsWindowVisible { get; set; } = true;

    public async Task PollAsync(bool force = false)
    {
        if (_polling || _disposed || _previewing) return;
        if (!force && !IsWindowVisible && !_hardware.Sensors.HasManualFans) return;
        _polling = true;
        try
        {
            var snapshot = await Task.Run(_hardware.Sensors.Read);
            ShowSensors(snapshot);
            if (HasBattery) BatteryText = SystemInfo.BatteryText();
            // nvidia-smi startet jedes Mal einen Prozess, daher seltener.
            if (++_tick % 3 == 0 && IsWindowVisible) await RefreshGpusAsync();
            if (++_scanTick % 4 == 0 && IsWindowVisible) await ScanProcessesAsync();

            _snapshot = snapshot;
            _gpuLoadAverage = Smooth(_gpuLoadAverage, snapshot.GpuLoad ?? _nvidia.Max(g => g.Load));
            _cpuLoadAverage = Smooth(_cpuLoadAverage, snapshot.CpuLoad);
            if (IsWindowVisible && !_previewing) UpdateBudget();
        }
        catch (Exception ex)
        {
            Log.Error("Sensorabfrage", ex);
        }
        finally
        {
            _polling = false;
        }
    }

    private void ShowSensors(SensorSnapshot s)
    {
        var admin = Admin.IsElevated;
        var missing = admin ? "von der Hardware nicht gemeldet" : "braucht Adminrechte";
        Fill(CpuTile, s.CpuTemperature, "°C", missing);
        Fill(GpuTile, s.GpuTemperature, "°C", "von der Hardware nicht gemeldet");
        Fill(LoadTile, s.CpuLoad, "%", missing);
        Fill(CpuPowerTile, s.CpuPower, "W", missing);

        Fill(GpuPowerTile, s.GpuPower, "W", "von der Hardware nicht gemeldet");

        Sync(Temperatures, s.Values.Where(v => v.Kind == ReadingKind.Temperature && !v.Name.Contains("Distance")), v => $"{v.Value:0} °C");
        Sync(FanSpeeds, s.Values.Where(v => v.Kind == ReadingKind.Fan), v => $"{v.Value:0} U/min");

        if (!Fans.Select(f => f.Id).SequenceEqual(s.Fans.Select(f => f.Id)))
        {
            Fans.Clear();
            var fanWrite = CanWrite && !IsExternal(ControlArea.Luefter);
            foreach (var channel in s.Fans) Fans.Add(new FanItem(channel, fanWrite, _hardware.Sensors));
            Raise(nameof(HasFanControl));
        }
        else
        {
            for (var i = 0; i < Fans.Count; i++) Fans[i].Update(s.Fans[i]);
        }

        FanSummary = s.Fans.Count > 0
            ? $"{s.Fans.Count} steuerbare Ausgänge gefunden."
            : "Dieses Gerät gibt keine Lüftersteuerung frei. Das ist bei den meisten Laptops und manchen Komplett-PCs normal; " +
              "dort regelt die Firmware (oft mit eigenem Hersteller-Tool)." + (admin ? "" : " Ohne Adminrechte lässt sich das nicht sicher prüfen.");

        SensorNotice = !_hardware.Sensors.IsAvailable
            ? "Die Sensorbibliothek ließ sich nicht starten. Temperaturen und Lüfter sind nicht verfügbar."
            : !admin ? "Ohne Adminrechte fehlen CPU- und Mainboard-Sensoren." : "";
    }

    private static void Fill(StatTile tile, double? value, string unit, string missing)
    {
        tile.Value = value is { } v ? $"{v:0} {unit}" : "–";
        tile.Hint = value is null ? missing : "";
    }

    private static void Sync(ObservableCollection<ReadingItem> target, IEnumerable<SensorValue> source, Func<SensorValue, string> format)
    {
        var values = source.ToList();
        if (!target.Select(t => t.Id).SequenceEqual(values.Select(v => v.Id)))
        {
            target.Clear();
            foreach (var v in values) target.Add(new ReadingItem(v.Id, v.Hardware, v.Name));
        }
        for (var i = 0; i < values.Count; i++) target[i].Value = format(values[i]);
    }

    public bool HasFanControl => Fans.Count > 0;
    public string FanSummary { get => _fanSummary; private set => Set(ref _fanSummary, value); }

    private void OnSafetyTriggered(string reason) => Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        SafetyNotice = "Schutzschaltung: " + reason;
        Notify?.Invoke(SafetyNotice);
    });

    private void OnDisplayChanged(object? sender, EventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(async () =>
        {
            // Direkt nach einem Moduswechsel antworten viele Monitore noch nicht über DDC/CI.
            await Task.Delay(1500);
            await RefreshMonitorsAsync();
        });

    // Nach dem Aufwachen setzt die Firmware die Lüfterregelung oft selbst zurück.
    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume) _hardware.Sensors.RestoreAllFans();
    }

    // ---------- Monitore ----------

    public async Task RefreshMonitorsAsync()
    {
        if (_scanning)
        {
            // Nicht verwerfen: Der laufende Scan kennt die neueste Änderung vielleicht noch nicht.
            _rescanRequested = true;
            return;
        }
        _scanning = true;
        try
        {
            do
            {
                _rescanRequested = false;
                var found = await Task.Run(_hardware.Monitors.Scan);
                Monitors.Clear();
                foreach (var info in found)
                    Monitors.Add(new MonitorItem(info, CanWrite, _hardware.Monitors, ChangeRefreshRateAsync));
                MonitorNotice = found.Count == 0 ? "Es wurde kein Bildschirm erkannt (z. B. in einer Remote-Sitzung)." : "";
            } while (_rescanRequested);
        }
        finally
        {
            _scanning = false;
        }
    }

    private async Task ChangeRefreshRateAsync(MonitorItem item)
    {
        var device = item.Info.DeviceName;
        var previous = item.CurrentRate;
        var wanted = item.SelectedRate;

        var error = await Task.Run(() => _hardware.Monitors.SetRefreshRate(device, wanted));
        if (error is not null)
        {
            item.Message = error;
            item.SelectedRate = previous;
            return;
        }

        if (Dialogs.ConfirmDisplayChange(Application.Current.MainWindow, $"{item.Info.Name} läuft jetzt mit {wanted} Hz."))
        {
            item.CurrentRate = wanted;
            Status = $"{item.Info.Name}: {wanted} Hz";
        }
        else
        {
            var back = await Task.Run(() => _hardware.Monitors.SetRefreshRate(device, previous));
            Status = back ?? $"{item.Info.Name}: zurück auf {previous} Hz";
        }
        await RefreshMonitorsAsync();
    }

    // ---------- GPU ----------

    private async Task RefreshGpusAsync()
    {
        if (GpuAdapters.Count == 0)
        {
            var adapters = await Task.Run(_hardware.Gpu.GetAdapters);
            _adapters = adapters;
            foreach (var a in adapters)
            {
                var support = a.Vendor switch
                {
                    GpuVendor.Nvidia => _hardware.Gpu.NvidiaAvailable ? "Power-Limit über nvidia-smi, sofern freigegeben" : "nvidia-smi fehlt, nur Anzeige",
                    GpuVendor.Amd => "nur Statusanzeige (Power-Limit in AMD Software einstellen)",
                    GpuVendor.Intel => "nur Statusanzeige (Einstellungen in Intel Graphics Software)",
                    _ => "nur Statusanzeige"
                };
                GpuAdapters.Add($"{a.Name}  ·  Treiber {a.DriverVersion}  ·  {support}");
            }
            if (adapters.Count == 0) GpuAdapters.Add("Keine Grafikkarte erkannt.");
        }

        var gpus = await _hardware.Gpu.QueryNvidiaAsync();
        // Ein einzelner Fehlschlag von nvidia-smi soll das Budget nicht umwerfen.
        if (gpus.Count > 0) _nvidia = gpus;
        if (!NvidiaGpus.Select(g => g.Index).SequenceEqual(gpus.Select(g => g.Index)))
        {
            NvidiaGpus.Clear();
            var gpuWrite = CanWrite && !IsExternal(ControlArea.GpuLimit);
            foreach (var gpu in gpus) NvidiaGpus.Add(new GpuItem(gpu, gpuWrite, _hardware.Gpu, RefreshGpusAsync));
        }
        else
        {
            for (var i = 0; i < gpus.Count; i++) NvidiaGpus[i].Update(gpus[i]);
        }
    }

    // ---------- Energie ----------

    public PowerPlan? SelectedPlan { get => _selectedPlan; set => Set(ref _selectedPlan, value); }
    public bool HasCpuLimits { get => _hasCpuLimits; private set => Set(ref _hasCpuLimits, value); }
    public bool CanEditCpu => CanControlCpu && HasCpuLimits;

    public int MinAc { get => _minAc; set { if (Set(ref _minAc, value) && value > MaxAc) MaxAc = value; } }
    public int MaxAc { get => _maxAc; set { if (Set(ref _maxAc, value) && value < MinAc) MinAc = value; } }
    public int MinDc { get => _minDc; set { if (Set(ref _minDc, value) && value > MaxDc) MaxDc = value; } }
    public int MaxDc { get => _maxDc; set { if (Set(ref _maxDc, value) && value < MinDc) MinDc = value; } }

    public string PowerMessage { get => _powerMessage; private set => Set(ref _powerMessage, value); }

    private Guid ActivePlanId() =>
        _hardware.Power.GetActiveId() ?? throw new InvalidOperationException("Der aktive Energieplan ist unbekannt.");

    private void RunPower(Func<string> action)
    {
        try { PowerMessage = action(); }
        catch (Exception ex)
        {
            Log.Error("Energieeinstellung", ex);
            PowerMessage = ex.Message;
        }
        RefreshPower();
    }

    public void RefreshPower()
    {
        Plans.Clear();
        foreach (var plan in _hardware.Power.GetPlans()) Plans.Add(plan);
        SelectedPlan = Plans.FirstOrDefault(p => p.IsActive);

        var limits = SelectedPlan is null ? null : _hardware.Power.GetCpuLimits(SelectedPlan.Id);
        HasCpuLimits = limits is not null;
        _hasCpuBackup = SelectedPlan is not null && _hardware.Power.HasBackup(SelectedPlan.Id);
        Raise(nameof(CanEditCpu));
        if (limits is null) return;
        // Direkt in die Felder, damit die Min/Max-Kopplung vorhandene Werte nicht verschiebt.
        (_minAc, _maxAc, _minDc, _maxDc) = (limits.MinAc, limits.MaxAc, limits.MinDc, limits.MaxDc);
        Raise(nameof(MinAc));
        Raise(nameof(MaxAc));
        Raise(nameof(MinDc));
        Raise(nameof(MaxDc));
    }

    // ---------- FPS ----------

    public int FpsValue { get => _fpsValue; set => Set(ref _fpsValue, value); }
    public string FpsStatus => _hardware.Fps.StatusText;
    public bool CanUseFps => CanWrite && _hardware.Fps.CanControl;
    public string FpsMessage { get => _fpsMessage; private set => Set(ref _fpsMessage, value); }

    private void SetFps(int fps)
    {
        FpsMessage = _hardware.Fps.SetLimit(fps) ?? (fps > 0 ? $"Grenze auf {fps} FPS gesetzt." : "Grenze aufgehoben.");
        Raise(nameof(FpsStatus));
    }

    // ---------- Profile ----------

    public ProfileItem? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value)) return;
            Editor = value is { Profile.BuiltIn: false } ? new ProfileEditor(value.Profile, _hardware.Power.GetPlans()) : null;
            Raise(nameof(IsPresetSelected));
        }
    }

    public ProfileEditor? Editor
    {
        get => _editor;
        private set { Set(ref _editor, value); Raise(nameof(HasEditor)); }
    }

    public bool HasEditor => Editor is not null;

    /// <summary>Nur für den Screenshot-Modus: zeigt den Editor, ohne ein Profil zu speichern.</summary>
    internal void PreviewEditor(PowerProfile profile) => Editor = new ProfileEditor(profile, _hardware.Power.GetPlans());
    public bool IsPresetSelected => SelectedProfile is { Profile.BuiltIn: true };

    public event Action? ProfilesChanged;

    private void ReloadProfiles(string? select = null)
    {
        var active = ActiveProfile?.Profile.Id;
        Profiles.Clear();
        foreach (var p in _store.All) Profiles.Add(new ProfileItem(p) { IsActive = p.Id == active });
        SelectedProfile = Profiles.FirstOrDefault(p => p.Profile.Id == select) ?? Profiles.FirstOrDefault();
        ProfilesChanged?.Invoke();
    }

    public async Task ApplyProfileAsync(PowerProfile profile)
    {
        Status = $"„{profile.Name}“ wird angewendet …";
        SafetyNotice = "";
        var results = await _applier.ApplyAsync(profile);

        LastResults.Clear();
        foreach (var r in results) LastResults.Add(r);
        Raise(nameof(HasResults));

        if (CanWrite)
        {
            foreach (var item in Profiles) item.IsActive = item.Profile.Id == profile.Id;
            Settings.LastProfile = profile.Id;
            Settings.Save();
            Raise(nameof(MoodBear));
            Raise(nameof(ActiveProfileText));
            ProfilesChanged?.Invoke();
            ApplyOwnership();
        }

        var failed = results.Count(r => r.State == StepState.Fehler);
        Status = !CanWrite ? results[0].Text
            : failed == 0 ? $"„{profile.Name}“ angewendet."
            : $"„{profile.Name}“ angewendet, {failed} Schritt(e) fehlgeschlagen. Details in der Übersicht.";
        Notify?.Invoke(Status);

        RefreshPower();
        await RefreshMonitorsAsync();
        await RefreshGpusAsync();
        await PollAsync(force: true);
    }

    private async Task SaveCurrentAsProfileAsync()
    {
        var number = 1;
        while (Profiles.Any(p => p.Name == $"Mein Profil {number}")) number++;
        var profile = await _applier.CaptureAsync($"Mein Profil {number}");
        Status = _store.Upsert(profile) ? $"Aktuellen Zustand als „{profile.Name}“ gespeichert." : "Speichern fehlgeschlagen.";
        ReloadProfiles(profile.Id);
    }

    private void Duplicate()
    {
        var source = SelectedProfile!.Profile;
        var copy = new ProfileEditor(source, _hardware.Power.GetPlans()) { Name = source.Name + " (Kopie)" }.Build();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Monitors = source.Monitors.Select(m => new MonitorSetting { MonitorId = m.MonitorId, RefreshRate = m.RefreshRate, Brightness = m.Brightness }).ToList();
        copy.Fans = new Dictionary<string, int>(source.Fans);
        Status = _store.Upsert(copy) ? $"„{copy.Name}“ angelegt." : "Speichern fehlgeschlagen.";
        ReloadProfiles(copy.Id);
    }

    private void SaveEditor()
    {
        var profile = Editor!.Build();
        Status = _store.Upsert(profile) ? $"„{profile.Name}“ gespeichert." : "Speichern fehlgeschlagen.";
        ReloadProfiles(profile.Id);
        if (profile.Id == Settings.LastProfile) ApplyOwnership();
    }

    private void DeleteSelected()
    {
        var profile = SelectedProfile!.Profile;
        if (MessageBox.Show($"„{profile.Name}“ wirklich löschen?", "PowerBär", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        _store.Delete(profile.Id);
        Status = $"„{profile.Name}“ gelöscht.";
        ReloadProfiles();
        if (profile.Id == Settings.LastProfile) ApplyOwnership();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _hardware.Sensors.SafetyTriggered -= OnSafetyTriggered;
    }
}
