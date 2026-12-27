using System;
using Crestron.RAD.Common.BasicDriver;
using Crestron.RAD.Common.Enums;
using Crestron.RAD.Common.Transports;
using Crestron.RAD.DeviceTypes.VideoServer;

namespace AndroidTvRadDriver
{
    public class AndroidTvProtocol : AVideoServerProtocol
    {
        private readonly AndroidTvTransport _transport;

        public AndroidTvProtocol(ISerialTransport transportDriver, byte id)
            : base(transportDriver, id)
        {
            _transport = transportDriver as AndroidTvTransport;
        }

        public override void SetUserAttribute(string attributeId, string attributeValue)
        {
            if (string.Equals(attributeId, "CompanionId", StringComparison.OrdinalIgnoreCase))
            {
                _transport?.SetBoxId(attributeValue);
            }
            else if (string.Equals(attributeId, "UseAdb", StringComparison.OrdinalIgnoreCase))
            {
                _transport?.SetUseAdb(attributeValue == "1" || string.Equals(attributeValue, "true", StringComparison.OrdinalIgnoreCase));
            }
            else if (string.Equals(attributeId, "TrackCurrentApp", StringComparison.OrdinalIgnoreCase))
            {
                _transport?.SetTrackCurrentApp(attributeValue == "1" || string.Equals(attributeValue, "true", StringComparison.OrdinalIgnoreCase));
            }
            base.SetUserAttribute(attributeId, attributeValue);
        }

        public override void SetUserAttribute(string attributeId, ushort attributeValue)
        {
            if (string.Equals(attributeId, "UseAdb", StringComparison.OrdinalIgnoreCase))
            {
                _transport?.SetUseAdb(attributeValue != 0);
            }
            else if (string.Equals(attributeId, "TrackCurrentApp", StringComparison.OrdinalIgnoreCase))
            {
                _transport?.SetTrackCurrentApp(attributeValue != 0);
            }
            base.SetUserAttribute(attributeId, attributeValue);
        }

        public override void SetUserAttribute(string attributeId, bool attributeValue)
        {
            if (string.Equals(attributeId, "UseAdb", StringComparison.OrdinalIgnoreCase))
            {
                _transport?.SetUseAdb(attributeValue);
            }
            else if (string.Equals(attributeId, "TrackCurrentApp", StringComparison.OrdinalIgnoreCase))
            {
                _transport?.SetTrackCurrentApp(attributeValue);
            }
            base.SetUserAttribute(attributeId, attributeValue);
        }

        // The transport reports the TV's power state as "PWR:ON" / "PWR:OFF".
        public override void DataHandler(string rx)
        {
            if (string.IsNullOrEmpty(rx)) return;

            if (rx.Contains("PWR:ON"))
            {
                PowerIsOn = true;
                FireEvent(VideoServerStateObjects.Power, new Power { PowerIsOn = true });
            }
            else if (rx.Contains("PWR:OFF"))
            {
                PowerIsOn = false;
                FireEvent(VideoServerStateObjects.Power, new Power { PowerIsOn = false });
            }
        }

        protected override void ConnectionChangedEvent(bool connection)
        {
            RoutineLog.Notice("AndroidTV-RAD: protocol ConnectionChangedEvent(" + connection + ")");
            // Without this the platform never learns the connection state and the device
            // stays Offline in Crestron Home.
            base.ConnectionChangedEvent(connection);
        }

        protected override void ChooseDeconstructMethod(ValidatedRxData validatedData)
        {
        }
    }
}
