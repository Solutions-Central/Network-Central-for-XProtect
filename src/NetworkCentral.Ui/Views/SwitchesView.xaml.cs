using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NetworkCentral.Ui.ViewModels;

namespace NetworkCentral.Ui.Views
{
    /// <summary>
    /// The Switches page. The only code here is moving switches in the list: drag a row, or Alt+Up and Alt+Down
    /// on the focused row. The view model saves the order on the Event Server so everyone sees the same rack.
    /// </summary>
    public partial class SwitchesView : UserControl
    {
        private const string DragFormat = "NetworkCentral.SwitchMac";

        private Point _pressedAt;
        private SwitchRow? _pressed;

        public SwitchesView()
        {
            InitializeComponent();
            AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnPageKeyDown), handledEventsToo: true);
        }

        private SwitchesViewModel? Model => DataContext as SwitchesViewModel;

        private void OnListMouseDown(object sender, MouseButtonEventArgs e)
        {
            _pressed = (e.OriginalSource as FrameworkElement)?.DataContext as SwitchRow;
            _pressedAt = e.GetPosition(List);
        }

        private void OnListMouseMove(object sender, MouseEventArgs e)
        {
            if (_pressed == null || e.LeftButton != MouseButtonState.Pressed || Model?.MayArrange != true) return;
            Vector moved = e.GetPosition(List) - _pressedAt;
            if (System.Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance
                && System.Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance) return;

            SwitchRow row = _pressed;
            _pressed = null;
            // The row's button holds the mouse; let it go so it does not think it was clicked.
            Mouse.Capture(null);
            try
            {
                DragDrop.DoDragDrop(List, new DataObject(DragFormat, row.Mac), DragDropEffects.Move);
            }
            catch (System.Exception)
            {
                // A failed drag leaves the order as it was; it must never take the Smart Client down.
            }
            finally
            {
                Model?.ClearDrop();
            }
        }

        private void OnListDragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (Model == null || !e.Data.GetDataPresent(DragFormat))
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            e.Effects = DragDropEffects.Move;
            Model.ShowDropAt(DropIndex(e));
        }

        private void OnListDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (Model == null || !(e.Data.GetData(DragFormat) is string mac)) return;
            Model.Move(mac, DropIndex(e));
        }

        private void OnListDragLeave(object sender, DragEventArgs e)
        {
            // Leave events also come from rows inside the list; only clear the line when the pointer is outside it.
            Point p = e.GetPosition(List);
            if (p.X < 0 || p.Y < 0 || p.X >= List.ActualWidth || p.Y >= List.ActualHeight) Model?.ClearDrop();
        }

        /// <summary>The position a dragged switch would take: before the first row whose middle is below the pointer.</summary>
        private int DropIndex(DragEventArgs e)
        {
            int count = List.Items.Count;
            for (int i = 0; i < count; i++)
            {
                if (List.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement row
                    && e.GetPosition(row).Y < row.ActualHeight / 2) return i;
            }
            return count;
        }

        /// <summary>
        /// Alt+Up and Alt+Down move the selected switch, wherever the keyboard is on this page. Listened to even
        /// when something above (the Smart Client) already handled the key.
        /// </summary>
        private void OnPageKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.System || (e.SystemKey != Key.Up && e.SystemKey != Key.Down)) return;
            SwitchesViewModel? model = Model;
            if (model?.MayArrange != true || model.Selected == null) return;

            e.Handled = true;
            string mac = model.Selected.Mac;
            model.MoveSelected(e.SystemKey == Key.Up ? -1 : 1);
            // The list was rebuilt in the new order; put the keyboard back on the switch that moved.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new System.Action(() => FocusRow(mac)));
        }

        private int IndexOf(string mac)
        {
            var switches = Model?.Switches;
            if (switches == null) return -1;
            for (int i = 0; i < switches.Count; i++)
            {
                if (switches[i].Mac == mac) return i;
            }
            return -1;
        }

        /// <summary>Puts the keyboard back on a switch after the list was rebuilt around it.</summary>
        private void FocusRow(string mac)
        {
            int index = IndexOf(mac);
            if (index < 0) return;
            if (List.ItemContainerGenerator.ContainerFromIndex(index) is DependencyObject row && FindButton(row) is Button button)
            {
                button.Focus();
            }
        }

        private static Button? FindButton(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is Button button) return button;
                if (FindButton(child) is Button found) return found;
            }
            return null;
        }
    }
}
