using LibreHardwareMonitor.Hardware;
using PowerBaer.Core;

namespace PowerBaer.Hardware;

public enum ReadingKind { Temperature, Fan, Power, Load }

public sealed record SensorValue(string Id, string Hardware, string Name, ReadingKind Kind, double Value, HardwareType HardwareType)
{
    public bool IsCpu => HardwareType == HardwareType.Cpu;
    public bool IsGpu => HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
}

/// <summary>Ein vom Controller freigegebener Lüfterausgang.</summary>
public sealed record FanChannel(string Id, string Hardware, string Name, double? Percent, double? Rpm, int MinPercent, bool IsManual);

/// <summary>
/// Manche Treiber liefern Fantasiewerte (gesehen: 20981 W bei einer RTX 3060). Was kein einzelner
/// Chip ziehen kann, gilt als nicht gemessen.
/// </summary>
public static class PowerReading
{
    public const double MaxWatts = 1000;

    public static bool IsPlausible(double watts) => watts is > 0 and <= MaxWatts;
}

public sealed record SensorSnapshot(IReadOnlyList<SensorValue> Values, IReadOnlyList<FanChannel> Fans)
{
    public static readonly SensorSnapshot Empty = new(Array.Empty<SensorValue>(), Array.Empty<FanChannel>());

    private double? Max(Func<SensorValue, bool> filter) =>
        Values.Where(filter).Select(v => (double?)v.Value).Max();

    // "Distance to TjMax" zählt rückwärts und wäre als Temperatur irreführend.
    private static bool IsRealTemperature(SensorValue v) =>
        v.Kind == ReadingKind.Temperature && v.Value is > 0 and < 150 &&
        !v.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase);

    public double? CpuTemperature => Max(v => v.IsCpu && IsRealTemperature(v));
    public double? GpuTemperature => Max(v => v.IsGpu && IsRealTemperature(v) &&
        !v.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase) &&
        !v.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase));
    // Ohne Adminrechte meldet die Bibliothek 0 W; das ist "unbekannt", nicht "kein Verbrauch".
    public double? CpuPower => Max(v => v.IsCpu && v.Kind == ReadingKind.Power && PowerReading.IsPlausible(v.Value) &&
        v.Name.Contains("Package", StringComparison.OrdinalIgnoreCase));
    public double? CpuLoad => Max(v => v.IsCpu && v.Kind == ReadingKind.Load && v.Name == "CPU Total");
    public double? GpuLoad => Max(v => v.IsGpu && v.Kind == ReadingKind.Load && v.Name is "GPU Core" or "D3D 3D");

    /// <summary>
    /// Summe aller gemessenen Grafikkarten. Die integrierte Intel-Grafik steckt schon im CPU-Paket
    /// und zählt deshalb nicht, wenn eine andere Karte misst.
    /// </summary>
    public double? GpuPower
    {
        get
        {
            var readings = Values.Where(v => v.IsGpu && v.Kind == ReadingKind.Power && PowerReading.IsPlausible(v.Value) &&
                v.Name.Contains("Package", StringComparison.OrdinalIgnoreCase)).ToList();
            var dedicated = readings.Where(v => v.HardwareType != HardwareType.GpuIntel).ToList();
            if (dedicated.Count > 0) readings = dedicated;
            return readings.Count > 0 ? readings.Sum(v => v.Value) : null;
        }
    }
}

/// <summary>
/// Kapselt LibreHardwareMonitor. Ohne Adminrechte oder ohne PawnIO-Treiber fehlen
/// einzelne Sensoren; das ist kein Fehler, sondern wird in der Oberfläche erklärt.
/// </summary>
public sealed class SensorService : IDisposable
{
    public const int MinFanPercent = 25;
    public const int CriticalCpu = 90;
    public const int CriticalGpu = 85;

    private readonly object _gate = new();
    private readonly Dictionary<string, ISensor> _controls = new();
    private readonly HashSet<string> _manual = new();
    private Computer? _computer;
    private int _blindReadings;

    public bool IsAvailable { get; private set; }

    /// <summary>Wird ausgelöst, wenn die Schutzschaltung alle Lüfter an die Automatik zurückgegeben hat.</summary>
    public event Action<string>? SafetyTriggered;

    public bool HasManualFans
    {
        get { lock (_gate) return _manual.Count > 0; }
    }

