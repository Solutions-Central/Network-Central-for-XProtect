using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NetworkCentral.Ui.ViewModels;

namespace NetworkCentral.Ui.Views
{
    /// <summary>
    /// A divider in a table header. Place it in the column it resizes: it puts itself on that column's right
    /// edge when the column is left of the fill column, otherwise on its left edge. Drag to resize; double-click
    /// to go back to the starting width.
    /// </summary>
    public sealed class ColumnSplitter : Thumb
    {
        public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(
            nameof(Layout), typeof(ColumnLayout), typeof(ColumnSplitter), new PropertyMetadata(null, (d, e) => ((ColumnSplitter)d).Place()));

        public static readonly DependencyProperty ColumnProperty = DependencyProperty.Register(
            nameof(Column), typeof(string), typeof(ColumnSplitter), new PropertyMetadata(null, (d, e) => ((ColumnSplitter)d).Place()));

        public ColumnSplitter()
        {
            Width = 12;
            Cursor = Cursors.SizeWE;
            Focusable = false;
            DragDelta += OnDragDelta;
            DragCompleted += (s, e) => Layout?.Save();
            PreviewMouseLeftButtonDown += OnMouseDown;
        }

        public ColumnLayout? Layout
        {
            get => (ColumnLayout?)GetValue(LayoutProperty);
            set => SetValue(LayoutProperty, value);
        }

        public string? Column
        {
            get => (string?)GetValue(ColumnProperty);
            set => SetValue(ColumnProperty, value);
        }

        private bool RightEdge => Layout != null && Column != null && Layout.IsLeftOfFill(Column);

        private void Place()
        {
            HorizontalAlignment = RightEdge ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            Margin = RightEdge ? new Thickness(0, 0, -6, 0) : new Thickness(-6, 0, 0, 0);
            ToolTip = Column == null ? null : "Drag to Resize, Double-Click to Reset";
        }

        private void OnDragDelta(object sender, DragDeltaEventArgs e)
        {
            if (Layout == null || Column == null) return;
            double tableWidth = (Parent as FrameworkElement)?.ActualWidth ?? 0;
            // The thumb moves with the edge it sits on, so each change is measured from where it is now.
            Layout.Resize(Column, RightEdge ? e.HorizontalChange : -e.HorizontalChange, tableWidth);
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2 || Layout == null || Column == null) return;
            e.Handled = true;
            Layout.Reset(Column);
        }
    }
}
