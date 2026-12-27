using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using AndroidTvHub.Core;

namespace AndroidTvHubDriver
{
    /// <summary>
    /// HttpWebRequest client with per-request self-signed cert acceptance (proven on 4-Series Mono 6.12
    /// where HttpClient rejects the processor's own self-signed CWS certificate).
    /// </summary>
    internal sealed class HttpWebRequestHttp : IHttpClient
    {
        public Task<HttpReply> SendAsync(string method, string url, IDictionary<string, string> headers, string jsonBody)
        {
            return Task.Run(() => Send(method, url, headers, jsonBody));
        }

        private static HttpReply Send(string method, string url, IDictionary<string, string> headers, string jsonBody)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method ?? "GET";
                req.Timeout = 10000;
                req.ReadWriteTimeout = 10000;
                req.ServerCertificateValidationCallback = (s, c, ch, e) => true;

                if (headers != null)
                {
                    foreach (var kv in headers)
                    {
                        if (!string.IsNullOrEmpty(kv.Key)) req.Headers[kv.Key] = kv.Value ?? "";
                    }
                }

                if (jsonBody != null)
                {
                    req.ContentType = "application/json; charset=utf-8";
                    byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
                    req.ContentLength = bytes.Length;
                    using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                }
                else if (string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    req.ContentLength = 0;
                }

                using (var res = (HttpWebResponse)req.GetResponse())
                {
                    return new HttpReply { Status = (int)res.StatusCode, Body = ReadAll(res) };
                }
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                if (resp != null)
                {
                    try { return new HttpReply { Status = (int)resp.StatusCode, Body = ReadAll(resp) }; }
                    finally { resp.Dispose(); }
                }
                return new HttpReply { Status = 0, Error = ex.Status.ToString() };
            }
            catch (Exception ex)
            {
                return new HttpReply { Status = 0, Error = ex.GetType().Name + ": " + ex.Message };
            }
        }

        private static string ReadAll(HttpWebResponse res)
        {
            using (var s = res.GetResponseStream())
            {
                if (s == null) return "";
                using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
            }
        }
    }
}
