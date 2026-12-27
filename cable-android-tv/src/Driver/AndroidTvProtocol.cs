using System;
using System.Threading.Tasks;
using Crestron.RAD.Common.StandardCommands;
using Crestron.RAD.Common.BasicDriver;
using Crestron.RAD.Common.Enums;
using Crestron.RAD.Common.Transports;
using Crestron.RAD.DeviceTypes.CableBox;

namespace AndroidTvRadDriver
{
    public class AndroidTvProtocol : ACableBoxProtocol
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
                FireEvent(CableBoxStateObjects.Power, new Power { PowerIsOn = true });
            }
            else if (rx.Contains("PWR:OFF"))
            {
                PowerIsOn = false;
                FireEvent(CableBoxStateObjects.Power, new Power { PowerIsOn = false });
            }
        }

        // Direct channel entry: the digits as keypad keys, then Enter, with a
        // short gap between keys. Runs off the caller's thread; a second request
        // while one is typing is dropped.
        private int _settingChannel;
        private static readonly StandardCommandsEnum[] Digits =
        {
            StandardCommandsEnum._0, StandardCommandsEnum._1, StandardCommandsEnum._2,
            StandardCommandsEnum._3, StandardCommandsEnum._4, StandardCommandsEnum._5,
            StandardCommandsEnum._6, StandardCommandsEnum._7, StandardCommandsEnum._8,
            StandardCommandsEnum._9,
        };

        public override void SetChannel(string channel)
        {
            if (string.IsNullOrEmpty(channel)) return;
            if (System.Threading.Interlocked.Exchange(ref _settingChannel, 1) != 0) return;

            Task.Run(() =>
            {
                try
                {
                    foreach (char c in channel)
                    {
                        if (c < '0' || c > '9') continue;
                        var key = Digits[c - '0'];
                        SendCommand(BuildCommand(key, CommonCommandGroupType.Keypad, CommandPriority.Normal));
                        System.Threading.Thread.Sleep(250);
                    }
                    Enter();
                }
                catch (Exception ex)
                {
                    RoutineLog.Notice("AndroidTV-RAD: SetChannel failed: " + ex.Message);
                }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _settingChannel, 0);
                }
            });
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
