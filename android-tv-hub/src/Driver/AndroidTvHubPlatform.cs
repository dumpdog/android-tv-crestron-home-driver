using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AndroidTvHub.Core;
using AndroidTvHub.Core.Web;
using AndroidTvRemote.Pairing;
using Crestron.DeviceDrivers.EntityModel;
using Crestron.DeviceDrivers.EntityModel.Data;
using Crestron.DeviceDrivers.EntityModel.Logging;
using Crestron.DeviceDrivers.SDK;
using Crestron.DeviceDrivers.SDK.EntityModel;
using Crestron.DeviceDrivers.SDK.EntityModel.Attributes;

namespace AndroidTvHubDriver
{
    /// <summary>
    /// V2 Platform driver ("Android TV Hub"):
    ///   - Hosts the web setup UI at https://&lt;processor&gt;/cws/androidtv/ (shared CrestronTools auth &amp; connection)
    ///   - Replaces the standalone V1 Pairing Utility
    ///   - Offers child tiles to Crestron Home:
    ///       1. "Android TV Setup" (web URL, one-time setup code, status)
    ///       2. One App Launcher tile per discovered Android TV / Cable Android TV box
    ///       3. One standalone tile per pinned Activity (PinAsTile == true)
    /// </summary>
    public sealed class AndroidTvHubPlatform : ReflectedAttributeDriverEntity
    {
        public const string WebPath = "/androidtv";
        public const string Maker = "Android TV";

        private readonly DriverControllerCreationArgs _args;
        private readonly DataDrivenConfigurationControllerArgs _cfgArgs;
        private readonly object _childLock = new object();
        private readonly object _webLock = new object();
        private readonly LogBuffer _logBuf = new LogBuffer();

        private ConfigStore _store;
        private SharedStore _shared;
        private FileBoxBridge _bridge;
        private CrestronMediaApi _mediaApi;
        private ActivityRunner _runner;
        private AuthService _auth;
        private ApiRouter _api;
        private CwsHost _web;
        private Timer _pollTimer;

        private AndroidTvSetupEntity _setup;
        private readonly Dictionary<string, BoxLauncherTileEntity> _boxTiles =
            new Dictionary<string, BoxLauncherTileEntity>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ActivityTileEntity> _activityTiles =
            new Dictionary<string, ActivityTileEntity>(StringComparer.OrdinalIgnoreCase);
        private List<BoxInfo> _boxes = new List<BoxInfo>();

        private string _address;
        private DateTime _addressRead = DateTime.MinValue;
        private bool _disposed;

        public DataDrivenConfigurationController ConfigurationController { get; }

        [EntityProperty("platform:managedDevices")]
        public IDictionary<string, PlatformManagedDevice> ManagedDevices { get; private set; } =
            new Dictionary<string, PlatformManagedDevice>();

        [EntityProperty(Id = "onlineIndicator:isOnline")]
        public bool OnlineIndicatorIsOnline { get; private set; } = true;

        [EntityProperty(Id = "readyIndicator:isReady")]
        public bool ReadyIndicatorIsReady { get; private set; } = true;

        public AndroidTvHubPlatform(DriverControllerCreationArgs args, DriverImplementationResources resources)
            : base(DriverController.RootControllerId)
        {
            FileLog.Startup("---- Android TV Hub starting, version " + Version());
            _args = args;
            _cfgArgs = DataDrivenConfigurationControllerArgs.FromResources(args, resources, ControllerId);
            ConfigurationController = new DelegateDataDrivenConfigurationController(_cfgArgs, ApplyConfiguration);

            Step("stores", InitStores);
            Step("setup tile", AddSetupDevice);
            Step("web host", StartWeb);
            Step("initial sync", SyncChildren);
            Step("timer", () => _pollTimer = new Timer(_ => PollTick(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3)));

            NotifyPropertyChanged("onlineIndicator:isOnline", new DriverEntityValue(true));
            NotifyPropertyChanged("readyIndicator:isReady", new DriverEntityValue(true));
            Log("Android TV Hub started, version " + Version() + ".");
        }

