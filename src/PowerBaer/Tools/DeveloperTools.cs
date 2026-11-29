using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PowerBaer.Budget;
using PowerBaer.Core;
using PowerBaer.Hardware;
using PowerBaer.Profiles;
using PowerBaer.Themes;
using PowerBaer.UI;
using PowerBaer.UI.ViewModels;

namespace PowerBaer.Tools;

/// <summary>Hilfsmodi für Fehlersuche und Build. Keiner davon verändert Einstellungen am PC.</summary>
internal static class DeveloperTools
{
    /// <summary>--diag datei.txt: Hardwarebericht, auch hilfreich für Fehlermeldungen von Nutzern.</summary>
    public static async Task<int> WriteDiagnosticsAsync(string path)
    {
        try
        {
            using var hardware = new HardwareContext { ReadOnly = true };
            var text = new StringBuilder();
            var system = await Task.Run(SystemInfo.Detect);
            text.AppendLine($"PowerBär-Bericht, {DateTime.Now:g}, Adminrechte: {Admin.IsElevated}");
            text.AppendLine($"{system.FormFactor}, Akku: {system.HasBattery}\nCPU: {system.Cpu}\nGerät: {system.Computer}\nMainboard: {system.Mainboard}");

            text.AppendLine("\n[Energiepläne]");
            foreach (var plan in hardware.Power.GetPlans())
                text.AppendLine($"{(plan.IsActive ? "*" : " ")} {plan.Name} {plan.Id}  CPU: {hardware.Power.GetCpuLimits(plan.Id)}");

            text.AppendLine("\n[Monitore]");
            foreach (var m in await Task.Run(hardware.Monitors.Scan))
                text.AppendLine($"{m.DeviceName} {m.Name} {m.Width}x{m.Height} @ {m.RefreshRate} Hz, intern={m.IsInternal}, " +
                                $"Raten=[{string.Join(",", m.SupportedRates)}], Helligkeit={m.BrightnessMethod} {m.Brightness}");

            text.AppendLine("\n[GPU]");
            foreach (var a in hardware.Gpu.GetAdapters()) text.AppendLine($"{a.Vendor}: {a.Name} ({a.DriverVersion})");
            foreach (var g in await hardware.Gpu.QueryNvidiaAsync()) text.AppendLine($"{g} steuerbar={g.CanSetPowerLimit}");

            text.AppendLine($"\n[FPS] {hardware.Fps.StatusText}");

            var processes = await Task.Run(ProcessScanner.Scan);
            text.AppendLine("\n[Steuerprogramme] " + string.Join(", ", ExternalTools.Detect(processes).Select(t => t.Name)));

            var pawnIo = await Task.Run(PawnIoService.Query);
            text.AppendLine($"\n[Sensoren] PawnIO={pawnIo.State} {pawnIo.Version}");
            await Task.Run(hardware.Sensors.Open);
            await Task.Run(hardware.Sensors.Read);
            await Task.Delay(1500);
            var snapshot = await Task.Run(hardware.Sensors.Read);
            text.AppendLine($"CPU {snapshot.CpuTemperature} °C, GPU {snapshot.GpuTemperature} °C, CPU {snapshot.CpuPower} W, Last {snapshot.CpuLoad} %");
            foreach (var v in snapshot.Values) text.AppendLine($"{v.Kind,-11} {v.Hardware} / {v.Name} = {v.Value:0.#}");
            foreach (var f in snapshot.Fans) text.AppendLine($"Regler      {f.Hardware} / {f.Name} = {f.Percent:0} % ({f.Rpm:0} U/min), Minimum {f.MinPercent} %");

            var nvidia = await hardware.Gpu.QueryNvidiaAsync();
            var model = PowerModel.Describe(system.Cpu, system.IsLaptop, hardware.Gpu.GetAdapters(), nvidia);
            var activity = ActivityDetector.Detect(processes, snapshot.GpuLoad, snapshot.CpuLoad);
            var live = BudgetAdvisor.Measure(model, snapshot.CpuPower, snapshot.CpuLoad,
                snapshot.GpuPower, snapshot.GpuLoad);
            text.AppendLine($"\n[Budget] {model.Cpu}, feste GPU {model.FixedGpuWatts} W, Rest {model.RestWatts} W, " +
                            $"Regler {model.SliderMin}-{model.SliderMax} W");
            text.AppendLine($"Aktivität: {activity.Description}; jetzt ca. {live.Total:0} W (CPU geschätzt={live.CpuEstimated}, GPU geschätzt={live.GpuEstimated})");
            foreach (var watts in new[] { 95, 260, 350, model.SliderMax }.Distinct())
            {
                var assessment = BudgetAdvisor.Assess(watts, model, activity, live.MeasuredTotal);
                var split = PowerModel.Split(watts, model, false, false, activity.Gaming);
                text.AppendLine($"{watts,4} W: {assessment.Level}, CPU {split.CpuWatts} W = {split.CpuPercent} %, " +
                                $"GPU [{string.Join(", ", split.Gpus.Select(g => g.Watts))}], erreichbar ab {split.LowestReachable} W");
            }

            File.WriteAllText(path, text.ToString());
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Diagnose", ex);
            File.WriteAllText(path, ex.ToString());
            return 1;
        }
    }

