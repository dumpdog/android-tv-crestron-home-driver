using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AndroidTvHub.Core.Web;
using AndroidTvRemote.Pairing;
using Newtonsoft.Json.Linq;

namespace AndroidTvHub.Core
{
    /// <summary>
    /// Persistent configuration store under /user/Data/ThirdParty/AndroidTvRemote/:
    ///   activities.json   - configured app/activity launchers
    ///   keymaps.json      - per-box and default remote button remaps
    ///   hub-options.json  - web setup flag and tile visibility toggles
    /// Also syncs keymaps.json to keymaps/default.txt and keymaps/box_&lt;ip&gt;.txt for the V1 remote drivers.
    /// </summary>
    public sealed class ConfigStore
    {
        private readonly string _baseDir;
        private readonly object _lock = new object();
        private readonly Action<string> _log;

        private List<ActivityDef> _activities = new List<ActivityDef>();
        private Dictionary<string, Dictionary<string, ButtonRemapDto>> _keyMaps =
            new Dictionary<string, Dictionary<string, ButtonRemapDto>>(StringComparer.OrdinalIgnoreCase);
        private HubOptions _options = new HubOptions();

        public event Action ActivitiesChanged;
        public event Action KeyMapsChanged;

        public ConfigStore(string baseDirectory, Action<string> log = null)
        {
            _baseDir = baseDirectory;
            _log = log ?? (_ => { });
            LoadAll();
        }

        private string FilePath(string name) { return string.IsNullOrEmpty(_baseDir) ? null : Path.Combine(_baseDir, name); }

        private void LoadAll()
        {
            LoadActivities();
            LoadKeyMaps();
            LoadOptions();
        }

        // ---- Activities ------------------------------------------------------------------

        public List<ActivityDef> GetActivities()
        {
            lock (_lock)
            {
                return _activities
                    .OrderBy(a => a.SortOrder)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(a => a.Clone())
                    .ToList();
            }
        }

        public ActivityDef GetActivity(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (_lock)
            {
                var found = _activities.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                return found?.Clone();
            }
        }

        public string SaveActivity(ActivityDef input, out ActivityDef saved)
        {
            saved = null;
            if (input == null) return "Activity data is required.";
            string name = (input.Name ?? "").Trim();
            if (name.Length == 0) return "Activity name is required.";
            if (name.Length > 40) name = name.Substring(0, 40).Trim();

            string uri = (input.Uri ?? "").Trim();
            string adbTarget = (input.AdbTarget ?? "").Trim();
            string mode = NormalizeMode(input.LaunchMode);
            if (uri.Length == 0 && adbTarget.Length == 0)
                return "Enter an App Link URI, an ADB package/activity, or both.";
            if (mode == "adb" && adbTarget.Length == 0 && uri.Length == 0)
                return "ADB launch mode requires a package/activity or URI.";

            int delay = Math.Max(0, Math.Min(10000, input.LaunchDelayMs));

            lock (_lock)
            {
                string id = CleanSlug(input.Id);
                bool isNew = false;
                if (id.Length == 0)
                {
                    id = MakeUniqueId(name);
                    isNew = true;
                }

                var clean = new ActivityDef
                {
                    Id = id,
                    Name = name,
                    BoxIp = (input.BoxIp ?? "").Trim(),
                    Icon = AppCatalog.SafeIcon(input.Icon),
                    LaunchMode = mode,
                    Uri = uri,
                    AdbTarget = adbTarget,
                    PowerOnBox = input.PowerOnBox,
                    LaunchDelayMs = delay,
                    SwitchSource = input.SwitchSource,
                    MediaRoomId = (input.MediaRoomId ?? "").Trim(),
                    MediaRoomName = (input.MediaRoomName ?? "").Trim(),
                    SourceId = (input.SourceId ?? "").Trim(),
                    SourceName = (input.SourceName ?? "").Trim(),
                    ShowInBoxTile = input.ShowInBoxTile,
                    PinAsTile = input.PinAsTile,
                    SortOrder = isNew ? (_activities.Count > 0 ? _activities.Max(x => x.SortOrder) + 1 : 0) : input.SortOrder
                };

                int idx = _activities.FindIndex(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) _activities[idx] = clean;
                else _activities.Add(clean);

                string err = PersistActivitiesLocked();
                if (err != null) return err;
                saved = clean.Clone();
            }

            // Re-sync keymaps in case any button remap references this activityId.
            SyncAllKeyMapFiles();
            RaiseActivitiesChanged();
            return null;
        }

