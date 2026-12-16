using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NetworkCentral.Ui.ViewModels;
using NetworkCentral.Ui.Views;

namespace NetworkCentral.Preview
{
    /// <summary>
    /// --check-keys: clicks a switch in the list as a mouse would, then presses Alt+Up and Alt+Down, and reports
    /// whether the switch moved. Runs in a window placed off screen that never takes the focus, and sends no
    /// keys to Windows: the key presses are raised inside the window only.
    /// </summary>
    internal static class KeyCheck
    {
        public static int Run(NetworkShell shell, Window window, string switchName, bool swallowAlt, Action refresh)
        {
            SwitchesViewModel vm = shell.ViewModel.Switches;
            int failures = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what);
                if (!ok) failures++;
            }

            string Order() => string.Join(" | ", vm.Switches.Select(s => s.Name));
            int IndexOf(string name) => vm.Switches.Select(s => s.Name).ToList().IndexOf(name);

            if (swallowAlt)
            {
                // Stands in for a host (the Smart Client) that handles Alt keys before the page sees them.
                window.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler((s, e) =>
                {
                    if (e.Key == Key.System) e.Handled = true;
                }));
            }

            Settle();
            SwitchesView page = Find<SwitchesView>(window) ?? throw new InvalidOperationException("The Switches page is not on screen.");
            var list = (ItemsControl)page.FindName("List");
            Console.WriteLine("Start:        " + Order());

            Button row = RowButton(list, IndexOf(switchName));
            new ButtonAutomationPeer(row).GetPattern(PatternInterface.Invoke).As<IInvokeProvider>().Invoke();
            Settle();
            Check(vm.Selected?.Name == switchName, "clicking the row selects " + switchName);
            Check(PresentationSource.FromVisual(row) != null && ReferenceEquals(RowButton(list, IndexOf(switchName)), row),
                "the clicked row is still the same row after the page refreshed (so it keeps the keyboard)");

            // A refresh from the Event Server with nothing reordered must not replace the rows either.
            refresh();
            Settle();
            Check(PresentationSource.FromVisual(row) != null, "a data refresh keeps the row");

            int before = IndexOf(switchName);
            Press(row, Key.Up);
            Settle();
            Console.WriteLine("After Alt+Up: " + Order());
            Check(IndexOf(switchName) == before - 1, "Alt+Up moves " + switchName + " up one place");

            Button moved = RowButton(list, IndexOf(switchName));
            Press(moved, Key.Down);
            Settle();
            Press(RowButton(list, IndexOf(switchName)), Key.Down);
            Settle();
            Console.WriteLine("After 2 Down: " + Order());
            Check(IndexOf(switchName) == before + 1, "Alt+Down twice moves it down two places");

            Console.WriteLine(failures == 0 ? "All checks passed." : failures + " check(s) failed.");
            return failures == 0 ? 0 : 1;
        }

        private static T As<T>(this object o) => (T)o;

        /// <summary>Raises Alt+key inside the window, the way WPF delivers it: Key = System, SystemKey = the arrow.</summary>
        private static void Press(UIElement target, Key key)
        {
            PresentationSource source = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("The row is not on screen.");
            foreach (RoutedEvent re in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
            {
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = re };
                typeof(KeyEventArgs).GetMethod("MarkSystem", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(args, null);
                if (args.Key != Key.System || args.SystemKey != key) throw new InvalidOperationException("Could not build an Alt key press.");
                target.RaiseEvent(args);
                if (args.Handled) break;
            }
        }

        private static Button RowButton(ItemsControl list, int index)
        {
            var container = list.ItemContainerGenerator.ContainerFromIndex(index) as DependencyObject
                ?? throw new InvalidOperationException("No row at " + index + ".");
            return Find<Button>(container) ?? throw new InvalidOperationException("No button in row " + index + ".");
        }

        private static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        private static T? Find<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T hit) return hit;
                if (Find<T>(child) is T found) return found;
            }

            return null;
        }
    }
}
