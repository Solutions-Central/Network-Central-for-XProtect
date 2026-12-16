using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using NetworkCentral.Core.Cameras;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Ui.ViewModels
{
    public sealed class SectionLink : ObservableObject
    {
        private bool _isCurrent;

        public SectionLink(string name, Action<string> go)
        {
            Name = name;
            Go = new RelayCommand(() => go(name));
        }

        public string Name { get; }

        public ICommand Go { get; }

        public bool IsCurrent
        {
            get => _isCurrent;
            set => Set(ref _isCurrent, value);
        }
    }

    /// <summary>The Network tab: header, four sections, and the power cycle confirmation on top.</summary>
    public sealed class ShellViewModel : ObservableObject
    {
        public const string OverviewName = "Overview";
        public const string CamerasName = "Cameras";
        public const string SwitchesName = "Switches";
        public const string ActivityName = "Activity";

        private readonly INetworkActions _actions;
        private NetworkView _view = NetworkView.Empty;
        private DateTimeOffset _now = DateTimeOffset.Now;
        private bool _hasView;
        private string _current = OverviewName;
        private string _waitingDetail = "The Network tab gets its information from Network Central on the Event Server.";

        public ShellViewModel(INetworkActions actions)
        {
            _actions = actions;
            Overview = new OverviewViewModel(this);
            Cameras = new CamerasViewModel(this);
            Switches = new SwitchesViewModel(this);
            Activity = new ActivityViewModel();
            Confirm = new ConfirmViewModel(actions);
            Sections = new[] { OverviewName, CamerasName, SwitchesName, ActivityName }.Select(n => new SectionLink(n, Go)).ToList();
            Sections[0].IsCurrent = true;
            ShowOverview = new RelayCommand(() => Go(OverviewName));
            ShowFailures = new RelayCommand(() => ShowCameras(attentionOnly: true));
        }

        public OverviewViewModel Overview { get; }

        public CamerasViewModel Cameras { get; }

        public SwitchesViewModel Switches { get; }

        public ActivityViewModel Activity { get; }

        public ConfirmViewModel Confirm { get; }

        public IReadOnlyList<SectionLink> Sections { get; }

        public ICommand ShowOverview { get; }

        public ICommand ShowFailures { get; }

        public bool MayPowerCycle => _actions.MayPowerCycle;

        public bool MayArrange => _actions.MayArrange;

        public System.Threading.Tasks.Task<bool> SaveSwitchOrderAsync(IReadOnlyList<string> macs) => _actions.SaveSwitchOrderAsync(macs);

        public NetworkView View => _view;

        public bool HasView => _hasView;

        public bool IsWaiting => !_hasView;

        public string WaitingDetail
        {
            get => _waitingDetail;
            set => Set(ref _waitingDetail, value);
        }

        public string Current => _current;

        public bool IsOverview => _hasView && _current == OverviewName;

        public bool IsCameras => _hasView && _current == CamerasName;

        public bool IsSwitches => _hasView && _current == SwitchesName;

        public bool IsActivity => _hasView && _current == ActivityName;

        public string ControllerText { get; private set; } = string.Empty;

        public Brush ControllerBrush { get; private set; } = Palette.TextTertiary;

        public string FailurePillText { get; private set; } = string.Empty;

        public bool HasFailures => FailurePillText.Length > 0;

        public void Apply(NetworkView view, DateTimeOffset now)
        {
            _view = view;
            _now = now;
            _hasView = true;

            if (view.Controllers.Count == 0)
            {
                ControllerText = "No Network Controller Set Up";
                ControllerBrush = Palette.TextTertiary;
            }
            else
            {
                ControllerView c = view.Controllers.FirstOrDefault(x => x.Status == ControllerStatus.Problem) ?? view.Controllers[0];
                string state = c.Status switch
                {
                    ControllerStatus.Connected => "Connected",
                    ControllerStatus.Connecting => "Connecting",
                    _ => "Not Answering",
                };
                ControllerText = (view.Controllers.Count > 1 && c.Status != ControllerStatus.Problem ? view.Controllers.Count + " Network Controllers" : c.Name) + " · " + state;
                ControllerBrush = c.Status == ControllerStatus.Problem ? Palette.AlarmText : Palette.TextTertiary;
            }

            int failed = view.Devices.Count(d => d.Health == CameraHealth.Offline && Phrases.Status(d) == "Recovery Failed");
            FailurePillText = failed == 0 ? string.Empty : failed == 1 ? "1 Recovery Failed" : failed + " Recoveries Failed";

            Overview.Apply(view, now);
            Cameras.Apply(view, now);
            Switches.Apply(view, now);
            Activity.Apply(view, now);
            RaiseAll();
        }

        /// <summary>Refreshes relative times ("2 minutes ago") without new data.</summary>
        public void Tick(DateTimeOffset now)
        {
            if (_hasView) Apply(_view, now);
        }

        public void Go(string section)
        {
            _current = section;
            foreach (SectionLink s in Sections) s.IsCurrent = s.Name == section;
            Raise(nameof(Current));
            Raise(nameof(IsOverview));
            Raise(nameof(IsCameras));
            Raise(nameof(IsSwitches));
            Raise(nameof(IsActivity));
        }

        public void ShowCamera(Guid hardwareId)
        {
            Cameras.Select(hardwareId);
            Go(CamerasName);
        }

        public void ShowCameras(bool attentionOnly)
        {
            if (attentionOnly) Cameras.ShowAttention();
            Go(CamerasName);
        }

        public void ShowSwitch(string mac, int? port)
        {
            Switches.Select(mac, port);
            Go(SwitchesName);
        }

        public void AskPowerCycle(DeviceView device)
        {
            if (!MayPowerCycle || !device.CanPowerCycle) return;
            Confirm.Ask(device, _view.Switch(device.SwitchMac));
        }

        public void AskPowerCycle(SwitchView sw, PortView port, IReadOnlyList<string> devices)
        {
            if (!MayPowerCycle || !port.CanPowerCycle) return;
            Confirm.Ask(sw, port, devices);
        }
    }
}
