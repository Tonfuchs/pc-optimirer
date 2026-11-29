using System.Windows;
using PowerBaer.Core;
using PowerBaer.UI.ViewModels;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PowerBaer.UI;

public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu = new();
    private readonly MainWindow _window;
    private readonly MainViewModel _model;
    private readonly Action _exit;
    private bool _hintShown;

    public TrayIcon(MainWindow window, MainViewModel model, Action exit)
    {
        _window = window;
        _model = model;
        _exit = exit;

        _icon = new Forms.NotifyIcon { Icon = LoadIcon(), Text = "PowerBär", ContextMenuStrip = _menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) _window.ShowFromTray(); };

        _model.ProfilesChanged += Rebuild;
        _model.Notify += OnNotify;
        _window.HiddenToTray += OnHidden;
        Rebuild();
    }

    private static Drawing.Icon LoadIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri("/PowerBaer;component/app.ico", UriKind.Relative));
            if (resource is not null)
            {
                using var stream = resource.Stream;
                return new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Tray-Symbol", ex);
        }
        return Drawing.SystemIcons.Application;
    }

    private void Rebuild()
    {
        _menu.Items.Clear();
        _menu.Items.Add("PowerBär öffnen", null, (_, _) => _window.ShowFromTray());
        _menu.Items.Add(new Forms.ToolStripSeparator());
        foreach (var item in _model.Profiles)
        {
            var profile = item.Profile;
            var entry = new Forms.ToolStripMenuItem(profile.Name.Replace("&", "&&"))
            {
                Checked = item.IsActive,
                Enabled = _model.CanWrite
            };
            entry.Click += async (_, _) =>
            {
                try { await _model.ApplyProfileAsync(profile); }
                catch (Exception ex) { Log.Error("Profilwechsel aus dem Tray", ex); }
            };
            _menu.Items.Add(entry);
        }
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Beenden", null, (_, _) => _exit());
    }

    private void OnNotify(string message)
    {
        if (!_window.IsVisible) _icon.ShowBalloonTip(4000, "PowerBär", message, Forms.ToolTipIcon.Info);
    }

    private void OnHidden()
    {
        if (_hintShown) return;
        _hintShown = true;
        _icon.ShowBalloonTip(3000, "PowerBär läuft weiter", "Rechtsklick auf den Bären wechselt Profile.", Forms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        _model.ProfilesChanged -= Rebuild;
        _model.Notify -= OnNotify;
        _window.HiddenToTray -= OnHidden;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
