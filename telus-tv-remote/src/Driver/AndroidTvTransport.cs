// ============================================================================
// Classic-RAD transport for the Android TV Remote Protocol v2.
//
// The platform hands the driver the TV's IP through ITcp.Initialize (proven on
// the MC4-R), so there is no custom IP field and the installer types the
// address exactly once. This class owns the real work: certificate, pairing
// handshake, remote channel, key sending.
//
// Pairing is NOT part of the add wizard. A wizard attribute page is shown
// before the platform calls Initialize/Connect (confirmed on hardware), so a
// pairing code can't be entered there. Instead:
//   - adding the device does NOT start pairing; the installer presses Start
//     pairing in the separate Android TV Pairing Utility driver, the 6-digit
//     code appears on the TV, and is typed into that same utility. The two drivers talk only through small files in a shared folder
//     (PairingRuntime): this class publishes a status and polls for
//     start_pairing / submit_code / cancel requests.
//
// Lifecycle facts observed on hardware:
//  - The platform constructs a throwaway instance, disposes it, then builds the
//    real one and calls Initialize, then Connect() twice in a row -> nothing
//    heavy in constructors, Start() idempotent.
//  - Start() runs on the watchdog-monitored Commissioning thread; the first
//    certificate takes ~1 minute to generate, so all real work is in the
//    background.
// ============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using AndroidTvRemote;
using AndroidTvRemote.Pairing;
using AndroidTvRemote.Protocol;
using AndroidTvRemote.Transport;
using Crestron.RAD.Common.Transports;
using Crestron.SimplSharp;

namespace AndroidTvRadDriver
{
    // One certificate for every TV (it is Crestron Home's client identity, each
    // TV pairs against it). Generated once, in the background, as early as the
    // driver is first selected, and stored in the shared folder so it survives
    // removing/re-adding the device.
    internal static class ClientCertificateCache
    {
        private const string CertFileName = "androidtv_rad_cert.pfx";
        private const string ClientName = "Crestron Home";
        private static readonly object Gate = new object();
        private static Task<X509Certificate2> _task;

        public static Task<X509Certificate2> GetAsync()
        {
            lock (Gate)
            {
                if (_task == null || _task.IsFaulted)
                {
                    _task = Task.Run(() =>
                    {
                        Directory.CreateDirectory(SharedPairingPaths.BaseDirectory);
                        return ClientCertificate.LoadOrCreate(
                            Path.Combine(SharedPairingPaths.BaseDirectory, CertFileName), ClientName);
                    });
                }
                return _task;
            }
        }
    }

    public class AndroidTvTransport : ATransportDriver
    {
        // Keyed by host so the in-flight pairing handshake survives this
        // transport instance being disposed and rebuilt by the platform -- a
        // fresh instance must NOT start a second handshake (the TV would show a
        // different code than the one being typed).
        private sealed class PairingSession
        {
            public AndroidTvRemoteClient Client;
            public string CertThumbprint;
            public Task PairingStartTask;
            public Task<bool> FinishPairingTask;
            public Task ConnectTask;
            public string CurrentAttempt;
            public PairingRuntime.Endpoint Endpoint;
            public readonly object TickLock = new object();
            // Live transport instances using this session. When it stays at zero for
            // ReleaseGraceMs (device removed, or its IP changed) the session is closed,
            // so the old connection and its reconnect loop do not run forever.
            public int Attached;
            public System.Threading.Timer ReleaseTimer;
        }

        // Longer than a platform rebuild (dispose, then a new instance attaches).
        private const int ReleaseGraceMs = 120000;
        private int _attached;

        private static readonly object SessionLock = new object();
        private static readonly Dictionary<string, PairingSession> SessionsByHost =
            new Dictionary<string, PairingSession>();

        private string _host;
        private int _startRequested;
        private volatile bool _stopped;
        private AndroidTvRemoteClient _client;
        private PairingSession _session;
        private System.Threading.Timer _tickTimer;
        private int _lastReported = -1;

        public AndroidTvTransport()
        {
            IsEthernetTransport = true;
        }

        public static void WarmUpCertificate()
        {
            ClientCertificateCache.GetAsync();
        }

        // Optional installer-chosen label (the "Box ID" attribute). Display only:
        // pairing state is still keyed by the box's IP address.
        private volatile string _boxId = "";

