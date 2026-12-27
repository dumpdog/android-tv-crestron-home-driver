using System;

namespace AndroidTvRemote.Protocol
{
    // Wire-level encoding for the remote-control connection, matching
    // remotemessage.proto field-for-field (field numbers below are taken
    // directly from that file so this stays byte-compatible with the real
    // device: https://github.com/tronikos/androidtvremote2, Apache-2.0).
    public static class Remote
    {
        // RemoteMessage container field numbers.
        private const int FieldConfigure = 1;
        private const int FieldSetActive = 2;
        private const int FieldError = 3;
        private const int FieldPingRequest = 8;
        private const int FieldPingResponse = 9;
        private const int FieldKeyInject = 10;
        private const int FieldImeKeyInject = 20;
        private const int FieldImeBatchEdit = 21;
        private const int FieldStart = 40;
        private const int FieldSetVolumeLevel = 50;
        private const int FieldAppLinkLaunchRequest = 90;

        public enum Direction
        {
            Unknown = 0,
            StartLong = 1,
            EndLong = 2,
            Short = 3,
        }

        // Bitmask reported/negotiated in RemoteConfigure.code1. Matches the
        // Feature IntFlag in the Python reference implementation.
        [Flags]
        public enum Feature
        {
            None = 0,
            Ping = 1 << 0,
            Key = 1 << 1,
            Ime = 1 << 2,
            Voice = 1 << 3,
            Power = 1 << 5,
            Volume = 1 << 6,
            AppLink = 1 << 9,
        }

        // The set of features this client asks for. IME/voice omitted for
        // this first pass -- app launch and text input come later.
        public const Feature RequestedFeatures = Feature.Ping | Feature.Key | Feature.Power | Feature.Volume | Feature.AppLink;

        private static byte[] BuildDeviceInfo(string packageName, string appVersion) =>
            new ProtoWriter()
                .WriteInt32(3, 1)              // "unknown1" in the reference impl -- always 1
                .WriteString(4, "1")            // "unknown2" -- always "1"
                .WriteString(5, packageName)
                .WriteString(6, appVersion)
                .ToArray();

        public static byte[] BuildConfigureResponse(Feature activeFeatures, string packageName = "atvremote_crestron", string appVersion = "1.0.0") =>
            new ProtoWriter()
                .WriteMessage(FieldConfigure, new ProtoWriter()
                    .WriteInt32(1, (int)activeFeatures)
                    .WriteMessage(2, BuildDeviceInfo(packageName, appVersion)))
                .ToArray();

        public static byte[] BuildSetActiveResponse(Feature activeFeatures) =>
            new ProtoWriter()
                .WriteMessage(FieldSetActive, new ProtoWriter()
                    .WriteInt32(1, (int)activeFeatures))
                .ToArray();

        public static byte[] BuildPingResponse(int val1) =>
            new ProtoWriter()
                .WriteMessage(FieldPingResponse, new ProtoWriter()
                    .WriteInt32(1, val1))
                .ToArray();

        public static byte[] BuildKeyInject(RemoteKeyCode keyCode, Direction direction = Direction.Short) =>
            new ProtoWriter()
                .WriteMessage(FieldKeyInject, new ProtoWriter()
                    .WriteEnum(1, (int)keyCode)
                    .WriteEnum(2, (int)direction))
                .ToArray();

        public static byte[] BuildAppLinkLaunch(string appLink) =>
            new ProtoWriter()
                .WriteMessage(FieldAppLinkLaunchRequest, new ProtoWriter()
                    .WriteString(1, appLink))
                .ToArray();

        public sealed class ParsedMessage
        {
            public bool HasConfigure;
            public Feature SupportedFeatures;
            public string DeviceVendor = "";
            public string DeviceModel = "";
            public string DeviceAppVersion = "";

            public bool HasSetActive;

            public bool HasStart;
            public bool IsOn;

            public bool HasPingRequest;
            public int PingVal1;

            public bool HasSetVolumeLevel;
            public int VolumeLevel;
            public int VolumeMax;
            public bool VolumeMuted;

            public bool HasImeKeyInject;
            public string CurrentAppPackage = "";

            public bool HasError;
        }

        public static ParsedMessage Parse(byte[] raw)
        {
            var msg = ProtoReader.Parse(raw);
            var result = new ParsedMessage();

            if (msg.Has(FieldConfigure))
            {
                var cfg = msg.GetMessage(FieldConfigure);
                result.HasConfigure = true;
                result.SupportedFeatures = (Feature)cfg.GetInt32(1);
                var deviceInfo = cfg.GetMessage(2);
                result.DeviceVendor = deviceInfo.GetString(2);
                result.DeviceModel = deviceInfo.GetString(1);
                result.DeviceAppVersion = deviceInfo.GetString(6);
            }
            if (msg.Has(FieldSetActive))
            {
                result.HasSetActive = true;
            }
            if (msg.Has(FieldStart))
            {
                result.HasStart = true;
                result.IsOn = msg.GetMessage(FieldStart).GetBool(1);
            }
            if (msg.Has(FieldPingRequest))
            {
                result.HasPingRequest = true;
                result.PingVal1 = msg.GetMessage(FieldPingRequest).GetInt32(1);
            }
            if (msg.Has(FieldSetVolumeLevel))
            {
                result.HasSetVolumeLevel = true;
                var vol = msg.GetMessage(FieldSetVolumeLevel);
                result.VolumeLevel = vol.GetInt32(7);
                result.VolumeMax = vol.GetInt32(6);
                result.VolumeMuted = vol.GetBool(8);
            }
            if (msg.Has(FieldImeKeyInject))
            {
                result.HasImeKeyInject = true;
                var appInfo = msg.GetMessage(FieldImeKeyInject).GetMessage(1);
                result.CurrentAppPackage = appInfo.GetString(12);
            }
            if (msg.Has(FieldError))
            {
                result.HasError = true;
            }
            return result;
        }
    }
}
