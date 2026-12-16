using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NetworkCentral.Core.Activity;
using NetworkCentral.Core.Demo;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Recovery;
using NetworkCentral.Core.Service;
using NetworkCentral.Core.Vendors;
using NetworkCentral.Ui.ViewModels;
using NetworkCentral.Ui.Views;

namespace NetworkCentral.Preview
{
    /// <summary>
    /// Usage:
    ///   NetworkCentral.Preview                         opens the Network tab in a window, with a simulated site
    ///   NetworkCentral.Preview --png out.png           renders it to an image and exits
    ///   --section Cameras                       Overview, Cameras, Switches or Activity
    ///   --camera "Loading Dock 3"               selects a camera (implies --section Cameras)
    ///   --switch "Warehouse East" --port 5      selects a switch and port (implies --section Switches)
    ///   --drop 2                                shows the line where a dragged switch would land
    ///   --drag "Link:80,Port:-20"               drags header dividers (column:pixels) before rendering
    ///   --check-keys [--swallow-alt]            clicks the --switch row, presses Alt+Up/Down inside an off-screen window, reports
    ///   --confirm                               opens the power cycle confirmation for the selected or most urgent camera
    ///   --quiet                                 nothing wrong anywhere
    ///   --waiting                               the state before the Event Server answers
    ///   --no-permission                         as a user who may not power cycle
    ///   --size 1440x900                         window or image size
    /// </summary>
    internal static class Program
    {
        private static readonly DateTimeOffset End = new DateTimeOffset(2026, 11, 13, 14, 20, 0, TimeSpan.FromHours(-6));

