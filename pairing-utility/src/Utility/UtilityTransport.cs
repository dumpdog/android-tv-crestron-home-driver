using Crestron.RAD.Common.Transports;

namespace AndroidTvPairingUtility
{
    // Extension devices do their I/O out of band (shared-folder IPC); the
    // base classes just require a transport object.
    internal sealed class UtilityTransport : ATransportDriver
    {
        public UtilityTransport()
        {
            IsConnected = true;
        }

        public override void SendMethod(string message, object[] parameters) { }
        public override void Start() { }
        public override void Stop() { }
    }
}