        private void Step(string name, Action action)
        {
            try { action(); FileLog.Startup("ok: " + name); }
            catch (Exception ex)
            {
                FileLog.Startup("FAILED " + name + ": " + ex.GetType().Name + " " + ex.Message);
                Log("Startup problem in '" + name + "': " + ex.GetType().Name + " " + ex.Message);
            }
        }

        private void InitStores()
        {
            Directory.CreateDirectory(SharedPairingPaths.BaseDirectory);
            _store = new ConfigStore(SharedPairingPaths.BaseDirectory, Log);
            _shared = new SharedStore(SharedStore.DefaultDirectory);
            _bridge = new FileBoxBridge(SharedPairingPaths.BaseDirectory);
            _mediaApi = new CrestronMediaApi(
                new HttpWebRequestHttp(),
                () => { string h, t; _shared.GetConnection(out h, out t); return h; },
                () => { string h, t; _shared.GetConnection(out h, out t); return t; });
            _runner = new ActivityRunner(_store, _bridge, _mediaApi, Log);

            _store.ActivitiesChanged += () => SyncChildren();
            _runner.LaunchRecorded += () => RefreshAllTiles();
        }

        private void StartWeb()
        {
            _auth = new AuthService(SharedStore.DefaultDirectory);
            _auth.StateChanged += () => _setup?.Refresh();
            if (_auth.SetupNeeded)
            {
                FileLog.Append("No password is set yet. Open https://<processor>/cws/androidtv/ and use one-time setup code: " + _auth.SetupCode);
            }
            _api = new ApiRouter(_store, _bridge, _runner, _mediaApi, _shared, _auth, LoadPage, _logBuf)
            {
                Version = Version()
            };
            SetWeb(_store.GetOptions().WebSetup);
        }