        [STAThread]
        private static int Main(string[] args)
        {
            string? png = Value(args, "--png");
            int width = 1440, height = 900;
            if (Value(args, "--size") is string size)
            {
                var parts = size.Split('x');
                width = int.Parse(parts[0]);
                height = int.Parse(parts[1]);
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var clock = new Clock(End.AddMinutes(-40));
            var site = new DemoSite(() => clock.Now);
            var service = new NetworkService(site, _ => site, null, () => clock.Now);
            service.Configure(new[]
            {
                new ControllerConfig
                {
                    Id = new Guid("a1b2c3d4-0000-4000-8000-00000000c0de"),
                    Name = "UDM Pro",
                    Settings = new ControllerSettings(new Dictionary<string, string?> { ["Address"] = "192.168.1.1" }),
                    Policy = RecoveryPolicy.Default,
                },
            });

            if (!args.Contains("--quiet")) Script(site, service, clock).GetAwaiter().GetResult();
            else Play(service, clock, End).GetAwaiter().GetResult();

            var actions = new PreviewActions(service, !args.Contains("--no-permission"));
            var shell = new NetworkShell(actions) { Width = width, Height = height };
            Func<DateTimeOffset> now = png != null ? () => End : () => DateTimeOffset.Now;
            shell.Clock = now;
            if (!args.Contains("--waiting")) shell.ViewModel.Apply(service.View, End);

            string? camera = Value(args, "--camera");
            string? switchName = Value(args, "--switch");
            if (camera != null)
            {
                Guid id = service.View.Devices.First(d => d.Name == camera).Id;
                shell.ViewModel.ShowCamera(id);
            }
            else if (switchName != null)
            {
                string mac = service.View.Switches.First(s => s.Name == switchName).Mac;
                shell.ViewModel.ShowSwitch(mac, Value(args, "--port") is string p ? int.Parse(p) : (int?)null);
                if (Value(args, "--drop") is string drop) shell.ViewModel.Switches.ShowDropAt(int.Parse(drop));
            }
            else if (Value(args, "--section") is string section)
            {
                shell.ViewModel.Go(section);
            }

            if (args.Contains("--confirm"))
            {
                DeviceView? target = shell.ViewModel.Cameras.Selected?.Device;
                if (camera == null) target = shell.ViewModel.Overview.Lead?.Device ?? target;
                if (target != null) shell.ViewModel.AskPowerCycle(target);
            }

            var window = new Window { Title = "Network Preview", Content = shell, SizeToContent = SizeToContent.WidthAndHeight, Background = Brushes.Black };

            if (args.Contains("--check-keys"))
            {
                // Off screen and never activated, so it cannot take the keyboard from anything else.
                shell.Width = double.NaN;
                shell.Height = double.NaN;
                window.SizeToContent = SizeToContent.Manual;
                window.Width = width;
                window.Height = height;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -32000;
                window.Top = -32000;
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
                window.Show();
                int result = KeyCheck.Run(shell, window, switchName ?? "Warehouse West", args.Contains("--swallow-alt"), () => shell.ViewModel.Apply(service.View, End));
                window.Close();
                return result;
            }

            if (png == null)
            {
                shell.Width = double.NaN;
                shell.Height = double.NaN;
                window.SizeToContent = SizeToContent.Manual;
                window.Width = width;
                window.Height = height;
                window.Closed += (s, e) => app.Shutdown();

                // Keep the simulation running in real time so power cycles play out on screen.
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                clock.Now = End;
                timer.Tick += async (s, e) =>
                {
                    clock.Now = clock.Now.AddSeconds(5);
                    await service.ReadNetworkAsync(CancellationToken.None);
                    service.ReadCameras();
                    await service.TickAsync(CancellationToken.None);
                    shell.ViewModel.Apply(service.View, clock.Now);
                };
                shell.Clock = () => clock.Now;
                timer.Start();
                window.Show();
                app.Run();
                return 0;
            }

            // Lay the screen out without a window, so the image can be taller than the monitor.
            window.Content = null;
            var area = new Rect(0, 0, width, height);
            for (int pass = 0; pass < 3; pass++)
            {
                shell.Measure(area.Size);
                shell.Arrange(area);
                shell.UpdateLayout();
                shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }

            if (Value(args, "--drag") is string drags)
            {
                // Drags the visible header dividers as a mouse would (DragDelta then DragCompleted), then lays out again.
                foreach (string drag in drags.Split(','))
                {
                    string[] d = drag.Split(':');
                    var splitter = Descendants<ColumnSplitter>(shell).FirstOrDefault(s => Shown(s) && s.Column == d[0].Trim())
                        ?? throw new InvalidOperationException("No visible divider for column " + d[0] + ".");
                    double dx = double.Parse(d[1], System.Globalization.CultureInfo.InvariantCulture);
                    splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(dx, 0));
                    splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(dx, 0, false));
                    Console.WriteLine("Dragged " + d[0] + " by " + dx + ": " + splitter.Layout?.Table + " " + splitter.Column + " = " + splitter.Layout?.Width(splitter.Column!));
                    for (int pass = 0; pass < 2; pass++)
                    {
                        shell.Measure(area.Size);
                        shell.Arrange(area);
                        shell.UpdateLayout();
                        shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                }
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(shell);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string path = Path.GetFullPath(png);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = File.Create(path)) encoder.Save(stream);
            Console.WriteLine("Wrote " + path);
            return 0;
        }

        /// <summary>A believable afternoon: a dead camera, one restarting, one just gone, an operator's power cycle, older history.</summary>
        private static async Task Script(DemoSite site, NetworkService service, Clock clock)
        {
            DateTimeOffset start = clock.Now;
            Seed(service.Activity, End);
            await Play(service, clock, start.AddMinutes(1));
            site.Fail("Fence Line East", recoversOnCycle: false, linkStaysUp: false);
            await Play(service, clock, End.AddMinutes(-26));

            // An operator power cycles a camera whose picture had frozen.
            await service.PowerCycleAsync(new PowerCycleRequest { HardwareId = site.Hardware("Yard Gate").Id, User = "jsmith" }, CancellationToken.None);
            await Play(service, clock, End.AddMinutes(-4));
            site.Fail("Loading Dock 3", recoversOnCycle: true);
            await Play(service, clock, End.AddMinutes(-1.5));
            site.Fail("Aisle 5", recoversOnCycle: true);
            await Play(service, clock, End);
        }

