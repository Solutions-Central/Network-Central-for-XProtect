using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NetworkCentral.Ui.ViewModels;

namespace NetworkCentral.Ui.Views
{
    public partial class CamerasView : UserControl
    {
        private Guid? _scrolledTo;

        public CamerasView()
        {
            InitializeComponent();
            DataContextChanged += (s, e) =>
            {
                if (e.OldValue is INotifyPropertyChanged old) old.PropertyChanged -= OnChanged;
                if (e.NewValue is INotifyPropertyChanged now) now.PropertyChanged += OnChanged;
            };
        }

        /// <summary>When another screen opens a camera here, scroll the list so it can be seen.</summary>
        private void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!(DataContext is CamerasViewModel vm) || vm.Selected == null || _scrolledTo == vm.Selected.Id) return;
            _scrolledTo = vm.Selected.Id;
            DeviceRow row = vm.Selected;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (List.ItemContainerGenerator.ContainerFromItem(row) is FrameworkElement container) container.BringIntoView();
            }));
        }
    }
}
