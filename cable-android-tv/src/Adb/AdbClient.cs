// ============================================================================
// Minimal ADB (Android Debug Bridge) client over TCP, used for:
//   - "input keyevent <code>" (keys dropped by the Android TV remote service)
//   - Launching apps / activities ("am start" / "monkey") when ADB is enabled
//   - Discovering installed apps / Leanback launcher activities
//
// Protocol (ADB over TCP, port 5555): 24-byte little-endian header
//   command, arg0, arg1, data_length, data_check, magic(= command ^ 0xFFFFFFFF)
// then data. Handshake: we send CNXN; the device answers AUTH(TOKEN); we sign the
// 20-byte token with our RSA key (AUTH SIGNATURE). A key the device does not know
// yet is rejected with another token, then we send our public key (AUTH RSAPUBLICKEY)
// and the TV shows "Allow USB debugging?" -- once the user accepts (with "Always
// allow") the device answers CNXN, and later connections just sign the token.
// ============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;

namespace AndroidTvRemote.Adb
{
    public sealed class AdbKey
    {
        private readonly RsaPrivateCrtKeyParameters _key;

        private AdbKey(RsaPrivateCrtKeyParameters key)
        {
            _key = key;
        }

        public static AdbKey LoadOrCreate(string path)
        {
            if (File.Exists(path))
            {
                try
                {
                    var existing = (RsaPrivateCrtKeyParameters)PrivateKeyFactory.CreateKey(File.ReadAllBytes(path));
                    return new AdbKey(existing);
                }
                catch
                {
                    // Corrupt key file: fall through and make a new one (the TV will ask again).
                }
            }

            var generator = new RsaKeyPairGenerator();
            generator.Init(new KeyGenerationParameters(new SecureRandom(), 2048));
            var pair = generator.GenerateKeyPair();
            var key = (RsaPrivateCrtKeyParameters)pair.Private;
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, PrivateKeyInfoFactory.CreatePrivateKeyInfo(key).GetEncoded());
            return new AdbKey(key);
        }

        // AUTH SIGNATURE: PKCS#1 v1.5 signature over DigestInfo(SHA-1, token) where the
        // 20-byte token is used directly as the digest (no extra hashing).
        public byte[] SignToken(byte[] token)
        {
            var signer = new RsaDigestSigner(new NullDigest(), X509ObjectIdentifiers.IdSha1);
            signer.Init(true, _key);
            signer.BlockUpdate(token, 0, token.Length);
            return signer.GenerateSignature();
        }

        // AUTH RSAPUBLICKEY: base64 of Android's RSAPublicKey struct plus " name", NUL-terminated.
        public byte[] PublicKeyPayload(string name)
        {
            BigInteger n = _key.Modulus;
            var r32 = BigInteger.One.ShiftLeft(32);
            uint n0inv = (uint)r32.Subtract(n.Mod(r32).ModInverse(r32)).LongValue;
            BigInteger rr = BigInteger.One.ShiftLeft(4096).Mod(n);

            var blob = new byte[4 + 4 + 256 + 256 + 4];
            WriteUInt32(blob, 0, 64);                 // modulus length in 32-bit words
            WriteUInt32(blob, 4, n0inv);
            Array.Copy(LittleEndian(n, 256), 0, blob, 8, 256);
            Array.Copy(LittleEndian(rr, 256), 0, blob, 8 + 256, 256);
            WriteUInt32(blob, 8 + 512, (uint)_key.PublicExponent.LongValue);
            return Encoding.ASCII.GetBytes(Convert.ToBase64String(blob) + " " + name + "\0");
        }

