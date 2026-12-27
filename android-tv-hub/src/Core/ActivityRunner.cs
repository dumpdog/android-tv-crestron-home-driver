using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AndroidTvHub.Core
{
    /// <summary>
    /// Executes an ActivityDef: optionally switches the Crestron Home room source via REST API,
    /// then sends the app/activity launch command to the target Android TV / Cable Android TV box.
    /// </summary>
    public sealed class ActivityRunner
    {
        private readonly ConfigStore _store;
        private readonly IBoxBridge _bridge;
        private readonly CrestronMediaApi _mediaApi;
        private readonly Action<string> _log;
        private readonly object _lock = new object();
        private readonly Dictionary<string, string> _lastByBox = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _lastByActivity = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<LaunchRecord> _history = new List<LaunchRecord>();

        public event Action LaunchRecorded;

        public ActivityRunner(ConfigStore store, IBoxBridge bridge, CrestronMediaApi mediaApi, Action<string> log = null)
        {
            _store = store;
            _bridge = bridge;
            _mediaApi = mediaApi;
            _log = log ?? (_ => { });
        }

        public string LastLaunchForBox(string boxIp)
        {
            lock (_lock)
            {
                string text;
                return !string.IsNullOrEmpty(boxIp) && _lastByBox.TryGetValue(boxIp, out text) ? text : "";
            }
        }

        public string LastLaunchForActivity(string activityId)
        {
            lock (_lock)
            {
                string text;
                return !string.IsNullOrEmpty(activityId) && _lastByActivity.TryGetValue(activityId, out text) ? text : "";
            }
        }

        public List<LaunchRecord> RecentHistory()
        {
            lock (_lock) return new List<LaunchRecord>(_history);
        }

        public async Task<string> LaunchAsync(string activityId, string overrideBoxIp = null)
        {
            var act = _store.GetActivity(activityId);
            if (act == null) return "Activity not found.";
            return await LaunchActivityAsync(act, overrideBoxIp).ConfigureAwait(false);
        }

        public async Task<string> LaunchActivityAsync(ActivityDef act, string overrideBoxIp = null)
        {
            if (act == null) return "Activity is null.";

            var boxes = _bridge.DiscoverBoxes();
            string targetIp = !string.IsNullOrWhiteSpace(overrideBoxIp) ? overrideBoxIp.Trim() : act.BoxIp;
            BoxInfo box = null;
            if (!string.IsNullOrWhiteSpace(targetIp))
            {
                box = boxes.FirstOrDefault(b =>
                    string.Equals(b.Ip, targetIp, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(b.Id, targetIp, StringComparison.OrdinalIgnoreCase));
            }
            else if (boxes.Count > 0)
            {
                box = boxes[0];
            }

            if (box == null)
            {
                string err = string.IsNullOrWhiteSpace(targetIp)
                    ? "No Android TV boxes found."
                    : "Box " + targetIp + " is not responding.";
                Record(act, targetIp, false, err);
                return err;
            }

            bool switchedSource = false;
            if (act.SwitchSource && !string.IsNullOrWhiteSpace(act.MediaRoomId) && !string.IsNullOrWhiteSpace(act.SourceId))
            {
                if (_mediaApi == null || !_mediaApi.IsConfigured)
                {
                    _log("Activity '" + act.Name + "': source switching skipped (Crestron Home REST API not configured).");
                }
                else
                {
                    string srcErr = await _mediaApi.SelectSourceAsync(act.MediaRoomId, act.SourceId).ConfigureAwait(false);
                    if (srcErr != null)
                    {
                        _log("Activity '" + act.Name + "': source switch failed: " + srcErr);
                    }
                    else
                    {
                        switchedSource = true;
                        _log("Activity '" + act.Name + "': selected source " + act.SourceId + " in room " + act.MediaRoomId + ".");
                    }
                }
            }

            // If we just switched sources, give the TV/AVR/box the configured delay before launching.
            int delayMs = act.LaunchDelayMs;
            if (switchedSource && delayMs > 0)
            {
                await Task.Delay(Math.Min(delayMs, 10000)).ConfigureAwait(false);
                delayMs = 0; // already waited
            }

            string errLaunch = _bridge.LaunchApp(box.Folder, act.LaunchMode, act.Uri, act.AdbTarget, act.PowerOnBox, delayMs);
            if (errLaunch != null)
            {
                Record(act, box.Ip, false, errLaunch);
                return errLaunch;
            }

            string msg = switchedSource ? "Source switched · Launched" : "Launched";
            _log("Activity '" + act.Name + "' -> " + box.DisplayName + " (" + box.Ip + "): " + msg);
            Record(act, box.Ip, true, msg);
            return null;
        }

        private void Record(ActivityDef act, string boxIp, bool ok, string message)
        {
            lock (_lock)
            {
                string summary = ok ? act.Name : (act.Name + " failed");
                if (!string.IsNullOrEmpty(boxIp)) _lastByBox[boxIp] = summary;
                if (!string.IsNullOrEmpty(act.Id)) _lastByActivity[act.Id] = ok ? ("Sent " + DateTime.Now.ToString("h:mm tt")) : message;
                _history.Insert(0, new LaunchRecord
                {
                    Utc = DateTime.UtcNow,
                    ActivityId = act.Id,
                    ActivityName = act.Name,
                    BoxIp = boxIp ?? "",
                    Ok = ok,
                    Message = message
                });
                if (_history.Count > 30) _history.RemoveRange(30, _history.Count - 30);
            }
            try { LaunchRecorded?.Invoke(); } catch { }
        }
    }
}
