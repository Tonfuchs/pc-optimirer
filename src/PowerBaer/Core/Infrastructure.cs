using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace PowerBaer.Core;

public static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PowerBaer");

    public static string File(string name) => Path.Combine(DataDir, name);
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("FEHLER", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                var path = AppPaths.File("powerbaer.log");
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 512 * 1024)
                    System.IO.File.Move(path, path + ".alt", overwrite: true);
                System.IO.File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Ein nicht schreibbares Protokoll darf die App nie beenden.
        }
    }
}

public static class JsonStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static T? Load<T>(string path) where T : class
    {
        try
        {
            return System.IO.File.Exists(path)
                ? JsonSerializer.Deserialize<T>(System.IO.File.ReadAllText(path), Options)
                : null;
        }
        catch (Exception ex)
        {
            Log.Error($"Konnte {Path.GetFileName(path)} nicht lesen", ex);
            // Defekte Datei aufheben, damit das nächste Speichern sie nicht still überschreibt.
            try { System.IO.File.Copy(path, path + ".defekt", overwrite: true); } catch { }
            return null;
        }
    }

    public static bool Save<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
            System.IO.File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Konnte {Path.GetFileName(path)} nicht speichern", ex);
            return false;
        }
    }
}

public sealed class AppSettings
{
    public AppStyle Style { get; set; } = AppStyle.TuerkisBaer;
    public ColorMode Mode { get; set; } = ColorMode.System;
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; }
    public bool CheckForUpdates { get; set; } = true;
    public string? LastProfile { get; set; }

    public ControlOwner FanOwner { get; set; } = ControlOwner.PowerBaer;
    public ControlOwner GpuOwner { get; set; } = ControlOwner.PowerBaer;
    public ControlOwner CpuOwner { get; set; } = ControlOwner.PowerBaer;

    /// <summary>Zuletzt angewendetes Gesamtbudget in Watt, null wenn keines gilt.</summary>
    public int? PowerBudgetWatts { get; set; }
    /// <summary>Werte von vor dem Budget, damit es sich wieder aufheben lässt.</summary>
    public PowerBaer.Budget.BudgetRestore? BudgetRestore { get; set; }

    public ControlOwner OwnerOf(ControlArea area) => area switch
    {
        ControlArea.Luefter => FanOwner,
        ControlArea.GpuLimit => GpuOwner,
        _ => CpuOwner
    };

    public void SetOwner(ControlArea area, ControlOwner owner)
    {
        if (area == ControlArea.Luefter) FanOwner = owner;
        else if (area == ControlArea.GpuLimit) GpuOwner = owner;
        else CpuOwner = owner;
    }

    public static AppSettings Load() => JsonStore.Load<AppSettings>(AppPaths.File("settings.json")) ?? new AppSettings();
    public void Save() => JsonStore.Save(AppPaths.File("settings.json"), this);
}

public enum AppStyle { Windows11, TuerkisBaer }

public enum ColorMode { System, Hell, Dunkel }

public static class Admin
{
    public static bool IsElevated { get; } = CheckElevated();

    private static bool CheckElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Startet die App über den UAC-Dialog neu. false, wenn abgelehnt.</summary>
    public static bool TryRestartElevated()
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return false;
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--elevated") { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception ex)
        {
            Log.Error("Neustart als Administrator abgebrochen", ex);
            return false;
        }
    }
}

public sealed record ProcessResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
}

public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(string file, IEnumerable<string> args, int timeoutMs = 8000)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var process = Process.Start(psi);
            if (process is null) return new ProcessResult(-1, "", "Prozess ließ sich nicht starten");

            using var cts = new CancellationTokenSource(timeoutMs);
            var stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
            var stderr = process.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                return new ProcessResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                return new ProcessResult(-1, "", "Zeitüberschreitung");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"{Path.GetFileName(file)} fehlgeschlagen", ex);
            return new ProcessResult(-1, "", ex.Message);
        }
    }
}

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RelayCommand : ICommand
{
    private readonly Func<object?, Task> _run;
    private readonly Func<object?, bool>? _can;
    private bool _busy;

    public RelayCommand(Action run, Func<bool>? can = null)
        : this(_ => { run(); return Task.CompletedTask; }, can is null ? null : _ => can()) { }

    public RelayCommand(Func<Task> run, Func<bool>? can = null)
        : this(_ => run(), can is null ? null : _ => can()) { }

    public RelayCommand(Func<object?, Task> run, Func<object?, bool>? can = null)
    {
        _run = run;
        _can = can;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => !_busy && (_can?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        _busy = true;
        try
        {
            await _run(parameter);
        }
        catch (Exception ex)
        {
            Log.Error("Aktion fehlgeschlagen", ex);
            System.Windows.MessageBox.Show($"Die Aktion hat nicht geklappt:\n{ex.Message}", "PowerBär");
        }
        finally
        {
            _busy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
