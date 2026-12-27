using System;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using AndroidTvRemote.Protocol;

namespace AndroidTvRemote.Transport
{
    // A TCP+TLS connection carrying varint-length-prefixed protobuf messages,
    // matching ProtobufProtocol in the Python reference (base.py) and the
    // TLS setup in androidtv_remote.py: client-certificate auth, but the
    // server's certificate is neither hostname-checked nor chain-validated
    // (the Android TV Remote Service presents an ephemeral self-signed cert;
    // trust here comes from the pairing handshake, not from PKI).
    //
    // This class deliberately owns its own Socket/SslStream rather than
    // going through a Crestron ITcp/IP transport, since the Entity Model IP
    // configuration items don't expose TLS-with-client-certificate options.
    // See README.md.
    public sealed class FramedTlsChannel : IDisposable
    {
        private readonly X509Certificate2 _clientCertificate;
        private TcpClient _tcpClient;
        private SslStream _sslStream;
        private CancellationTokenSource _cts;
        private readonly object _writeLock = new object();

        public event Action<byte[]> MessageReceived;
        public event Action<Exception> Closed;

        public X509Certificate2 RemoteCertificate { get; private set; }
        // True only after the TLS handshake finished and until the channel closes.
        private volatile bool _ready;

        public bool IsConnected
        {
            get
            {
                if (!_ready) return false;
                try { var tcp = _tcpClient; return tcp != null && tcp.Connected; }
                catch { return false; }
            }
        }

        public FramedTlsChannel(X509Certificate2 clientCertificate)
        {
            _clientCertificate = clientCertificate;
        }

        // 30 s for the TCP connect, 60 s for the TLS handshake. Without
        // them a half-open box could hang a connect (and the reconnect loop) forever.
        public const int ConnectTimeoutMs = 30000;
        public const int HandshakeTimeoutMs = 60000;

        // When the last framed message arrived (UTC). Used for dead-link detection.
        public DateTime LastReceivedUtc { get; private set; }

        public async Task ConnectAsync(string host, int port)
        {
            try
            {
                _cts = new CancellationTokenSource();
                _tcpClient = new TcpClient();
                await WithTimeout(_tcpClient.ConnectAsync(host, port), ConnectTimeoutMs, "TCP connect").ConfigureAwait(false);

                _sslStream = new SslStream(
                    _tcpClient.GetStream(),
                    leaveInnerStreamOpen: false,
                    userCertificateValidationCallback: (_, __, ___, ____) => true); // no PKI trust; see class remarks

                var clientCerts = new X509CertificateCollection { _clientCertificate };
                await WithTimeout(_sslStream.AuthenticateAsClientAsync(
                    host, clientCerts, SslProtocols.Tls12, checkCertificateRevocation: false), HandshakeTimeoutMs, "TLS handshake").ConfigureAwait(false);

                RemoteCertificate = _sslStream.RemoteCertificate is X509Certificate2 v2
                    ? v2
                    : new X509Certificate2(_sslStream.RemoteCertificate);
            }
            catch
            {
                // Never leave a half-built socket behind (a box that stays off would
                // otherwise leak one socket per reconnect attempt).
                Dispose();
                throw;
            }

            LastReceivedUtc = DateTime.UtcNow;
            _ready = true;
            var token = _cts.Token;
            _ = Task.Run(() => ReadLoopAsync(token));
        }

        // Waits for the task or the timeout. On timeout the caller disposes the
        // socket, which also ends the abandoned task (its exception is observed here).
        private static async Task WithTimeout(Task task, int timeoutMs, string what)
        {
            var finished = await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (finished != task)
            {
                _ = task.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                throw new TimeoutException(what + " timed out after " + (timeoutMs / 1000) + " s");
            }
            await task.ConfigureAwait(false);
        }

        public void Send(byte[] messageBytes)
        {
            if (_sslStream == null) throw new InvalidOperationException("Not connected");
            lock (_writeLock)
            {
                using var framed = new MemoryStream();
                Varint.Write(framed, (ulong)messageBytes.Length);
                framed.Write(messageBytes, 0, messageBytes.Length);
                var buffer = framed.ToArray();
                _sslStream.Write(buffer, 0, buffer.Length);
                _sslStream.Flush();
            }
        }

        private async Task ReadLoopAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    int messageLength = await ReadVarintAsync(token).ConfigureAwait(false);
                    var payload = new byte[messageLength];
                    int read = 0;
                    while (read < messageLength)
                    {
                        int n = await _sslStream.ReadAsync(payload, read, messageLength - read, token).ConfigureAwait(false);
                        if (n == 0) throw new IOException("Connection closed by remote host");
                        read += n;
                    }
                    LastReceivedUtc = DateTime.UtcNow;
                    MessageReceived?.Invoke(payload);
                }
            }
            catch (Exception ex)
            {
                _ready = false;
                // Report every end of the read loop, including a cancel/dispose, so the
                // owner always learns that this channel is gone. Never let it escape.
                try { Closed?.Invoke(ex); } catch { }
            }
        }

        // Reads a varint one byte at a time directly off the stream (we
        // can't know the length up front, unlike the buffered approach the
        // Python asyncio.Protocol uses over its receive buffer).
        private async Task<int> ReadVarintAsync(CancellationToken token)
        {
            ulong result = 0;
            int shift = 0;
            var single = new byte[1];
            while (true)
            {
                int n = await _sslStream.ReadAsync(single, 0, 1, token).ConfigureAwait(false);
                if (n == 0) throw new IOException("Connection closed by remote host");
                result |= (ulong)(single[0] & 0x7F) << shift;
                if ((single[0] & 0x80) == 0) break;
                shift += 7;
            }
            return (int)result;
        }

        public void Dispose()
        {
            _ready = false;
            try { _cts?.Cancel(); } catch { }
            try { _sslStream?.Dispose(); } catch { }
            try { _tcpClient?.Dispose(); } catch { }
        }
    }
}
