using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AndroidTvRemote.Protocol;
using AndroidTvRemote.Transport;

namespace AndroidTvRemote
{
    // Orchestrates both connections that make up the Android TV Remote v2
    // protocol: the one-time pairing handshake (port 6467) and the ongoing
    // remote-control connection (port 6466). Mirrors AndroidTVRemote in the
    // Python reference (androidtv_remote.py), scoped for now to: pairing,
    // key injection, power state feedback, volume feedback. App launch /
    // text input / voice are stubbed at the protocol layer (Protocol/) but
    // not wired up here yet -- add them once this is validated end to end.
    public sealed class AndroidTvRemoteClient : IDisposable
    {
        public const int PairPort = 6467;
        public const int ApiPort = 6466;

        private readonly string _host;
        private readonly X509Certificate2 _clientCertificate;
        private readonly string _clientName;

        private FramedTlsChannel _pairingChannel;
        private TaskCompletionSource<byte[]> _pendingPairingResponse;

        private FramedTlsChannel _remoteChannel;
        private Remote.Feature _activeFeatures = Remote.RequestedFeatures;

        // Reconnect state for the remote-control connection. Pairing is a
        // one-time handshake and is never retried here -- only the ongoing
        // connection (which the TV itself can drop, e.g. on missed pings,
        // TV reboot, or the user's Wi-Fi hiccuping) auto-reconnects.
        private CancellationTokenSource _reconnectCts;
        private Task _reconnectTask;
        private readonly object _reconnectLock = new object();
        private volatile bool _disposed;

        // Each pairing step must be answered within this time, or the attempt fails
        // (and the installer can press Start Pairing again).
        private const int PairingStepTimeoutMs = 30000;

        // Dead-link detection. The TV pings every few seconds once Ping is negotiated.
        // If a channel that has pinged before goes this long without receiving
        // anything, it is treated as dead (a box pulled off the network never closes
        // the socket, so the read loop alone would wait forever).
        private const int DeadLinkTimeoutMs = 30000;
        private const int DeadLinkCheckMs = 5000;
        private Timer _deadLinkTimer;
        private volatile bool _pingSeenOnChannel;

        private static readonly TimeSpan[] ReconnectBackoff =
        {
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30),
        };

        public event Action Connected;
        public event Action<Exception> Disconnected;
        // Fired before each reconnect attempt: 1-based attempt number and
        // the backoff delay just waited. Purely for logging/UI -- driver
        // code doesn't need to act on it.
        public event Action<int, TimeSpan> Reconnecting;
        public event Action<bool> PowerChanged;
        public event Action<int, int, bool> VolumeChanged; // level, max, muted
        public event Action<string> CurrentAppChanged;
        // Diagnostic text from the client (dead link, reconnect failures). Optional.
        public event Action<string> Log;

        public bool IsOn { get; private set; }
        public string CurrentApp { get; private set; } = "";
        // Negotiates Feature.Ime so the TV pushes foreground app package changes.
        // Default false at client level; drivers opt in via TrackCurrentApp setting.
        public bool EnableIme { get; set; }
        // Number of power-state reports (RemoteStart) received, and when the
        // current remote channel was opened. Lets callers tell a fresh report
        // from one they already acted on.
        public long PowerReportCount { get; private set; }
        public DateTime ConnectedUtc { get; private set; }
        public bool IsReady
        {
            get { var channel = _remoteChannel; return channel != null && channel.IsConnected; }
        }

        // When true (the default), losing the remote-control connection
        // after it was established triggers automatic reconnect attempts
        // with exponential backoff instead of just raising Disconnected and
        // stopping. Set to false before Dispose()/tearing down a device to
        // skip the wait for backoff cancellation, or if the caller wants to
        // own reconnect policy itself.
        public bool AutoReconnect { get; set; } = true;

