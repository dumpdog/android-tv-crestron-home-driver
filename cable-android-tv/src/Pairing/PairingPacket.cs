// ============================================================================
// Wire format + id helpers for the file-based pairing IPC protocol used
// between the main Android TV driver (the "owner" of a pairing session) and
// the separate AndroidTvPairingUtility driver (the "client" that discovers
// sessions and drives the handshake). See PairingRuntime.cs for the protocol
// itself -- this file is just the on-disk record format both sides read and
// write.
// ============================================================================

using System;
using System.Collections.Generic;
using System.Text;

namespace AndroidTvRemote.Pairing
{
    internal static class PairingPacket
    {
        // A random 32-char lowercase-hex id, used for session ids, owner
        // ids, and request/attempt correlation ids. Never anything an
        // attacker could predict or a filename could collide on by chance.
        internal static string NewId()
        {
            return Guid.NewGuid().ToString("N");
        }

        internal static bool IsId(string value)
        {
            if (value == null || value.Length != 32)
            {
                return false;
            }

            foreach (char c in value)
            {
                if ((c < '0' || c > '9') && (c < 'a' || c > 'f'))
                {
                    return false;
                }
            }

            return true;
        }

        internal static string Value(Dictionary<string, string> packet, string key)
        {
            if (packet == null || !packet.TryGetValue(key, out string value))
            {
                return "";
            }

            return value;
        }

        // key=base64(utf8 value)\n, one line per field, keys sorted so the
        // encoded bytes are deterministic (useful for the "did anything
        // actually change" comparison PairingRuntime does before rewriting
        // status.txt). Base64-encoding the value means a value can safely
        // contain '\n', '=', or anything else without corrupting the format.
        internal static string Encode(Dictionary<string, string> packet)
        {
            var keys = new List<string>(packet.Keys);
            keys.Sort(StringComparer.Ordinal);

            var sb = new StringBuilder();
            foreach (string key in keys)
            {
                sb.Append(key).Append('=')
                    .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(packet[key] ?? "")))
                    .Append('\n');
            }

            return sb.ToString().TrimEnd('\n');
        }

        // Deliberately strict: any malformed line, duplicate key, key with
        // characters outside [a-z_], or oversized input returns null rather
        // than a partial/best-effort parse. Both sides of this protocol are
        // our own code, but the files are still an inter-process boundary on
        // a shared filesystem -- fail closed, not open, on anything
        // unexpected.
        internal static Dictionary<string, string> Decode(string text)
        {
            if (text == null || text.Length > 32768)
            {
                return null;
            }

            try
            {
                var result = new Dictionary<string, string>();
                foreach (string line in text.Split('\n'))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 1 || eq > 32 || result.Count >= 64)
                    {
                        return null;
                    }

                    string key = line.Substring(0, eq);
                    foreach (char c in key)
                    {
                        if ((c < 'a' || c > 'z') && (c < '0' || c > '9') && c != '_')
                        {
                            return null;
                        }
                    }

                    if (result.ContainsKey(key))
                    {
                        return null;
                    }

                    result.Add(key, Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(eq + 1))));
                }

                return result;
            }
            catch
            {
                return null;
            }
        }
    }
}
