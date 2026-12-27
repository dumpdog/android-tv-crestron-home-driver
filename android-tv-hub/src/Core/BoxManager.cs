using System;
using System.Collections.Generic;
using System.Linq;
using AndroidTvRemote.Pairing;

namespace AndroidTvHub.Core
{
    public interface IBoxBridge
    {
        List<BoxInfo> DiscoverBoxes();
        string StartPairing(string folder);
        string SubmitPairingCode(string folder, string code);
        string CancelPairing(string folder);
        string LaunchApp(string folder, string launchMode, string uri, string adbTarget, bool powerOn, int delayMs);
        string SendKey(string folder, string key, int holdMs, bool useAdb);
        string ProbeAdb(string folder);
        string RequestInstalledApps(string folder);
    }

    /// <summary>
    /// Talks to the V1 classic-RAD Android TV and Cable Android TV drivers through the shared
    /// file-based IPC folder (/user/Data/ThirdParty/AndroidTvRemote/pairing-runtime).
    /// </summary>
    public sealed class FileBoxBridge : IBoxBridge
    {
        private readonly PairingRuntime _runtime;
        private readonly object _cacheLock = new object();
        private List<BoxInfo> _lastBoxes = new List<BoxInfo>();

        public FileBoxBridge(string baseDirectory)
        {
            _runtime = new PairingRuntime(baseDirectory);
        }

