using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace AndroidTvHub.Core.Web
{
    /// <summary>
    /// Settings shared across Crestron Home web-enabled drivers on the processor:
    ///   /user/Data/ThirdParty/CrestronTools/auth.json       (shared login password & HMAC key)
    ///   /user/Data/ThirdParty/CrestronTools/connection.json (shared Crestron Home REST API host & token)
    /// </summary>
    public sealed class SharedStore
    {
        public const string DefaultDirectory = "/user/Data/ThirdParty/CrestronTools";
        private readonly string _dir;
        private readonly object _lock = new object();

        public SharedStore(string directory) { _dir = string.IsNullOrEmpty(directory) ? null : directory; }

        public string DirectoryPath { get { return _dir; } }
        public bool Persistent { get { return _dir != null; } }

        private string FilePath(string name) { return _dir == null ? null : Path.Combine(_dir, name); }

        private string _memHost = "", _memToken = "";

        public void GetConnection(out string host, out string token)
        {
            lock (_lock)
            {
                host = _memHost; token = _memToken;
                string f = FilePath("connection.json");
                string text = ReadText(f); if (text == null) return;
                try
                {
                    var o = JObject.Parse(text);
                    host = JsonText.Of(o["host"]) ?? "";
                    token = JsonText.Of(o["token"]) ?? "";
                }
                catch (Exception) { }
            }
        }

        public string SaveConnection(string host, string tokenOrNull)
        {
            lock (_lock)
            {
                string h, t; GetConnection(out h, out t);
                h = (host ?? "").Trim();
                if (tokenOrNull != null) t = tokenOrNull.Trim();
                _memHost = h; _memToken = t;
                string f = FilePath("connection.json");
                if (f == null) return null;
                return WriteAtomic(f, new JObject { ["host"] = h, ["token"] = t }.ToString());
            }
        }

        public static string ReadText(string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            try
            {
                if (File.Exists(file)) return File.ReadAllText(file, Encoding.UTF8);
                string tmp = file + ".tmp";
                if (!File.Exists(tmp)) return null;
                string text = File.ReadAllText(tmp, Encoding.UTF8);
                try { JToken.Parse(text); } catch (Exception) { return null; }
                try { File.Move(tmp, file); } catch (Exception) { }
                return text;
            }
            catch (Exception) { return ""; }
        }

        public static string WriteAtomic(string file, string text)
        {
            return WriteAtomic(file, text, (tmp, f) => File.Replace(tmp, f, null));
        }

        public static string WriteAtomic(string file, string text, Action<string, string> replace)
        {
            try
            {
                string dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = file + ".tmp";
                ReadText(file);
                using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var b = new UTF8Encoding(false).GetBytes(text);
                    s.Write(b, 0, b.Length);
                    s.Flush(true);
                }
                if (File.Exists(file))
                {
                    try { replace(tmp, file); return null; }
                    catch (Exception) { if (!File.Exists(tmp)) throw; }
                    File.Delete(file);
                }
                File.Move(tmp, file);
                return null;
            }
            catch (Exception ex) { return "Could not save to " + file + ": " + ex.Message; }
        }
    }

    internal static class JsonText
    {
        public static string Of(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null || t.Type == JTokenType.Undefined) return null;
            if (t.Type == JTokenType.String) return (string)t;
            if (t.Type == JTokenType.Boolean) return (bool)t ? "true" : "false";
            return t.ToString(Newtonsoft.Json.Formatting.None);
        }

        public static bool Bool(JToken t, bool fallback)
        {
            if (t == null || t.Type == JTokenType.Null || t.Type == JTokenType.Undefined) return fallback;
            if (t.Type == JTokenType.Boolean) return (bool)t;
            bool b;
            return bool.TryParse(Of(t), out b) ? b : fallback;
        }

        public static int Int(JToken t, int fallback)
        {
            if (t == null || t.Type == JTokenType.Null || t.Type == JTokenType.Undefined) return fallback;
            if (t.Type == JTokenType.Integer) return (int)t;
            int n;
            return int.TryParse(Of(t), out n) ? n : fallback;
        }
    }
}
