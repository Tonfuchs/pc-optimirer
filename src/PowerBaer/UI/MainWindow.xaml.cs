using System.ComponentModel;
using System.Windows;
using PowerBaer.Themes;
using PowerBaer.UI.ViewModels;

namespace PowerBaer.UI;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;

    public MainWindow(MainViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;

        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && _model.MinimizeToTray) HideToTray();
        };
        IsVisibleChanged += (_, _) => _model.IsWindowVisible = IsVisible;
    }

    private async void OnAutostartClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.CheckBox box)
            await _model.SetAutostartAsync(box.IsChecked == true);
    }

    /// <summary>Beim Autostart bleibt das Fenster zu, nur das Tray-Symbol erscheint.</summary>
    public void StartHidden() => _model.IsWindowVisible = false;

    /// <summary>true, sobald wirklich beendet werden soll.</summary>
    public bool ExitRequested { get; set; }

    public event Action? HiddenToTray;

    private void HideToTray()
    {
        Hide();
        HiddenToTray?.Invoke();
    }

    public void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        _ = _model.PollAsync(force: true);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (ExitRequested) return;
        if (_model.CloseToTray)
        {
            e.Cancel = true;
            HideToTray();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Application.Current.Shutdown();
    }
}
