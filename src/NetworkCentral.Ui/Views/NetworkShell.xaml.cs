using System;
using System.Windows.Controls;
using System.Windows.Threading;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Ui.ViewModels;

namespace NetworkCentral.Ui.Views
{
    /// <summary>
    /// The whole Network tab. It knows nothing about XProtect: the plugin hosts it, hands it each new
    /// <see cref="NetworkView"/>, and carries out the actions it asks for.
    /// </summary>
    public partial class NetworkShell : UserControl
    {
        private readonly DispatcherTimer _timer;

        public NetworkShell(INetworkActions actions)
        {
            InitializeComponent();
            ViewModel = new ShellViewModel(actions);
            DataContext = ViewModel;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _timer.Tick += (s, e) => ViewModel.Tick(Clock());
            _timer.Start();
            Unloaded += (s, e) => _timer.Stop();
            Loaded += (s, e) => _timer.Start();
        }

        /// <summary>Replaceable so the preview tool can freeze time.</summary>
        public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

        public ShellViewModel ViewModel { get; }

        /// <summary>Shows a new view. Safe to call from any thread.</summary>
        public void Show(NetworkView view)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => Show(view)));
                return;
            }

            ViewModel.Apply(view, Clock());
        }

        /// <summary>Explains why nothing has arrived yet. Safe to call from any thread.</summary>
        public void ShowWaiting(string detail)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => ShowWaiting(detail)));
                return;
            }

            ViewModel.WaitingDetail = detail;
        }
    }
}
