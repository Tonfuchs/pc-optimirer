using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PowerBaer.Themes;

namespace PowerBaer.UI;

/// <summary>Kleine, zum aktiven Theme passende Dialoge.</summary>
public static class Dialogs
{
    public enum StartChoice { Administrator, NurLesen, Beenden }

    public static StartChoice AskStartMode()
    {
        var choice = StartChoice.Beenden;
        var window = Create("PowerBär starten", "logo", "Wie möchtest du starten?",
            "Für Lüfter, Energiepläne, CPU-Grenzen, GPU-Power-Limit und alle Sensoren braucht PowerBär Adminrechte. " +
            "Im Nur-Lesen-Modus werden Werte nur angezeigt und nichts am PC verändert.", out _, out var buttons);

        Add(buttons, window, "Als Administrator starten", true, () => choice = StartChoice.Administrator, isDefault: true);
        Add(buttons, window, "Nur lesen", false, () => choice = StartChoice.NurLesen);
        window.ShowDialog();
        return choice;
    }

    /// <summary>
    /// Wie in den Windows-Einstellungen: Ohne Bestätigung wird die alte Einstellung
    /// wiederhergestellt, falls der Bildschirm mit dem neuen Modus schwarz bleibt.
    /// </summary>
    public static bool ConfirmDisplayChange(Window? owner, string description)
    {
        var keep = false;
        var seconds = 15;
        var window = Create("Anzeige prüfen", "balanced", "Einstellung behalten?", "", out var body, out var buttons);
        void Refresh() => body.Text = $"{description}\n\nIn {seconds} Sekunden wird der vorherige Wert wiederhergestellt.";
        Refresh();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            if (--seconds <= 0) window.Close();
            else Refresh();
        };

        Add(buttons, window, "Behalten", true, () => keep = true);
        // Enter und Esc führen absichtlich zum Zurücksetzen: Bei schwarzem Bild tippt man blind.
        Add(buttons, window, "Zurücksetzen", false, () => keep = false, isDefault: true, isCancel: true);

        if (owner is { IsVisible: true }) window.Owner = owner;
        timer.Start();
        window.ShowDialog();
        timer.Stop();
        return keep;
    }

    private static Window Create(string title, string bear, string heading, string text, out TextBlock body, out StackPanel buttons)
    {
        var window = new Window
        {
            Title = title,
            Width = 500,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Topmost = true,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
        };
        window.SetResourceReference(Control.BackgroundProperty, "Brush.Window");
        window.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
        window.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(window);

        var root = new StackPanel { Margin = new Thickness(24) };
        var image = new Image { Source = BearImages.Get(bear), Height = 96, Margin = new Thickness(0, 0, 0, 12) };
        image.SetResourceReference(UIElement.VisibilityProperty, "Vis.Bear");
        root.Children.Add(image);

        var headingBlock = new TextBlock { Text = heading };
        headingBlock.SetResourceReference(FrameworkElement.StyleProperty, "H1");
        root.Children.Add(headingBlock);

        body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        root.Children.Add(body);

        buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        root.Children.Add(buttons);
        window.Content = root;
        return window;
    }

    private static void Add(StackPanel panel, Window window, string text, bool accent, Action onClick, bool isDefault = false, bool isCancel = false)
    {
        var button = new Button { Content = text, Margin = new Thickness(10, 0, 0, 0), MinWidth = 120, IsDefault = isDefault, IsCancel = isCancel };
        if (accent) button.SetResourceReference(FrameworkElement.StyleProperty, "AccentButton");
        button.Click += (_, _) =>
        {
            onClick();
            window.Close();
        };
        panel.Children.Add(button);
    }
}