        public static bool TryNormalizeCode(string input, out string code)
        {
            code = null;
            if (input == null) return false;
            string trimmed = input.Trim().ToUpperInvariant();
            if (trimmed.Length != 6) return false;
            foreach (char c in trimmed)
            {
                bool hex = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            code = trimmed;
            return true;
        }

        public List<BoxInfo> DiscoverBoxes()
        {
            var list = new List<BoxInfo>();
            List<Dictionary<string, string>> discovered;
            try { discovered = _runtime.Discover(); }
            catch (PairingRuntime.BusyException)
            {
                // Transient lock contention: keep the last known box list instead of
                // returning empty so discovered boxes never flicker out of the UI or tiles.
                lock (_cacheLock) return new List<BoxInfo>(_lastBoxes);
            }

            foreach (var raw in discovered)
            {
                if (!_runtime.IsFresh(raw)) continue;
                string folder = PairingPacket.Value(raw, "folder");
                var box = new BoxInfo
                {
                    Folder = folder,
                    Id = PairingPacket.Value(raw, "id"),
                    Ip = PairingPacket.Value(raw, "ip"),
                    Kind = (PairingPacket.Value(raw, "kind") == "cable" || PairingPacket.Value(raw, "kind") == "telus") ? "cable" : "android",
                    Paired = PairingPacket.Value(raw, "paired") == "1",
                    State = PairingPacket.Value(raw, "state"),
                    Attempt = PairingPacket.Value(raw, "attempt"),
                    Online = PairingPacket.Value(raw, "online") == "1",
                    Power = string.IsNullOrEmpty(PairingPacket.Value(raw, "power")) ? "unknown" : PairingPacket.Value(raw, "power"),
                    CurrentApp = PairingPacket.Value(raw, "app"),
                    TrackAppEnabled = PairingPacket.Value(raw, "track_app") == "1" || !string.IsNullOrEmpty(PairingPacket.Value(raw, "app")),
                    AdbEnabled = PairingPacket.Value(raw, "adb_enabled") == "1" ||
                                 (!string.IsNullOrEmpty(PairingPacket.Value(raw, "adb")) && PairingPacket.Value(raw, "adb") != "off"),
                    AdbState = string.IsNullOrEmpty(PairingPacket.Value(raw, "adb")) ? "off" : PairingPacket.Value(raw, "adb"),
                    LastError = PairingPacket.Value(raw, "error")
                };
                if (string.IsNullOrEmpty(box.State)) box.State = box.Paired ? "paired" : "idle";
                if (!box.Online && box.Paired && string.IsNullOrEmpty(PairingPacket.Value(raw, "online")))
                {
                    // Older remote driver builds that don't publish "online" yet.
                    box.Online = true;
                }

                try
                {
                    string appsText = _runtime.ReadSessionFile(folder, "apps_cache.txt");
                    if (!string.IsNullOrEmpty(appsText))
                    {
                        foreach (string line in appsText.Split('\n'))
                        {
                            string t = line.Trim();
                            if (t.Length > 0) box.InstalledApps.Add(t);
                        }
                    }
                }
                catch { }

                list.Add(box);
            }

            var ordered = list.OrderBy(b => b.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            lock (_cacheLock) _lastBoxes = ordered;
            return new List<BoxInfo>(ordered);
        }

        public string StartPairing(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return "Choose a box first.";
            try
            {
                _runtime.Send(folder, "start_pairing", PairingPacket.NewId(), "");
                return null;
            }
            catch (PairingRuntime.BusyException) { return "Busy — try again."; }
            catch (Exception ex) { return ex.Message; }
        }

        public string SubmitPairingCode(string folder, string code)
        {
            if (string.IsNullOrEmpty(folder)) return "Choose a box first.";
            string normalized;
            if (!TryNormalizeCode(code, out normalized))
                return "Pairing code must be 6 hex characters (0-9, A-F).";

            try
            {
                var status = _runtime.Status(folder);
                if (status == null || !_runtime.IsFresh(status))
                    return "Box is not responding. Refresh and try again.";
                string attempt = PairingPacket.Value(status, "attempt");
                if (PairingPacket.Value(status, "state") != "waiting_for_code" || string.IsNullOrEmpty(attempt))
                    return "No pairing code is active. Press Start Pairing first.";
                _runtime.Send(folder, "submit_code", attempt, normalized);
                return null;
            }
            catch (PairingRuntime.BusyException) { return "Busy — try again."; }
            catch (Exception ex) { return ex.Message; }
        }

        public string CancelPairing(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return "Choose a box first.";
            try
            {
                var status = _runtime.Status(folder);
                string attempt = PairingPacket.Value(status, "attempt");
                if (!string.IsNullOrEmpty(attempt)) _runtime.Cancel(folder, attempt);
                return null;
            }
            catch (PairingRuntime.BusyException) { return "Busy — try again."; }
            catch (Exception ex) { return ex.Message; }
        }

        public string LaunchApp(string folder, string launchMode, string uri, string adbTarget, bool powerOn, int delayMs)
        {
            if (string.IsNullOrEmpty(folder)) return "Target box is not available.";
            try
            {
                _runtime.Send(folder, "launch_app", new Dictionary<string, string>
                {
                    ["launch_mode"] = launchMode ?? "auto",
                    ["uri"] = uri ?? "",
                    ["adb_target"] = adbTarget ?? "",
                    ["power_on"] = powerOn ? "1" : "0",
                    ["delay_ms"] = Math.Max(0, Math.Min(10000, delayMs)).ToString()
                });
                return null;
            }
            catch (PairingRuntime.BusyException) { return "Box IPC busy — try again."; }
            catch (Exception ex) { return ex.Message; }
        }

        public string SendKey(string folder, string key, int holdMs, bool useAdb)
        {
            if (string.IsNullOrEmpty(folder)) return "Target box is not available.";
            if (string.IsNullOrWhiteSpace(key)) return "Key is required.";
            try
            {
                _runtime.Send(folder, "send_key", new Dictionary<string, string>
                {
                    ["key"] = key.Trim(),
                    ["hold_ms"] = Math.Max(0, Math.Min(5000, holdMs)).ToString(),
                    ["use_adb"] = useAdb ? "1" : "0"
                });
                return null;
            }
            catch (PairingRuntime.BusyException) { return "Box IPC busy — try again."; }
            catch (Exception ex) { return ex.Message; }
        }

        public string ProbeAdb(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return "Target box is not available.";
            try
            {
                _runtime.Send(folder, "adb_probe", new Dictionary<string, string>());
                return null;
            }
            catch (PairingRuntime.BusyException) { return "Box IPC busy — try again."; }
            catch (Exception ex) { return ex.Message; }
        }

        public string RequestInstalledApps(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return "Target box is not available.";
            try
            {
                _runtime.Send(folder, "adb_list_apps", new Dictionary<string, string>());
                return null;
            }
            catch (PairingRuntime.BusyException) { return "Box IPC busy — try again."; }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
