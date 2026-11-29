using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PowerBaer.Hardware;
using PowerBaer.Themes;

namespace PowerBaer.UI;

/// <summary>"Lizenzen &amp; Info": Version, SmartScreen-Hinweis und die eingebetteten Lizenztexte.</summary>
public static class InfoDialog
{
    public static string Version =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";

    internal static string AboutText =>
        $"""
         PowerBär {Version}
         Copyright (c) 2026 Tonfuchs. Freie Software unter der MIT-Lizenz, ohne jede Gewährleistung.

         WARUM WARNT WINDOWS BEIM ERSTEN START?

         PowerBär ist ein Community-Programm ohne gekauftes Code-Signing-Zertifikat. Windows SmartScreen kennt deshalb keinen Herausgeber und hat noch keine Erfahrungswerte zu der Datei. Es zeigt dann „Der Computer wurde durch Windows geschützt“. Das bedeutet „unbekannt“ und ist keine Virenprüfung: Die Meldung sagt weder, dass die Datei schädlich ist, noch dass sie sicher ist.

         Starten kannst du über „Weitere Informationen“ und dann „Trotzdem ausführen“. Tu das nur, wenn du die Datei aus der offiziellen Quelle hast. Ob sie unverändert ist, zeigt der Vergleich mit der veröffentlichten Prüfsumme aus SHA256.txt:

             Get-FileHash .\PowerBaer.exe -Algorithm SHA256

         Auf manchen Firmen-PCs oder mit aktivierter „Intelligenter App-Steuerung“ von Windows 11 gibt es keinen Knopf zum Trotzdem-Ausführen. Dort startet die Datei nicht.

         ADMINRECHTE

         Energiepläne, CPU-Werte, GPU-Limit, Lüfter und viele Sensoren brauchen Adminrechte. Im Nur-Lesen-Modus ändert PowerBär nichts am PC.

         DATENSCHUTZ

         PowerBär überträgt keine Daten über deinen PC. Ins Netz geht nur die Updatesuche: Beim Start und über „Nach Update suchen“ fragt die App bei GitHub nach der neuesten Version, wobei GitHub wie bei jedem Webaufruf deine IP-Adresse sieht. Die Suche beim Start lässt sich mit „Auto-Updatesuche“ abschalten. Heruntergeladen wird erst nach deinem Klick. Die Liste laufender Programme dient nur der Konflikt- und Lasterkennung und wird nicht gespeichert. Einstellungen und Protokoll liegen in %APPDATA%\PowerBaer. Der Knopf „PawnIO herunterladen“ öffnet eine Webseite im Browser: {PawnIoService.DownloadUrl}
         """;

    internal static string ReadDocument(string name)
    {
        var resource = Application.GetResourceStream(new Uri($"/PowerBaer;component/Docs/{name}", UriKind.Relative));
        if (resource is null) return $"{name} fehlt in dieser Ausgabe.";
        using var reader = new StreamReader(resource.Stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static void Show(Window? owner)
    {
        var window = Build(out _);
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        window.ShowDialog();
    }

    internal static Window Build(out FrameworkElement root)
    {
        var window = new Window
        {
            Title = "Lizenzen & Info",
            Width = 780,
            Height = 640,
            MinWidth = 520,
            MinHeight = 400,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 13.5
        };
        window.SetResourceReference(Control.BackgroundProperty, "Brush.Window");
        window.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
        window.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(window);

        var grid = new DockPanel { Margin = new Thickness(18) };
        var surface = new Border { Child = grid };
        surface.SetResourceReference(Border.BackgroundProperty, "Brush.Window");

        var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(tabs, Dock.Top);
        grid.Children.Add(tabs);

        var close = new Button
        {
            Content = "Schließen", IsCancel = true, IsDefault = true, MinWidth = 120,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0)
        };
        close.Click += (_, _) => window.Close();
        DockPanel.SetDock(close, Dock.Bottom);
        grid.Children.Add(close);

        // Ein schreibgeschütztes Textfeld ließe sich zwar markieren, passt aber nicht in die schlanke Vorlage.
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = text, Padding = new Thickness(0, 0, 8, 0) };
        var card = new Border { Child = scroll };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        card.Margin = new Thickness(0);
        grid.Children.Add(card);

        var current = "";
        var pages = new (string Label, Func<string> Load)[]
        {
            ("Info & SmartScreen", () => AboutText),
            ("PowerBär-Lizenz", () => ReadDocument("LICENSE.md")),
            ("Drittanbieter", () => ReadDocument("THIRD-PARTY-NOTICES.md"))
        };
        foreach (var (label, load) in pages)
        {
            var tab = new RadioButton { Content = label, GroupName = "InfoPages", Margin = new Thickness(0, 0, 6, 0) };
            tab.SetResourceReference(FrameworkElement.StyleProperty, "Segment");
            tab.Checked += (_, _) =>
            {
                text.Text = current = load();
                scroll.ScrollToTop();
            };
            tabs.Children.Add(tab);
        }

        var copy = new Button { Content = "Diese Seite kopieren", Margin = new Thickness(12, 0, 0, 0) };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(current); }
            catch (System.Runtime.InteropServices.COMException) { } // Zwischenablage gerade belegt
        };
        tabs.Children.Add(copy);
        ((RadioButton)tabs.Children[0]).IsChecked = true;

        window.Content = root = surface;
        return window;
    }
}