        public string DeleteActivity(string id)
        {
            if (string.IsNullOrEmpty(id)) return "Activity ID is required.";
            bool removed;
            lock (_lock)
            {
                int idx = _activities.FindIndex(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (idx < 0) return "Activity not found.";
                _activities.RemoveAt(idx);
                removed = true;
                string err = PersistActivitiesLocked();
                if (err != null) return err;
            }
            if (removed) RaiseActivitiesChanged();
            return null;
        }

        private string MakeUniqueId(string name)
        {
            string baseSlug = CleanSlug(name);
            if (baseSlug.Length == 0) baseSlug = "activity";
            string candidate = baseSlug;
            int n = 2;
            while (_activities.Any(a => string.Equals(a.Id, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                candidate = baseSlug + n.ToString();
                n++;
            }
            return candidate;
        }

        public static string CleanSlug(string raw)
        {
            var sb = new StringBuilder();
            foreach (char c in (raw ?? "").Trim().ToLowerInvariant())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
                else if ((c == '-' || c == '_' || c == ' ') && sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
            }
            string s = sb.ToString().Trim('-');
            return s.Length > 28 ? s.Substring(0, 28).TrimEnd('-') : s;
        }

        private static string NormalizeMode(string mode)
        {
            switch ((mode ?? "").Trim().ToLowerInvariant())
            {
                case "applink": return "applink";
                case "adb": return "adb";
                default: return "auto";
            }
        }

        private void LoadActivities()
        {
            string text = SharedStore.ReadText(FilePath("activities.json"));
            if (string.IsNullOrWhiteSpace(text)) return;
            try
            {
                var root = JObject.Parse(text);
                var arr = root["activities"] as JArray;
                if (arr == null) return;
                var list = new List<ActivityDef>();
                foreach (var item in arr.OfType<JObject>())
                {
                    string id = CleanSlug(JsonText.Of(item["id"]));
                    string name = (JsonText.Of(item["name"]) ?? "").Trim();
                    if (id.Length == 0 || name.Length == 0) continue;
                    list.Add(new ActivityDef
                    {
                        Id = id,
                        Name = name,
                        BoxIp = (JsonText.Of(item["boxIp"]) ?? "").Trim(),
                        Icon = AppCatalog.SafeIcon(JsonText.Of(item["icon"])),
                        LaunchMode = NormalizeMode(JsonText.Of(item["launchMode"])),
                        Uri = (JsonText.Of(item["uri"]) ?? "").Trim(),
                        AdbTarget = (JsonText.Of(item["adbTarget"]) ?? "").Trim(),
                        PowerOnBox = JsonText.Bool(item["powerOnBox"], true),
                        LaunchDelayMs = Math.Max(0, Math.Min(10000, JsonText.Int(item["launchDelayMs"], 1500))),
                        SwitchSource = JsonText.Bool(item["switchSource"], false),
                        MediaRoomId = (JsonText.Of(item["mediaRoomId"]) ?? "").Trim(),
                        MediaRoomName = (JsonText.Of(item["mediaRoomName"]) ?? "").Trim(),
                        SourceId = (JsonText.Of(item["sourceId"]) ?? "").Trim(),
                        SourceName = (JsonText.Of(item["sourceName"]) ?? "").Trim(),
                        ShowInBoxTile = JsonText.Bool(item["showInBoxTile"], true),
                        PinAsTile = JsonText.Bool(item["pinAsTile"], false),
                        SortOrder = JsonText.Int(item["sortOrder"], list.Count)
                    });
                }
                lock (_lock) _activities = list;
            }
            catch (Exception ex) { _log("Could not load activities.json: " + ex.Message); }
        }

        private string PersistActivitiesLocked()
        {
            string file = FilePath("activities.json");
            if (file == null) return null;
            var arr = new JArray();
            foreach (var a in _activities)
            {
                arr.Add(new JObject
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
                    ["sortOrder"] = a.SortOrder
                });
            }
            return SharedStore.WriteAtomic(file, new JObject { ["activities"] = arr }.ToString());
        }

        // ---- Button Remaps (keymaps.json + keymaps/*.txt) --------------------------------

        public Dictionary<string, Dictionary<string, ButtonRemapDto>> GetAllKeyMaps()
        {
            lock (_lock)
            {
                var copy = new Dictionary<string, Dictionary<string, ButtonRemapDto>>(StringComparer.OrdinalIgnoreCase);
                foreach (var scope in _keyMaps)
                {
                    var inner = new Dictionary<string, ButtonRemapDto>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in scope.Value) inner[kv.Key] = kv.Value.Clone();
                    copy[scope.Key] = inner;
                }
                return copy;
            }
        }

        public string SaveKeyMap(string scope, IDictionary<string, ButtonRemapDto> overrides)
        {
            scope = NormalizeScope(scope);
            var clean = new Dictionary<string, ButtonRemapDto>(StringComparer.OrdinalIgnoreCase);
            if (overrides != null)
            {
                foreach (var kv in overrides)
                {
                    string token = KeyMapOverrides.NormalizeToken(kv.Key);
                    if (token.Length == 0 || kv.Value == null) continue;
                    string action = (kv.Value.Action ?? "default").Trim().ToLowerInvariant();
                    if (action == "default" || action.Length == 0) continue;

                    var dto = new ButtonRemapDto
                    {
                        Action = action,
                        Key = (kv.Value.Key ?? "").Trim(),
                        HoldMs = Math.Max(200, Math.Min(5000, kv.Value.HoldMs <= 0 ? 1500 : kv.Value.HoldMs)),
                        AdbKeyCode = kv.Value.AdbKeyCode,
                        ActivityId = (kv.Value.ActivityId ?? "").Trim(),
                        LaunchMode = NormalizeMode(kv.Value.LaunchMode),
                        Uri = (kv.Value.Uri ?? "").Trim(),
                        AdbTarget = (kv.Value.AdbTarget ?? "").Trim(),
                        PowerOn = kv.Value.PowerOn,
                        DelayMs = Math.Max(0, Math.Min(10000, kv.Value.DelayMs))
                    };

                    if (action == "key" && dto.Key.Length == 0) continue;
                    if (action == "hold" && dto.Key.Length == 0) continue;
                    if (action == "adb_key" && (dto.AdbKeyCode <= 0 || dto.AdbKeyCode > 1000)) continue;
                    if (action == "app" && dto.ActivityId.Length == 0 && dto.Uri.Length == 0 && dto.AdbTarget.Length == 0) continue;
                    if (action != "key" && action != "hold" && action != "adb_key" && action != "app" && action != "none") continue;

                    clean[token] = dto;
                }
            }

            lock (_lock)
            {
                if (clean.Count == 0) _keyMaps.Remove(scope);
                else _keyMaps[scope] = clean;

                string err = PersistKeyMapsLocked();
                if (err != null) return err;
                WriteOverrideFileLocked(scope, clean);
            }

            try { KeyMapsChanged?.Invoke(); } catch { }
            return null;
        }

        private static string NormalizeScope(string scope)
        {
            string s = (scope ?? "").Trim();
            return s.Length == 0 || string.Equals(s, "default", StringComparison.OrdinalIgnoreCase) ? "default" : s;
        }

        private void LoadKeyMaps()
        {
            string text = SharedStore.ReadText(FilePath("keymaps.json"));
            if (string.IsNullOrWhiteSpace(text)) return;
            try
            {
                var root = JObject.Parse(text);
                var result = new Dictionary<string, Dictionary<string, ButtonRemapDto>>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in root.Properties())
                {
                    var obj = prop.Value as JObject;
                    if (obj == null) continue;
                    var inner = new Dictionary<string, ButtonRemapDto>(StringComparer.OrdinalIgnoreCase);
                    foreach (var btn in obj.Properties())
                    {
                        var b = btn.Value as JObject;
                        if (b == null) continue;
                        string token = KeyMapOverrides.NormalizeToken(btn.Name);
                        if (token.Length == 0) continue;
                        inner[token] = new ButtonRemapDto
                        {
                            Action = (JsonText.Of(b["action"]) ?? "default").ToLowerInvariant(),
                            Key = (JsonText.Of(b["key"]) ?? "").Trim(),
                            HoldMs = JsonText.Int(b["holdMs"], 1500),
                            AdbKeyCode = JsonText.Int(b["adbKeyCode"], 0),
                            ActivityId = (JsonText.Of(b["activityId"]) ?? "").Trim(),
                            LaunchMode = NormalizeMode(JsonText.Of(b["launchMode"])),
                            Uri = (JsonText.Of(b["uri"]) ?? "").Trim(),
                            AdbTarget = (JsonText.Of(b["adbTarget"]) ?? "").Trim(),
                            PowerOn = JsonText.Bool(b["powerOn"], false),
                            DelayMs = JsonText.Int(b["delayMs"], 0)
                        };
                    }
                    if (inner.Count > 0) result[NormalizeScope(prop.Name)] = inner;
                }
                lock (_lock) _keyMaps = result;
                SyncAllKeyMapFiles();
            }
            catch (Exception ex) { _log("Could not load keymaps.json: " + ex.Message); }
        }