        private static async Task Play(NetworkService service, Clock clock, DateTimeOffset until)
        {
            int i = 0;
            while (clock.Now < until)
            {
                if (i++ % 3 == 0) await service.ReadNetworkAsync(CancellationToken.None);
                service.ReadCameras();
                await service.TickAsync(CancellationToken.None);
                clock.Now = clock.Now.AddSeconds(5);
            }

            clock.Now = until;
            await service.ReadNetworkAsync(CancellationToken.None);
            service.ReadCameras();
            await service.TickAsync(CancellationToken.None);
        }

        private static void Seed(ActivityLog log, DateTimeOffset end)
        {
            DateTimeOffset y = end.AddDays(-1);
            var items = new List<ActivityEntry>
            {
                new ActivityEntry { At = y.Date.AddHours(2).AddMinutes(14), Kind = ActivityKind.SwitchOffline, Title = "Switch Offline", Subject = "Warehouse West", Detail = "UniFi reports the switch offline (Updating). Cameras on it are not power cycled while it is down.", SwitchName = "Warehouse West" },
                new ActivityEntry { At = y.Date.AddHours(2).AddMinutes(19), Kind = ActivityKind.SwitchOnline, Title = "Switch Online", Subject = "Warehouse West", Detail = "UniFi reports the switch online again.", SwitchName = "Warehouse West" },
                new ActivityEntry { At = y.Date.AddHours(16).AddMinutes(41), Kind = ActivityKind.AutoPowerCycle, Title = "Power Cycled", Subject = "Cold Storage", Detail = "Automatic attempt 1 of 2, port 4 on warehouse west. Offline for 3 minutes.", SwitchName = "Warehouse West", Port = 4 },
                new ActivityEntry { At = y.Date.AddHours(16).AddMinutes(43), Kind = ActivityKind.Recovered, Title = "Recovered", Subject = "Cold Storage", Detail = "Responding again after 1 automatic power cycle. Offline for 5 minutes.", SwitchName = "Warehouse West", Port = 4 },
                new ActivityEntry { At = end.Date.AddHours(7).AddMinutes(52), Kind = ActivityKind.PowerCycle, Title = "Power Cycled", Subject = "Parking Lot North", Detail = "Port 2 on MDF Core. Requested by mlopez.", SwitchName = "MDF Core", Port = 2, User = "mlopez" },
            };
            foreach (ActivityEntry e in items) log.Add(e);
        }

        private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T hit) yield return hit;
                foreach (T deeper in Descendants<T>(child)) yield return deeper;
            }
        }

        /// <summary>True when the element and everything above it is visible (IsVisible needs a window, which the image path has not).</summary>
        private static bool Shown(DependencyObject element)
        {
            for (DependencyObject? e = element; e != null; e = VisualTreeHelper.GetParent(e))
            {
                if (e is UIElement u && u.Visibility != Visibility.Visible) return false;
            }

            return true;
        }

        private static string? Value(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        private sealed class Clock
        {
            public Clock(DateTimeOffset now)
            {
                Now = now;
            }

            public DateTimeOffset Now { get; set; }
        }

        private sealed class PreviewActions : INetworkActions
        {
            private readonly NetworkService _service;

            public PreviewActions(NetworkService service, bool may)
            {
                _service = service;
                MayPowerCycle = may;
            }

            public bool MayPowerCycle { get; }

            public Task<PowerCycleReply> PowerCycleAsync(PowerCycleRequest request) =>
                _service.PowerCycleAsync(request with { User = "Preview" }, CancellationToken.None);

            public bool MayArrange => MayPowerCycle;

            public Task<bool> SaveSwitchOrderAsync(IReadOnlyList<string> macs)
            {
                _service.SetSwitchOrder(macs);
                return Task.FromResult(true);
            }
        }
    }
}
