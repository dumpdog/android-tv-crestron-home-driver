using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AndroidTvHub.Core;
using Crestron.DeviceDrivers.EntityModel;
using Crestron.DeviceDrivers.EntityModel.Data;
using Crestron.DeviceDrivers.SDK;
using Crestron.DeviceDrivers.SDK.EntityModel;

namespace AndroidTvHubDriver
{
    /// <summary>The "Android TV Setup" child entity: shows web page URL, one-time setup code, box count, and Refresh.</summary>
    internal sealed class AndroidTvSetupEntity : BaseDriverEntity
    {
        public const string ControllerIdValue = "atv-setup";

        private readonly object _sync = new object();
        private readonly Func<Dictionary<string, string>> _describe;
        private readonly Action<string> _log;
        private readonly Dictionary<string, CachedPropertyInstance> _props = new Dictionary<string, CachedPropertyInstance>();
        private readonly Dictionary<string, string> _last = new Dictionary<string, string>();
        private readonly CachedPropertyInstance _ui;
        private bool _disposed;

        public AndroidTvSetupEntity(
            Func<Dictionary<string, string>> describe,
            Action onRefresh,
            bool showHome,
            bool showRoom,
            IComponentLogger executorLogger,
            Action<string> log) : base(ControllerIdValue)
        {
            _describe = describe;
            _log = log;

            AddCommand(this, ExtensionDoCommandExecutor.CommandName, new ExtensionDoCommandExecutor(GetCommand, executorLogger));
            AddCommand(this, EntityTools.SetPropertyName, new ExtensionSetPropertyValueExecutor(GetCommand, executorLogger));
            AddCommand(this, "refresh", EntityTools.Command("refresh", "Refresh", false, onRefresh, log));

            foreach (var name in TileModel.SetupPropNames)
            {
                var p = EntityTools.StringProp(name, "");
                AddProperty(this, name, p);
                _props[name] = p;
            }

            _ui = EntityTools.UiDefinition(TileModel.BuildSetupUi(showHome, showRoom));
            AddProperty(this, EntityTools.UiDefinitionName, _ui);
        }

        public void Refresh()
        {
            lock (_sync)
            {
                if (_disposed) return;
                try
                {
                    var values = _describe();
                    foreach (var kv in values)
                    {
                        CachedPropertyInstance inst;
                        if (!_props.TryGetValue(kv.Key, out inst)) continue;
                        string old;
                        if (_last.TryGetValue(kv.Key, out old) && old == kv.Value) continue;
                        _last[kv.Key] = kv.Value;
                        var dv = new DriverEntityValue(kv.Value ?? "");
                        inst.Value = dv;
                        NotifyPropertyChanged(kv.Key, dv);
                    }
                }
                catch (Exception ex) { _log("Setup tile refresh failed: " + ex.Message); }
            }
        }

        public void ApplyVisibility(bool showHome, bool showRoom)
        {
            lock (_sync)
            {
                if (_disposed) return;
                var dv = new DriverEntityValue(TileModel.BuildSetupUi(showHome, showRoom));
                _ui.Value = dv;
                NotifyPropertyChanged(EntityTools.UiDefinitionName, dv);
            }
        }

        public override void Dispose() { lock (_sync) _disposed = true; base.Dispose(); }
    }

    /// <summary>
    /// One App Launcher tile per Android TV / Cable Android TV box. Dynamically updates its button list and
    /// programmable Launch commands whenever activities are edited on the web page.
    /// </summary>
    internal sealed class BoxLauncherTileEntity : BaseDriverEntity
    {
        private readonly object _sync = new object();
        private readonly string _boxIp;
        private readonly Func<BoxInfo> _getBox;
        private readonly Func<List<ActivityDef>> _getActivities;
        private readonly ActivityRunner _runner;
        private readonly Action<string> _log;

        private readonly Dictionary<string, CachedPropertyInstance> _props = new Dictionary<string, CachedPropertyInstance>();
        private readonly Dictionary<string, string> _last = new Dictionary<string, string>();
        private readonly List<string> _dynamicPropKeys = new List<string>();
        private readonly List<string> _dynamicCmdKeys = new List<string>();
        private readonly CachedPropertyInstance _ui;
        private readonly ManuallyRaisedEventInstance _appChangedEvent;
        private bool _showHome;
        private bool _showRoom;
        private string _layoutStamp = "";
        private bool _observedApp;
        private string _lastObservedApp = "";
        private bool _disposed;

        public string BoxIp { get { return _boxIp; } }