        public AndroidTvRemoteClient(string host, X509Certificate2 clientCertificate, string clientName = "Crestron Home")
        {
            _host = host;
            _clientCertificate = clientCertificate;
            _clientName = clientName;
        }

        private void Report(string message)
        {
            try { Log?.Invoke(message); } catch { }
        }

        // --- Pairing -----------------------------------------------------

        // Opens the pairing connection and runs the handshake up through
        // ConfigurationAck. When this returns, the TV is displaying a
        // 6-digit hex code on screen; pass it to FinishPairingAsync.
        public async Task StartPairingAsync()
        {
            // A repeat start (installer pressed Repair while an earlier code was
            // still showing) must close the previous pairing connection first,
            // otherwise it stays open and the TV keeps the old session.
            var previousChannel = _pairingChannel;
            _pairingChannel = null;
            try { previousChannel?.Dispose(); } catch { }

            var channel = new FramedTlsChannel(_clientCertificate);
            channel.MessageReceived += OnPairingMessage;
            _pairingChannel = channel;
            try
            {
                await channel.ConnectAsync(_host, PairPort).ConfigureAwait(false);

                var ack = await SendAndWaitForPairingResponseAsync(Polo.BuildPairingRequest(_clientName)).ConfigureAwait(false);
                RequireKind(ack, Polo.MessageKind.PairingRequestAck);

                var options = await SendAndWaitForPairingResponseAsync(Polo.BuildOptionsResponse()).ConfigureAwait(false);
                RequireKind(options, Polo.MessageKind.Options);

                var configAck = await SendAndWaitForPairingResponseAsync(Polo.BuildConfigurationResponse()).ConfigureAwait(false);
                RequireKind(configAck, Polo.MessageKind.ConfigurationAck);
            }
            catch
            {
                if (ReferenceEquals(_pairingChannel, channel)) _pairingChannel = null;
                try { channel.Dispose(); } catch { }
                throw;
            }
            // Pairing connection stays open -- FinishPairingAsync needs its
            // TLS session (and the server cert captured on it) to compute
            // the secret and to send it on the same channel.
        }

        // code is the 6 hex-digit PIN shown on the TV screen.
        public async Task<bool> FinishPairingAsync(string code)
        {
            if (string.IsNullOrEmpty(code) || code.Length != 6)
                throw new ArgumentException("Pairing code must be exactly 6 hex digits");
            if (_pairingChannel == null)
                throw new InvalidOperationException("No pairing in progress. Press Start Pairing again.");

            var secret = ComputePairingSecret(code);

            var ack = await SendAndWaitForPairingResponseAsync(Polo.BuildSecret(secret)).ConfigureAwait(false);
            RequireKind(ack, Polo.MessageKind.SecretAck);

            _pairingChannel.Dispose();
            _pairingChannel = null;
            return true;
        }

