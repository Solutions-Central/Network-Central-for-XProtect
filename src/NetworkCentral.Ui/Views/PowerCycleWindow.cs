using System;
using System.Windows;
using System.Windows.Media;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Ui.ViewModels;

namespace NetworkCentral.Ui.Views
{
    /// <summary>
    /// The confirmation as a small window of its own, opened from the Power Cycle button on a camera's
    /// toolbar in Live or Playback.
    /// </summary>
    public sealed class PowerCycleWindow : Window
    {
        public PowerCycleWindow(INetworkActions actions, DeviceView device, SwitchView? sw)
        {
            ViewModel = new ConfirmViewModel(actions);
            ViewModel.Closed += (s, e) => Close();
            ViewModel.Ask(device, sw);

            Title = "Power Cycle";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Content = new ConfirmView { DataContext = ViewModel };
            MouseLeftButtonDown += (s, e) =>
            {
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                }
            };
        }

        public ConfirmViewModel ViewModel { get; }
    }
}
