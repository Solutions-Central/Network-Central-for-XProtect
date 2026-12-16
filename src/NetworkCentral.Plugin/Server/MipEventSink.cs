using System;
using System.Linq;
using VideoOS.Platform;
using VideoOS.Platform.Data;
using VideoOS.Platform.Messaging;
using NetworkCentral.Core;
using NetworkCentral.Core.Service;

namespace NetworkCentral.Plugin.Server
{
    /// <summary>
    /// Raises the plugin's events in XProtect. Camera events use the camera as their source, so an alarm
    /// built on them shows that camera's video; switch and console events use the UniFi console item.
    /// </summary>
    internal sealed class MipEventSink : IEventSink
    {
        public void Raise(NetworkEvent e)
        {
            try
            {
                EventCatalog.Entry entry = EventCatalog.Of(e.Kind);
                FQID? source = null;
                if (entry.CameraSource && e.CameraIds.Count > 0)
                {
                    source = Configuration.Instance.GetItem(e.CameraIds[0], Kind.Camera)?.FQID;
                }

                if (source == null && e.ControllerId != Guid.Empty)
                {
                    source = Configuration.Instance.GetItemConfiguration(Ids.Plugin, Ids.ControllerKind, e.ControllerId)?.FQID;
                }

                if (source == null)
                {
                    // Any controller will do as the source; XProtect rejects an event without one ("Invalid event").
                    source = Configuration.Instance.GetItemConfigurations(Ids.Plugin, null, Ids.ControllerKind)?.FirstOrDefault()?.FQID;
                }

                if (source == null)
                {
                    PluginLog.Info(nameof(MipEventSink), "Not sent, as no controller is configured to be its source: " + entry.Name + ".");
                    return;
                }

                var data = new EventData
                {
                    EventHeader = new EventHeader
                    {
                        ID = Guid.NewGuid(),
                        Class = "Operational",
                        Type = ProductInfo.PluginName,
                        Timestamp = DateTime.UtcNow,
                        Name = entry.Name,
                        Message = entry.Name,
                        MessageId = entry.Id,
                        Priority = entry.Priority,
                        CustomTag = e.Message,
                        Source = new EventSource { FQID = source, Name = e.Subject },
                    },
                };
                EnvironmentManager.Instance.SendMessage(new Message(MessageId.Server.NewEventCommand) { Data = data });
            }
            catch (Exception ex)
            {
                PluginLog.Error(nameof(MipEventSink), ex);
            }
        }
    }
}