        public BoxLauncherTileEntity(
            string controllerId,
            string boxIp,
            Func<BoxInfo> getBox,
            Func<List<ActivityDef>> getActivities,
            ActivityRunner runner,
            TileVisOptions options,
            IComponentLogger executorLogger,
            Action<string> log) : base(controllerId)
        {
            _boxIp = boxIp;
            _getBox = getBox;
            _getActivities = getActivities;
            _runner = runner;
            _log = log;
            _showHome = options == null || options.ShowHome;
            _showRoom = options == null || options.ShowRoom;

            AddCommand(this, ExtensionDoCommandExecutor.CommandName, new ExtensionDoCommandExecutor(GetCommand, executorLogger));
            AddCommand(this, EntityTools.SetPropertyName, new ExtensionSetPropertyValueExecutor(GetCommand, executorLogger));

            foreach (var name in new[] { "status", "boxTitle", "boxState", "lastAction" })
            {
                var p = EntityTools.StringProp(name, "");
                AddProperty(this, name, p);
                _props[name] = p;
            }

            _ui = EntityTools.UiDefinition("");
            AddProperty(this, EntityTools.UiDefinitionName, _ui);
            _appChangedEvent = EntityTools.Event("appChanged", "Current App Changed");
            AddEvent(this, "appChanged", _appChangedEvent);

            RebuildAndRefresh(forceLayout: true);
        }

        public void ApplyOptions(TileVisOptions options)
        {
            lock (_sync)
            {
                if (_disposed || options == null) return;
                _showHome = options.ShowHome;
                _showRoom = options.ShowRoom;
            }
            RebuildAndRefresh(forceLayout: true);
        }

        public void RebuildAndRefresh(bool forceLayout = false)
        {
            lock (_sync)
            {
                if (_disposed) return;
                try
                {
                    var acts = _getActivities().Take(TileModel.MaxBoxActivities).ToList();
                    string stamp = string.Join("|", acts.Select(a => a.Id + ":" + a.Name + ":" + a.Icon))
                        + "|" + _showHome + "|" + _showRoom;

                    if (forceLayout || stamp != _layoutStamp)
                    {
                        _layoutStamp = stamp;
                        RebuildMembersLocked(acts);
                    }

                    var box = _getBox();
                    var values = TileModel.DescribeBoxLauncher(box, acts, _runner.LastLaunchForBox(_boxIp));
                    foreach (var kv in values)
                    {
                        CachedPropertyInstance inst;
                        if (!_props.TryGetValue(kv.Key, out inst)) continue;
                        string old;
                        if (_last.TryGetValue(kv.Key, out old) && old == kv.Value) continue;
                        _last[kv.Key] = kv.Value;
                        var dv = new DriverEntityValue(kv.Value ?? "");
                        inst.Value = dv;
                        NotifyPropertyChanged(kv.Key, dv);
                    }

                    string curApp = (box != null && box.Online) ? (box.CurrentApp ?? "") : "";
                    if (!_observedApp)
                    {
                        _observedApp = true;
                        _lastObservedApp = curApp;
                    }
                    else if (!string.Equals(curApp, _lastObservedApp, StringComparison.OrdinalIgnoreCase))
                    {
                        _lastObservedApp = curApp;
                        if (!string.IsNullOrEmpty(curApp))
                        {
                            try { _appChangedEvent.RaiseEvent(null); } catch { }
                        }
                    }
                }
                catch (Exception ex) { _log("Box tile " + _boxIp + " refresh failed: " + ex.Message); }
            }
        }

        private void RebuildMembersLocked(List<ActivityDef> acts)
        {
            foreach (var k in _dynamicPropKeys) { RemoveProperty(k); _props.Remove(k); _last.Remove(k); }
            foreach (var k in _dynamicCmdKeys) { RemoveCommand(k); }
            _dynamicPropKeys.Clear();
            _dynamicCmdKeys.Clear();

            for (int i = 0; i < acts.Count; i++)
            {
                var act = acts[i];
                string propKey = "actLabel" + i;
                var prop = EntityTools.StringProp(act.Name, act.Name);
                AddProperty(this, propKey, prop);
                _props[propKey] = prop;
                _dynamicPropKeys.Add(propKey);

                string uiCmd = "launch" + i;
                string actId = act.Id;
                AddCommand(this, uiCmd, EntityTools.Command(uiCmd, "Launch " + act.Name, true, () =>
                {
                    var ignored = Task.Run(() => _runner.LaunchAsync(actId, _boxIp));
                }, _log));
                _dynamicCmdKeys.Add(uiCmd);
            }

            string xml = TileModel.BuildBoxLauncherUi(acts, _showHome, _showRoom);
            var dv = new DriverEntityValue(xml);
            _ui.Value = dv;
            RaiseDefinitionChangedEvent();
            NotifyPropertyChanged(EntityTools.UiDefinitionName, dv);
        }

        public override void Dispose() { lock (_sync) _disposed = true; base.Dispose(); }
    }

    /// <summary>
    /// Standalone tile for a pinned activity (PinAsTile == true). Tapping the tile in a room
    /// directly launches the activity (and switches the room source if configured).
    /// </summary>
    internal sealed class ActivityTileEntity : BaseDriverEntity
    {
        private readonly object _sync = new object();
        private readonly string _activityId;
        private readonly Func<ActivityDef> _getActivity;
        private readonly Func<string, BoxInfo> _findBox;
        private readonly ActivityRunner _runner;
        private readonly Action<string> _log;

