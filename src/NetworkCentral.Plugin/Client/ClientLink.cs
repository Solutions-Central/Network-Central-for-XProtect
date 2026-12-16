using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VideoOS.Platform;
using VideoOS.Platform.Messaging;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Plugin.Client
{
    /// <summary>
    /// The client side of the conversation with the Event Server, one per Smart Client or Management Client.
    /// It fetches the view while something is showing it (every 5 seconds when the Network tab is open,
    /// every 30 seconds for camera toolbar buttons alone) and sends power cycle requests.
    /// </summary>
    internal sealed class ClientLink : IDisposable
    {
        private static readonly object Gate = new object();
        private static ClientLink? _instance;

        private readonly ConcurrentDictionary<string, TaskCompletionSource<Json>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<Json>>();
        private readonly List<object> _filters = new List<object>();
        private readonly Timer _timer;
        private MessageCommunication? _messages;
        private int _fast;
        private int _slow;
        private DateTime _lastPoll = DateTime.MinValue;

        private ClientLink()
        {
            StartedAt = DateTime.UtcNow;
            _timer = new Timer(_ => Poll(force: false), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        public static ClientLink Instance
        {
            get
            {
                lock (Gate)
                {
                    if (_instance == null)
                    {
                        _instance = new ClientLink();
                        _instance.Start();
                    }

                    return _instance;
                }
            }
        }

        public NetworkView? View { get; private set; }

        public DateTime StartedAt { get; }

        public DateTime? LastReplyAt { get; private set; }

        /// <summary>Raised on a worker thread whenever a newer view arrives.</summary>
        public event EventHandler<NetworkView>? ViewChanged;

        public static void Shutdown()
        {
            lock (Gate)
            {
                _instance?.Dispose();
                _instance = null;
            }
        }

        /// <summary>Keeps the view coming while the returned object is alive.</summary>
        public IDisposable Subscribe(bool fast)
        {
            if (fast) Interlocked.Increment(ref _fast);
            else Interlocked.Increment(ref _slow);
            Poll(force: true);
            return new Subscription(this, fast);
        }

        public async Task<PowerCycleReply> PowerCycleAsync(PowerCycleRequest request, TimeSpan timeout)
        {
            Json? reply = await RequestAsync(MessageIds.PowerCycleRequest, request.RequestId, request.ToJson(), timeout).ConfigureAwait(false);
            return reply == null
                ? new PowerCycleReply(request.RequestId, false, "The Event Server did not answer. Check that Network Central is installed on it.")
                : PowerCycleReply.FromJson(reply);
        }

        /// <summary>Saves the order of the switches on the Event Server. False when it does not answer.</summary>
        public async Task<bool> SaveSwitchOrderAsync(SwitchOrderRequest request, TimeSpan timeout)
        {
            Json? reply = await RequestAsync(MessageIds.OrderRequest, request.RequestId, request.ToJson(), timeout).ConfigureAwait(false);
            if (reply != null) Poll(force: true);
            return reply?["ok"].Bool == true;
        }

        /// <summary>The Event Server's public key for secrets, or null when it does not answer.</summary>
        public async Task<string?> GetServerKeyAsync(TimeSpan timeout)
        {
            string id = Guid.NewGuid().ToString("N");
            Json? reply = await RequestAsync(MessageIds.KeyRequest, id, Json.Obj().Set("requestId", id), timeout).ConfigureAwait(false);
            return reply?["key"].Text;
        }

        public void Dispose()
        {
            _timer.Dispose();
            if (_messages == null) return;
            foreach (object f in _filters)
            {
                try
                {
                    _messages.UnRegisterCommunicationFilter(f);
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(ClientLink) + ".Dispose", ex);
                }
            }

            _filters.Clear();
        }

        private void Start()
        {
            try
            {
                ServerId serverId = EnvironmentManager.Instance.MasterSite.ServerId;
                MessageCommunicationManager.Start(serverId);
                _messages = MessageCommunicationManager.Get(serverId);
                _filters.Add(_messages.RegisterCommunicationFilter(OnViewReply, new CommunicationIdFilter(MessageIds.ViewReply)));
                _filters.Add(_messages.RegisterCommunicationFilter(OnReply, new CommunicationIdFilter(MessageIds.PowerCycleReply)));
                _filters.Add(_messages.RegisterCommunicationFilter(OnReply, new CommunicationIdFilter(MessageIds.KeyReply)));
                _filters.Add(_messages.RegisterCommunicationFilter(OnReply, new CommunicationIdFilter(MessageIds.OrderReply)));
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(ClientLink) + ".Start", ex);
            }
        }

        private void Poll(bool force)
        {
            if (_messages == null) return;
            int fast = Volatile.Read(ref _fast), slow = Volatile.Read(ref _slow);
            if (fast + slow == 0) return;
            TimeSpan every = fast > 0 ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(30);
            if (!force && DateTime.UtcNow - _lastPoll < every) return;
            _lastPoll = DateTime.UtcNow;
            try
            {
                var request = new ViewRequest(Guid.NewGuid().ToString("N"), View?.Version ?? 0);
                _messages.TransmitMessage(new Message(MessageIds.ViewRequest, Wire.Pack(request.ToJson().ToString())), null, null, null);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(Poll), ex);
            }
        }

        private async Task<Json?> RequestAsync(string messageId, string requestId, Json body, TimeSpan timeout)
        {
            if (_messages == null) return null;
            var waiter = new TaskCompletionSource<Json>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[requestId] = waiter;
            try
            {
                _messages.TransmitMessage(new Message(messageId, Wire.Pack(body.ToString())), null, null, null);
                Task finished = await Task.WhenAny(waiter.Task, Task.Delay(timeout)).ConfigureAwait(false);
                return finished == waiter.Task ? waiter.Task.Result : null;
            }
            finally
            {
                _pending.TryRemove(requestId, out _);
            }
        }

        private object? OnViewReply(Message message, FQID destination, FQID sender)
        {
            try
            {
                ViewReply reply = ViewReply.FromJson(Json.Parse(Wire.Unpack(message.Data)));
                LastReplyAt = DateTime.UtcNow;
                if (reply.View != null && (View == null || reply.View.Version != View.Version || reply.View.At > View.At))
                {
                    View = reply.View;
                    ViewChanged?.Invoke(this, reply.View);
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(OnViewReply), ex);
            }

            return null;
        }

        private object? OnReply(Message message, FQID destination, FQID sender)
        {
            try
            {
                Json reply = Json.Parse(Wire.Unpack(message.Data));
                string? id = reply["requestId"].Text;
                if (id != null && _pending.TryGetValue(id, out TaskCompletionSource<Json>? waiter)) waiter.TrySetResult(reply);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(OnReply), ex);
            }

            return null;
        }

        private sealed class Subscription : IDisposable
        {
            private ClientLink? _link;
            private readonly bool _fast;

            public Subscription(ClientLink link, bool fast)
            {
                _link = link;
                _fast = fast;
            }

            public void Dispose()
            {
                ClientLink? link = Interlocked.Exchange(ref _link, null);
                if (link == null) return;
                if (_fast) Interlocked.Decrement(ref link._fast);
                else Interlocked.Decrement(ref link._slow);
            }
        }
    }
}
