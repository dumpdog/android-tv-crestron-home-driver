using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace AndroidTvHub.Core.Web
{
    public sealed class AuthResult
    {
        public bool Ok;
        public int Status = 200;
        public string Error;
        public string Token;
    }

    /// <summary>
    /// Shared login for Crestron driver web pages (compatible with Nest, Scheduler, Pushover, Tile Studio):
    /// PBKDF2 password hash + shared HMAC session key in /user/Data/ThirdParty/CrestronTools/auth.json.
    /// </summary>
    public sealed class AuthService
    {
        public const int MinPasswordLength = 8;
        private const int Rounds = 20000;
        private const int MaxFailures = 5;
        private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10), LockFor = TimeSpan.FromMinutes(5), SessionLife = TimeSpan.FromHours(12);
        private const int MaxRevoked = 200;

        private sealed class Attempts { public int Count; public DateTime First, LockedUntil; }

        private readonly string _file;
        private readonly Func<DateTime> _now;
        private readonly object _lock = new object();
        private readonly HashSet<string> _revoked = new HashSet<string>();
        private byte[] _key;
        private DateTime _stamp;
        private readonly Dictionary<string, Attempts> _attempts = new Dictionary<string, Attempts>();
        private byte[] _salt, _hash;

        public Action StateChanged;

        public AuthService(string directory, Func<DateTime> clock = null)
        {
            _file = string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, "auth.json");
            _now = clock ?? (() => DateTime.UtcNow);
            Load();
            if (_key == null) { _key = NewKey(); Save(); }
            SetupCode = NewCode();
        }

        public string SetupCode { get; private set; }
        public bool SetupNeeded { get { lock (_lock) { Refresh(); return _hash == null; } } }
        public static int SessionSeconds { get { return (int)SessionLife.TotalSeconds; } }

        public AuthResult Setup(string ip, string password, string code)
        {
            lock (_lock)
            {
                Refresh();
                if (_hash != null) return Fail(409, "A password is already set. Sign in instead.");
                var locked = Locked(ip); if (locked != null) return locked;
                if (!ConstantEquals(Norm(code), Norm(SetupCode)))
                    return Failed(ip, "That setup code is not right. Check the Android TV Setup tile or driver.log on the processor.");
                string weak = Weak(password); if (weak != null) return Fail(400, weak);
                SetPassword(password);
                Clear(ip);
                SetupCode = null;
            }
            Raise();
            return Issue();
        }

        public AuthResult Login(string ip, string password)
        {
            lock (_lock)
            {
                Refresh();
                var locked = Locked(ip); if (locked != null) return locked;
                if (_hash == null) return Fail(409, "No password has been set yet.");
                if (!ConstantEquals(Hash(password ?? "", _salt), _hash)) return Failed(ip, "Wrong password.");
                Clear(ip);
            }
            return Issue();
        }

        public bool ChangePassword(string token, string current, string next, out string error, out string newToken)
        {
            error = null; newToken = null;
            lock (_lock)
            {
                Refresh();
                if (!Valid(token)) { error = "Sign in again."; return false; }
                if (_hash == null || !ConstantEquals(Hash(current ?? "", _salt), _hash)) { error = "The current password is wrong."; return false; }
                error = Weak(next); if (error != null) return false;
                SetPassword(next);
                newToken = Mint();
            }
            return true;
        }

        public bool ValidateSession(string token) { lock (_lock) { Refresh(); return Valid(token); } }

        public void Logout(string token)
        {
            if (string.IsNullOrEmpty(token)) return;
            lock (_lock) { if (_revoked.Count >= MaxRevoked) _revoked.Clear(); _revoked.Add(token); }
        }

        private string Sign(long exp)
        {
            using (var h = new HMACSHA256(_key)) return ToHex(h.ComputeHash(Encoding.UTF8.GetBytes("crestron-session|" + exp)));
        }

        private string Mint()
        {
            long end = ToUnix(_now() + SessionLife);
            using (var rng = RandomNumberGenerator.Create())
            {
                var b = new byte[4];
                while (true)
                {
                    rng.GetBytes(b);
                    long exp = end - BitConverter.ToUInt32(b, 0) % 3600;
                    string token = exp.ToString("x") + "." + Sign(exp);
                    if (!_revoked.Contains(token)) return token;
                }
            }
        }

        private bool Valid(string token)
        {
            if (string.IsNullOrEmpty(token) || _key == null || _revoked.Contains(token)) return false;
            int dot = token.IndexOf('.');
            if (dot <= 0) return false;
            long exp;
            if (!long.TryParse(token.Substring(0, dot), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out exp)) return false;
            if (exp < ToUnix(_now())) return false;
            return ConstantEquals(token.Substring(dot + 1), Sign(exp));
        }

        private static long ToUnix(DateTime t) { return (long)(t.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        private AuthResult Issue() { lock (_lock) return new AuthResult { Ok = true, Token = Mint() }; }

        private AuthResult Locked(string ip)
        {
            Attempts a; ip = ip ?? "";
            if (_attempts.TryGetValue(ip, out a) && a.LockedUntil > _now())
                return Fail(429, "Too many wrong attempts. Try again in " + Math.Max(1, (int)Math.Ceiling((a.LockedUntil - _now()).TotalMinutes)) + " minute(s).");
            return null;
        }

        private AuthResult Failed(string ip, string message)
        {
            ip = ip ?? "";
            Attempts a; var now = _now();
            if (!_attempts.TryGetValue(ip, out a) || now - a.First > FailureWindow) { a = new Attempts { First = now }; _attempts[ip] = a; }
            a.Count++;
            if (a.Count >= MaxFailures) { a.LockedUntil = now + LockFor; a.Count = 0; a.First = now; }
            if (_attempts.Count > 200)
                foreach (var k in _attempts.Where(x => x.Value.LockedUntil < now && now - x.Value.First > FailureWindow).Select(x => x.Key).ToList())
                    _attempts.Remove(k);
            return Fail(401, message);
        }

        private void Clear(string ip) { _attempts.Remove(ip ?? ""); }
        private static AuthResult Fail(int status, string error) { return new AuthResult { Ok = false, Status = status, Error = error }; }

        private static string Weak(string p)
        {
            if (string.IsNullOrEmpty(p) || p.Length < MinPasswordLength) return "Use at least " + MinPasswordLength + " characters.";
            return null;
        }

        private void SetPassword(string password)
        {
            var salt = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(salt);
            _salt = salt; _hash = Hash(password, salt);
            _key = NewKey();
            _revoked.Clear();
            Save();
        }

        private static byte[] Hash(string password, byte[] salt)
        {
            using (var kdf = new Rfc2898DeriveBytes(password, salt, Rounds)) return kdf.GetBytes(32);
        }

        private static byte[] NewKey() { var k = new byte[32]; using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(k); return k; }

        private DateTime StampOf() { try { return _file != null && File.Exists(_file) ? File.GetLastWriteTimeUtc(_file) : DateTime.MinValue; } catch (Exception) { return DateTime.MinValue; } }

        private void Refresh() { if (_file != null && StampOf() != _stamp) Load(); }

        private void Load()
        {
            string text = SharedStore.ReadText(_file); _stamp = StampOf();
            if (text == null) return;
            try
            {
                var o = JObject.Parse(text);
                _salt = FromHex(JsonText.Of(o["salt"])); _hash = FromHex(JsonText.Of(o["hash"]));
                if (_salt == null || _hash == null || _salt.Length != 16 || _hash.Length != 32) { _salt = null; _hash = null; }
                var k = FromHex(JsonText.Of(o["key"]));
                if (k != null && k.Length == 32) _key = k;
            }
            catch (Exception) { _salt = null; _hash = null; }
        }

        private void Save()
        {
            if (_file == null) return;
            try
            {
                var o = new JObject { ["rounds"] = Rounds };
                if (_salt != null && _hash != null) { o["salt"] = ToHex(_salt); o["hash"] = ToHex(_hash); }
                if (_key != null) o["key"] = ToHex(_key);
                SharedStore.WriteAtomic(_file, o.ToString());
                _stamp = StampOf();
            }
            catch (Exception) { }
        }

        private void Raise() { try { StateChanged?.Invoke(); } catch (Exception) { } }

        private static string NewCode()
        {
            const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            var b = new byte[8];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return new string(b.Select(x => alphabet[x % alphabet.Length]).ToArray());
        }

        private static string Norm(string s) { return (s ?? "").Replace(" ", "").Replace("-", "").ToUpperInvariant(); }

        public static bool ConstantEquals(string a, string b) { return ConstantEquals(Encoding.UTF8.GetBytes(a ?? ""), Encoding.UTF8.GetBytes(b ?? "")); }

        public static bool ConstantEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null) return false;
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < a.Length && i < b.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static string ToHex(byte[] b) { var sb = new StringBuilder(b.Length * 2); foreach (var x in b) sb.Append(x.ToString("x2")); return sb.ToString(); }

        private static byte[] FromHex(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length % 2 != 0) return null;
            try { var b = new byte[s.Length / 2]; for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(s.Substring(i * 2, 2), 16); return b; }
            catch (Exception) { return null; }
        }
    }
}
