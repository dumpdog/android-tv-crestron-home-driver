using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AndroidTvHub.Core;
using AndroidTvHub.Core.Web;
using AndroidTvRemote.Pairing;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Hub.Tests
{
    public class CoreTests : IDisposable
    {
        private readonly string _dir;

        public CoreTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "AndroidTvHubTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void ConfigStore_PersistsActivitiesAndGeneratesUniqueSlugs()
        {
            var store = new ConfigStore(_dir);
            ActivityDef a1, a2;
            Assert.Null(store.SaveActivity(new ActivityDef { Name = "Netflix", Uri = "netflix://", BoxIp = "192.168.1.50", PinAsTile = true }, out a1));
            Assert.Null(store.SaveActivity(new ActivityDef { Name = "Netflix", Uri = "netflix://", BoxIp = "192.168.1.51" }, out a2));
            Assert.Equal("netflix", a1.Id);
            Assert.Equal("netflix2", a2.Id);

            var reloaded = new ConfigStore(_dir);
            Assert.Equal(2, reloaded.GetActivities().Count);
            Assert.True(reloaded.GetActivity("netflix").PinAsTile);
            Assert.Null(reloaded.DeleteActivity("netflix2"));
            Assert.Single(new ConfigStore(_dir).GetActivities());
        }

        [Fact]
        public void ConfigStore_RejectsActivityWithoutUriOrAdbTarget()
        {
            var store = new ConfigStore(_dir);
            ActivityDef saved;
            string err = store.SaveActivity(new ActivityDef { Name = "Empty" }, out saved);
            Assert.NotNull(err);
            Assert.Null(saved);
        }

        [Fact]
        public void ConfigStore_KeyMapsSyncToDriverOverrideFilesAndResolveActivities()
        {
            var store = new ConfigStore(_dir);
            ActivityDef act;
            Assert.Null(store.SaveActivity(new ActivityDef
            {
                Id = "plex", Name = "Plex", Uri = "plex://", AdbTarget = "com.plexapp.android", LaunchMode = "auto", PowerOnBox = true, LaunchDelayMs = 1000
            }, out act));

            Assert.Null(store.SaveKeyMap("default", new Dictionary<string, ButtonRemapDto>
            {
                ["MENU"] = new ButtonRemapDto { Action = "key", Key = "Settings" },
                ["INFO"] = new ButtonRemapDto { Action = "hold", Key = "DpadCenter", HoldMs = 1200 }
            }));
            Assert.Null(store.SaveKeyMap("192.168.1.50", new Dictionary<string, ButtonRemapDto>
            {
                ["MENU"] = new ButtonRemapDto { Action = "app", ActivityId = "plex" },
                ["GUIDE"] = new ButtonRemapDto { Action = "adb_key", AdbKeyCode = 172 },
                ["DVR"] = new ButtonRemapDto { Action = "none" }
            }));

            var eff = KeyMapOverrides.LoadEffective(_dir, "192.168.1.50");
            Assert.Equal("app", eff["MENU"].Action);
            Assert.Equal("plex://", eff["MENU"].Uri);
            Assert.Equal("com.plexapp.android", eff["MENU"].AdbTarget);
            Assert.Equal("hold", eff["INFO"].Action);
            Assert.Equal(1200, eff["INFO"].HoldMs);
            Assert.Equal("adb_key", eff["GUIDE"].Action);
            Assert.Equal(172, eff["GUIDE"].AdbKeyCode);
            Assert.Equal("none", eff["DVR"].Action);

            // Different box only sees default overrides
            var effOther = KeyMapOverrides.LoadEffective(_dir, "192.168.1.99");
            Assert.Equal("key", effOther["MENU"].Action);
            Assert.Equal("Settings", effOther["MENU"].Key);
            Assert.False(effOther.ContainsKey("GUIDE"));
        }

        [Fact]
        public void PairingRuntime_RoundTripsLaunchAppSendKeyAndAdbApps()
        {
            var runtime = new PairingRuntime(_dir);
            string ownerId = PairingPacket.NewId();
            using (var ep = runtime.CreateEndpoint(ownerId))
            {
                var status = new Dictionary<string, string>
                {
                    ["id"] = "SHIELD",
                    ["ip"] = "192.168.1.50",
                    ["paired"] = "1",
                    ["state"] = "paired",
                    ["online"] = "1",
                    ["power"] = "on",
                    ["adb"] = "ready",
                    ["adb_enabled"] = "1",
                    ["kind"] = "android"
                };
                bool cancelled;
                ep.Tick(status, "", out cancelled);
                runtime.WriteSessionFile(ep.Name, "apps_cache.txt", "com.netflix.ninja/.MainActivity\ncom.plexapp.android");

                var bridge = new FileBoxBridge(_dir);
                var boxes = bridge.DiscoverBoxes();
                Assert.Single(boxes);
                Assert.Equal("SHIELD", boxes[0].DisplayName);
                Assert.True(boxes[0].Online);
                Assert.Equal(2, boxes[0].InstalledApps.Count);

                Assert.Null(bridge.LaunchApp(boxes[0].Folder, "adb", "", "com.plexapp.android", true, 500));
                Assert.Null(bridge.SendKey(boxes[0].Folder, "Home", 0, false));
                Assert.Null(bridge.RequestInstalledApps(boxes[0].Folder));

                var reqs = ep.Tick(status, "", out cancelled);
                Assert.Equal(3, reqs.Count);
                Assert.Contains(reqs, r => PairingPacket.Value(r, "operation") == "launch_app" && PairingPacket.Value(r, "adb_target") == "com.plexapp.android");
                Assert.Contains(reqs, r => PairingPacket.Value(r, "operation") == "send_key" && PairingPacket.Value(r, "key") == "Home");
                Assert.Contains(reqs, r => PairingPacket.Value(r, "operation") == "adb_list_apps");
            }
        }

        private sealed class FakeHttp : IHttpClient
        {
            public readonly List<string> Calls = new List<string>();
            public bool FailFirstAuth;

            public Task<HttpReply> SendAsync(string method, string url, IDictionary<string, string> headers, string jsonBody)
            {
                Calls.Add(method + " " + url);
                if (url.EndsWith("/login"))
                    return Task.FromResult(new HttpReply { Status = 200, Body = "{\"authkey\":\"k1\"}" });
                if (FailFirstAuth)
                {
                    FailFirstAuth = false;
                    return Task.FromResult(new HttpReply { Status = 401, Body = "" });
                }
                if (url.EndsWith("/mediarooms"))
                    return Task.FromResult(new HttpReply { Status = 200, Body = "{\"mediaRooms\":[{\"id\":52371,\"name\":\"Living Room\",\"availableSources\":[{\"id\":52422,\"sourceName\":\"Shield\"}]}]}" });
                if (url.Contains("/selectsource/"))
                    return Task.FromResult(new HttpReply { Status = 200, Body = "{}" });
                return Task.FromResult(new HttpReply { Status = 404, Body = "" });
            }
        }

        [Fact]
        public async Task CrestronMediaApi_LogsInListsRoomsAndSelectsSource()
        {
            var http = new FakeHttp { FailFirstAuth = true };
            var api = new CrestronMediaApi(http, () => "192.0.2.10", () => "secret-token");

            var roomsRes = await api.ListMediaRoomsAsync();
            Assert.Null(roomsRes.Error);
            Assert.Single(roomsRes.Rooms);
            Assert.Equal("Living Room", roomsRes.Rooms[0].Name);
            Assert.Equal("52422", roomsRes.Rooms[0].Sources[0].Id);

            string err = await api.SelectSourceAsync("52371", "52422");
            Assert.Null(err);
            Assert.Contains("POST https://192.0.2.10/cws/api/mediarooms/52371/selectsource/52422", http.Calls);
        }

        private sealed class StubBridge : IBoxBridge
        {
            public readonly List<string> Launched = new List<string>();
            public readonly List<BoxInfo> Boxes = new List<BoxInfo>
            {
                new BoxInfo { Folder = "session_1", Id = "SHIELD", Ip = "192.168.1.50", Paired = true, Online = true, State = "paired" }
            };
            public List<BoxInfo> DiscoverBoxes() => Boxes;
            public string StartPairing(string folder) => null;
            public string SubmitPairingCode(string folder, string code) => null;
            public string CancelPairing(string folder) => null;
            public string LaunchApp(string folder, string launchMode, string uri, string adbTarget, bool powerOn, int delayMs)
            {
                Launched.Add($"{folder}|{launchMode}|{uri}|{adbTarget}|{powerOn}|{delayMs}");
                return null;
            }
            public string SendKey(string folder, string key, int holdMs, bool useAdb) => null;
            public string ProbeAdb(string folder) => null;
            public string RequestInstalledApps(string folder) => null;
        }

        [Fact]
        public async Task ActivityRunner_SwitchesSourceThenLaunchesBox()
        {
            var store = new ConfigStore(_dir);
            ActivityDef act;
            store.SaveActivity(new ActivityDef
            {
                Id = "netflix", Name = "Netflix", BoxIp = "192.168.1.50", Uri = "netflix://",
                SwitchSource = true, MediaRoomId = "52371", SourceId = "52422", LaunchDelayMs = 0
            }, out act);

            var http = new FakeHttp();
            var media = new CrestronMediaApi(http, () => "192.0.2.10", () => "tok");
            var bridge = new StubBridge();
            var runner = new ActivityRunner(store, bridge, media);

            string err = await runner.LaunchAsync("netflix");
            Assert.Null(err);
            Assert.Contains("POST https://192.0.2.10/cws/api/mediarooms/52371/selectsource/52422", http.Calls);
            Assert.Single(bridge.Launched);
            Assert.Contains("netflix://", bridge.Launched[0]);
            Assert.Single(runner.RecentHistory());
        }

        [Fact]
        public void ApiRouter_EnforcesAuthAndHandlesFullWorkflow()
        {
            var store = new ConfigStore(_dir);
            var shared = new SharedStore(_dir);
            var auth = new AuthService(_dir);
            var bridge = new StubBridge();
            var media = new CrestronMediaApi(new FakeHttp(), () => "192.0.2.10", () => "tok");
            var runner = new ActivityRunner(store, bridge, media);
            var router = new ApiRouter(store, bridge, runner, media, shared, auth, () => "<html>ok</html>", new LogBuffer());

            // Unauthenticated blocked
            var r401 = router.Handle(new ApiRequest { Method = "GET", Path = "api/status" });
            Assert.Equal(401, r401.Status);

            // Setup password
            var rSetup = router.Handle(new ApiRequest
            {
                Method = "POST", Path = "api/auth/setup", ClientIp = "127.0.0.1",
                Body = new JObject { ["code"] = auth.SetupCode, ["password"] = "supersecret1" }.ToString()
            });
            Assert.Equal(200, rSetup.Status);
            string token = (string)JObject.Parse(rSetup.Body)["token"];
            Assert.False(string.IsNullOrEmpty(token));

            var hdr = new Dictionary<string, string> { ["X-Crestron-Session"] = token };

            // Create activity
            var rCreate = router.Handle(new ApiRequest
            {
                Method = "POST", Path = "api/activities", Headers = hdr,
                Body = new JObject { ["name"] = "YouTube", ["uri"] = "https://www.youtube.com", ["boxIp"] = "192.168.1.50", ["pinAsTile"] = true }.ToString()
            });
            Assert.Equal(200, rCreate.Status);

            // Launch activity
            var rLaunch = router.Handle(new ApiRequest { Method = "POST", Path = "api/activities/youtube/launch", Headers = hdr, Body = "{}" });
            Assert.Equal(200, rLaunch.Status);
            Assert.Single(bridge.Launched);

            // Save keymap
            var rKm = router.Handle(new ApiRequest
            {
                Method = "POST", Path = "api/keymaps", Headers = hdr,
                Body = new JObject
                {
                    ["scope"] = "default",
                    ["overrides"] = new JObject { ["MENU"] = new JObject { ["action"] = "key", ["key"] = "Home" } }
                }.ToString()
            });
            Assert.Equal(200, rKm.Status);
            Assert.Equal("Home", KeyMapOverrides.LoadEffective(_dir, "192.168.1.50")["MENU"].Key);

            // Active app reflected in api/boxes and api/activities
            bridge.Boxes[0].CurrentApp = "com.google.android.youtube.tv";
            var rBoxes = router.Handle(new ApiRequest { Method = "GET", Path = "api/boxes", Headers = hdr });
            Assert.Equal(200, rBoxes.Status);
            Assert.Equal("YouTube", (string)JObject.Parse(rBoxes.Body)["boxes"][0]["currentAppName"]);

            var rActs = router.Handle(new ApiRequest { Method = "GET", Path = "api/activities", Headers = hdr });
            Assert.Equal(200, rActs.Status);
            Assert.True((bool)JObject.Parse(rActs.Body)["activities"][0]["active"]);
        }

        [Fact]
        public void AppCatalog_ResolvesFriendlyNamesAndMatchesActiveActivities()
        {
            var custom = new[]
            {
                new ActivityDef { Id = "nf", Name = "Watch Netflix", Uri = "netflix://" },
                new ActivityDef { Id = "custom", Name = "My IPTV", AdbTarget = "com.example.iptv/.MainActivity" }
            };

            Assert.Equal("Watch Netflix", AppCatalog.ResolveAppName("com.netflix.ninja", custom));
            Assert.Equal("My IPTV", AppCatalog.ResolveAppName("com.example.iptv", custom));
            Assert.Equal("Plex", AppCatalog.ResolveAppName("com.plexapp.android", custom));
            Assert.Equal("Home", AppCatalog.ResolveAppName("com.google.android.tvlauncher", custom));
            Assert.Equal("com.unknown.app", AppCatalog.ResolveAppName("com.unknown.app", custom));

            Assert.True(AppCatalog.ActivityMatchesPackage(custom[0], "com.netflix.ninja"));
            Assert.True(AppCatalog.ActivityMatchesPackage(custom[1], "com.example.iptv"));
            Assert.False(AppCatalog.ActivityMatchesPackage(custom[0], "com.plexapp.android"));
        }
    }
}