    /// <summary>--screenshot ordner: rendert alle Seiten in allen Themes als PNG.</summary>
    public static async Task<int> ScreenshotAsync(string folder, AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var hardware = new HardwareContext { ReadOnly = true };
            using var model = new MainViewModel(hardware, settings);
            var window = new MainWindow(model) { ShowActivated = false, Left = -4000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual };
            window.Show();
            await model.InitializeAsync();
            var tabs = (TabControl)window.FindName("Tabs");
            var root = (FrameworkElement)window.FindName("Root");
            var names = new[] { "uebersicht", "monitore", "energie", "kuehlung", "profile" };

            foreach (var (theme, style, mode) in new[]
                     {
                         ("baer", AppStyle.TuerkisBaer, ColorMode.System),
                         ("win-hell", AppStyle.Windows11, ColorMode.Hell),
                         ("win-dunkel", AppStyle.Windows11, ColorMode.Dunkel)
                     })
            {
                // Nur im Speicher umschalten; die gespeicherte Einstellung bleibt unberührt.
                ThemeManager.Apply(style, mode);
                for (var i = 0; i < names.Length; i++)
                {
                    tabs.SelectedIndex = i;
                    // Im Profil-Tab auch den Editor zeigen, falls ein eigenes Profil existiert.
                    await Settle();
                    Save(root, Path.Combine(folder, $"{theme}-{names[i]}.png"));
                }
                model.PreviewEditor(PowerProfile.Presets()[2]);
                await Settle();
                Save(root, Path.Combine(folder, $"{theme}-editor.png"));
                // Den unteren Teil des Editors mit der Zuständigkeit zeigen.
                ScrollToEnd(root);
                await Settle();
                Save(root, Path.Combine(folder, $"{theme}-editor-ende.png"));

                var info = InfoDialog.Build(out var infoRoot);
                (info.ShowActivated, info.WindowStartupLocation, info.Left, info.Top) = (false, WindowStartupLocation.Manual, -4000, 0);
                info.Show();
                await Settle();
                Save(infoRoot, Path.Combine(folder, $"{theme}-info.png"));
                info.Close();
            }

            // Zum Schluss die Warnzustände, weil die Vorschau das Messen anhält.
            model.PreviewWarnings(110);
            window.Height = 1500;
            foreach (var (theme, style, mode) in new[]
                     {
                         ("baer", AppStyle.TuerkisBaer, ColorMode.System),
                         ("win-dunkel", AppStyle.Windows11, ColorMode.Dunkel)
                     })
            {
                ThemeManager.Apply(style, mode);
                foreach (var (index, name) in new[] { (0, "uebersicht"), (2, "energie"), (3, "kuehlung") })
                {
                    tabs.SelectedIndex = index;
                    await Settle();
                    Save(root, Path.Combine(folder, $"warnung-{theme}-{name}.png"));
                }
            }

            foreach (var bear in new[] { "logo", "eco", "balanced", "leistung", "eigen" })
            {
                var image = new Image { Source = BearImages.Get(bear), Width = 384, Height = 384 };
                image.Measure(new Size(384, 384));
                image.Arrange(new Rect(0, 0, 384, 384));
                Save(image, Path.Combine(folder, $"bear-{bear}.png"));
            }

            window.ExitRequested = true;
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Screenshot", ex);
            File.WriteAllText(Path.Combine(folder, "fehler.txt"), ex.ToString());
            return 1;
        }

        static async Task Settle()
        {
            await Task.Delay(500);
            await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>--make-icon app.ico: erzeugt das Programmsymbol aus logo.svg.</summary>
    public static int MakeIcon(string path)
    {
        try
        {
            var source = BearImages.Logo ?? throw new InvalidOperationException("logo.svg fehlt");
            var sizes = new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
            var images = sizes.Select(size =>
            {
                var visual = new DrawingVisual();
                using (var context = visual.RenderOpen()) context.DrawImage(source, new Rect(0, 0, size, size));
                var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                return Encode(bitmap);
            }).ToList();

            // ICO-Container mit PNG-Einträgen, ab Windows Vista unterstützt.
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write((short)0);
            writer.Write((short)1);
            writer.Write((short)sizes.Length);
            var offset = 6 + 16 * sizes.Length;
            for (var i = 0; i < sizes.Length; i++)
            {
                writer.Write((byte)(sizes[i] % 256));
                writer.Write((byte)(sizes[i] % 256));
                writer.Write((short)0);
                writer.Write((short)1);
                writer.Write((short)32);
                writer.Write(images[i].Length);
                writer.Write(offset);
                offset += images[i].Length;
            }
            foreach (var image in images) writer.Write(image);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Symbol erzeugen", ex);
            return 1;
        }
    }

    private static void ScrollToEnd(DependencyObject element)
    {
        if (element is ScrollViewer { IsVisible: true } viewer) viewer.ScrollToEnd();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            ScrollToEnd(VisualTreeHelper.GetChild(element, i));
    }

    private static void Save(FrameworkElement element, string path)
    {
        var width = (int)Math.Ceiling(element.ActualWidth);
        var height = (int)Math.Ceiling(element.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        File.WriteAllBytes(path, Encode(bitmap));
    }

    private static byte[] Encode(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
