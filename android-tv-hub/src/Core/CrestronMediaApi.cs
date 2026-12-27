using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AndroidTvHub.Core
{
    public sealed class HttpReply
    {
        public int Status;
        public string Body = "";
        public string Error;
        public bool Ok { get { return Error == null && Status >= 200 && Status < 300; } }
    }

    public interface IHttpClient
    {
        Task<HttpReply> SendAsync(string method, string url, IDictionary<string, string> headers, string jsonBody);
    }

    /// <summary>
    /// Minimal Crestron Home REST API client for optional room source switching before launching an Android TV activity.
    /// Uses the same shared /user/Data/ThirdParty/CrestronTools/connection.json as Scheduler and Tile Studio.
    /// </summary>
    public sealed class CrestronMediaApi
    {
        private readonly IHttpClient _http;
        private readonly Func<string> _host;
        private readonly Func<string> _token;
        private readonly Func<DateTime> _now;
        private readonly object _lock = new object();
        private string _authKey = "";
        private DateTime _authKeyAt = DateTime.MinValue;
        private static readonly TimeSpan KeyLife = TimeSpan.FromMinutes(8);

        public CrestronMediaApi(IHttpClient http, Func<string> host, Func<string> token, Func<DateTime> now = null)
        {
            _http = http;
            _host = host;
            _token = token;
            _now = now ?? (() => DateTime.UtcNow);
        }

        public bool IsConfigured
        {
            get { return BaseUrl() != null && !string.IsNullOrWhiteSpace(_token()); }
        }

        private string BaseUrl()
        {
            string h = (_host() ?? "").Trim().Replace("https://", "").Replace("http://", "").TrimEnd('/');
            int slash = h.IndexOf('/');
            if (slash >= 0) h = h.Substring(0, slash);
            return h.Length == 0 ? null : "https://" + h + "/cws/api";
        }

        public Task<string> TestLoginAsync() { return LoginAsync(); }

        private async Task<string> LoginAsync()
        {
            string b = BaseUrl();
            if (b == null) return "Crestron Home address is not set (configure in Settings > Crestron Home Connection).";
            string tok = (_token() ?? "").Trim();
            if (tok.Length == 0) return "Crestron Home Web API token is not set.";

            var r = await _http.SendAsync("GET", b + "/login",
                new Dictionary<string, string> { ["Crestron-RestAPI-AuthToken"] = tok }, null).ConfigureAwait(false);
            if (r.Error != null) return "Could not reach Crestron Home (" + r.Error + ").";
            if (!r.Ok)
            {
                return r.Status == 401 || r.Status == 403
                    ? "Crestron Home refused the Web API token."
                    : "Crestron Home login failed (HTTP " + r.Status + ").";
            }

            string key = null;
            try { key = Find(JObject.Parse(r.Body), "authkey"); } catch { }
            if (string.IsNullOrEmpty(key)) return "Crestron Home login returned no session key.";

            lock (_lock) { _authKey = key; _authKeyAt = _now(); }
            return null;
        }

        private async Task<string> CallAsync(string method, string path, string body, Action<string> setError)
        {
            string b = BaseUrl();
            if (b == null) { setError("Crestron Home address is not set."); return null; }

            for (int attempt = 0; attempt < 2; attempt++)
            {
                string key; bool stale;
                lock (_lock) { key = _authKey; stale = key.Length == 0 || _now() - _authKeyAt > KeyLife; }
                if (stale)
                {
                    string err = await LoginAsync().ConfigureAwait(false);
                    if (err != null) { setError(err); return null; }
                    lock (_lock) key = _authKey;
                }

                var r = await _http.SendAsync(method, b + path,
                    new Dictionary<string, string> { ["Crestron-RestAPI-AuthKey"] = key }, body).ConfigureAwait(false);
                if (r.Error != null) { setError("Could not reach Crestron Home (" + r.Error + ")."); return null; }
                if (r.Status == 401 || r.Status == 403) { lock (_lock) _authKey = ""; continue; }
                if (!r.Ok) { setError("Crestron Home returned HTTP " + r.Status + " for " + method + " " + path + "."); return null; }
                return r.Body;
            }
            setError("Crestron Home kept refusing the session key.");
            return null;
        }

        public async Task<(List<MediaRoomInfo> Rooms, string Error)> ListMediaRoomsAsync()
        {
            string err = null;
            string body = await CallAsync("GET", "/mediarooms", null, e => err = e).ConfigureAwait(false);
            if (body == null) return (new List<MediaRoomInfo>(), err);

            try
            {
                var root = JToken.Parse(body);
                var arr = root as JArray ?? FindToken(root, "mediaRooms") as JArray ?? new JArray();
                var rooms = new List<MediaRoomInfo>();
                foreach (var item in arr.OfType<JObject>())
                {
                    string id = Find(item, "id") ?? Find(item, "roomId");
                    if (string.IsNullOrEmpty(id)) continue;
                    var room = new MediaRoomInfo
                    {
                        Id = id,
                        Name = Find(item, "name") ?? ("Room " + id),
                        CurrentPowerState = Find(item, "currentPowerState") ?? "",
                        CurrentSourceId = Find(item, "currentSourceId") ?? ""
                    };
                    var sources = FindToken(item, "availableSources") as JArray;
                    if (sources != null)
                    {
                        foreach (var s in sources.OfType<JObject>())
                        {
                            string sid = Find(s, "id");
                            if (string.IsNullOrEmpty(sid)) continue;
                            room.Sources.Add(new MediaSourceInfo
                            {
                                Id = sid,
                                Name = Find(s, "sourceName") ?? Find(s, "name") ?? ("Source " + sid)
                            });
                        }
                    }
                    rooms.Add(room);
                }
                return (rooms.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList(), null);
            }
            catch (Exception ex)
            {
                return (new List<MediaRoomInfo>(), "Could not parse media rooms response: " + ex.Message);
            }
        }

        public async Task<string> SelectSourceAsync(string roomId, string sourceId)
        {
            if (string.IsNullOrWhiteSpace(roomId) || string.IsNullOrWhiteSpace(sourceId))
                return "Media room and source ID are required.";
            string err = null;
            string path = "/mediarooms/" + Uri.EscapeDataString(roomId.Trim()) + "/selectsource/" + Uri.EscapeDataString(sourceId.Trim());
            await CallAsync("POST", path, "{}", e => err = e).ConfigureAwait(false);
            return err;
        }

        private static string Find(JToken token, string name)
        {
            var obj = token as JObject;
            if (obj == null) return null;
            foreach (var p in obj.Properties())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (p.Value.Type == JTokenType.Null) return null;
                    if (p.Value.Type == JTokenType.String) return (string)p.Value;
                    if (p.Value is JValue jv) return Convert.ToString(jv.Value, CultureInfo.InvariantCulture);
                    return p.Value.ToString(Newtonsoft.Json.Formatting.None);
                }
            }
            return null;
        }

        private static JToken FindToken(JToken token, string name)
        {
            var obj = token as JObject;
            if (obj == null) return null;
            foreach (var p in obj.Properties())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
            }
            return null;
        }
    }
}
