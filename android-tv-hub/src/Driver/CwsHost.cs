using System;
using System.Text;
using AndroidTvHub.Core.Web;
using Crestron.SimplSharp.WebScripting;

namespace AndroidTvHubDriver
{
    /// <summary>Serves the Android TV Hub web page and API at https://&lt;processor&gt;/cws/androidtv/.</summary>
    public sealed class CwsHost : IDisposable
    {
        private readonly string _path;
        private readonly ApiRouter _api;
        private readonly Action<string> _log;
        private HttpCwsServer _server;

        public CwsHost(string path, ApiRouter api, Action<string> log)
        {
            _path = path.StartsWith("/") ? path : "/" + path;
            _api = api;
            _log = log ?? (_ => { });
        }

        public string Prefix { get { return "/cws" + _path; } }

        public bool Start()
        {
            try
            {
                _server = new HttpCwsServer(_path);
                _server.ReceivedRequestEvent += OnRequest;
                bool ok = _server.Register();
                _log(ok
                    ? "Web setup page is at https://<processor>" + Prefix + "/"
                    : "Could not register web path " + Prefix + " (another driver may be using it).");
                if (!ok) Dispose();
                return ok;
            }
            catch (Exception ex)
            {
                _log("Web host failed to start: " + ex.GetType().Name + " " + ex.Message);
                return false;
            }
        }

        private void OnRequest(object sender, HttpCwsRequestEventArgs e)
        {
            var ctx = e.Context;
            try
            {
                string abs = ctx.Request.Url != null ? ctx.Request.Url.AbsolutePath : (ctx.Request.Path ?? "");
                int at = abs.IndexOf(Prefix, StringComparison.OrdinalIgnoreCase);
                string rel = at >= 0 ? abs.Substring(at + Prefix.Length) : abs;
                if (rel.Length == 0)
                {
                    ctx.Response.StatusCode = 302;
                    ctx.Response.AppendHeader("Location", Prefix + "/");
                    ctx.Response.Write("", true);
                    return;
                }

                var req = new ApiRequest
                {
                    Method = ctx.Request.HttpMethod ?? "GET",
                    Path = rel.TrimStart('/'),
                    ClientIp = ctx.Request.UserHostAddress ?? "",
                    ContentType = ctx.Request.ContentType ?? ""
                };

                var q = ctx.Request.QueryString;
                if (q != null && q.Count > 0)
                {
                    var sb = new StringBuilder("?");
                    foreach (string k in q.AllKeys)
                        if (k != null) sb.Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(q[k] ?? "")).Append('&');
                    req.Query = sb.ToString();
                }

                if (ctx.Request.Headers != null)
                {
                    foreach (string k in ctx.Request.Headers.AllKeys)
                        if (k != null) req.Headers[k] = ctx.Request.Headers[k];
                }

                req.Body = ReadBody(ctx.Request);
                var res = _api.Handle(req);
                ctx.Response.StatusCode = res.Status;
                ctx.Response.ContentType = res.ContentType;
                ctx.Response.AppendHeader("Cache-Control", "no-store");
                ctx.Response.ContentEncoding = Encoding.UTF8;
                ctx.Response.Write(res.Body, true);
            }
            catch (Exception ex)
            {
                _log("Web request failed: " + ex.GetType().Name + " " + ex.Message);
                try
                {
                    ctx.Response.StatusCode = 500;
                    ctx.Response.ContentType = "application/json; charset=utf-8";
                    ctx.Response.Write("{\"ok\":false,\"error\":\"Something went wrong.\"}", true);
                }
                catch { }
            }
        }

        private static string ReadBody(HttpCwsRequest r)
        {
            if (r.InputStream == null || r.ContentLength <= 0) return "";
            int limit = 512 * 1024;
            var buffer = new byte[Math.Min(r.ContentLength, limit)];
            int total = 0;
            while (total < buffer.Length)
            {
                int n = r.InputStream.Read(buffer, total, buffer.Length - total);
                if (n <= 0) break;
                total += n;
            }
            return Encoding.UTF8.GetString(buffer, 0, total);
        }

        public void Dispose()
        {
            try
            {
                if (_server != null)
                {
                    _server.ReceivedRequestEvent -= OnRequest;
                    _server.Unregister();
                    _server.Dispose();
                }
            }
            catch { }
            _server = null;
        }
    }
}
