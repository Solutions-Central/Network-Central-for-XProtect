using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VideoOS.Platform;
using VideoOS.Platform.Messaging;
using NetworkCentral.Core.Protocol;
using NetworkCentral.Core.Service;
using NetworkCentral.Core.Text;

namespace NetworkCentral.Plugin.Server
{
    /// <summary>
    /// Answers the Smart Clients and Management Clients over XProtect's message bus: the current view,
    /// power cycle requests, and the public key for secrets.
    /// </summary>
    internal sealed class MessageServer : IDisposable
    {
        private readonly NetworkService _service;
        private readonly ServerKeyStore _keys;
        private readonly List<object> _filters = new List<object>();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();

        /// <summary>Power cycle requests already taken, so a message delivered twice is acted on once.</summary>
        private readonly Dictionary<string, DateTime> _seen = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private MessageCommunication? _messages;

        public MessageServer(NetworkService service, ServerKeyStore keys)
        {
            _service = service;
            _keys = keys;
        }

        public void Start()
        {
            ServerId serverId = EnvironmentManager.Instance.MasterSite.ServerId;
            MessageCommunicationManager.Start(serverId);
            _messages = MessageCommunicationManager.Get(serverId);
            _filters.Add(_messages.RegisterCommunicationFilter(OnViewRequest, new CommunicationIdFilter(MessageIds.ViewRequest)));
            _filters.Add(_messages.RegisterCommunicationFilter(OnPowerCycleRequest, new CommunicationIdFilter(MessageIds.PowerCycleRequest)));
            _filters.Add(_messages.RegisterCommunicationFilter(OnKeyRequest, new CommunicationIdFilter(MessageIds.KeyRequest)));
            _filters.Add(_messages.RegisterCommunicationFilter(OnOrderRequest, new CommunicationIdFilter(MessageIds.OrderRequest)));
        }

        public void Dispose()
        {
            _stop.Cancel();
            if (_messages == null) return;
            foreach (object f in _filters)
            {
                try
                {
                    _messages.UnRegisterCommunicationFilter(f);
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(MessageServer) + ".Dispose", ex);
                }
            }

            _filters.Clear();
        }

        private object? OnViewRequest(Message message, FQID destination, FQID sender)
        {
            try
            {
                ViewRequest request = ViewRequest.FromJson(Json.Parse(Wire.Unpack(message.Data)));
                NetworkView view = _service.View;
                var reply = new ViewReply(request.RequestId, request.Since != 0 && request.Since == view.Version ? null : view);
                Send(MessageIds.ViewReply, reply.ToJson(), message, sender);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(OnViewRequest), ex);
            }

            return null;
        }

        private object? OnPowerCycleRequest(Message message, FQID destination, FQID sender)
        {
            PowerCycleRequest request;
            try
            {
                request = PowerCycleRequest.FromJson(Json.Parse(Wire.Unpack(message.Data)));
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(OnPowerCycleRequest), ex);
                return null;
            }

            lock (_seen)
            {
                DateTime now = DateTime.UtcNow;
                foreach (string old in _seen.Where(s => now - s.Value > TimeSpan.FromMinutes(5)).Select(s => s.Key).ToList()) _seen.Remove(old);
                if (string.IsNullOrEmpty(request.RequestId) || _seen.ContainsKey(request.RequestId)) return null;
                _seen[request.RequestId] = now;
            }

            PluginLog.Info(nameof(OnPowerCycleRequest), "Power cycle requested by " + request.User + ".");
            Task.Run(async () =>
            {
                PowerCycleReply reply;
                try
                {
                    reply = await _service.PowerCycleAsync(request, _stop.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    PluginLog.Error(nameof(OnPowerCycleRequest), ex);
                    reply = new PowerCycleReply(request.RequestId, false, "The Event Server could not carry out the request: " + ex.Message);
                }

                Send(MessageIds.PowerCycleReply, reply.ToJson(), message, sender);
            });
            return null;
        }

        /// <summary>Someone arranged the switches on the Switches page; the order is kept for everyone.</summary>
        private object? OnOrderRequest(Message message, FQID destination, FQID sender)
        {
            try
            {
                SwitchOrderRequest request = SwitchOrderRequest.FromJson(Json.Parse(Wire.Unpack(message.Data)));
                _service.SetSwitchOrder(request.Macs);
                PluginLog.Info(nameof(OnOrderRequest), "Switch order changed by " + request.User + ".");
                Send(MessageIds.OrderReply, Json.Obj().Set("requestId", request.RequestId).Set("ok", true), message, sender);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(OnOrderRequest), ex);
            }

            return null;
        }

        private object? OnKeyRequest(Message message, FQID destination, FQID sender)
        {
            try
            {
                Json request = Json.Parse(Wire.Unpack(message.Data));
                Send(MessageIds.KeyReply, Json.Obj().Set("requestId", request["requestId"].Text).Set("key", _keys.PublicKeyJson), message, sender);
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(OnKeyRequest), ex);
            }

            return null;
        }

        private void Send(string id, Json body, Message request, FQID sender)
        {
            MessageCommunication? messages = _messages;
            if (messages == null) return;
            FQID? to = request.ExternalMessageSourceEndPoint ?? sender;
            messages.TransmitMessage(new Message(id, Wire.Pack(body.ToString())), to, null, null);
        }
    }
}
