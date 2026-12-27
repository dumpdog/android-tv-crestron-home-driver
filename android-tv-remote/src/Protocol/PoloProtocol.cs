namespace AndroidTvRemote.Protocol
{
    // Wire-level encoding for the pairing handshake, matching
    // polo.proto (OuterMessage) field-for-field:
    //   https://android.googlesource.com/platform/external/google-tv-pairing-protocol
    // Field numbers below are taken directly from that .proto so this stays
    // byte-compatible with the real device, even though the classes here are
    // hand-written rather than protoc-generated.
    public static class Polo
    {
        // OuterMessage field numbers.
        private const int FieldProtocolVersion = 1;
        private const int FieldStatus = 2;
        private const int FieldPairingRequest = 10;
        private const int FieldPairingRequestAck = 11;
        private const int FieldOptions = 20;
        private const int FieldConfiguration = 30;
        private const int FieldConfigurationAck = 31;
        private const int FieldSecret = 40;
        private const int FieldSecretAck = 41;

        public enum Status
        {
            Ok = 200,
            Error = 400,
            BadConfiguration = 401,
            BadSecret = 402,
        }

        public enum RoleType
        {
            Unknown = 0,
            Input = 1,
            Output = 2,
        }

        public enum EncodingType
        {
            Unknown = 0,
            Alphanumeric = 1,
            Numeric = 2,
            Hexadecimal = 3,
            QrCode = 4,
        }

        private static byte[] BuildEncoding(EncodingType type, int symbolLength) =>
            new ProtoWriter()
                .WriteEnum(1, (int)type)
                .WriteInt32(2, symbolLength)
                .ToArray();

        // Step 1: "I'd like to pair" -- PairingRequest{service_name, client_name}.
        public static byte[] BuildPairingRequest(string clientName) =>
            new ProtoWriter()
                .WriteInt32(FieldProtocolVersion, 2)
                .WriteEnum(FieldStatus, (int)Status.Ok)
                .WriteMessage(FieldPairingRequest, new ProtoWriter()
                    .WriteString(1, "atvremote")
                    .WriteString(2, clientName))
                .ToArray();

        // Step 2 (reply to PairingRequestAck): declare we want the INPUT role
        // and a 6-digit hex code, per Options.Encoding.
        public static byte[] BuildOptionsResponse() =>
            new ProtoWriter()
                .WriteInt32(FieldProtocolVersion, 2)
                .WriteEnum(FieldStatus, (int)Status.Ok)
                .WriteMessage(FieldOptions, new ProtoWriter()
                    .WriteMessage(1, BuildEncoding(EncodingType.Hexadecimal, 6))
                    .WriteEnum(3, (int)RoleType.Input))
                .ToArray();

        // Step 3 (reply to Options): confirm the chosen Configuration.
        public static byte[] BuildConfigurationResponse() =>
            new ProtoWriter()
                .WriteInt32(FieldProtocolVersion, 2)
                .WriteEnum(FieldStatus, (int)Status.Ok)
                .WriteMessage(FieldConfiguration, new ProtoWriter()
                    .WriteMessage(1, BuildEncoding(EncodingType.Hexadecimal, 6))
                    .WriteEnum(2, (int)RoleType.Input))
                .ToArray();

        // Step 4 (after ConfigurationAck, once the user has typed the code
        // shown on the TV): send the derived Secret.
        public static byte[] BuildSecret(byte[] secretHash) =>
            new ProtoWriter()
                .WriteInt32(FieldProtocolVersion, 2)
                .WriteEnum(FieldStatus, (int)Status.Ok)
                .WriteMessage(FieldSecret, new ProtoWriter()
                    .WriteBytes(1, secretHash))
                .ToArray();

        public enum MessageKind
        {
            Unknown,
            PairingRequestAck,
            Options,
            ConfigurationAck,
            SecretAck,
        }

        // Not `readonly struct`: that modifier (C# 7.2+) emits
        // IsReadOnlyAttribute on the type, which the Crestron driver host's
        // sandbox rejects (RestrictionViolationException) exactly like it
        // does RefSafetyRulesAttribute -- confirmed live on a real MC4-R.
        // The individual `readonly` fields below are unaffected; that's a
        // much older, plain field modifier with no special attribute.
        public struct ParsedMessage
        {
            public readonly Status Status;
            public readonly MessageKind Kind;
            public readonly byte[] SecretAck; // only set when Kind == SecretAck

            public ParsedMessage(Status status, MessageKind kind, byte[] secretAck = null)
            {
                Status = status;
                Kind = kind;
                SecretAck = secretAck;
            }
        }

        public static ParsedMessage Parse(byte[] raw)
        {
            var msg = ProtoReader.Parse(raw);
            var status = (Status)msg.GetInt32(FieldStatus);

            if (msg.Has(FieldPairingRequestAck))
                return new ParsedMessage(status, MessageKind.PairingRequestAck);
            if (msg.Has(FieldOptions))
                return new ParsedMessage(status, MessageKind.Options);
            if (msg.Has(FieldConfigurationAck))
                return new ParsedMessage(status, MessageKind.ConfigurationAck);
            if (msg.Has(FieldSecretAck))
                return new ParsedMessage(status, MessageKind.SecretAck, msg.GetMessage(FieldSecretAck).GetBytes(1));

            return new ParsedMessage(status, MessageKind.Unknown);
        }
    }
}