        private string PersistKeyMapsLocked()
        {
            string file = FilePath("keymaps.json");
            if (file == null) return null;
            var root = new JObject();
            foreach (var scope in _keyMaps.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                var obj = new JObject();
                foreach (var btn in scope.Value.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var d = btn.Value;
                    obj[btn.Key] = new JObject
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
            return SharedStore.WriteAtomic(file, root.ToString());
        }

        private void SyncAllKeyMapFiles()
        {
            if (string.IsNullOrEmpty(_baseDir)) return;
            lock (_lock)
            {
                foreach (var scope in _keyMaps)
                {
                    WriteOverrideFileLocked(scope.Key, scope.Value);
                }
            }
        }

        private void WriteOverrideFileLocked(string scope, IDictionary<string, ButtonRemapDto> map)
        {
            if (string.IsNullOrEmpty(_baseDir)) return;
            try
            {
                string path = string.Equals(scope, "default", StringComparison.OrdinalIgnoreCase)
                    ? KeyMapOverrides.DefaultFilePath(_baseDir)
                    : KeyMapOverrides.BoxFilePath(_baseDir, scope);

                var resolved = new Dictionary<string, ButtonRemapEntry>(StringComparer.OrdinalIgnoreCase);
                if (map != null)
                {
                    foreach (var kv in map)
                    {
                        var d = kv.Value;
                        var entry = new ButtonRemapEntry
                        {
                            Action = d.Action,
                            Key = d.Key,
                            HoldMs = d.HoldMs,
                            AdbKeyCode = d.AdbKeyCode,
                            LaunchMode = d.LaunchMode,
                            Uri = d.Uri,
                            AdbTarget = d.AdbTarget,
                            PowerOn = d.PowerOn,
                            DelayMs = d.DelayMs
                        };
                        if (d.Action == "app" && !string.IsNullOrEmpty(d.ActivityId))
                        {
                            var act = _activities.FirstOrDefault(a => string.Equals(a.Id, d.ActivityId, StringComparison.OrdinalIgnoreCase));
                            if (act != null)
                            {
                                entry.LaunchMode = act.LaunchMode;
                                entry.Uri = act.Uri;
                                entry.AdbTarget = act.AdbTarget;
                                entry.PowerOn = act.PowerOnBox;
                                entry.DelayMs = act.LaunchDelayMs;
                            }
                        }
                        resolved[kv.Key] = entry;
                    }
                }
                KeyMapOverrides.WriteFile(path, resolved);
            }
            catch (Exception ex) { _log("Could not sync keymap file for " + scope + ": " + ex.Message); }
        }

        // ---- Hub & Tile Visibility Options -----------------------------------------------

        public HubOptions GetOptions()
        {
            lock (_lock)
            {
                var copy = new HubOptions
                {
                    WebSetup = _options.WebSetup,
                    SetupHome = _options.SetupHome,
                    SetupRoom = _options.SetupRoom
                };
                foreach (var kv in _options.Tiles) copy.Tiles[kv.Key] = kv.Value.Clone();
                return copy;
            }
        }

        public string UpdateOptions(Action<HubOptions> mutate)
        {
            lock (_lock)
            {
                mutate(_options);
                return PersistOptionsLocked();
            }
        }

        private void LoadOptions()
        {
            string text = SharedStore.ReadText(FilePath("hub-options.json"));
            if (string.IsNullOrWhiteSpace(text)) return;
            try
            {
                var root = JObject.Parse(text);
                var o = new HubOptions
                {
                    WebSetup = JsonText.Bool(root["webSetup"], true),
                    SetupHome = JsonText.Bool(root["setupHome"], false),
                    SetupRoom = JsonText.Bool(root["setupRoom"], true)
                };
                var tiles = root["tiles"] as JObject;
                if (tiles != null)
                {
                    foreach (var p in tiles.Properties())
                    {
                        var t = p.Value as JObject;
                        if (t == null) continue;
                        o.Tiles[p.Name] = new TileVisOptions
                        {
                            ShowHome = JsonText.Bool(t["home"], true),
                            ShowRoom = JsonText.Bool(t["room"], true),
                            CustomName = (JsonText.Of(t["name"]) ?? "").Trim()
                        };
                    }
                }
                lock (_lock) _options = o;
            }
            catch (Exception ex) { _log("Could not load hub-options.json: " + ex.Message); }
        }

        private string PersistOptionsLocked()
        {
            string file = FilePath("hub-options.json");
            if (file == null) return null;
            var tiles = new JObject();
            foreach (var kv in _options.Tiles)
            {
                tiles[kv.Key] = new JObject
                {
                    ["home"] = kv.Value.ShowHome,
                    ["room"] = kv.Value.ShowRoom,
                    ["name"] = kv.Value.CustomName ?? ""
                };
            }
            var root = new JObject
            {
                ["webSetup"] = _options.WebSetup,
                ["setupHome"] = _options.SetupHome,
                ["setupRoom"] = _options.SetupRoom,
                ["tiles"] = tiles
            };
            return SharedStore.WriteAtomic(file, root.ToString());
        }

        private void RaiseActivitiesChanged()
        {
            try { ActivitiesChanged?.Invoke(); } catch { }
        }
    }
}
