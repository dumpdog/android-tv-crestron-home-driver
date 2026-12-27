// ============================================================================
// Classic-RAD Android TV cable box. The platform calls ITcp.Initialize with
// the IP typed once on the standard Installation Settings page (confirmed on
// a Crestron MC4-R), then Connect(). Shape follows the SDK's TiVo cable-box
// sample.
// ============================================================================

using System;
using Crestron.RAD.Common.BasicDriver;
using Crestron.RAD.Common.Interfaces;
using Crestron.RAD.Common.Transports;
using Crestron.RAD.DeviceTypes.CableBox;
using Crestron.SimplSharp;

namespace AndroidTvRadDriver
{
    public class AndroidTvCableBox : ABasicCableBox, ITcp
    {
        private AndroidTvTransport _transport;
        private string _configuredHost;
        private int _configuredPort;

        public AndroidTvCableBox()
        {
            // Deliberately trivial: the platform builds and disposes a
            // throwaway instance before the real one.
            RoutineLog.Notice("AndroidTV-RAD: AndroidTvCableBox constructed");

            // Start generating the client certificate now (background, once) so it is
            // usually ready by the time the installer has typed the IP address.
            AndroidTvTransport.WarmUpCertificate();
        }

        public void Initialize(IPAddress ipAddress, int port)
        {
            string host = ipAddress?.ToString();
            RoutineLog.Notice($"AndroidTV-RAD: Initialize(ip={host}, port={port})");

            if (string.IsNullOrEmpty(host)) return;

            // Same address again (the platform can repeat the call): keep the
            // existing transport/protocol rather than restarting pairing.
            if (_transport != null && host == _configuredHost && port == _configuredPort) return;

            try
            {
                _transport?.Shutdown();

                var transport = new AndroidTvTransport
                {
                    EnableLogging = InternalEnableLogging,
                    CustomLogger = InternalCustomLogger,
                    EnableRxDebug = InternalEnableRxDebug,
                    EnableTxDebug = InternalEnableTxDebug,
                };
                transport.Initialize(host, port);

                var protocol = new AndroidTvProtocol(transport, Id)
                {
                    EnableLogging = InternalEnableLogging,
                    CustomLogger = InternalCustomLogger,
                };

                ConnectionTransport = transport;
                CableBoxProtocol = protocol;

                protocol.StateChange += StateChange;
                protocol.RxOut += SendRxOut;
                protocol.Initialize(CableBoxData);

                _transport = transport;
                _configuredHost = host;
                _configuredPort = port;
            }
            catch (Exception ex)
            {
                ErrorLog.Exception("AndroidTV-RAD: Initialize FAILED", ex);
            }
        }

        public override void Connect()
        {
            RoutineLog.Notice("AndroidTV-RAD: Connect()");
            base.Connect();
        }

        public override void Dispose()
        {
            RoutineLog.Notice("AndroidTV-RAD: Dispose()");
            // The pairing session is shared per host and deliberately outlives
            // this instance; only detach this instance's event handlers.
            _transport?.Shutdown();
            base.Dispose();
        }
    }
}
