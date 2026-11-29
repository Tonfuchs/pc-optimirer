using System.Windows.Input;
using PowerBaer.Core;
using PowerBaer.Hardware;

namespace PowerBaer.UI.ViewModels;

public sealed class UpdateViewModel : Observable
{
    private readonly AppSettings _settings;
    private readonly Action<string> _status;
    private UpdateInfo? _available;
    private string _text = "";
    private bool _installing;

    public UpdateViewModel(AppSettings settings, Action<string> status)
    {
        _settings = settings;
        _status = status;
        CheckCommand = new RelayCommand(() => CheckAsync(manual: true), () => !_installing);
        InstallCommand = new RelayCommand(InstallAsync, () => _available is not null && !_installing);
    }

    public RelayCommand CheckCommand { get; }
    public RelayCommand InstallCommand { get; }

    /// <summary>Die neue EXE liegt bereit, die App muss sich neu starten.</summary>
    public event Action? RestartRequested;

    public bool IsAvailable => _available is not null;
    public string Text { get => _text; private set => Set(ref _text, value); }
    public string ButtonText => Updater.CanSelfUpdate ? "Jetzt aktualisieren" : "Download-Seite öffnen";

    public bool CheckAutomatically
    {
        get => _settings.CheckForUpdates;
        set { _settings.CheckForUpdates = value; _settings.Save(); Raise(); }
    }

    public async Task CheckAsync(bool manual = false)
    {
        if (_installing || (!manual && !CheckAutomatically)) return;
        if (manual) _status("Suche nach Updates …");
        try
        {
            _available = await Updater.CheckAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Updateprüfung", ex);
            // Beim automatischen Start ohne Netz soll nichts stören.
            if (manual) _status("Die Suche nach Updates hat nicht geklappt. Besteht eine Internetverbindung?");
            return;
        }

        if (_available is { } update)
            Text = $"PowerBär {update.Version} ist verfügbar (installiert: {Updater.CurrentVersion}).";
        Raise(nameof(IsAvailable));
        CommandManager.InvalidateRequerySuggested();
        if (manual) _status(_available is null ? $"PowerBär {Updater.CurrentVersion} ist aktuell." : Text);
    }

    private async Task InstallAsync()
    {
        if (_available is not { } update) return;
        if (!Updater.CanSelfUpdate)
        {
            OpenReleasePage();
            return;
        }

        _installing = true;
        try
        {
            var progress = new Progress<int>(percent =>
            {
                if (_installing) Text = $"PowerBär {update.Version} wird geladen … {percent} %";
            });
            await Updater.InstallAsync(update, progress);
            RestartRequested?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error("Update", ex);
            _installing = false;
            Text = $"Update fehlgeschlagen: {ex.Message}";
            OpenReleasePage();
        }
    }

    private void OpenReleasePage() => _status(Links.Open(Updater.ReleasePage)
        ? "Die Download-Seite öffnet sich im Browser."
        : "Der Browser ließ sich nicht öffnen. Adresse: " + Updater.ReleasePage);
}