    public void Open()
    {
        lock (_gate)
        {
            try
            {
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMotherboardEnabled = true,
                    IsControllerEnabled = true,
                    IsBatteryEnabled = true,
                    IsPsuEnabled = true
                };
                _computer.Open();
                IsAvailable = true;
            }
            catch (Exception ex)
            {
                Log.Error("LibreHardwareMonitor ließ sich nicht starten", ex);
            }
        }
    }

    /// <summary>Liest die Hardware neu ein, etwa nachdem PawnIO installiert wurde.</summary>
    public void Reopen()
    {
        lock (_gate)
        {
            CloseLocked();
            Open();
        }
    }

    public SensorSnapshot Read()
    {
        string? alarm = null;
        SensorSnapshot snapshot;
        lock (_gate)
        {
            if (_computer is null) return SensorSnapshot.Empty;

            var values = new List<SensorValue>();
            var fans = new List<FanChannel>();
            _controls.Clear();
            foreach (var hardware in _computer.Hardware)
                Collect(hardware, values, fans);
            snapshot = new SensorSnapshot(values, fans);

            if (_manual.Count > 0)
            {
                alarm = EvaluateSafety(snapshot.CpuTemperature, snapshot.GpuTemperature, ref _blindReadings);
                if (alarm is not null) RestoreAllLocked();
            }
        }
        if (alarm is not null)
        {
            Log.Info("Lüfter-Schutzschaltung: " + alarm);
            SafetyTriggered?.Invoke(alarm);
        }
        return snapshot;
    }

    internal static string? EvaluateSafety(double? cpu, double? gpu, ref int blindReadings)
    {
        if (cpu >= CriticalCpu) return $"CPU bei {cpu:0} °C. Alle Lüfter laufen wieder automatisch.";
        if (gpu >= CriticalGpu) return $"GPU bei {gpu:0} °C. Alle Lüfter laufen wieder automatisch.";

        // Ohne jede Temperatur wäre eine feste Drehzahl ein Blindflug.
        blindReadings = cpu is null && gpu is null ? blindReadings + 1 : 0;
        return blindReadings >= 3 ? "Keine Temperaturen mehr lesbar. Alle Lüfter laufen wieder automatisch." : null;
    }

    private void Collect(IHardware hardware, List<SensorValue> values, List<FanChannel> fans)
    {
        try
        {
            hardware.Update();
            var sensors = hardware.Sensors;
            foreach (var sensor in sensors)
            {
                ReadingKind? kind = sensor.SensorType switch
                {
                    SensorType.Temperature => ReadingKind.Temperature,
                    SensorType.Fan => ReadingKind.Fan,
                    SensorType.Power => ReadingKind.Power,
                    SensorType.Load => ReadingKind.Load,
                    _ => null
                };
                if (kind is not null && sensor.Value is { } value && !float.IsNaN(value))
                    values.Add(new SensorValue(sensor.Identifier.ToString(), hardware.Name, sensor.Name, kind.Value, value, hardware.HardwareType));
            }

            var rpmSensors = sensors.Where(s => s.SensorType == SensorType.Fan).OrderBy(s => s.Index).ToList();
            var controlSensors = sensors.Where(s => s.SensorType == SensorType.Control && s.Control is not null).OrderBy(s => s.Index).ToList();
            foreach (var control in controlSensors)
            {
                var id = control.Identifier.ToString();
                var rpm = rpmSensors.FirstOrDefault(s => s.Name == control.Name)
                          ?? rpmSensors.FirstOrDefault(s => s.Index == control.Index);
                _controls[id] = control;
                var floor = Math.Clamp((int)Math.Ceiling(control.Control.MinSoftwareValue), MinFanPercent, 100);
                fans.Add(new FanChannel(id, hardware.Name, control.Name, control.Value, rpm?.Value, floor, _manual.Contains(id)));
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Sensoren von {hardware.Name} nicht lesbar", ex);
        }

        foreach (var sub in hardware.SubHardware)
            Collect(sub, values, fans);
    }

    public bool SetFan(string id, int percent)
    {
        lock (_gate)
        {
            if (!_controls.TryGetValue(id, out var sensor)) return false;
            try
            {
                var floor = Math.Clamp((int)Math.Ceiling(sensor.Control.MinSoftwareValue), MinFanPercent, 100);
                var ceiling = Math.Max(floor, (int)Math.Min(100, sensor.Control.MaxSoftwareValue));
                // Vor dem Schreiben merken, damit auch ein halb gelungener Zugriff zurückgesetzt wird.
                _manual.Add(id);
                _blindReadings = 0;
                sensor.Control.SetSoftware(Math.Clamp(percent, floor, ceiling));
                return true;
            }
            catch (Exception ex)
            {
                Log.Error($"Lüfter {sensor.Name} nicht steuerbar", ex);
                return false;
            }
        }
    }

    public void SetFanAuto(string id)
    {
        lock (_gate) RestoreLocked(id);
    }

    public void RestoreAllFans()
    {
        lock (_gate) RestoreAllLocked();
    }

    private void RestoreAllLocked()
    {
        foreach (var id in _manual.ToList()) RestoreLocked(id);
    }

    private void RestoreLocked(string id)
    {
        if (!_controls.TryGetValue(id, out var sensor)) return;
        try
        {
            sensor.Control.SetDefault();
            _manual.Remove(id);
        }
        catch (Exception ex)
        {
            Log.Error($"Automatik für {sensor.Name} nicht wiederhergestellt", ex);
        }
    }

    public void Dispose()
    {
        lock (_gate) CloseLocked();
    }

    private void CloseLocked()
    {
        RestoreAllLocked();
        try { _computer?.Close(); }
        catch (Exception ex) { Log.Error("LibreHardwareMonitor schließen", ex); }
        _computer = null;
        _controls.Clear();
        IsAvailable = false;
    }
}
