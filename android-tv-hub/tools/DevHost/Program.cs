using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using AndroidTvHub.Core;
using AndroidTvHub.Core.Web;

namespace AndroidTvHub.DevHost
{
    /// <summary>
    /// Local PC dev server for testing and screenshotting the Android TV Hub web UI without a Crestron processor.
    /// Usage: dotnet run --project tools/DevHost [--port 8097] [--dev-password password123]
    /// </summary>
    internal static class Program
    {
        private sealed class FakeBoxBridge : IBoxBridge
        {
            private readonly List<BoxInfo> _boxes = new List<BoxInfo>
            {
                new BoxInfo
                {
                    Folder = "session_11111111111111111111111111111111",
                    Id = "LIVING-SHIELD",
                    Ip = "192.168.1.50",
                    Kind = "android",
                    Paired = true,
                    State = "paired",
                    Online = true,
                    Power = "on",
                    CurrentApp = "com.netflix.ninja",
                    TrackAppEnabled = true,
                    AdbEnabled = true,
                    AdbState = "ready",
                    InstalledApps = new List<string>
                    {
                        "com.netflix.ninja/.MainActivity",
                        "com.google.android.youtube.tv/com.google.android.apps.youtube.tv.activity.ShellActivity",
                        "com.plexapp.android/com.plexapp.plex.activities.SplashActivity",
                        "com.disney.disneyplus/com.bamtechmedia.dominguez.main.MainActivity",
                        "org.jellyfin.androidtv/.ui.startup.StartupActivity",
                        "com.spotify.tv.android/.SpotifyTVActivity"
                    }
                },
                new BoxInfo
                {
                    Folder = "session_22222222222222222222222222222222",
                    Id = "KITCHEN-CABLE",
                    Ip = "192.168.1.51",
                    Kind = "cable",
                    Paired = false,
                    State = "idle",
                    Online = false,
                    Power = "off",
                    TrackAppEnabled = true,
                    AdbEnabled = true,
                    AdbState = "ready",
                    InstalledApps = new List<string>
                    {
                        "com.telus.mediaroom.tvx/.MainActivity",
                        "com.netflix.ninja/.MainActivity"
                    }
                }
            };

            private readonly Action<string> _log;
            public FakeBoxBridge(Action<string> log) { _log = log; }

            public List<BoxInfo> DiscoverBoxes() { return _boxes.ToList(); }

            public string StartPairing(string folder)
            {
                var b = _boxes.FirstOrDefault(x => x.Folder == folder);
                if (b == null) return "Box not found.";
                b.Paired = false;
                b.State = "waiting_for_code";
                b.Attempt = Guid.NewGuid().ToString("N");
                _log("FakeBox: pairing started on " + b.DisplayName + " (enter any 6 hex chars, e.g. A1B2C3)");
                return null;
            }

            public string SubmitPairingCode(string folder, string code)
            {
                var b = _boxes.FirstOrDefault(x => x.Folder == folder);
                if (b == null) return "Box not found.";
                string norm;
                if (!FileBoxBridge.TryNormalizeCode(code, out norm)) return "Code must be 6 hex characters.";
                b.Paired = true;
                b.Online = true;
                b.State = "paired";
                b.Attempt = "";
                _log("FakeBox: paired " + b.DisplayName + " with code " + norm);
                return null;
            }

            public string CancelPairing(string folder)
            {
                var b = _boxes.FirstOrDefault(x => x.Folder == folder);
                if (b != null) { b.State = b.Paired ? "paired" : "idle"; b.Attempt = ""; }
                return null;
            }