        private void SetWeb(bool on)
        {
            lock (_webLock)
            {
                if (on && _web == null && _api != null && !_disposed)
                {
                    var host = NewHost();
                    if (host.Start()) _web = host;
                }
                else if (!on && _web != null)
                {
                    _web.Dispose();
                    _web = null;
                    Log("Setup web page switched off.");
                }
            }
            _setup?.Refresh();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private CwsHost NewHost() { return new CwsHost(WebPath, _api, Log); }

        private static string LoadPage()
        {
            using (var s = typeof(AndroidTvHubPlatform).Assembly.GetManifestResourceStream("AndroidTvHub.index.html"))
                return s == null ? "<h1>Android TV Hub page is missing from the driver.</h1>" : new StreamReader(s, Encoding.UTF8).ReadToEnd();
        }

        // ---- Platform configuration ------------------------------------------------------

        private ConfigurationItemErrors ApplyConfiguration(
            DataDrivenConfigurationController.ApplyConfigurationAction action,
            string stepId,
            IDictionary<string, DriverEntityValue?> values)
        {
            if (action == DataDrivenConfigurationController.ApplyConfigurationAction.ClearValues || values == null || values.Count == 0)
                return null;
            try
            {
                var raw = EntityTools.Raw(values);
                bool on;
                if (EntityTools.TryReadBool(raw, "EnableWebSetup", out on))
                {
                    _store?.UpdateOptions(o => o.WebSetup = on);
                    SetWeb(on);
                }
            }
            catch (Exception ex) { Log("Configuration failed: " + ex.Message); }
            return null;
        }

        // ---- Child tile lifecycle --------------------------------------------------------

        private IComponentLogger LoggerFor(string id) { return new ControllerComponentLogger(_args.Logger, id); }

        private void AddSetupDevice()
        {
            lock (_childLock)
            {
                var opts = _store.GetOptions();
                var dev = new AndroidTvSetupEntity(
                    DescribeSetup,
                    () => SyncChildren(),
                    opts.SetupHome,
                    opts.SetupRoom,
                    LoggerFor(AndroidTvSetupEntity.ControllerIdValue),
                    Log);

                var cfg = ChildPage("Android TV Setup", AndroidTvSetupEntity.ControllerIdValue,
                    EntityTools.Page(
                        EntityTools.Flag("ShowOnHomeScreen", "Show on Home Screen", "Show the Android TV Setup tile on the Home screen.", opts.SetupHome),
                        EntityTools.Flag("ShowInRoomPage", "Show in Room Page", "Show the Android TV Setup tile on the room page.", opts.SetupRoom)),
                    raw =>
                    {
                        bool home = opts.SetupHome, room = opts.SetupRoom;
                        EntityTools.TryReadBool(raw, "ShowOnHomeScreen", out home);
                        EntityTools.TryReadBool(raw, "ShowInRoomPage", out room);
                        _store.UpdateOptions(o => { o.SetupHome = home; o.SetupRoom = room; });
                        dev.ApplyVisibility(home, room);
                    });

                _setup = dev;
                UpdateSubControllers(new[] { new ConfigurableDriverEntity(AndroidTvSetupEntity.ControllerIdValue, dev, cfg) }, new string[0]);
                PublishDevicesLocked();
            }
            _setup?.Refresh();
        }

        private void PollTick()
        {
            if (_disposed) return;
            try { SyncChildren(); }
            catch (Exception ex) { Log("Poll failed: " + ex.Message); }
        }

        private void SyncChildren()
        {
            if (_disposed || _bridge == null || _store == null) return;

            var boxes = _bridge.DiscoverBoxes();
            var activities = _store.GetActivities();

            lock (_childLock)
            {
                _boxes = boxes;
                var added = new List<ConfigurableDriverEntity>();
                var removed = new List<string>();
                var opts = _store.GetOptions();

                // 1. Per-box App Launcher tiles (keep existing tiles for boxes referenced by activities or currently discovered).
                var wantedBoxIps = new HashSet<string>(boxes.Select(b => b.Ip).Where(ip => !string.IsNullOrEmpty(ip)), StringComparer.OrdinalIgnoreCase);
                foreach (var a in activities)
                {
                    if (!string.IsNullOrEmpty(a.BoxIp)) wantedBoxIps.Add(a.BoxIp);
                }

                foreach (var ip in wantedBoxIps)
                {
                    if (_boxTiles.ContainsKey(ip)) continue;
                    string cid = BoxControllerId(ip);
                    string targetIp = ip;
                    var vis = opts.GetTile(cid);
                    var tile = new BoxLauncherTileEntity(
                        cid,
                        targetIp,
                        () => FindBox(targetIp),
                        () => ActivitiesForBox(targetIp),
                        _runner,
                        vis,
                        LoggerFor(cid),
                        Log);

                    var cfg = ChildPage("Android TV App Launcher", cid,
                        EntityTools.Page(
                            EntityTools.Flag("ShowOnHomeScreen", "Show on Home Screen", "Show this App Launcher tile on the Home screen.", vis.ShowHome),
                            EntityTools.Flag("ShowInRoomPage", "Show in Room Page", "Show this App Launcher tile on the room page.", vis.ShowRoom),
                            EntityTools.TextItem("CustomName", "Tile Name", "Optional custom name shown for this launcher.", vis.CustomName)),
                        raw =>
                        {
                            var cur = _store.GetOptions().GetTile(cid);
                            bool h, r;
                            if (EntityTools.TryReadBool(raw, "ShowOnHomeScreen", out h)) cur.ShowHome = h;
                            if (EntityTools.TryReadBool(raw, "ShowInRoomPage", out r)) cur.ShowRoom = r;
                            object n;
                            if (raw.TryGetValue("CustomName", out n) && n is string s) cur.CustomName = s.Trim();
                            _store.UpdateOptions(o => o.SetTile(cid, cur));
                            tile.ApplyOptions(cur);
                            lock (_childLock) PublishDevicesLocked();
                        });

                    _boxTiles[targetIp] = tile;
                    added.Add(new ConfigurableDriverEntity(cid, tile, cfg));
                }

                // 2. Standalone pinned Activity tiles (PinAsTile == true).
                var pinned = activities.Where(a => a.PinAsTile).ToList();
                var wantedActIds = new HashSet<string>(pinned.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);

                foreach (var act in pinned)
                {
                    if (_activityTiles.ContainsKey(act.Id)) continue;
                    string cid = ActivityControllerId(act.Id);
                    string aid = act.Id;
                    var vis = opts.GetTile(cid);
                    var tile = new ActivityTileEntity(
                        cid,
                        act,
                        () => _store.GetActivity(aid),
                        ip => FindBox(ip),
                        _runner,
                        vis,
                        LoggerFor(cid),
                        Log);

                    var cfg = ChildPage("Android TV Activity", cid,
                        EntityTools.Page(
                            EntityTools.Flag("ShowOnHomeScreen", "Show on Home Screen", "Show this Activity tile on the Home screen.", vis.ShowHome),
                            EntityTools.Flag("ShowInRoomPage", "Show in Room Page", "Show this Activity tile on the room page.", vis.ShowRoom)),
                        raw =>
                        {
                            var cur = _store.GetOptions().GetTile(cid);
                            bool h, r;
                            if (EntityTools.TryReadBool(raw, "ShowOnHomeScreen", out h)) cur.ShowHome = h;
                            if (EntityTools.TryReadBool(raw, "ShowInRoomPage", out r)) cur.ShowRoom = r;
                            _store.UpdateOptions(o => o.SetTile(cid, cur));
                            tile.ApplyOptions(cur);
                        });

                    _activityTiles[aid] = tile;
                    added.Add(new ConfigurableDriverEntity(cid, tile, cfg));
                }

                foreach (var oldId in _activityTiles.Keys.Where(id => !wantedActIds.Contains(id)).ToList())
                {
                    var t = _activityTiles[oldId];
                    _activityTiles.Remove(oldId);
                    removed.Add(ActivityControllerId(oldId));
                    try { t.Dispose(); } catch { }
                }

                if (added.Count > 0 || removed.Count > 0)
                {
                    UpdateSubControllers(added, removed);
                }

                PublishDevicesLocked();
            }

            RefreshAllTiles();
        }

        private void RefreshAllTiles()
        {
            _setup?.Refresh();
            List<BoxLauncherTileEntity> boxTiles;
            List<ActivityTileEntity> actTiles;
            lock (_childLock)
            {
                boxTiles = _boxTiles.Values.ToList();
                actTiles = _activityTiles.Values.ToList();
            }
            foreach (var bt in boxTiles) bt.RebuildAndRefresh();
            foreach (var at in actTiles) at.Refresh();
        }

        private void PublishDevicesLocked()
        {
            var opts = _store.GetOptions();
            var d = new Dictionary<string, PlatformManagedDevice>();

            if (_setup != null)
            {
                d[AndroidTvSetupEntity.ControllerIdValue] = new PlatformManagedDevice(
                    DeviceUxCategory.VideoServer, "Android TV Setup", Maker, "Android TV Setup", AndroidTvSetupEntity.ControllerIdValue);
            }

            foreach (var kv in _boxTiles.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                string cid = BoxControllerId(kv.Key);
                var box = FindBox(kv.Key);
                var vis = opts.GetTile(cid);
                string defaultName = (box != null ? box.DisplayName : kv.Key) + " Apps";
                string name = string.IsNullOrEmpty(vis.CustomName) ? defaultName : vis.CustomName;
                d[cid] = new PlatformManagedDevice(DeviceUxCategory.VideoServer, name, Maker, "Android TV App Launcher", cid);
            }

            foreach (var kv in _activityTiles.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                string cid = ActivityControllerId(kv.Key);
                var act = _store.GetActivity(kv.Key);
                string name = act != null ? act.Name : kv.Key;
                d[cid] = new PlatformManagedDevice(DeviceUxCategory.VideoServer, name, Maker, "Android TV Activity", cid);
            }

            PlatformManagedDevice old;
            if (d.Count == ManagedDevices.Count && d.All(x => ManagedDevices.TryGetValue(x.Key, out old) && old.Name == x.Value.Name))
                return;

            ManagedDevices = d;
            NotifyPropertyChanged("platform:managedDevices", CreateValueForEntries(ManagedDevices));
            Log("Devices offered to Crestron Home: " + d.Count + ".");
        }

        private IDriverConfigurationController ChildPage(string model, string id, ConfigurationStepsDefinition def, Action<Dictionary<string, object>> apply)
        {
            var a = new DataDrivenConfigurationControllerArgs(
                model, id, def,
                Enumerable.Empty<KeyValuePair<string, IList<ConfigurationItemDefinition>>>(),
                _cfgArgs.ConditionLookup, _cfgArgs.TransformationLookup, _cfgArgs.Logger);
            return new DelegateDataDrivenConfigurationController(a, (action, step, values) =>
            {
                if (action == DataDrivenConfigurationController.ApplyConfigurationAction.ClearValues || values == null) return null;
                try { apply(EntityTools.Raw(values)); }
                catch (Exception ex) { Log("Child settings for " + id + " failed: " + ex.Message); }
                return null;
            });
        }

        private BoxInfo FindBox(string ip)
        {
            List<BoxInfo> snapshot;
            lock (_childLock) snapshot = _boxes;
            if (string.IsNullOrWhiteSpace(ip)) return snapshot.FirstOrDefault();
            return snapshot.FirstOrDefault(b =>
                string.Equals(b.Ip, ip, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(b.Id, ip, StringComparison.OrdinalIgnoreCase));
        }

        private List<ActivityDef> ActivitiesForBox(string boxIp)
        {
            return _store.GetActivities()
                .Where(a => a.ShowInBoxTile && (string.IsNullOrEmpty(a.BoxIp) || string.Equals(a.BoxIp, boxIp, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        private Dictionary<string, string> DescribeSetup()
        {
            List<BoxInfo> boxes;
            lock (_childLock) boxes = _boxes;
            string code = null;
            try { if (_auth != null && _auth.SetupNeeded) code = _auth.SetupCode; } catch { }
            int acts = _store != null ? _store.GetActivities().Count : 0;
            return TileModel.DescribeSetup(
                Address(),
                _web != null,
                code,
                boxes.Count,
                boxes.Count(b => b.Paired),
                acts,
                _mediaApi != null && _mediaApi.IsConfigured);
        }

        private static string BoxControllerId(string ip)
        {
            return "atv-box-" + KeyMapOverrides.SafeHost(ip).Replace('.', '-');
        }

        private static string ActivityControllerId(string id)
        {
            return "atv-act-" + ConfigStore.CleanSlug(id);
        }

        private string Address()
        {
            if (_address == null || (DateTime.UtcNow - _addressRead).TotalMinutes >= 1)
            {
                _addressRead = DateTime.UtcNow;
                _address = ReadAddress();
            }
            return _address;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string ReadAddress()
        {
            try
            {
                string ip = Crestron.SimplSharp.CrestronEthernetHelper.GetEthernetParameter(
                    Crestron.SimplSharp.CrestronEthernetHelper.ETHERNET_PARAMETER_TO_GET.GET_CURRENT_IP_ADDRESS,
                    Crestron.SimplSharp.CrestronEthernetHelper.GetAdapterdIdForSpecifiedAdapterType(
                        Crestron.SimplSharp.EthernetAdapterType.EthernetLANAdapter));
                return string.IsNullOrWhiteSpace(ip) || ip.StartsWith("0.", StringComparison.Ordinal) ? null : ip.Trim();
            }
            catch { return null; }
        }

        private static string Version()
        {
            try { return typeof(AndroidTvHubPlatform).Assembly.GetName().Version.ToString(3); }
            catch { return "0.1.0"; }
        }

        private void Log(string message)
        {
            _logBuf.Add(message);
            FileLog.Append(message);
            try { _args.Logger.Log(ControllerId, LogEntryLevel.Debug, message.Replace("{", "{{").Replace("}", "}}")); } catch { }
        }

        public override void Dispose()
        {
            _disposed = true;
            try { _pollTimer?.Dispose(); } catch { }
            lock (_webLock) { try { _web?.Dispose(); } catch { } _web = null; }
            lock (_childLock)
            {
                try { _setup?.Dispose(); } catch { }
                foreach (var t in _boxTiles.Values) try { t.Dispose(); } catch { }
                foreach (var t in _activityTiles.Values) try { t.Dispose(); } catch { }
                _boxTiles.Clear();
                _activityTiles.Clear();
            }
            base.Dispose();
        }
    }
}