        // Reproduces the hash in pairing.py: sha256(client_modulus ||
        // client_exponent || server_modulus || server_exponent ||
        // last-4-hex-digits-of-code), with the first hash byte required to
        // equal the first two hex digits of the code (an integrity check
        // the TV also performs on its side).
        private byte[] ComputePairingSecret(string code)
        {
            var (clientModulus, clientExponent) = ClientCertificate.GetRsaPublicNumbers(_clientCertificate);
            var (serverModulus, serverExponent) = ClientCertificate.GetRsaPublicNumbers(_pairingChannel.RemoteCertificate);

            byte checkByte = byte.Parse(code.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte[] codeTail = HexToBytes(code.Substring(2));

            using var sha256 = SHA256.Create();
            sha256.TransformBlock(clientModulus, 0, clientModulus.Length, clientModulus, 0);
            sha256.TransformBlock(clientExponent, 0, clientExponent.Length, clientExponent, 0);
            sha256.TransformBlock(serverModulus, 0, serverModulus.Length, serverModulus, 0);
            sha256.TransformBlock(serverExponent, 0, serverExponent.Length, serverExponent, 0);
            sha256.TransformFinalBlock(codeTail, 0, codeTail.Length);
            var hash = sha256.Hash;

            if (hash[0] != checkByte)
                throw new InvalidOperationException($"Pairing code check failed (got 0x{hash[0]:X2}, expected 0x{checkByte:X2}). Re-enter the code shown on the TV.");

            return hash;
        }

        private static byte[] HexToBytes(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return bytes;
        }

        private async Task<byte[]> SendAndWaitForPairingResponseAsync(byte[] message)
        {
            var pending = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingPairingResponse = pending;
            _pairingChannel.Send(message);
            var finished = await Task.WhenAny(pending.Task, Task.Delay(PairingStepTimeoutMs)).ConfigureAwait(false);
            if (finished != pending.Task)
            {
                pending.TrySetCanceled();
                throw new TimeoutException("The TV did not answer the pairing step within " + (PairingStepTimeoutMs / 1000) + " s");
            }
            return await pending.Task.ConfigureAwait(false);
        }

        private void OnPairingMessage(byte[] raw) => _pendingPairingResponse?.TrySetResult(raw);

        private static void RequireKind(byte[] raw, Polo.MessageKind expected)
        {
            var parsed = Polo.Parse(raw);
            if (parsed.Status != Polo.Status.Ok)
                throw new InvalidOperationException($"Pairing failed: device returned status {parsed.Status}");
            if (parsed.Kind != expected)
                throw new InvalidOperationException($"Pairing failed: expected {expected}, got {parsed.Kind}");
        }

        // --- Remote control ------------------------------------------------

        // Requires that pairing has already completed (the same client
        // certificate is recognized by the TV from here on). Does nothing if the
        // control connection is already up.
        public Task ConnectAsync() => IsReady ? Task.CompletedTask : OpenRemoteChannelAsync();

        // Keeps trying to open the control connection (with backoff) until it is up.
        // For a paired box that was off or unreachable when the driver started: the
        // automatic reconnect only follows a drop of a connection that was open.
        public void EnsureConnecting()
        {
            if (_disposed || IsReady) return;
            lock (_reconnectLock)
            {
                if (_reconnectTask != null && !_reconnectTask.IsCompleted) return;
                StartReconnectLoopLocked(immediate: true);
            }
        }

        private void StartReconnectLoopLocked(bool immediate)
        {
            _reconnectCts?.Cancel();
            var cts = new CancellationTokenSource();
            _reconnectCts = cts;
            _reconnectTask = ReconnectLoopAsync(cts.Token, immediate);
        }

        private async Task OpenRemoteChannelAsync()
        {
            var channel = new FramedTlsChannel(_clientCertificate);
            channel.MessageReceived += raw => OnRemoteMessage(channel, raw);
            channel.Closed += ex => OnRemoteChannelClosed(channel, ex);

            // Replace (and close) any previous channel first. It is no longer the
            // current one, so its Closed event is ignored and starts no reconnect.
            var previous = _remoteChannel;
            _remoteChannel = channel;
            _activeFeatures = EnableIme ? (Remote.RequestedFeatures | Remote.Feature.Ime) : Remote.RequestedFeatures;
            _pingSeenOnChannel = false;
            try { previous?.Dispose(); } catch { }

            try
            {
                await channel.ConnectAsync(_host, ApiPort).ConfigureAwait(false);
            }
            catch
            {
                // ConnectAsync already closed the socket; just forget the channel.
                if (ReferenceEquals(_remoteChannel, channel)) _remoteChannel = null;
                throw;
            }

            if (_disposed)
            {
                try { channel.Dispose(); } catch { }
                return;
            }

            ConnectedUtc = DateTime.UtcNow;
            StartDeadLinkTimer();
            Connected?.Invoke();
        }

        // Closes the active control channel so AutoReconnect opens a fresh session
        // with updated negotiated features (e.g. toggling EnableIme).
        public void Reconnect()
        {
            var channel = _remoteChannel;
            if (channel == null) return;
            try { channel.Dispose(); } catch { }
        }

        private void OnRemoteChannelClosed(FramedTlsChannel channel, Exception ex)
        {
            // A replaced channel, or the client was disposed: nothing to report.
            if (!ReferenceEquals(_remoteChannel, channel)) return;
            _remoteChannel = null;
            if (!string.IsNullOrEmpty(CurrentApp))
            {
                CurrentApp = "";
                try { CurrentAppChanged?.Invoke(""); } catch { }
            }
            if (_disposed) return;

            try { Disconnected?.Invoke(ex); } catch { }
            if (!AutoReconnect) return;

            lock (_reconnectLock)
            {
                StartReconnectLoopLocked(immediate: false);
            }
        }

        private void StartDeadLinkTimer()
        {
            lock (_reconnectLock)
            {
                if (_deadLinkTimer != null || _disposed) return;
                _deadLinkTimer = new Timer(_ => CheckDeadLink(), null, DeadLinkCheckMs, DeadLinkCheckMs);
            }
        }

        private void CheckDeadLink()
        {
            try
            {
                var channel = _remoteChannel;
                if (_disposed || channel == null || !channel.IsConnected) return;
                // Only for a TV that is known to ping: one without Ping support may be
                // silent for long stretches on a healthy connection.
                if (!_pingSeenOnChannel) return;
                double silentMs = (DateTime.UtcNow - channel.LastReceivedUtc).TotalMilliseconds;
                if (silentMs < DeadLinkTimeoutMs) return;

                Report("no data from the TV for " + (int)(silentMs / 1000) + " s, closing the dead connection");
                // Closing fires Closed -> Disconnected -> reconnect with backoff.
                channel.Dispose();
            }
            catch (Exception ex)
            {
                Report("dead-link check failed: " + ex.Message);
            }
        }

        // Retries OpenRemoteChannelAsync with exponential backoff (capped at
        // the last entry of ReconnectBackoff) until it succeeds or is
        // cancelled. Runs until success because there's no way to tell a
        // TV being off from the network being briefly down -- both look
        // like a failed connect, and the whole point of this loop is to
        // ride out exactly that ambiguity unattended.
        private async Task ReconnectLoopAsync(CancellationToken token, bool immediate)
        {
            int attempt = 0;
            while (!token.IsCancellationRequested && !_disposed)
            {
                attempt++;
                var delay = immediate && attempt == 1
                    ? TimeSpan.Zero
                    : ReconnectBackoff[Math.Min(attempt - 1, ReconnectBackoff.Length - 1)];
                try { Reconnecting?.Invoke(attempt, delay); } catch { }
                try
                {
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (token.IsCancellationRequested || _disposed) return;
                if (IsReady) return;

                try
                {
                    await OpenRemoteChannelAsync().ConfigureAwait(false);
                    return;
                }
                catch (Exception ex)
                {
                    // Connect failed (TV off, network down, etc.) -- loop
                    // and try again at the next backoff step.
                    if (attempt == 1 || attempt % 20 == 0) Report("connect attempt " + attempt + " failed: " + ex.Message);
                }
            }
        }

        public void SendKey(RemoteKeyCode key, Remote.Direction direction = Remote.Direction.Short)
        {
            var channel = _remoteChannel;
            if (channel == null || !channel.IsConnected) throw new InvalidOperationException("Not connected to the remote-control endpoint");
            channel.Send(Remote.BuildKeyInject(key, direction));
        }

        // Convenience for press-and-release as two calls (e.g. from a
        // press/release-driven UI element) rather than a single short tap.
        public void SendKeyDown(RemoteKeyCode key) => SendKey(key, Remote.Direction.StartLong);
        public void SendKeyUp(RemoteKeyCode key) => SendKey(key, Remote.Direction.EndLong);

        // Matches androidtv_remote.py's urlparse(...).scheme check: true if
        // the string starts with an RFC 3986 scheme ("letter, then
        // letters/digits/+/-/.", then ':'), e.g. "https:", "market:".
        private static readonly Regex UriSchemePattern = new Regex(@"^[a-zA-Z][a-zA-Z0-9+\-.]*:", RegexOptions.Compiled);

        // Accepts either a real app link (a URI with a scheme -- https://,
        // intent://, or an app's own scheme like vnd.youtube:// or plex://,
        // sent as-is) or a bare package name. Sending a bare package name
        // used to make the TV drop the connection outright -- not obvious
        // until tested live, since nothing about it looks wrong locally.
        // Matching the reference implementation, a schemeless string now
        // gets prefixed with "market://launch?id=" first, which keeps the
        // TV from disconnecting -- but on real hardware (Google TV) that
        // scheme is swallowed silently rather than resolved into an actual
        // launch, so it's not a working substitute for a real app link.
        // Bare package names are effectively still unsupported for
        // launching; callers need each app's own URI scheme.
        public void LaunchApp(string appLinkOrPackage)
        {
            var channel = _remoteChannel;
            if (channel == null || !channel.IsConnected) throw new InvalidOperationException("Not connected to the remote-control endpoint");
            string appLink = UriSchemePattern.IsMatch(appLinkOrPackage)
                ? appLinkOrPackage
                : $"market://launch?id={appLinkOrPackage}";
            channel.Send(Remote.BuildAppLinkLaunch(appLink));
        }

        // Runs on the channel's read loop. Answers go back on the channel the
        // message came from. The ping answer is sent before anything else and
        // event handlers cannot throw into the read loop, so a slow or failing
        // handler never costs a pong (the TV drops the link after missed pings).
        private void OnRemoteMessage(FramedTlsChannel channel, byte[] raw)
        {
            var msg = Remote.Parse(raw);

            if (msg.HasPingRequest)
            {
                _pingSeenOnChannel = true;
                channel.Send(Remote.BuildPingResponse(msg.PingVal1));
            }
            else if (msg.HasConfigure)
            {
                // Narrow our requested features down to what the device actually supports,
                // exactly like remote.py does, then echo our own RemoteConfigure back.
                _activeFeatures &= msg.SupportedFeatures;
                channel.Send(Remote.BuildConfigureResponse(_activeFeatures));
            }
            else if (msg.HasSetActive)
            {
                channel.Send(Remote.BuildSetActiveResponse(_activeFeatures));
            }
            else if (msg.HasStart)
            {
                IsOn = msg.IsOn;
                PowerReportCount++;
                try { PowerChanged?.Invoke(IsOn); } catch (Exception ex) { Report("PowerChanged handler failed: " + ex.Message); }
            }
            else if (msg.HasSetVolumeLevel)
            {
                try { VolumeChanged?.Invoke(msg.VolumeLevel, msg.VolumeMax, msg.VolumeMuted); } catch { }
            }
            else if (msg.HasImeKeyInject && !string.IsNullOrEmpty(msg.CurrentAppPackage))
            {
                if (!string.Equals(CurrentApp, msg.CurrentAppPackage, StringComparison.Ordinal))
                {
                    CurrentApp = msg.CurrentAppPackage;
                    try { CurrentAppChanged?.Invoke(msg.CurrentAppPackage); } catch { }
                }
            }
            // remote_error and anything unhandled are ignored.
        }

        public void Dispose()
        {
            _disposed = true;
            lock (_reconnectLock)
            {
                try { _reconnectCts?.Cancel(); } catch { }
                try { _deadLinkTimer?.Dispose(); } catch { }
                _deadLinkTimer = null;
            }
            try { _pairingChannel?.Dispose(); } catch { }
            var channel = _remoteChannel;
            _remoteChannel = null;
            try { channel?.Dispose(); } catch { }
        }
    }
}