            public string LaunchApp(string folder, string launchMode, string uri, string adbTarget, bool powerOn, int delayMs)
            {
                var b = _boxes.FirstOrDefault(x => x.Folder == folder);
                if (b == null) return "Box not found.";
                b.Power = "on";
                string pkg = AppCatalog.ExtractPackage(adbTarget);
                if (string.IsNullOrEmpty(pkg) && !string.IsNullOrEmpty(uri))
                {
                    var preset = AppCatalog.Presets.FirstOrDefault(p =>
                        !string.IsNullOrEmpty(p.Uri) &&
                        string.Equals(p.Uri.TrimEnd('/'), uri.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
                    if (preset != null) pkg = preset.AdbPackage;
                }
                if (!string.IsNullOrEmpty(pkg)) b.CurrentApp = pkg;
                _log($"FakeBox: LaunchApp on {b.DisplayName} mode={launchMode} uri={uri} adb={adbTarget} wake={powerOn} delay={delayMs}ms -> app={b.CurrentApp}");
                return null;
            }

            public string SendKey(string folder, string key, int holdMs, bool useAdb)
            {
                var b = _boxes.FirstOrDefault(x => x.Folder == folder);
                if (b == null) return "Box not found.";
                _log($"FakeBox: SendKey on {b.DisplayName} key={key} holdMs={holdMs} adb={useAdb}");
                return null;
            }

            public string ProbeAdb(string folder)
            {
                var b = _boxes.FirstOrDefault(x => x.Folder == folder);
                if (b == null) return "Box not found.";
                b.AdbState = "ready";
                _log("FakeBox: ADB ready on " + b.DisplayName);
                return null;
            }

            public string RequestInstalledApps(string folder)
            {
                var b = _boxes.FirstOrDefault(x => x.Folder == folder);
                if (b == null) return "Box not found.";
                _log("FakeBox: scanned " + b.InstalledApps.Count + " installed apps on " + b.DisplayName);
                return null;
            }
        }

        private sealed class FakeCrestronHttp : IHttpClient
        {
            public Task<HttpReply> SendAsync(string method, string url, IDictionary<string, string> headers, string jsonBody)
            {
                if (url.EndsWith("/login"))
                    return Task.FromResult(new HttpReply { Status = 200, Body = "{\"authkey\":\"mock-session-key\"}" });
                if (url.EndsWith("/mediarooms"))
                {
                    return Task.FromResult(new HttpReply
                    {
                        Status = 200,
                        Body = "{\"mediaRooms\":[{\"id\":52371,\"name\":\"Living Room\",\"currentPowerState\":\"on\",\"currentSourceId\":52422,\"availableSources\":[{\"id\":52422,\"sourceName\":\"Shield TV\"},{\"id\":52378,\"sourceName\":\"Smart TV\"}]},{\"id\":52009,\"name\":\"Kitchen\",\"currentPowerState\":\"off\",\"currentSourceId\":0,\"availableSources\":[{\"id\":52418,\"sourceName\":\"Cable Box\"}]}]}"
                    });
                }
                if (url.Contains("/selectsource/"))
                    return Task.FromResult(new HttpReply { Status = 200, Body = "{}" });
                return Task.FromResult(new HttpReply { Status = 404, Body = "{}" });
            }
        }

        public static void Main(string[] args)
        {
            int port = 8097;
            string devPassword = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Length) int.TryParse(args[++i], out port);
                if (args[i] == "--dev-password" && i + 1 < args.Length) devPassword = args[++i];
            }

