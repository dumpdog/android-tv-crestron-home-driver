using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace AndroidTvHub.Core.Web
{
    public sealed class ApiRequest
    {
        public string Method = "GET";
        public string Path = "";
        public string Query = "";
        public string Body = "";
        public string ClientIp = "";
        public string ContentType = "";
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class ApiResponse
    {
        public int Status = 200;
        public string ContentType = "application/json; charset=utf-8";
        public string Body = "{}";
    }

    public sealed class ApiRouter
    {
        private readonly ConfigStore _store;
        private readonly IBoxBridge _bridge;
        private readonly ActivityRunner _runner;
        private readonly CrestronMediaApi _mediaApi;
        private readonly SharedStore _shared;
        private readonly AuthService _auth;
        private readonly Func<string> _pageLoader;
        private readonly LogBuffer _log;

        public string Version { get; set; } = "0.1.0";

        public ApiRouter(
            ConfigStore store,
            IBoxBridge bridge,
            ActivityRunner runner,
            CrestronMediaApi mediaApi,
            SharedStore shared,
            AuthService auth,
            Func<string> pageLoader,
            LogBuffer log)
        {
            _store = store;
            _bridge = bridge;
            _runner = runner;
            _mediaApi = mediaApi;
            _shared = shared;
            _auth = auth;
            _pageLoader = pageLoader;
            _log = log;
        }

        public ApiResponse Handle(ApiRequest req)
        {
            string method = (req.Method ?? "GET").ToUpperInvariant();
            string path = (req.Path ?? "").Trim('/');

            if ((method == "GET" || method == "HEAD") && (path == "" || path == "index.html"))
            {
                return new ApiResponse { Status = 200, ContentType = "text/html; charset=utf-8", Body = method == "HEAD" ? "" : _pageLoader() };
            }

            if (path == "api/auth/status" && method == "GET")
            {
                string tok = SessionToken(req);
                bool authed = _auth.ValidateSession(tok);
                return Json(200, new JObject
                {
                    ["setupNeeded"] = _auth.SetupNeeded,
                    ["authenticated"] = authed,
                    ["version"] = Version
                });
            }

            if (path == "api/auth/setup" && method == "POST")
            {
                var body = ParseJson(req.Body);
                if (body == null) return Error(400, "Invalid JSON.");
                var r = _auth.Setup(req.ClientIp, JsonText.Of(body["password"]), JsonText.Of(body["code"]));
                if (!r.Ok) return Error(r.Status, r.Error);
                return Json(200, new JObject { ["ok"] = true, ["token"] = r.Token });
            }

            if (path == "api/auth/login" && method == "POST")
            {
                var body = ParseJson(req.Body);
                if (body == null) return Error(400, "Invalid JSON.");
                var r = _auth.Login(req.ClientIp, JsonText.Of(body["password"]));
                if (!r.Ok) return Error(r.Status, r.Error);
                return Json(200, new JObject { ["ok"] = true, ["token"] = r.Token });
            }

            if (path == "api/auth/logout" && method == "POST")
            {
                _auth.Logout(SessionToken(req));
                return Json(200, new JObject { ["ok"] = true });
            }

            // Everything below requires an authenticated session.
            string session = SessionToken(req);
            if (!_auth.ValidateSession(session))
            {
                return Error(401, "Sign in required.");
            }

            if (path == "api/auth/password" && method == "POST")
            {
                var body = ParseJson(req.Body);
                if (body == null) return Error(400, "Invalid JSON.");
                string err, newToken;
                if (!_auth.ChangePassword(session, JsonText.Of(body["current"]), JsonText.Of(body["next"]), out err, out newToken))
                    return Error(400, err);
                return Json(200, new JObject { ["ok"] = true, ["token"] = newToken });
            }

            // ---- Status & overview
            if (path == "api/status" && method == "GET")
            {
                var boxes = _bridge.DiscoverBoxes();
                var activities = _store.GetActivities();
                var keymaps = _store.GetAllKeyMaps();
                int remapCount = keymaps.Values.Sum(m => m.Count);
                string chHost, chToken;
                _shared.GetConnection(out chHost, out chToken);

                return Json(200, new JObject
                {
                    ["version"] = Version,
                    ["boxCount"] = boxes.Count,
                    ["pairedCount"] = boxes.Count(b => b.Paired),
                    ["onlineCount"] = boxes.Count(b => b.Online),
                    ["activityCount"] = activities.Count,
                    ["pinnedCount"] = activities.Count(a => a.PinAsTile),
                    ["remapCount"] = remapCount,
                    ["crestronConnected"] = !string.IsNullOrWhiteSpace(chHost) && !string.IsNullOrWhiteSpace(chToken),
                    ["crestronHost"] = chHost ?? "",
                    ["recentLaunches"] = SerializeHistory(_runner.RecentHistory())
                });
            }

            // ---- Boxes & pairing
            if (path == "api/boxes" && method == "GET")
            {
                var boxes = _bridge.DiscoverBoxes();
                var acts = _store.GetActivities();
                var arr = new JArray();
                foreach (var b in boxes)
                {
                    var boxActs = acts.Where(a => string.IsNullOrEmpty(a.BoxIp) || string.Equals(a.BoxIp, b.Ip, StringComparison.OrdinalIgnoreCase));
                    arr.Add(new JObject
                    {
                        ["folder"] = b.Folder,
                        ["id"] = b.Id,
                        ["ip"] = b.Ip,
                        ["displayName"] = b.DisplayName,
                        ["kind"] = b.Kind,
                        ["kindLabel"] = b.KindLabel,
                        ["paired"] = b.Paired,
                        ["state"] = b.State,
                        ["stateLabel"] = b.StateLabel,
                        ["attempt"] = b.Attempt,
                        ["online"] = b.Online,
                        ["power"] = b.Power,
                        ["currentApp"] = b.CurrentApp,
                        ["currentAppName"] = AppCatalog.ResolveAppName(b.CurrentApp, boxActs),
                        ["trackAppEnabled"] = b.TrackAppEnabled,
                        ["adbEnabled"] = b.AdbEnabled,
                        ["adbState"] = b.AdbState,
                        ["lastError"] = b.LastError ?? "",
                        ["installedApps"] = new JArray(b.InstalledApps),
                        ["lastLaunch"] = _runner.LastLaunchForBox(b.Ip)
                    });
                }
                return Json(200, new JObject { ["boxes"] = arr });
            }

            if (path == "api/boxes/pair/start" && method == "POST")
            {
                var body = ParseJson(req.Body);
                string err = _bridge.StartPairing(JsonText.Of(body?["folder"]));
                return err == null ? Ok("Pairing code requested. Look at the TV screen.") : Error(400, err);
            }

            if (path == "api/boxes/pair/submit" && method == "POST")
            {
                var body = ParseJson(req.Body);
                string err = _bridge.SubmitPairingCode(JsonText.Of(body?["folder"]), JsonText.Of(body?["code"]));
                return err == null ? Ok("Code sent to box.") : Error(400, err);
            }

            if (path == "api/boxes/pair/cancel" && method == "POST")
            {
                var body = ParseJson(req.Body);
                string err = _bridge.CancelPairing(JsonText.Of(body?["folder"]));
                return err == null ? Ok("Pairing cancelled.") : Error(400, err);
            }

            if (path == "api/boxes/adb/probe" && method == "POST")
            {
                var body = ParseJson(req.Body);
                string err = _bridge.ProbeAdb(JsonText.Of(body?["folder"]));
                return err == null ? Ok("ADB check triggered. Approve on TV if prompted.") : Error(400, err);
            }

            if (path == "api/boxes/adb/apps" && method == "POST")
            {
                var body = ParseJson(req.Body);
                string err = _bridge.RequestInstalledApps(JsonText.Of(body?["folder"]));
                return err == null ? Ok("Scanning installed apps over ADB...") : Error(400, err);
            }

            if (path == "api/boxes/key" && method == "POST")
            {
                var body = ParseJson(req.Body);
                if (body == null) return Error(400, "Invalid JSON.");
                string err = _bridge.SendKey(
                    JsonText.Of(body["folder"]),
                    JsonText.Of(body["key"]),
                    JsonText.Int(body["holdMs"], 0),
                    JsonText.Bool(body["useAdb"], false));
                return err == null ? Ok("Key sent.") : Error(400, err);
            }

            // ---- Catalog
            if (path == "api/catalog" && method == "GET")
            {
                return Json(200, new JObject
                {
                    ["presets"] = new JArray(AppCatalog.Presets.Select(p => new JObject
                    {
                        ["id"] = p.Id,
                        ["name"] = p.Name,
                        ["uri"] = p.Uri,
                        ["adbPackage"] = p.AdbPackage,
                        ["icon"] = p.Icon,
                        ["category"] = p.Category
                    })),
                    ["icons"] = new JArray(AppCatalog.Icons.Select(i => new JObject
                    {
                        ["id"] = i.Id,
                        ["label"] = i.Label
                    })),
                    ["buttons"] = new JArray(AppCatalog.RemappableButtons.Select(b => new JObject
                    {
                        ["token"] = b.Token,
                        ["label"] = b.Label,
                        ["defaultAndroid"] = b.DefaultAndroid,
                        ["defaultCable"] = b.DefaultCable,
                        ["group"] = b.Group
                    })),
                    ["androidKeys"] = new JArray(AppCatalog.AndroidKeys.Select(k => new JObject
                    {
                        ["name"] = k.Name,
                        ["code"] = k.Code,
                        ["label"] = k.Label
                    }))
                });
            }

            // ---- Activities
            if (path == "api/activities" && method == "GET")
            {
                var boxes = _bridge.DiscoverBoxes();
                return Json(200, new JObject
                {
                    ["activities"] = new JArray(_store.GetActivities().Select(a => SerializeActivity(a, boxes)))
                });
            }

            if (path == "api/activities" && method == "POST")
            {
                var body = ParseJson(req.Body);
                if (body == null) return Error(400, "Invalid JSON.");
                var dto = ParseActivity(body);
                ActivityDef saved;
                string err = _store.SaveActivity(dto, out saved);
                if (err != null) return Error(400, err);
                return Json(200, new JObject { ["ok"] = true, ["activity"] = SerializeActivity(saved, _bridge.DiscoverBoxes()) });
            }

            if (path.StartsWith("api/activities/", StringComparison.OrdinalIgnoreCase))
            {
                string rest = path.Substring("api/activities/".Length);
                if (rest.EndsWith("/launch", StringComparison.OrdinalIgnoreCase) && method == "POST")
                {
                    string id = rest.Substring(0, rest.Length - "/launch".Length).Trim('/');
                    var body = ParseJson(req.Body);
                    string overrideIp = JsonText.Of(body?["boxIp"]);
                    string err = _runner.LaunchAsync(id, overrideIp).GetAwaiter().GetResult();
                    return err == null ? Ok("Launch command sent.") : Error(400, err);
                }
                if (method == "DELETE" && !rest.Contains("/"))
                {
                    string err = _store.DeleteActivity(rest);
                    return err == null ? Ok("Activity deleted.") : Error(404, err);
                }
            }

            // ---- Button remaps
            if (path == "api/keymaps" && method == "GET")
            {
                var all = _store.GetAllKeyMaps();
                var root = new JObject();
                foreach (var scope in all)
                {
                    var obj = new JObject();
                    foreach (var kv in scope.Value)
                    {
                        var d = kv.Value;
                        obj[kv.Key] = new JObject
                        {
                            ["action"] = d.Action,
                            ["key"] = d.Key,
                            ["holdMs"] = d.HoldMs,
                            ["adbKeyCode"] = d.AdbKeyCode,
                            ["activityId"] = d.ActivityId,
                            ["launchMode"] = d.LaunchMode,
                            ["uri"] = d.Uri,
                            ["adbTarget"] = d.AdbTarget,
                            ["powerOn"] = d.PowerOn,
                            ["delayMs"] = d.DelayMs
                        };
                    }
                    root[scope.Key] = obj;
                }
                return Json(200, new JObject { ["keymaps"] = root });
            }

            if (path == "api/keymaps" && method == "POST")
            {
                var body = ParseJson(req.Body);
                if (body == null) return Error(400, "Invalid JSON.");
                string scope = JsonText.Of(body["scope"]) ?? "default";
                var overridesObj = body["overrides"] as JObject;
                var map = new Dictionary<string, ButtonRemapDto>(StringComparer.OrdinalIgnoreCase);
                if (overridesObj != null)
                {
                    foreach (var p in overridesObj.Properties())
                    {
                        var v = p.Value as JObject;
                        if (v == null) continue;
                        map[p.Name] = new ButtonRemapDto
                        {
                            Action = JsonText.Of(v["action"]) ?? "default",
                            Key = JsonText.Of(v["key"]) ?? "",
                            HoldMs = JsonText.Int(v["holdMs"], 1500),
                            AdbKeyCode = JsonText.Int(v["adbKeyCode"], 0),
                            ActivityId = JsonText.Of(v["activityId"]) ?? "",
                            LaunchMode = JsonText.Of(v["launchMode"]) ?? "auto",
                            Uri = JsonText.Of(v["uri"]) ?? "",
                            AdbTarget = JsonText.Of(v["adbTarget"]) ?? "",
                            PowerOn = JsonText.Bool(v["powerOn"], false),
                            DelayMs = JsonText.Int(v["delayMs"], 0)
                        };
                    }
                }
                string err = _store.SaveKeyMap(scope, map);
                return err == null ? Ok("Button remaps saved and synced to remote drivers.") : Error(400, err);
            }

            // ---- Crestron Home REST API connection + media rooms
            if (path == "api/connection" && method == "GET")
            {
                string host, token;
                _shared.GetConnection(out host, out token);
                return Json(200, new JObject
                {
                    ["host"] = host ?? "",
                    ["hasToken"] = !string.IsNullOrWhiteSpace(token)
                });
            }

            if (path == "api/connection" && method == "POST")
            {
                var body = ParseJson(req.Body);
                if (body == null) return Error(400, "Invalid JSON.");
                string host = JsonText.Of(body["host"]) ?? "";
                string token = body["token"] != null && body["token"].Type != JTokenType.Null
                    ? JsonText.Of(body["token"])
                    : null;
                if (token != null && token.Length == 0 && !JsonText.Bool(body["clearToken"], false)) token = null;
                string err = _shared.SaveConnection(host, token);
                return err == null ? Ok("Connection saved.") : Error(500, err);
            }

            if (path == "api/connection/test" && method == "POST")
            {
                string err = _mediaApi.TestLoginAsync().GetAwaiter().GetResult();
                return err == null ? Ok("Connected to Crestron Home REST API.") : Error(400, err);
            }

            if (path == "api/mediarooms" && method == "GET")
            {
                var res = _mediaApi.ListMediaRoomsAsync().GetAwaiter().GetResult();
                if (res.Error != null) return Error(400, res.Error);
                return Json(200, new JObject
                {
                    ["mediaRooms"] = new JArray(res.Rooms.Select(r => new JObject
                    {
                        ["id"] = r.Id,
                        ["name"] = r.Name,
                        ["power"] = r.CurrentPowerState,
                        ["currentSourceId"] = r.CurrentSourceId,
                        ["sources"] = new JArray(r.Sources.Select(s => new JObject
                        {
                            ["id"] = s.Id,
                            ["name"] = s.Name
                        }))
                    }))
                });
            }

            // ---- Log
            if (path == "api/log" && method == "GET")
            {
                return Json(200, new JObject { ["lines"] = new JArray(_log.Snapshot()) });
            }

            return Error(404, "Not found.");
        }

        private static string SessionToken(ApiRequest req)
        {
            string tok;
            if (req.Headers.TryGetValue("X-Crestron-Session", out tok) && !string.IsNullOrEmpty(tok)) return tok.Trim();
            if (req.Headers.TryGetValue("Authorization", out tok) && !string.IsNullOrEmpty(tok) &&
                tok.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return tok.Substring(7).Trim();
            }
            return "";
        }

        private static JObject ParseJson(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return new JObject();
            try { return JObject.Parse(body); } catch { return null; }
        }

        private static ActivityDef ParseActivity(JObject b)
        {
            return new ActivityDef
            {
                Id = JsonText.Of(b["id"]) ?? "",
                Name = JsonText.Of(b["name"]) ?? "",
                BoxIp = JsonText.Of(b["boxIp"]) ?? "",
                Icon = JsonText.Of(b["icon"]) ?? "icPlayingVideoRegular",
                LaunchMode = JsonText.Of(b["launchMode"]) ?? "auto",
                Uri = JsonText.Of(b["uri"]) ?? "",
                AdbTarget = JsonText.Of(b["adbTarget"]) ?? "",
                PowerOnBox = JsonText.Bool(b["powerOnBox"], true),
                LaunchDelayMs = JsonText.Int(b["launchDelayMs"], 1500),
                SwitchSource = JsonText.Bool(b["switchSource"], false),
                MediaRoomId = JsonText.Of(b["mediaRoomId"]) ?? "",
                MediaRoomName = JsonText.Of(b["mediaRoomName"]) ?? "",
                SourceId = JsonText.Of(b["sourceId"]) ?? "",
                SourceName = JsonText.Of(b["sourceName"]) ?? "",
                ShowInBoxTile = JsonText.Bool(b["showInBoxTile"], true),
                PinAsTile = JsonText.Bool(b["pinAsTile"], false),
                SortOrder = JsonText.Int(b["sortOrder"], 0)
            };
        }

        private JObject SerializeActivity(ActivityDef a, List<BoxInfo> boxes)
        {
            bool active = false;
            if (boxes != null)
            {
                BoxInfo target = !string.IsNullOrEmpty(a.BoxIp)
                    ? boxes.FirstOrDefault(b => string.Equals(b.Ip, a.BoxIp, StringComparison.OrdinalIgnoreCase))
                    : boxes.FirstOrDefault();
                if (target != null && target.Online && !string.IsNullOrEmpty(target.CurrentApp))
                    active = AppCatalog.ActivityMatchesPackage(a, target.CurrentApp);
            }

            return new JObject
            {
                ["id"] = a.Id,
                ["name"] = a.Name,
                ["boxIp"] = a.BoxIp,
                ["icon"] = a.Icon,
                ["launchMode"] = a.LaunchMode,
                ["uri"] = a.Uri,
                ["adbTarget"] = a.AdbTarget,
                ["powerOnBox"] = a.PowerOnBox,
                ["launchDelayMs"] = a.LaunchDelayMs,
                ["switchSource"] = a.SwitchSource,
                ["mediaRoomId"] = a.MediaRoomId,
                ["mediaRoomName"] = a.MediaRoomName,
                ["sourceId"] = a.SourceId,
                ["sourceName"] = a.SourceName,
                ["showInBoxTile"] = a.ShowInBoxTile,
                ["pinAsTile"] = a.PinAsTile,
                ["sortOrder"] = a.SortOrder,
                ["lastLaunch"] = _runner.LastLaunchForActivity(a.Id),
                ["active"] = active
            };
        }

        private static JArray SerializeHistory(List<LaunchRecord> history)
        {
            var arr = new JArray();
            foreach (var h in history)
            {
                arr.Add(new JObject
                {
                    ["time"] = h.Utc.ToLocalTime().ToString("h:mm:ss tt"),
                    ["activityId"] = h.ActivityId,
                    ["activityName"] = h.ActivityName,
                    ["boxIp"] = h.BoxIp,
                    ["ok"] = h.Ok,
                    ["message"] = h.Message
                });
            }
            return arr;
        }

        private static ApiResponse Json(int status, JObject obj)
        {
            return new ApiResponse { Status = status, ContentType = "application/json; charset=utf-8", Body = obj.ToString(Newtonsoft.Json.Formatting.None) };
        }

        private static ApiResponse Ok(string message)
        {
            return Json(200, new JObject { ["ok"] = true, ["message"] = message ?? "" });
        }

        private static ApiResponse Error(int status, string message)
        {
            return Json(status, new JObject { ["ok"] = false, ["error"] = message ?? "Error" });
        }
    }
}
