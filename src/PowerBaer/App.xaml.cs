using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using PowerBaer.Core;
using PowerBaer.Profiles;
using PowerBaer.Themes;
using PowerBaer.Tools;
using PowerBaer.UI;
using PowerBaer.UI.ViewModels;

namespace PowerBaer;

public partial class App : Application
{
    private const string InstanceName = "PowerBaer.Instance";
    private const string ShowSignalName = "PowerBaer.Show";

    private Mutex? _mutex;
    private EventWaitHandle? _showSignal;
    private RegisteredWaitHandle? _showWait;
    private HardwareContext? _hardware;
    private MainViewModel? _model;
    private TrayIcon? _tray;
    private bool _reportingError;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherError;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error("Unbehandelter Fehler", args.ExceptionObject as Exception);
            RestoreFans();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreFans();
        SessionEnding += (_, _) => RestoreFans();

        var settings = AppSettings.Load();
        ThemeManager.Apply(settings.Style, settings.Mode);

        var args = e.Args;
        if (Argument(args, "--diag") is { } report)
        {
            Shutdown(await DeveloperTools.WriteDiagnosticsAsync(report));
            return;
        }
        if (Argument(args, "--screenshot") is { } folder)
        {
            Shutdown(await DeveloperTools.ScreenshotAsync(folder, settings));
            return;
        }
        if (Argument(args, "--make-icon") is { } icon)
        {
            Shutdown(DeveloperTools.MakeIcon(icon));
            return;
        }

        var autostart = args.Contains(Autostart.Argument);
        var readOnly = args.Contains("--readonly");
        if (autostart && !Admin.IsElevated)
        {
            // Beim Anmelden keinen Dialog zeigen; ohne Adminrechte wird nur gelesen.
            readOnly = true;
        }
        if (!readOnly && !Admin.IsElevated)
        {
            var choice = Dialogs.AskStartMode();
            if (choice == Dialogs.StartChoice.Beenden)
            {
                Shutdown();
                return;
            }
            if (choice == Dialogs.StartChoice.Administrator)
            {
                if (Admin.TryRestartElevated())
                {
                    Shutdown();
                    return;
                }
                MessageBox.Show("Ohne Bestätigung im UAC-Dialog startet PowerBär im Nur-Lesen-Modus.", "PowerBär");
            }
            readOnly = true;
        }

        // Beim Neustart als Administrator oder nach einem Update braucht die alte Instanz einen Moment zum Beenden.
        var wait = args.Contains("--updated") ? 20000 : args.Contains("--elevated") ? 5000 : 0;
        if (!AcquireInstance(wait))
        {
            SignalRunningInstance();
            Shutdown();
            return;
        }

        _hardware = new HardwareContext { ReadOnly = readOnly };
        _model = new MainViewModel(_hardware, settings);
        var window = new MainWindow(_model);
        MainWindow = window;

        _tray = new TrayIcon(window, _model, ExitApplication);
        _model.RestartRequested += RestartElevated;
        _model.Update.RestartRequested += RestartAfterUpdate;
        ListenForShowSignal(window);
        if (autostart) window.StartHidden();
        else window.Show();
        _ = _model.LoadAutostartAsync();

        // Beides läuft nebenher, damit weder Netz noch Dateisystem den Start aufhalten.
        _ = Updater.CleanUpAsync();
        _ = _model.Update.CheckAsync();

        try
        {
            await _model.InitializeAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Initialisierung", ex);
            _model.Status = "Ein Teil der Hardware ließ sich nicht erkennen. Details stehen im Protokoll.";
        }
    }

    private static string? Argument(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private bool AcquireInstance(int waitMs)
    {
        try
        {
            _mutex = new Mutex(false, InstanceName);
            try { return _mutex.WaitOne(waitMs); }
            catch (AbandonedMutexException) { return true; }
        }
        catch (UnauthorizedAccessException)
        {
            // Es läuft bereits eine Instanz mit höheren Rechten.
            return false;
        }
    }

    private void ReleaseInstance()
    {
        if (_mutex is null) return;
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex.Dispose();
        _mutex = null;
    }

    private void ListenForShowSignal(MainWindow window)
    {
        try
        {
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal,
                (_, _) => Dispatcher.BeginInvoke(window.ShowFromTray), null, Timeout.Infinite, false);
        }
        catch (Exception ex)
        {
            Log.Error("Signal für Zweitstart", ex);
        }
    }

    private static void SignalRunningInstance()
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(ShowSignalName);
            signal.Set();
        }
        catch
        {
            MessageBox.Show("PowerBär läuft bereits. Du findest das Symbol unten rechts im Infobereich.", "PowerBär");
        }
    }

    private void RestartElevated()
    {
        ReleaseInstance();
        if (Admin.TryRestartElevated()) ExitApplication();
        else AcquireInstance(0);
    }

    private void RestartAfterUpdate()
    {
        // Die neue Instanz wartet, bis diese hier Hardware und Instanzsperre freigegeben hat.
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        info.ArgumentList.Add("--updated");
        if (_hardware?.ReadOnly == true) info.ArgumentList.Add("--readonly");
        try
        {
            Process.Start(info)?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Neustart nach Update", ex);
            MessageBox.Show("Das Update ist installiert. Bitte PowerBär beenden und neu starten.", "PowerBär");
            return;
        }
        ExitApplication();
    }

    private void ExitApplication()
    {
        if (MainWindow is MainWindow window)
        {
            window.ExitRequested = true;
            window.Close();
        }
        else Shutdown();
    }

    private void RestoreFans()
    {
        try { _hardware?.Sensors.RestoreAllFans(); }
        catch (Exception ex) { Log.Error("Lüfter zurücksetzen", ex); }
    }

    private void OnDispatcherError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Oberflächenfehler", e.Exception);
        // Im Zweifel regelt wieder die Firmware.
        RestoreFans();
        e.Handled = true;
        if (_reportingError) return;
        _reportingError = true;
        MessageBox.Show($"Es ist ein Fehler aufgetreten:\n{e.Exception.Message}\n\nPowerBär läuft weiter. Details stehen in\n{AppPaths.File("powerbaer.log")}", "PowerBär");
        _reportingError = false;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _showWait?.Unregister(null);
        _showSignal?.Dispose();
        _model?.Dispose();
        _hardware?.Dispose();
        _hardware = null;
        ReleaseInstance();
        base.OnExit(e);
    }
}
