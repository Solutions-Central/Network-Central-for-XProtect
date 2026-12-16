using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using NetworkCentral.Core.Protocol;

namespace NetworkCentral.Ui.ViewModels
{
    /// <summary>
    /// "Power Cycle Loading Dock 3?" — the one confirmation step before a port loses power, then the result.
    /// Used inside the Network tab and in the small window opened from a camera's toolbar.
    /// </summary>
    public sealed class ConfirmViewModel : ObservableObject
    {
        private readonly INetworkActions _actions;
        private PowerCycleRequest? _request;
        private bool _isOpen;
        private bool _isBusy;
        private bool _isDone;
        private bool _succeeded;
        private string _title = string.Empty;
        private string _body = string.Empty;
        private string _warning = string.Empty;
        private string _result = string.Empty;

        public ConfirmViewModel(INetworkActions actions)
        {
            _actions = actions;
            Confirm = new RelayCommand(async () => await RunAsync(), () => !_isBusy && !_isDone && _request != null);
            Close = new RelayCommand(() =>
            {
                if (_isBusy) return;
                IsOpen = false;
                Closed?.Invoke(this, EventArgs.Empty);
            });
        }

        /// <summary>Raised when the person closes the dialog.</summary>
        public event EventHandler? Closed;

        /// <summary>Raised after a power cycle request finished, successfully or not.</summary>
        public event EventHandler<PowerCycleReply>? Finished;

        public bool IsOpen
        {
            get => _isOpen;
            private set => Set(ref _isOpen, value);
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (Set(ref _isBusy, value)) Raise(nameof(ConfirmText));
            }
        }

        public bool IsDone
        {
            get => _isDone;
            private set
            {
                if (Set(ref _isDone, value)) Raise(nameof(IsAsking));
            }
        }

        public bool IsAsking => !_isDone;

        public bool Succeeded
        {
            get => _succeeded;
            private set => Set(ref _succeeded, value);
        }

        public string Title
        {
            get => _title;
            private set => Set(ref _title, value);
        }

        public string Body
        {
            get => _body;
            private set => Set(ref _body, value);
        }

        public string Warning
        {
            get => _warning;
            private set
            {
                if (Set(ref _warning, value)) Raise(nameof(HasWarning));
            }
        }

        public bool HasWarning => _warning.Length > 0 && !_isDone;

        public string Result
        {
            get => _result;
            private set => Set(ref _result, value);
        }

        public string ConfirmText => _isBusy ? "Power Cycling…" : "Power Cycle";

        public ICommand Confirm { get; }

        public ICommand Close { get; }

        /// <summary>Asks before power cycling the port a camera is on.</summary>
        public void Ask(DeviceView device, SwitchView? sw)
        {
            string port = device.Port?.ToString(CultureInfo.InvariantCulture) ?? "?";
            Open(new PowerCycleRequest { HardwareId = device.Id },
                "Power Cycle " + device.Name + "?",
                "Power on port " + port + " of " + (device.SwitchName ?? "its switch") + " turns off and on again. The camera is offline for about two minutes while it starts.",
                SharedWarning(device.SharedWith, sw?.Port(device.Port ?? -1)?.Downstream));
        }

        /// <summary>Asks before power cycling a port picked on the switch drawing.</summary>
        public void Ask(SwitchView sw, PortView port, IReadOnlyList<string> devices)
        {
            string what = devices.Count == 1 ? devices[0] : devices.Count > 1 ? "These devices" : "The device on it";
            string title = "Power Cycle Port " + port.Index.ToString(CultureInfo.InvariantCulture) + "?";
            string body = "Power on port " + port.Index.ToString(CultureInfo.InvariantCulture) + " of " + sw.Name + " turns off and on again. "
                + what + (devices.Count > 1 ? " are" : " is") + " offline until " + (devices.Count > 1 ? "they start" : "it starts") + " again.";
            string warning = devices.Count > 1 ? "This port powers " + string.Join(", ", devices) + "." : string.Empty;
            Open(new PowerCycleRequest { SwitchMac = sw.Mac, Port = port.Index }, title, body, warning);
        }

        private static string SharedWarning(IReadOnlyList<string> shared, string? downstream)
        {
            // Other XProtect devices are named; anything else on the port is only "another device".
            var all = shared.Select(s => s == Core.Service.NetworkService.OtherDevice ? "another device" : s).ToList();
            if (downstream != null) all.Add(downstream);
            return all.Count == 0 ? string.Empty : "This port also powers " + string.Join(", ", all) + ". " + (all.Count == 1 ? "It restarts" : "They restart") + " too.";
        }

        private void Open(PowerCycleRequest request, string title, string body, string warning)
        {
            _request = request;
            Title = title;
            Body = body;
            Warning = warning;
            Result = string.Empty;
            Succeeded = false;
            IsDone = false;
            IsBusy = false;
            IsOpen = true;
            Raise(nameof(HasWarning));
        }

        private async Task RunAsync()
        {
            if (_request == null || _isBusy) return;
            IsBusy = true;
            PowerCycleReply reply;
            try
            {
                reply = await _actions.PowerCycleAsync(_request);
            }
            catch (Exception ex)
            {
                reply = new PowerCycleReply(_request.RequestId, false, "The request could not be sent: " + ex.Message);
            }

            IsBusy = false;
            Succeeded = reply.Ok;
            Title = reply.Ok ? "Power Cycled" : "Not Power Cycled";
            Result = reply.Message;
            IsDone = true;
            Raise(nameof(HasWarning));
            Finished?.Invoke(this, reply);
        }
    }
}