            string tempRoot = Path.Combine(Path.GetTempPath(), "AndroidTvHubDevHost_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            string webPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Web", "index.html"));
            if (!File.Exists(webPath))
                webPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "src", "Web", "index.html"));

            var logBuf = new LogBuffer();
            Action<string> log = msg => { logBuf.Add(msg); Console.WriteLine(msg); };

            var store = new ConfigStore(tempRoot, log);
            var shared = new SharedStore(tempRoot);
            shared.SaveConnection("192.168.1.10", "mock-web-api-token");

            var auth = new AuthService(tempRoot);
            if (!string.IsNullOrEmpty(devPassword))
            {
                auth.Setup("127.0.0.1", devPassword, auth.SetupCode);
                log("DevHost password pre-set.");
            }
            else
            {
                log("One-time setup code: " + auth.SetupCode);
            }

            // Seed sample activities & keymap
            ActivityDef dummy;
            store.SaveActivity(new ActivityDef
            {
                Id = "netflix", Name = "Watch Netflix", BoxIp = "192.168.1.50", Icon = "icPlayingVideoRegular",
                LaunchMode = "auto", Uri = "netflix://", AdbTarget = "com.netflix.ninja/.MainActivity",
                PowerOnBox = true, LaunchDelayMs = 1500, SwitchSource = true,
                MediaRoomId = "52371", MediaRoomName = "Living Room", SourceId = "52422", SourceName = "Shield TV",
                ShowInBoxTile = true, PinAsTile = true
            }, out dummy);
            store.SaveActivity(new ActivityDef
            {
                Id = "youtube", Name = "YouTube", BoxIp = "192.168.1.50", Icon = "icPlayCircled",
                LaunchMode = "auto", Uri = "https://www.youtube.com", AdbTarget = "com.google.android.youtube.tv",
                PowerOnBox = true, LaunchDelayMs = 1000, ShowInBoxTile = true, PinAsTile = false
            }, out dummy);
            store.SaveActivity(new ActivityDef
            {
                Id = "plex", Name = "Plex", BoxIp = "192.168.1.50", Icon = "icPlay",
                LaunchMode = "auto", Uri = "plex://", AdbTarget = "com.plexapp.android",
                PowerOnBox = true, LaunchDelayMs = 1000, ShowInBoxTile = true, PinAsTile = true
            }, out dummy);
            store.SaveActivity(new ActivityDef
            {
                Id = "telus-tv", Name = "TELUS TV+", BoxIp = "192.168.1.51", Icon = "icTvOn",
                LaunchMode = "adb", AdbTarget = "com.telus.mediaroom.tvx/.MainActivity",
                PowerOnBox = true, LaunchDelayMs = 1500, ShowInBoxTile = true, PinAsTile = false
            }, out dummy);
            store.SaveKeyMap("192.168.1.50", new Dictionary<string, ButtonRemapDto>
            {
                ["MENU"] = new ButtonRemapDto { Action = "key", Key = "Settings" },
                ["FAVORITE"] = new ButtonRemapDto { Action = "app", ActivityId = "netflix" }
            });

            var bridge = new FakeBoxBridge(log);
            var mediaApi = new CrestronMediaApi(new FakeCrestronHttp(),
                () => { string h, t; shared.GetConnection(out h, out t); return h; },
                () => { string h, t; shared.GetConnection(out h, out t); return t; });
            var runner = new ActivityRunner(store, bridge, mediaApi, log);
            var router = new ApiRouter(store, bridge, runner, mediaApi, shared, auth,
                () => File.Exists(webPath) ? File.ReadAllText(webPath, Encoding.UTF8) : "<h1>index.html not found</h1>",
                logBuf) { Version = "0.1.0-dev" };

            var listener = new HttpListener();
            string prefix = "http://127.0.0.1:" + port + "/";
            listener.Prefixes.Add(prefix);
            listener.Start();
            Console.WriteLine("Android TV Hub DevHost listening on " + prefix);

            while (true)
            {
                var ctx = listener.GetContext();
                Task.Run(() =>
                {
                    try
                    {
                        var req = new ApiRequest
                        {
                            Method = ctx.Request.HttpMethod,
                            Path = ctx.Request.Url.AbsolutePath.TrimStart('/'),
                            ClientIp = ctx.Request.RemoteEndPoint?.Address?.ToString() ?? "127.0.0.1",
                            ContentType = ctx.Request.ContentType ?? ""
                        };
                        foreach (string k in ctx.Request.Headers.AllKeys)
                            if (k != null) req.Headers[k] = ctx.Request.Headers[k];
                        if (ctx.Request.HasEntityBody)
                            using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8)) req.Body = sr.ReadToEnd();

                        var res = router.Handle(req);
                        byte[] bytes = Encoding.UTF8.GetBytes(res.Body ?? "");
                        ctx.Response.StatusCode = res.Status;
                        ctx.Response.ContentType = res.ContentType;
                        ctx.Response.Headers["Cache-Control"] = "no-store";
                        ctx.Response.ContentLength64 = bytes.Length;
                        ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                        ctx.Response.OutputStream.Close();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("Error: " + ex.Message);
                        try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
                    }
                });
            }
        }
    }
}