        private readonly Dictionary<string, CachedPropertyInstance> _props = new Dictionary<string, CachedPropertyInstance>();
        private readonly Dictionary<string, string> _last = new Dictionary<string, string>();
        private readonly CachedPropertyInstance _ui;
        private readonly ManuallyRaisedEventInstance _startedEvent;
        private readonly ManuallyRaisedEventInstance _stoppedEvent;
        private bool _showHome;
        private bool _showRoom;
        private string _iconStamp = "";
        private bool _observedActive;
        private bool _lastActive;
        private bool _disposed;

        public string ActivityId { get { return _activityId; } }

        public ActivityTileEntity(
            string controllerId,
            ActivityDef initial,
            Func<ActivityDef> getActivity,
            Func<string, BoxInfo> findBox,
            ActivityRunner runner,
            TileVisOptions options,
            IComponentLogger executorLogger,
            Action<string> log) : base(controllerId)
        {
            _activityId = initial.Id;
            _getActivity = getActivity;
            _findBox = findBox;
            _runner = runner;
            _log = log;
            _showHome = options == null || options.ShowHome;
            _showRoom = options == null || options.ShowRoom;

            AddCommand(this, ExtensionDoCommandExecutor.CommandName, new ExtensionDoCommandExecutor(GetCommand, executorLogger));
            AddCommand(this, EntityTools.SetPropertyName, new ExtensionSetPropertyValueExecutor(GetCommand, executorLogger));
            AddCommand(this, "launch", EntityTools.Command("launch", "Launch " + initial.Name, true, () =>
            {
                var ignored = Task.Run(() => _runner.LaunchAsync(_activityId));
            }, log));

            foreach (var name in TileModel.ActivityTilePropNames)
            {
                var p = EntityTools.StringProp(name, "");
                AddProperty(this, name, p);
                _props[name] = p;
            }

            _iconStamp = AppCatalog.SafeIcon(initial.Icon) + "|" + _showHome + "|" + _showRoom;
            _ui = EntityTools.UiDefinition(TileModel.BuildActivityTileUi(initial, _showHome, _showRoom));
            AddProperty(this, EntityTools.UiDefinitionName, _ui);
            _startedEvent = EntityTools.Event("activityStarted", "Activity Started");
            _stoppedEvent = EntityTools.Event("activityStopped", "Activity Stopped");
            AddEvent(this, "activityStarted", _startedEvent);
            AddEvent(this, "activityStopped", _stoppedEvent);
        }

        public void ApplyOptions(TileVisOptions options)
        {
            lock (_sync)
            {
                if (_disposed || options == null) return;
                _showHome = options.ShowHome;
                _showRoom = options.ShowRoom;
            }
            Refresh(forceUi: true);
        }

        public void Refresh(bool forceUi = false)
        {
            lock (_sync)
            {
                if (_disposed) return;
                try
                {
                    var act = _getActivity();
                    if (act == null) return;

                    string stamp = AppCatalog.SafeIcon(act.Icon) + "|" + _showHome + "|" + _showRoom;
                    if (forceUi || stamp != _iconStamp)
                    {
                        _iconStamp = stamp;
                        var uiVal = new DriverEntityValue(TileModel.BuildActivityTileUi(act, _showHome, _showRoom));
                        _ui.Value = uiVal;
                        RaiseDefinitionChangedEvent();
                        NotifyPropertyChanged(EntityTools.UiDefinitionName, uiVal);
                    }

                    var box = _findBox(act.BoxIp);
                    var values = TileModel.DescribeActivityTile(act, box, _runner.LastLaunchForActivity(_activityId));
                    foreach (var kv in values)
                    {
                        CachedPropertyInstance inst;
                        if (!_props.TryGetValue(kv.Key, out inst)) continue;
                        string old;
                        if (_last.TryGetValue(kv.Key, out old) && old == kv.Value) continue;
                        _last[kv.Key] = kv.Value;
                        var dv = new DriverEntityValue(kv.Value ?? "");
                        inst.Value = dv;
                        NotifyPropertyChanged(kv.Key, dv);
                    }

                    bool isActive = box != null && box.Online && AppCatalog.ActivityMatchesPackage(act, box.CurrentApp);
                    if (!_observedActive)
                    {
                        _observedActive = true;
                        _lastActive = isActive;
                    }
                    else if (isActive != _lastActive)
                    {
                        _lastActive = isActive;
                        try
                        {
                            if (isActive) _startedEvent.RaiseEvent(null);
                            else _stoppedEvent.RaiseEvent(null);
                        }
                        catch { }
                    }
                }
                catch (Exception ex) { _log("Activity tile " + _activityId + " refresh failed: " + ex.Message); }
            }
        }

        public override void Dispose() { lock (_sync) _disposed = true; base.Dispose(); }
    }
}