        public void SetBoxId(string value)
        {
            var safe = new StringBuilder();
            foreach (char c in (value ?? "").Trim())
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == ' ') safe.Append(c);
            }
            _boxId = safe.ToString();
            RoutineLog.Notice("AndroidTV-RAD: Box ID set to \"" + _boxId + "\"");
        }

        public void Initialize(string host, int port)
        {
            _host = host;
            RoutineLog.Notice($"AndroidTV-RAD: transport Initialize(host={host}, port={port}), state dir={SharedPairingPaths.BaseDirectory}");
        }

        public override void Start()
        {
            _stopped = false;

            // Report "connected" immediately so the platform treats the device as
            // started while the certificate and handshake finish in the background.
            IsConnected = true;
            System.Threading.Interlocked.Exchange(ref _lastReported, 1);
            ConnectionChanged?.Invoke(true);

            if (System.Threading.Interlocked.Exchange(ref _startRequested, 1) != 0)
            {
                RoutineLog.Notice("AndroidTV-RAD: Start() repeated, background start already running");
                return;
            }

            RoutineLog.Notice("AndroidTV-RAD: Start() -> background worker");
            Task.Run(StartWorker);
        }

        public override void Stop()
        {
            RoutineLog.Notice("AndroidTV-RAD: Stop()");
            Shutdown();
            System.Threading.Interlocked.Exchange(ref _startRequested, 0);
            SetConnected(false);
        }

        // Detach this instance from the shared session; the session itself
        // (client, pairing state, endpoint) deliberately outlives it.
        public void Shutdown()
        {
            _stopped = true;
            var timer = System.Threading.Interlocked.Exchange(ref _tickTimer, null);
            timer?.Dispose();
            _powerTimer?.Dispose();
            DetachClientHandlers();
            ReleaseSession();
        }

        private void ReleaseSession()
        {
            if (System.Threading.Interlocked.Exchange(ref _attached, 0) == 0) return;
            var session = _session;
            string host = _host;
            if (session == null) return;
            lock (SessionLock)
            {
                if (--session.Attached > 0) return;
                session.ReleaseTimer?.Dispose();
                session.ReleaseTimer = new System.Threading.Timer(_ => CloseIfUnused(host, session), null, ReleaseGraceMs, System.Threading.Timeout.Infinite);
            }
        }

        private static void CloseIfUnused(string host, PairingSession session)
        {
            try
            {
                lock (SessionLock)
                {
                    if (session.Attached > 0) return;
                    session.ReleaseTimer?.Dispose();
                    session.ReleaseTimer = null;
                    if (host != null && SessionsByHost.TryGetValue(host, out var current) && ReferenceEquals(current, session))
                    {
                        SessionsByHost.Remove(host);
                    }
                }
                RoutineLog.Notice("AndroidTV-RAD: no driver uses " + host + " any more, closing its session");
                lock (session.TickLock)
                {
                    try { session.Client.Dispose(); } catch { }
                    try { session.Endpoint?.Dispose(); } catch { }
                    session.Endpoint = null;
                }
            }
            catch (Exception ex)
            {
                ErrorLog.Exception("AndroidTV-RAD: closing an unused session FAILED", ex);
            }
        }

        private string PairedFlagPath(string host)
        {
            var safe = new StringBuilder();
            foreach (char c in host ?? "")
            {
                safe.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_');
            }
            return Path.Combine(SharedPairingPaths.BaseDirectory, "paired_" + safe + ".flag");
        }

        private string OwnerIdPath(string host)
        {
            return PairedFlagPath(host).Replace("paired_", "owner_").Replace(".flag", ".id");
        }

        private void StartWorker()
        {
            try
            {
                if (string.IsNullOrEmpty(_host))
                {
                    RoutineLog.Notice("AndroidTV-RAD: StartWorker: no host yet, nothing to do");
                    System.Threading.Interlocked.Exchange(ref _startRequested, 0);
                    return;
                }

                X509Certificate2 cert = ClientCertificateCache.GetAsync().GetAwaiter().GetResult();
                bool isPaired = File.Exists(PairedFlagPath(_host));
                RoutineLog.Notice($"AndroidTV-RAD: certificate ready, isPaired={isPaired}");

                if (_stopped)
                {
                    RoutineLog.Notice("AndroidTV-RAD: StartWorker: stopped before certificate was ready, aborting");
                    return;
                }

                PairingSession session;
                bool isNewSession = false;
                lock (SessionLock)
                {
                    SessionsByHost.TryGetValue(_host, out session);

                    // A session left over from before the pairing was cleared
                    // (flag deleted, certificate replaced) must not be reused: it
                    // would believe pairing already succeeded and never show a code.
                    bool stale = session != null &&
                        (session.CertThumbprint != cert.Thumbprint ||
                         (!isPaired && session.FinishPairingTask != null && session.FinishPairingTask.IsCompleted
                            && !session.FinishPairingTask.IsFaulted && session.FinishPairingTask.Result));
                    if (stale)
                    {
                        RoutineLog.Notice("AndroidTV-RAD: discarding stale pairing session");
                        try { session.ReleaseTimer?.Dispose(); } catch { }
                        try { session.Client.Dispose(); } catch { }
                        try { session.Endpoint?.Dispose(); } catch { }
                        SessionsByHost.Remove(_host);
                        session = null;
                    }

                    if (session == null)
                    {
                        session = new PairingSession
                        {
                            Client = new AndroidTvRemoteClient(_host, cert, "Crestron Home"),
                            CertThumbprint = cert.Thumbprint,
                        };
                        SessionsByHost[_host] = session;
                        isNewSession = true;
                    }

                    if (_stopped)
                    {
                        // Shutdown ran while the session was being looked up; do not attach.
                        if (isNewSession) { SessionsByHost.Remove(_host); try { session.Client.Dispose(); } catch { } }
                        return;
                    }
                    session.ReleaseTimer?.Dispose();
                    session.ReleaseTimer = null;
                    session.Attached++;
                    _session = session;
                    _client = session.Client;
                    _attached = 1;
                }

                _client = session.Client;
                _session = session;
                DetachClientHandlers();
                AttachClientHandlers();
                RoutineLog.Notice(isNewSession
                    ? "AndroidTV-RAD: started a new pairing session"
                    : "AndroidTV-RAD: reusing existing pairing session");

                if (isPaired)
                {
                    _ = ConnectClientAsync(session);
                }
                // Not paired: do nothing yet. Pairing starts only when the Pairing
                // Utility sends start_pairing, so adding the
                // device never shows a stray code that expires or gets replaced by
                // a second handshake when the installer then presses Start pairing.

                if (_client.IsReady)
                {
                    SetConnected(true);
                }

                if (!_stopped)
                {
                    _tickTimer = new System.Threading.Timer(_ => TickPairingRuntime(), null, 1000, 1000);
                }
            }
            catch (Exception ex)
            {
                System.Threading.Interlocked.Exchange(ref _startRequested, 0);
                ErrorLog.Exception("AndroidTV-RAD: StartWorker FAILED", ex);
            }
        }

        // ---- status / request channel to the Pairing Utility -------------------

        private void TickPairingRuntime()
        {
            var session = _session;
            if (session == null || _stopped) return;
            try
            {
                SyncOnline();
                PublishPowerIfNeeded();
                EnsureConnectedIfPaired(session);
            }
            catch (Exception ex)
            {
                ErrorLog.Exception("AndroidTV-RAD: tick FAILED", ex);
            }

            lock (session.TickLock)
            {
                try
                {
                    if (session.Endpoint == null)
                    {
                        var runtime = new PairingRuntime(SharedPairingPaths.BaseDirectory);
                        session.Endpoint = runtime.CreateEndpoint(LoadOrCreateOwnerId());
                        RoutineLog.Notice("AndroidTV-RAD: pairing endpoint created");
                    }

                    bool isPaired = File.Exists(PairedFlagPath(_host));
                    var status = new Dictionary<string, string>
                    {
                        ["id"] = string.IsNullOrEmpty(_boxId) ? (_host ?? "") : _boxId,
                        ["ip"] = _host ?? "",
                        ["paired"] = isPaired ? "1" : "0",
                        ["state"] = ComputePairingState(session, isPaired),
                        ["attempt"] = session.CurrentAttempt ?? "",
                        ["kind"] = DriverKind.Value,
                    };

                    var requests = session.Endpoint.Tick(status, session.CurrentAttempt, out bool cancelled);
                    if (cancelled)
                    {
                        RoutineLog.Notice("AndroidTV-RAD: pairing attempt cancelled from the Pairing Utility");
                        session.CurrentAttempt = null;
                    }

                    foreach (var request in requests)
                    {
                        string operation = PairingPacket.Value(request, "operation");
                        string attempt = PairingPacket.Value(request, "attempt");
                        if (operation == "start_pairing")
                        {
                            HandleStartPairingRequest(session, attempt);
                        }
                        else if (operation == "submit_code")
                        {
                            HandleSubmitCodeRequest(session, attempt, PairingPacket.Value(request, "code"));
                        }
                    }
                }
                catch (PairingRuntime.BusyException)
                {
                    // Another process holds the files for a moment; retry next tick.
                }
                catch (Exception ex)
                {
                    ErrorLog.Exception("AndroidTV-RAD: TickPairingRuntime FAILED", ex);
                }
            }
        }

        // A paired box that was off or unreachable when the driver started: the first
        // connect failed and nothing else would retry it. Hand it to the client's
        // backoff loop (which does nothing if it is connected or already retrying).
        private void EnsureConnectedIfPaired(PairingSession session)
        {
            var client = session.Client;
            if (client == null || client.IsReady || string.IsNullOrEmpty(_host)) return;
            var connectTask = session.ConnectTask;
            if (connectTask != null && !connectTask.IsCompleted) return;
            var pairingTask = session.PairingStartTask;
            if (pairingTask != null && !pairingTask.IsCompleted) return;
            var finishTask = session.FinishPairingTask;
            if (finishTask != null && !finishTask.IsCompleted) return;
            if (!File.Exists(PairedFlagPath(_host))) return;
            client.EnsureConnecting();
        }

        private string LoadOrCreateOwnerId()
        {
            string path = OwnerIdPath(_host);
            try
            {
                if (File.Exists(path))
                {
                    string existing = File.ReadAllText(path).Trim();
                    if (PairingPacket.IsId(existing)) return existing;
                }
            }
            catch (Exception ex)
            {
                ErrorLog.Exception("AndroidTV-RAD: could not read the owner id, generating a new one", ex);
            }

            string ownerId = PairingPacket.NewId();
            File.WriteAllText(path, ownerId);
            return ownerId;
        }

        private static string ComputePairingState(PairingSession session, bool isPaired)
        {
            if (isPaired) return "paired";

            var finishTask = session.FinishPairingTask;
            if (finishTask != null)
            {
                if (!finishTask.IsCompleted) return "submitting_code";
                if (finishTask.IsFaulted) return "error";
            }

            var pairingTask = session.PairingStartTask;
            if (pairingTask != null)
            {
                if (!pairingTask.IsCompleted) return "starting_pairing";
                if (pairingTask.IsFaulted) return "error";
                return "waiting_for_code";
            }
            return "idle";
        }

        private void HandleStartPairingRequest(PairingSession session, string attempt)
        {
            lock (SessionLock)
            {
                var existing = session.PairingStartTask;
                if (existing != null && !existing.IsCompleted)
                {
                    RoutineLog.Notice("AndroidTV-RAD: start_pairing ignored, a pairing start is already in progress");
                    return;
                }

                try { File.Delete(PairedFlagPath(_host)); }
                catch (Exception ex) { ErrorLog.Exception("AndroidTV-RAD: start_pairing: could not clear the paired flag", ex); }

                session.FinishPairingTask = null;
                session.CurrentAttempt = attempt;
                session.PairingStartTask = BeginPairingAsync(session);
                // Already logged; observe the fault so it is never reported as unobserved.
                session.PairingStartTask.ContinueWith(t => { var ignored = t.Exception; },
                    TaskContinuationOptions.OnlyOnFaulted);
            }
            RoutineLog.Notice($"AndroidTV-RAD: start_pairing accepted, attempt={attempt}");
        }

        private void HandleSubmitCodeRequest(PairingSession session, string attempt, string code)
        {
            if (session.CurrentAttempt != attempt)
            {
                RoutineLog.Notice("AndroidTV-RAD: submit_code ignored, attempt id does not match the one in progress");
                return;
            }
            if (string.IsNullOrWhiteSpace(code)) return;
            _ = SubmitPairingCodeAsync(session, code.Trim());
        }

        // ---- client events -----------------------------------------------------

        private void AttachClientHandlers()
        {
            if (_client == null) return;
            _client.Connected += OnClientConnected;
            _client.Disconnected += OnClientDisconnected;
            _client.PowerChanged += OnPowerChanged;
            _client.Log += OnClientLog;
        }

        private void OnClientLog(string message)
        {
            RoutineLog.Notice("AndroidTV-RAD: " + message);
        }

        private void DetachClientHandlers()
        {
            var client = _client;
            if (client == null) return;
            client.Connected -= OnClientConnected;
            client.Disconnected -= OnClientDisconnected;
            client.PowerChanged -= OnPowerChanged;
            client.Log -= OnClientLog;
        }

        private void OnClientConnected()
        {
            RoutineLog.Notice("AndroidTV-RAD: client Connected");
            SetConnected(true);
        }

        private void OnClientDisconnected(Exception ex)
        {
            RoutineLog.Notice($"AndroidTV-RAD: client Disconnected: {ex?.Message}");
            SetConnected(false);
        }

        // The power state is only reported by the TV when it changes. When the platform
        // rebuilds the driver (for example after a device setting is changed) the shared
        // control connection is reused and no new report arrives, so the new driver
        // instance would never learn the state and the device would stay Offline.
        // Re-publish the last known state once per instance.
        private volatile bool _powerPublished;

        private void OnPowerChanged(bool isOn)
        {
            _powerPublished = true;
            RoutineLog.Notice($"AndroidTV-RAD: PowerChanged: {isOn}");
            try
            {
                DataHandler?.Invoke(isOn ? "PWR:ON" : "PWR:OFF");
            }
            catch (Exception ex)
            {
                ErrorLog.Exception("AndroidTV-RAD: publishing the power state FAILED", ex);
            }
        }

        private void PublishPowerIfNeeded()
        {
            var client = _client;
            if (_powerPublished || client == null || !client.IsReady || client.PowerReportCount == 0) return;
            OnPowerChanged(client.IsOn);
        }

        // The platform's Online/Offline status follows ATransportDriver.IsConnected (together
        // with the ConnectionChanged event). Online as soon as the driver
        // is running ("available for setup", even before the box is paired); once paired it
        // follows the real control connection, so it goes Offline if that drops.
        private void SyncOnline()
        {
            var client = _client;
            bool paired = !string.IsNullOrEmpty(_host) && File.Exists(PairedFlagPath(_host));
            IsConnected = !_stopped && (!paired || (client != null && client.IsReady));
        }

        private void SetConnected(bool connected)
        {
            SyncOnline();
            int value = connected ? 1 : 0;
            if (System.Threading.Interlocked.Exchange(ref _lastReported, value) == value) return;
            ConnectionChanged?.Invoke(connected);
        }

        // ---- pairing / connection --------------------------------------------------

        private Task ConnectClientAsync(PairingSession session)
        {
            lock (SessionLock)
            {
                var existing = session.ConnectTask;
                if (existing == null || (existing.IsCompleted && existing.IsFaulted))
                {
                    session.ConnectTask = session.Client.ConnectAsync();
                }
                return session.ConnectTask;
            }
        }

        private async Task BeginPairingAsync(PairingSession session)
        {
            try
            {
                RoutineLog.Notice("AndroidTV-RAD: calling StartPairingAsync");
                await session.Client.StartPairingAsync();
                RoutineLog.Notice("AndroidTV-RAD: StartPairingAsync returned -- code should now be on the TV");
            }
            catch (ObjectDisposedException) when (_stopped)
            {
                RoutineLog.Notice("AndroidTV-RAD: StartPairingAsync aborted -- transport stopped mid-handshake");
            }
            catch (Exception ex)
            {
                ErrorLog.Exception("AndroidTV-RAD: StartPairingAsync FAILED", ex);
                // Fault the task so the Pairing Utility shows "error" (not "waiting
                // for code") and a new Start Pairing is accepted.
                throw;
            }
        }

        private async Task SubmitPairingCodeAsync(PairingSession session, string code)
        {
            try
            {
                // The Secret must not be sent until the PairingRequest/Options/
                // Configuration exchange has finished.
                var pairingStartTask = session.PairingStartTask;
                if (pairingStartTask != null)
                {
                    try
                    {
                        await pairingStartTask;
                    }
                    catch (Exception)
                    {
                        RoutineLog.Notice("AndroidTV-RAD: submit_code ignored, the pairing start failed; press Start Pairing again");
                        return;
                    }
                }

                Task<bool> finishTask;
                bool isPrimaryCaller;
                lock (SessionLock)
                {
                    var existing = session.FinishPairingTask;
                    isPrimaryCaller = existing == null || (existing.IsCompleted && existing.IsFaulted);
                    if (isPrimaryCaller)
                    {
                        RoutineLog.Notice("AndroidTV-RAD: calling FinishPairingAsync");
                        session.FinishPairingTask = session.Client.FinishPairingAsync(code);
                    }
                    else
                    {
                        RoutineLog.Notice("AndroidTV-RAD: FinishPairingAsync already in flight or done, awaiting it");
                    }
                    finishTask = session.FinishPairingTask;
                }

                bool ok = await finishTask;
                RoutineLog.Notice($"AndroidTV-RAD: FinishPairingAsync returned ok={ok}");

                if (ok)
                {
                    if (isPrimaryCaller)
                    {
                        File.WriteAllText(PairedFlagPath(_host), DateTime.UtcNow.ToString("O"));
                    }
                    await ConnectClientAsync(session);
                }
            }
            catch (ObjectDisposedException) when (_stopped)
            {
                RoutineLog.Notice("AndroidTV-RAD: FinishPairingAsync aborted -- transport stopped mid-handshake");
            }
            catch (Exception ex)
            {
                ErrorLog.Exception("AndroidTV-RAD: FinishPairingAsync FAILED", ex);
            }
        }

        // ---- key sending -----------------------------------------------------------

        public override void SendMethod(string message, object[] paramaters)
        {
            if (string.IsNullOrEmpty(message)) return;
            message = message.Trim();

            if (string.Equals(message, "POWER_ON", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(message, "KEY:POWER_ON", StringComparison.OrdinalIgnoreCase))
            {
                RequestPower(true);
                return;
            }
            if (string.Equals(message, "POWER_OFF", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(message, "KEY:POWER_OFF", StringComparison.OrdinalIgnoreCase))
            {
                RequestPower(false);
                return;
            }

            var client = _client;
            if (client == null || !client.IsReady)
            {
                RoutineLog.Notice($"AndroidTV-RAD: SendMethod({message}) ignored, not connected yet");
                return;
            }

            if (message.StartsWith("APP:", StringComparison.OrdinalIgnoreCase))
            {
                string appName = message.Substring(4).Trim();
                if (!AppLaunchCatalog.TryGet(appName, out string uri))
                {
                    RoutineLog.Notice($"AndroidTV-RAD: SendMethod: unknown app \"{appName}\"");
                    return;
                }
                try
                {
                    RoutineLog.Notice($"AndroidTV-RAD: launching {appName} ({uri}); launch is not confirmed");
                    client.LaunchApp(uri);
                }
                catch (Exception ex)
                {
                    ErrorLog.Exception($"AndroidTV-RAD: LaunchApp({appName}) FAILED", ex);
                }
                return;
            }

            string token = message.StartsWith("KEY:", StringComparison.OrdinalIgnoreCase)
                ? message.Substring(4).Trim()
                : message;

            if (AndroidTvKeyMap.TryGetHold(token, out RemoteKeyCode holdKey, out int holdMs))
            {
                HoldKey(client, message, holdKey, holdMs);
                return;
            }

            if (!AndroidTvKeyMap.TryGet(token, out RemoteKeyCode key))
            {
                RoutineLog.Notice($"AndroidTV-RAD: SendMethod: unknown command \"{message}\"");
                return;
            }

            try
            {
                RoutineLog.Notice($"AndroidTV-RAD: {message} -> SendKey({key})");
                client.SendKey(key);
            }
            catch (Exception ex)
            {
                ErrorLog.Exception($"AndroidTV-RAD: SendKey({message}) FAILED", ex);
            }
        }
        // Long press: key down, wait, key up (what Home Assistant's hold_secs does).
        // Runs off the caller's thread; a second hold while one is running is dropped.
        private int _holding;

        private void HoldKey(AndroidTvRemoteClient client, string message, RemoteKeyCode key, int holdMs)
        {
            if (System.Threading.Interlocked.Exchange(ref _holding, 1) != 0) return;
            Task.Run(() =>
            {
                try
                {
                    RoutineLog.Notice($"AndroidTV-RAD: {message} -> hold {key} for {holdMs} ms");
                    client.SendKeyDown(key);
                    System.Threading.Thread.Sleep(holdMs);
                    client.SendKeyUp(key);
                }
                catch (Exception ex)
                {
                    ErrorLog.Exception($"AndroidTV-RAD: hold({message}) FAILED", ex);
                }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _holding, 0);
                }
            });
        }

        // ---- power on / off --------------------------------------------------------
        // The Android TV Power key is a toggle, so it is only sent when a fresh
        // power report says the TV is not already in the requested state. (The
        // Sleep key is not usable: the TELUS box's remote service rejects it as an
        // unknown keycode, while Power works in both directions and the box keeps
        // answering over the network while in standby.) One attempt lasts up to
        // 15 s (also the cooldown before another is accepted): wait for the control
        // session, let it settle 3 s, then send Power once per power report.

        private const int PowerOnTimeoutMs = 15000;
        private const int PowerOnSettleMs = 3000;
        private readonly object _powerLock = new object();
        private DateTime _powerDeadlineUtc = DateTime.MinValue;
        private DateTime _powerNextRequestUtc = DateTime.MinValue;
        private long _lastToggleReport = -1;
        private DateTime _lastToggleConnectedUtc = DateTime.MinValue;
        private System.Threading.Timer _powerTimer;

        private bool _powerTarget;

        private void RequestPower(bool on)
        {
            lock (_powerLock)
            {
                var now = DateTime.UtcNow;
                if (now < _powerNextRequestUtc && on == _powerTarget)
                {
                    RoutineLog.Notice("AndroidTV-RAD: power request ignored, cooldown");
                    return;
                }
                _powerTarget = on;
                _lastToggleReport = -1;
                _powerDeadlineUtc = now.AddMilliseconds(PowerOnTimeoutMs);
                _powerNextRequestUtc = _powerDeadlineUtc;
                _powerTimer?.Dispose();
                _powerTimer = new System.Threading.Timer(_ => EvaluatePowerOn(), null, 0, 500);
            }
        }

        private void FinishPowerOn(string reason)
        {
            RoutineLog.Notice("AndroidTV-RAD: power " + (_powerTarget ? "on " : "off ") + reason);
            _powerDeadlineUtc = DateTime.MinValue;
            var timer = _powerTimer;
            _powerTimer = null;
            timer?.Dispose();
        }

        private void EvaluatePowerOn()
        {
            lock (_powerLock)
            {
                if (_powerDeadlineUtc == DateTime.MinValue) return;
                var now = DateTime.UtcNow;
                if (now >= _powerDeadlineUtc) { FinishPowerOn("timed out without confirmation"); return; }

                var client = _client;
                if (client == null || !client.IsReady) return;
                if (client.PowerReportCount == 0) return;           // no state report yet
                if (client.IsOn == _powerTarget) { FinishPowerOn("confirmed"); return; }
                if ((now - client.ConnectedUtc).TotalMilliseconds < PowerOnSettleMs) return;

                bool sameConnection = client.ConnectedUtc == _lastToggleConnectedUtc;
                if (sameConnection && client.PowerReportCount <= _lastToggleReport) return; // wait for a fresh report

                _lastToggleReport = client.PowerReportCount;
                _lastToggleConnectedUtc = client.ConnectedUtc;
                try
                {
                    RoutineLog.Notice("AndroidTV-RAD: power " + (_powerTarget ? "on" : "off") + " -> Power key (TV reports " + (client.IsOn ? "on" : "off") + ")");
                    client.SendKey(RemoteKeyCode.Power);
                }
                catch (Exception ex)
                {
                    ErrorLog.Exception("AndroidTV-RAD: power SendKey FAILED", ex);
                    FinishPowerOn("failed");
                }
            }
        }
    }
}