        private static byte[] LittleEndian(BigInteger value, int length)
        {
            byte[] big = value.ToByteArrayUnsigned();
            var result = new byte[length];
            for (int i = 0; i < big.Length && i < length; i++)
                result[i] = big[big.Length - 1 - i];
            return result;
        }

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }
    }

    public static class AdbClient
    {
        public const int DefaultPort = 5555;

        private const uint CNXN = 0x4e584e43, AUTH = 0x48545541, OPEN = 0x4e45504f,
                           OKAY = 0x59414b4f, CLSE = 0x45534c43, WRTE = 0x45545257;
        private const uint AuthToken = 1, AuthSignature = 2, AuthRsaPublicKey = 3;
        private const uint Version = 0x01000000;
        private const uint MaxData = 4096;

        public enum Result
        {
            Ok,
            Unauthorized,       // timed out waiting for the user to accept on the TV
            Unreachable,        // could not connect / port closed (ADB debugging off?)
            Failed,
        }

        // Runs "input keyevent <keyCode>" on the box. authorizeWaitMs is how long to wait
        // for the user to accept the "Allow USB debugging?" prompt the first time.
        public static Result SendKeyEvent(string host, int port, AdbKey key, int keyCode, int authorizeWaitMs, Action<string> log = null)
        {
            if (keyCode <= 0 || keyCode > 1000) return Result.Failed;
            return RunShell(host, port, key, "input keyevent " + keyCode, authorizeWaitMs, log);
        }

        // Strict allowlist for package/activity names and URIs passed into an ADB shell command.
        // Rejects quotes, spaces, semicolons, pipes, redirects, subshells, newlines, etc.
        public static bool IsSafeTarget(string target)
        {
            if (string.IsNullOrEmpty(target) || target.Length > 512) return false;
            foreach (char c in target)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c == '.' || c == '_' || c == '-' || c == '/' || c == ':' || c == '?'
                    || c == '=' || c == '&' || c == '%' || c == '+' || c == '#' || c == '~' || c == '@';
                if (!ok) return false;
            }
            return true;
        }

        // Launches an Android TV app or activity via ADB:
        //   - URI with scheme ("https://...", "netflix://..."): am start -a android.intent.action.VIEW -d '<uri>'
        //   - Component ("com.pkg/.Activity"):                  am start -n <component>
        //   - Bare package ("com.pkg"):                         monkey -p <pkg> -c android.intent.category.LEANBACK_LAUNCHER 1
        //     (with fallback to LAUNCHER if the app has no Leanback intent)
        public static Result LaunchTarget(string host, int port, AdbKey key, string target, int authorizeWaitMs, Action<string> log = null)
        {
            target = (target ?? "").Trim();
            if (!IsSafeTarget(target))
            {
                log?.Invoke("adb: rejected unsafe launch target");
                return Result.Failed;
            }

            if (target.Contains("://"))
            {
                return RunShell(host, port, key, "am start -a android.intent.action.VIEW -d '" + target + "'", authorizeWaitMs, log);
            }

            if (target.Contains("/"))
            {
                return RunShell(host, port, key, "am start -n " + target, authorizeWaitMs, log);
            }

            var output = new StringBuilder();
            var res = RunShell(host, port, key, "monkey -p " + target + " -c android.intent.category.LEANBACK_LAUNCHER 1",
                authorizeWaitMs, log, data => output.Append(Encoding.UTF8.GetString(data)));
            if (res == Result.Ok && output.ToString().IndexOf("No activities found", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                res = RunShell(host, port, key, "monkey -p " + target + " -c android.intent.category.LAUNCHER 1", authorizeWaitMs, log);
            }
            return res;
        }

        // Queries installed launcher activities (Android 8+ Leanback) and 3rd-party packages.
        public static Result ListInstalledApps(string host, int port, AdbKey key, int authorizeWaitMs, out List<string> apps, Action<string> log = null)
        {
            apps = new List<string>();
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var leanbackOut = new StringBuilder();
            var res = RunShell(host, port, key,
                "cmd package query-activities --brief -a android.intent.action.MAIN -c android.intent.category.LEANBACK_LAUNCHER",
                authorizeWaitMs, log, data => leanbackOut.Append(Encoding.UTF8.GetString(data)));
            if (res != Result.Ok) return res;

            foreach (string rawLine in leanbackOut.ToString().Split('\n'))
            {
                string line = rawLine.Trim();
                int slash = line.IndexOf('/');
                if (slash > 2 && line.IndexOf(' ') < 0 && line.Contains(".") && IsSafeTarget(line))
                {
                    found.Add(line);
                }
            }

            var pkgOut = new StringBuilder();
            var pkgRes = RunShell(host, port, key, "pm list packages -3", authorizeWaitMs, log,
                data => pkgOut.Append(Encoding.UTF8.GetString(data)));
            if (pkgRes == Result.Ok)
            {
                foreach (string rawLine in pkgOut.ToString().Split('\n'))
                {
                    string line = rawLine.Trim();
                    if (!line.StartsWith("package:", StringComparison.OrdinalIgnoreCase)) continue;
                    string pkg = line.Substring(8).Trim();
                    if (pkg.Length > 2 && pkg.Contains(".") && IsSafeTarget(pkg))
                    {
                        bool hasComponent = false;
                        foreach (string existing in found)
                        {
                            if (existing.StartsWith(pkg + "/", StringComparison.OrdinalIgnoreCase)) { hasComponent = true; break; }
                        }
                        if (!hasComponent) found.Add(pkg);
                    }
                }
            }

            apps.AddRange(found);
            apps.Sort(StringComparer.OrdinalIgnoreCase);
            return Result.Ok;
        }

        public static Result RunShell(string host, int port, AdbKey key, string command, int authorizeWaitMs, Action<string> log = null, Action<byte[]> onOutput = null)
        {
            TcpClient tcp = null;
            try
            {
                tcp = new TcpClient();
                var connect = tcp.BeginConnect(host, port, null, null);
                if (!connect.AsyncWaitHandle.WaitOne(4000))
                {
                    log?.Invoke("adb: connect timeout");
                    return Result.Unreachable;
                }
                tcp.EndConnect(connect);
                var stream = tcp.GetStream();
                stream.ReadTimeout = 5000;
                stream.WriteTimeout = 5000;

                Send(stream, CNXN, Version, MaxData, Encoding.ASCII.GetBytes("host::\0"));

                bool signed = false;
                bool sentPublicKey = false;
                while (true)
                {
                    uint cmd, arg0, arg1;
                    byte[] data = Receive(stream, out cmd, out arg0, out arg1);
                    if (cmd == CNXN) break;
                    if (cmd != AUTH || arg0 != AuthToken)
                    {
                        log?.Invoke("adb: unexpected message during handshake");
                        return Result.Failed;
                    }
                    if (!signed)
                    {
                        signed = true;
                        Send(stream, AUTH, AuthSignature, 0, key.SignToken(data));
                    }
                    else if (!sentPublicKey)
                    {
                        sentPublicKey = true;
                        log?.Invoke("adb: key not authorized yet; waiting for approval on the TV");
                        Send(stream, AUTH, AuthRsaPublicKey, 0, key.PublicKeyPayload("crestron-home@androidtv"));
                        stream.ReadTimeout = authorizeWaitMs;
                    }
                    else
                    {
                        return Result.Unauthorized;
                    }
                }

                stream.ReadTimeout = 5000;
                Send(stream, OPEN, 1, 0, Encoding.ASCII.GetBytes("shell:" + command + "\0"));
                uint remoteId = 0;
                while (true)
                {
                    uint cmd, arg0, arg1;
                    byte[] data = Receive(stream, out cmd, out arg0, out arg1);
                    if (cmd == OKAY) remoteId = arg0;
                    else if (cmd == WRTE) { onOutput?.Invoke(data); Send(stream, OKAY, 1, arg0, null); }
                    else if (cmd == CLSE)
                    {
                        if (remoteId != 0) { try { Send(stream, CLSE, 1, remoteId, null); } catch { } }
                        return Result.Ok;
                    }
                }
            }
            catch (System.IO.IOException ex)
            {
                // A read timeout while waiting for approval surfaces as an IOException.
                log?.Invoke("adb: " + ex.Message);
                return Result.Unauthorized;
            }
            catch (SocketException ex)
            {
                log?.Invoke("adb: " + ex.Message);
                return Result.Unreachable;
            }
            catch (Exception ex)
            {
                log?.Invoke("adb: " + ex.Message);
                return Result.Failed;
            }
            finally
            {
                try { tcp?.Close(); } catch { }
            }
        }

        private static void Send(Stream stream, uint command, uint arg0, uint arg1, byte[] data)
        {
            int length = data == null ? 0 : data.Length;
            uint check = 0;
            for (int i = 0; i < length; i++) check += data[i];

            var header = new byte[24];
            Put(header, 0, command);
            Put(header, 4, arg0);
            Put(header, 8, arg1);
            Put(header, 12, (uint)length);
            Put(header, 16, check);
            Put(header, 20, command ^ 0xFFFFFFFF);
            stream.Write(header, 0, 24);
            if (length > 0) stream.Write(data, 0, length);
            stream.Flush();
        }

        private static byte[] Receive(Stream stream, out uint command, out uint arg0, out uint arg1)
        {
            var header = new byte[24];
            ReadFully(stream, header, 24);
            command = Get(header, 0);
            arg0 = Get(header, 4);
            arg1 = Get(header, 8);
            uint length = Get(header, 12);
            if (Get(header, 20) != (command ^ 0xFFFFFFFF)) throw new InvalidDataException("bad adb magic");
            if (length > 1024 * 1024) throw new InvalidDataException("adb payload too large");
            var data = new byte[length];
            if (length > 0) ReadFully(stream, data, (int)length);
            return data;
        }

        private static void ReadFully(Stream stream, byte[] buffer, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n <= 0) throw new EndOfStreamException("adb connection closed");
                read += n;
            }
        }

        private static void Put(byte[] b, int o, uint v)
        {
            b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24);
        }

        private static uint Get(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }
    }
}
