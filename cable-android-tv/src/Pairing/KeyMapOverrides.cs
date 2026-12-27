// ============================================================================
// Dependency-free per-box button remap file shared between the Android TV Hub
// web UI (writer) and the classic-RAD remote drivers (readers).
//
// Files live in /user/Data/ThirdParty/AndroidTvRemote/keymaps/:
//   default.txt          (applies to any box without a per-box override)
//   box_<safe_ip>.txt    (overrides for one specific box IP)
//
// Format: one UTF-8 line per remapped button:
//   TOKEN=action|arg1|arg2|arg3|arg4|arg5
// where each field after '=' is base64-encoded UTF-8 separated by '|', so URIs,
// package names and arbitrary values never collide with delimiters.
// Actions:
//   key     : key|<RemoteKeyCode name or int>
//   hold    : hold|<RemoteKeyCode name or int>|<holdMs>
//   adb_key : adb_key|<android keyevent int>
//   app     : app|<launchMode>|<uri>|<adbTarget>|<powerOn:0|1>|<delayMs>
//   none    : none
// ============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AndroidTvRemote.Pairing
{
    internal sealed class ButtonRemapEntry
    {
        internal string Action = "default"; // key | hold | adb_key | app | none
        internal string Key = "";
        internal int HoldMs = 1500;
        internal int AdbKeyCode;
        internal string LaunchMode = "auto";
        internal string Uri = "";
        internal string AdbTarget = "";
        internal bool PowerOn;
        internal int DelayMs;
    }

    internal static class KeyMapOverrides
    {
        private static readonly string Sep = Path.DirectorySeparatorChar.ToString();

        internal static string Folder(string baseDirectory)
        {
            return baseDirectory.TrimEnd('\\', '/') + Sep + "keymaps" + Sep;
        }

        internal static string SafeHost(string host)
        {
            var sb = new StringBuilder();
            foreach (char c in host ?? "")
            {
                sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_');
            }
            return sb.ToString();
        }

        internal static string DefaultFilePath(string baseDirectory)
        {
            return Folder(baseDirectory) + "default.txt";
        }

        internal static string BoxFilePath(string baseDirectory, string host)
        {
            return Folder(baseDirectory) + "box_" + SafeHost(host) + ".txt";
        }

        internal static string Encode(IDictionary<string, ButtonRemapEntry> map)
        {
            if (map == null || map.Count == 0) return "";
            var keys = new List<string>(map.Keys);
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            foreach (string rawToken in keys)
            {
                var entry = map[rawToken];
                if (entry == null || string.IsNullOrEmpty(entry.Action) ||
                    string.Equals(entry.Action, "default", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string token = NormalizeToken(rawToken);
                if (token.Length == 0) continue;

                string[] fields;
                switch (entry.Action.ToLowerInvariant())
                {
                    case "key":
                        fields = new[] { "key", entry.Key ?? "" };
                        break;
                    case "hold":
                        fields = new[] { "hold", entry.Key ?? "", Clamp(entry.HoldMs, 200, 5000).ToString() };
                        break;
                    case "adb_key":
                        fields = new[] { "adb_key", entry.AdbKeyCode.ToString() };
                        break;
                    case "app":
                        fields = new[]
                        {
                            "app",
                            string.IsNullOrEmpty(entry.LaunchMode) ? "auto" : entry.LaunchMode,
                            entry.Uri ?? "",
                            entry.AdbTarget ?? "",
                            entry.PowerOn ? "1" : "0",
                            Clamp(entry.DelayMs, 0, 10000).ToString()
                        };
                        break;
                    case "none":
                        fields = new[] { "none" };
                        break;
                    default:
                        continue;
                }

                sb.Append(token).Append('=');
                for (int i = 0; i < fields.Length; i++)
                {
                    if (i > 0) sb.Append('|');
                    sb.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(fields[i] ?? "")));
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }

        internal static Dictionary<string, ButtonRemapEntry> Decode(string text)
        {
            var result = new Dictionary<string, ButtonRemapEntry>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(text) || text.Length > 65536) return result;

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                int eq = line.IndexOf('=');
                if (eq < 1) continue;
                string token = NormalizeToken(line.Substring(0, eq));
                if (token.Length == 0) continue;

                try
                {
                    string[] parts = line.Substring(eq + 1).Split('|');
                    var decoded = new string[parts.Length];
                    for (int i = 0; i < parts.Length; i++)
                    {
                        decoded[i] = Encoding.UTF8.GetString(Convert.FromBase64String(parts[i]));
                    }
                    if (decoded.Length == 0) continue;

                    var entry = new ButtonRemapEntry { Action = decoded[0].ToLowerInvariant() };
                    switch (entry.Action)
                    {
                        case "key":
                            if (decoded.Length < 2 || string.IsNullOrEmpty(decoded[1])) continue;
                            entry.Key = decoded[1];
                            break;
                        case "hold":
                            if (decoded.Length < 2 || string.IsNullOrEmpty(decoded[1])) continue;
                            entry.Key = decoded[1];
                            int ms;
                            entry.HoldMs = decoded.Length >= 3 && int.TryParse(decoded[2], out ms) ? Clamp(ms, 200, 5000) : 1500;
                            break;
                        case "adb_key":
                            int code;
                            if (decoded.Length < 2 || !int.TryParse(decoded[1], out code) || code <= 0) continue;
                            entry.AdbKeyCode = code;
                            break;
                        case "app":
                            entry.LaunchMode = decoded.Length >= 2 && !string.IsNullOrEmpty(decoded[1]) ? decoded[1] : "auto";
                            entry.Uri = decoded.Length >= 3 ? decoded[2] : "";
                            entry.AdbTarget = decoded.Length >= 4 ? decoded[3] : "";
                            entry.PowerOn = decoded.Length >= 5 && decoded[4] == "1";
                            int dms;
                            entry.DelayMs = decoded.Length >= 6 && int.TryParse(decoded[5], out dms) ? Clamp(dms, 0, 10000) : 0;
                            if (string.IsNullOrEmpty(entry.Uri) && string.IsNullOrEmpty(entry.AdbTarget)) continue;
                            break;
                        case "none":
                            break;
                        default:
                            continue;
                    }
                    result[token] = entry;
                }
                catch
                {
                    // Skip malformed line.
                }
            }
            return result;
        }

        internal static void WriteFile(string path, IDictionary<string, ButtonRemapEntry> map)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string encoded = Encode(map);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, encoded, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, null); return; }
                catch { if (!File.Exists(tmp)) throw; }
                File.Delete(path);
            }
            File.Move(tmp, path);
        }

        internal static Dictionary<string, ButtonRemapEntry> LoadEffective(string baseDirectory, string host)
        {
            var merged = new Dictionary<string, ButtonRemapEntry>(StringComparer.OrdinalIgnoreCase);
            MergeFile(DefaultFilePath(baseDirectory), merged);
            if (!string.IsNullOrEmpty(host))
            {
                MergeFile(BoxFilePath(baseDirectory, host), merged);
            }
            return merged;
        }

        internal static DateTime LatestStampUtc(string baseDirectory, string host)
        {
            DateTime stamp = StampOf(DefaultFilePath(baseDirectory));
            if (!string.IsNullOrEmpty(host))
            {
                DateTime boxStamp = StampOf(BoxFilePath(baseDirectory, host));
                if (boxStamp > stamp) stamp = boxStamp;
            }
            return stamp;
        }

        private static DateTime StampOf(string path)
        {
            try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
            catch { return DateTime.MinValue; }
        }

        private static void MergeFile(string path, Dictionary<string, ButtonRemapEntry> target)
        {
            try
            {
                if (!File.Exists(path)) return;
                string text = File.ReadAllText(path, Encoding.UTF8);
                foreach (var kv in Decode(text)) target[kv.Key] = kv.Value;
            }
            catch
            {
                // Ignore transient read errors; next poll will retry.
            }
        }

        internal static string NormalizeToken(string token)
        {
            var sb = new StringBuilder();
            foreach (char c in (token ?? "").Trim().ToUpperInvariant())
            {
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_') sb.Append(c);
            }
            return sb.ToString();
        }

        private static int Clamp(int value, int min, int max)
        {
            return value < min ? min : value > max ? max : value;
        }
    }
}
