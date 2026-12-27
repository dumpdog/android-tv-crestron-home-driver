// ============================================================================
// File-based IPC between two Crestron Home driver instances that can't share
// memory directly: the main Android TV driver (the "owner" of a pairing
// session -- it does the real TLS handshake) and the separate
// AndroidTvPairingUtility driver (the "client" -- it discovers the session
// and drives the handshake through its own UI tile, decoupled entirely from
// the main driver's add-device wizard). Both sides poll a shared directory
// on a timer; there is no other channel available between two independently
// loaded driver assemblies.
//
// Deliberately simple:
//   - One box per owner. The owner id itself is the whole identity (no
//     renaming a session while keeping its identity).
//   - Freshness is a plain wall-clock "published_at" timestamp, not a
//     nonce/challenge liveness ping: both drivers run in the same Crestron
//     Home program on the same processor, so there is no clock skew to guard
//     against.
// ============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AndroidTvRemote.Pairing
{
    internal sealed class PairingRuntime
    {
        // Thrown when the lock file couldn't be acquired -- another Tick/
        // Discover/Send/Cancel call (from this driver or the other one) is
        // already in its critical section. Callers should treat this as
        // "try again next poll", not a real failure.
        internal sealed class BusyException : Exception
        {
            internal BusyException(Exception cause) : base("Pairing files are busy; retry next poll.", cause)
            {
            }
        }

        // Owner-side handle for one session. Created once per driver
        // instance lifetime (the coordinator keeps one alive across its own
        // Dispose/reconstruct cycles the same way it already does for the
        // AndroidTvRemoteClient -- see PairingSession in
        // AndroidTvRemoteCoordinator.cs) and ticked on the existing
        // ProcessResponses poll.
        internal sealed class Endpoint : IDisposable
        {
            private readonly PairingRuntime _runtime;
            private readonly string _owner;
            private volatile bool _disposed;
            private string _publishedStatus;
            private long _publishedAtTicks;

            internal string Name => "session_" + _owner;

            // True if the last Tick() observed a fresh request or cancel
            // file -- purely informational for logging, not required for
            // correctness.
            internal bool ClientActivity { get; private set; }

            internal Endpoint(PairingRuntime runtime, string owner)
            {
                if (!PairingPacket.IsId(owner))
                {
                    throw new ArgumentException("owner");
                }

                _runtime = runtime;
                _owner = owner;
            }

            // Publishes the current status (only actually rewriting
            // status.txt when it changed, to avoid needless disk I/O every
            // poll), then reads and clears out any request_*.txt/
            // cancel_*.txt files left by the Utility since the last Tick.
            // Returns the decoded, still-valid requests for the coordinator
            // to act on (start_pairing/submit_code) and reports via
            // `cancelled` whether activeAttempt specifically was cancelled.
            internal List<Dictionary<string, string>> Tick(Dictionary<string, string> status, string activeAttempt, out bool cancelled)
            {
                cancelled = false;
                ClientActivity = false;
                var requests = new List<Dictionary<string, string>>();

                using (_runtime.Gate())
                {
                    if (_disposed)
                    {
                        throw new ObjectDisposedException(nameof(Endpoint));
                    }

                    string dir = _runtime.Directory(Name);
                    System.IO.Directory.CreateDirectory(dir);

                    long nowTicks = DateTime.UtcNow.Ticks;
                    string statusKey = PairingPacket.Encode(status);
                    bool heartbeatDue = nowTicks - _publishedAtTicks >= 5 * TimeSpan.TicksPerSecond;
                    if (statusKey != _publishedStatus || heartbeatDue)
                    {
                        var toPublish = new Dictionary<string, string>(status)
                        {
                            ["published_at"] = nowTicks.ToString()
                        };
                        PairingRuntime.Write(dir + "status.txt", PairingPacket.Encode(toPublish));
                        _publishedStatus = statusKey;
                        _publishedAtTicks = nowTicks;
                    }

                    foreach (string path in System.IO.Directory.GetFiles(dir, "cancel_*.txt"))
                    {
                        string attempt = Leaf(path).Substring(7, Leaf(path).Length - 11); // "cancel_" + id + ".txt"
                        bool expired = !long.TryParse(Read(path, 128), out long expiresAt) || nowTicks > expiresAt;
                        if (expired)
                        {
                            File.Delete(path);
                        }
                        else if (PairingPacket.IsId(activeAttempt) && attempt == activeAttempt)
                        {
                            cancelled = true;
                            ClientActivity = true;
                        }
                    }

                    int count = 0;
                    foreach (string path in System.IO.Directory.GetFiles(dir, "request_*.txt"))
                    {
                        if (++count > 8)
                        {
                            break;
                        }

                        var packet = PairingPacket.Decode(Read(path));
                        File.Delete(path);
                        if (packet == null)
                        {
                            continue;
                        }

                        string requestId = PairingPacket.Value(packet, "request");
                        string fileId = Leaf(path);
                        bool matchesFilename = fileId == "request_" + requestId + ".txt";
                        bool expired = !long.TryParse(PairingPacket.Value(packet, "expires"), out long expiresAt) || nowTicks > expiresAt;
                        if (PairingPacket.IsId(requestId) && matchesFilename && !expired)
                        {
                            requests.Add(packet);
                            ClientActivity = true;
                        }
                    }
                }

                return requests;
            }

            public void Dispose()
            {
                _disposed = true;
                try
                {
                    using (_runtime.Gate())
                    {
                        _runtime.DeleteSessionLocked(Name);
                    }
                }
                catch
                {
                    // Best-effort cleanup -- a leftover session folder just
                    // reads as "stale" (published_at ages out) to any
                    // Utility that discovers it later. Not a correctness
                    // problem, nothing to retry here.
                }
            }
        }

        internal readonly string Root;

        // How long a status.txt is trusted without a fresh Tick() before the
        // Utility treats the box as gone. Comfortably longer than the ~5s
        // poll interval the coordinator already runs on, short enough that
        // "box was removed/crashed" shows up promptly in the UI.
        private const long FreshnessTicks = 30 * TimeSpan.TicksPerSecond;
        private static readonly string Sep = Path.DirectorySeparatorChar.ToString();

        internal PairingRuntime(string baseDirectory)
        {
            // Platform separator, not a literal backslash: the processor's
            // Mono treats a backslash as a filename character.
            Root = baseDirectory.TrimEnd('\\', '/') + Sep + "pairing-runtime" + Sep;
        }

        internal static string Read(string path, int limit = 32768)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > limit)
                {
                    throw new IOException("Pairing file exceeds limit.");
                }

                var buffer = new byte[(int)stream.Length];
                int offset = 0;
                while (offset < buffer.Length)
                {
                    int read = stream.Read(buffer, offset, buffer.Length - offset);
                    if (read <= 0)
                    {
                        throw new IOException("Incomplete pairing file.");
                    }

                    offset += read;
                }

                return Encoding.UTF8.GetString(buffer);
            }
        }

        internal static void Write(string path, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            if (bytes.Length > 32768)
            {
                throw new IOException("Pairing file exceeds limit.");
            }

            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
            }
        }

        // Exclusive-lock mutex for the whole runtime directory. Held only
        // for the duration of one Tick/Discover/Send/Cancel call -- short
        // critical sections. Retry briefly on transient contention so multiple
        // pollers (remote driver + Android TV Hub + legacy utility) do not drop
        // discoveries or requests on a brief lock overlap.
        internal FileStream Gate()
        {
            System.IO.Directory.CreateDirectory(Root);
            IOException last = null;
            for (int i = 0; i < 12; i++)
            {
                try
                {
                    return new FileStream(Root + "runtime.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException ex)
                {
                    last = ex;
                    if (i < 11) System.Threading.Thread.Sleep(20);
                }
            }
            throw new BusyException(last);
        }

        internal static bool ValidSession(string name)
        {
            return name != null && name.Length == 40 && name.StartsWith("session_", StringComparison.Ordinal)
                && PairingPacket.IsId(name.Substring(8));
        }

        internal string Directory(string name)
        {
            if (!ValidSession(name))
            {
                throw new ArgumentException("Invalid pairing session.");
            }

            return Root + name + Sep;
        }

        internal static string Leaf(string path)
        {
            string normalized = path.TrimEnd('\\', '/').Replace('\\', '/');
            return normalized.Substring(normalized.LastIndexOf('/') + 1);
        }

        internal Dictionary<string, string> Status(string name)
        {
            string path = Directory(name) + "status.txt";
            if (!File.Exists(path))
            {
                return null;
            }

            return PairingPacket.Decode(Read(path));
        }

        internal bool IsFresh(Dictionary<string, string> status)
        {
            if (!long.TryParse(PairingPacket.Value(status, "published_at"), out long publishedAt))
            {
                return false;
            }

            return DateTime.UtcNow.Ticks - publishedAt <= FreshnessTicks;
        }

        // Utility side: lists every session this runtime knows about,
        // regardless of freshness -- callers that only want live boxes
        // should filter with IsFresh(). Also opportunistically deletes
        // sessions that have looked stale for a long while (well past
        // ordinary freshness) so an owner that crashed without disposing
        // cleanly doesn't leave folders around forever.
        internal List<Dictionary<string, string>> Discover()
        {
            var result = new List<Dictionary<string, string>>();
            using (Gate())
            {
                if (!System.IO.Directory.Exists(Root))
                {
                    return result;
                }

                foreach (string path in System.IO.Directory.GetDirectories(Root, "session_*"))
                {
                    string name = Leaf(path);
                    if (!ValidSession(name))
                    {
                        continue;
                    }

                    Dictionary<string, string> status;
                    try
                    {
                        status = Status(name);
                    }
                    catch (IOException)
                    {
                        continue;
                    }

                    if (status == null)
                    {
                        continue;
                    }

                    long.TryParse(PairingPacket.Value(status, "published_at"), out long publishedAt);
                    bool longStale = DateTime.UtcNow.Ticks - publishedAt > 10 * FreshnessTicks;
                    if (longStale)
                    {
                        try
                        {
                            DeleteSessionLocked(name);
                            continue;
                        }
                        catch
                        {
                            // Leave it for next time.
                        }
                    }

                    status["folder"] = name;
                    result.Add(status);
                }
            }

            return result;
        }

        // Utility/Hub side: writes a request file the owner's next Tick() will
        // pick up. `code` is only meaningful for "submit_code".
        internal string Send(string name, string operation, string attempt, string code)
        {
            return Send(name, operation, new Dictionary<string, string>
            {
                ["attempt"] = attempt ?? "",
                ["code"] = code ?? ""
            });
        }

        // Generalized request sender for pairing, app launch, key test and ADB actions.
        internal string Send(string name, string operation, IDictionary<string, string> fields)
        {
            using (Gate())
            {
                string dir = Directory(name);
                if (!System.IO.Directory.Exists(dir))
                {
                    throw new InvalidOperationException("Box is not responding. Refresh and try again.");
                }

                string requestId = PairingPacket.NewId();
                var packet = new Dictionary<string, string>();
                if (fields != null)
                {
                    foreach (var kv in fields)
                    {
                        if (!string.IsNullOrEmpty(kv.Key)) packet[kv.Key] = kv.Value ?? "";
                    }
                }
                packet["operation"] = operation ?? "";
                packet["request"] = requestId;
                packet["expires"] = (DateTime.UtcNow.AddSeconds(20).Ticks).ToString();
                Write(dir + "request_" + requestId + ".txt", PairingPacket.Encode(packet));
                return requestId;
            }
        }

        internal void WriteSessionFile(string name, string fileName, string content)
        {
            using (Gate())
            {
                string dir = Directory(name);
                System.IO.Directory.CreateDirectory(dir);
                Write(dir + fileName, content ?? "");
            }
        }

        internal string ReadSessionFile(string name, string fileName)
        {
            using (Gate())
            {
                string path = Directory(name) + fileName;
                return File.Exists(path) ? Read(path, 65536) : null;
            }
        }

        // Utility side: asks the owner to abandon a specific in-flight
        // attempt. Written the same way as a request so it survives the
        // owner being mid-reconstruct when this is sent -- picked up on its
        // next Tick() regardless of which coordinator instance is alive by
        // then.
        internal void Cancel(string name, string attempt)
        {
            if (!ValidSession(name) || !PairingPacket.IsId(attempt))
            {
                return;
            }

            using (Gate())
            {
                string dir = Directory(name);
                if (System.IO.Directory.Exists(dir))
                {
                    Write(dir + "cancel_" + attempt + ".txt", DateTime.UtcNow.AddMinutes(4).Ticks.ToString());
                }
            }
        }

        internal void DeleteSessionLocked(string name)
        {
            string dir = Directory(name);
            if (System.IO.Directory.Exists(dir))
            {
                System.IO.Directory.Delete(dir, recursive: true);
            }
        }

        internal Endpoint CreateEndpoint(string owner)
        {
            return new Endpoint(this, owner);
        }
    }
}
