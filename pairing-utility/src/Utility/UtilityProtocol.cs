using System;
using Crestron.RAD.Common.BasicDriver;
using Crestron.RAD.Common.Transports;

namespace AndroidTvPairingUtility
{
    internal sealed class UtilityProtocol : ABaseDriverProtocol
    {
        private readonly Action<string, bool> _visibility;

        public UtilityProtocol(ISerialTransport transport, byte id, Action<string, bool> visibility) : base(transport, id)
        {
            _visibility = visibility;
        }

        protected override void ConnectionChangedEvent(bool connection) { }
        protected override void ChooseDeconstructMethod(ValidatedRxData validatedData) { }
        public override void SetUserAttribute(string attributeId, string attributeValue)
        {
            bool parsed;
            if (bool.TryParse(attributeValue, out parsed)) _visibility?.Invoke(attributeId, parsed);
        }

        public override void SetUserAttribute(string attributeId, bool attributeValue)
        {
            _visibility?.Invoke(attributeId, attributeValue);
        }
        public override void SetUserAttribute(string attributeId, ushort attributeValue) { }
    }
}
