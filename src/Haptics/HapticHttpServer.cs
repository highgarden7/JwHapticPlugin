namespace Loupedeck.JwHapticPlugin
{
    using System;
    using System.Net;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    // A minimal, loopback-only HTTP front end that turns requests into haptic events:
    //
    //   GET      /health        -> 200 {"ok":true}
    //   GET      /waveforms     -> 200 ["sharp_state_change", ...]
    //   GET|POST /haptic/{name} -> 204 when {name} is a known waveform, 404 with the list otherwise
    //
    // Anything else answers 404, and a known path requested with the wrong verb answers 405.
    //
    // The trigger accepts GET as well as POST on purpose. Windows HTTP.sys rejects a POST that
    // carries neither Content-Length nor Transfer-Encoding with 411 before the request reaches
    // this code, which makes a plain "curl -X POST <url>" fail; GET keeps the endpoint usable
    // from curl without extra flags and from a browser address bar.
    //
    // The listener is bound to the explicit loopback address instead of a "+" or "*" wildcard.
    // That keeps it unreachable from outside the machine and, on Windows, avoids needing a
    // netsh URL ACL reservation or administrator rights.
    internal sealed class HapticHttpServer : IDisposable
    {
        public const Int32 Port = 47800;

        private static readonly String UrlPrefix = $"http://127.0.0.1:{HapticHttpServer.Port}/";

        private const String HapticPathPrefix = "/haptic/";

        private readonly Action<String> _raiseWaveform;
        private readonly Object _lock = new Object();

        private HttpListener _listener;
        private CancellationTokenSource _cancellation;
        private Task _acceptLoop;

        public HapticHttpServer(Action<String> raiseWaveform)
        {
            raiseWaveform.CheckNullArgument(nameof(raiseWaveform));
            this._raiseWaveform = raiseWaveform;
        }

        // Starts listening. Never throws: a busy port or a missing URL ACL is logged and the
        // plugin keeps working without the HTTP front end.
        public Boolean Start()
        {
            lock (this._lock)
            {
                if (this._listener != null)
                {
                    return true;
                }

                var listener = new HttpListener();
                listener.Prefixes.Add(HapticHttpServer.UrlPrefix);

                try
                {
                    listener.Start();
                }
                catch (HttpListenerException ex)
                {
                    // 183 == ERROR_ALREADY_EXISTS (port already bound), 5 == ERROR_ACCESS_DENIED.
                    PluginLog.Error(ex, $"Cannot listen on {HapticHttpServer.UrlPrefix} (Win32 error {ex.ErrorCode}). The HTTP interface is disabled for this session.");
                    listener.Close();
                    return false;
                }
                catch (Exception ex)
                {
                    PluginLog.Error(ex, $"Cannot listen on {HapticHttpServer.UrlPrefix}. The HTTP interface is disabled for this session.");
                    listener.Close();
                    return false;
                }

                var cancellation = new CancellationTokenSource();

                // Capture the listener and the token in locals: an immediate Stop() clears the
                // fields, and the loop must not read them after that.
                var cancellationToken = cancellation.Token;

                this._listener = listener;
                this._cancellation = cancellation;
                this._acceptLoop = Task.Run(() => this.AcceptLoopAsync(listener, cancellationToken));

                PluginLog.Info($"Haptic HTTP interface listening on {HapticHttpServer.UrlPrefix}");
                return true;
            }
        }

        // Stops listening and releases the port. Safe to call more than once.
        public void Stop()
        {
            HttpListener listener;
            CancellationTokenSource cancellation;
            Task acceptLoop;

            lock (this._lock)
            {
                listener = this._listener;
                cancellation = this._cancellation;
                acceptLoop = this._acceptLoop;

                this._listener = null;
                this._cancellation = null;
                this._acceptLoop = null;
            }

            if (listener == null)
            {
                return;
            }

            try
            {
                cancellation.Cancel();

                // Stop() aborts the pending GetContextAsync, Close() releases the port so that a
                // plugin reload or a Plugin Service restart can bind it again.
                listener.Stop();
                listener.Close();

                // The loop only has to unwind; don't block the Plugin Service if it misbehaves.
                acceptLoop?.Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                PluginLog.Error(ex, "Error while stopping the haptic HTTP interface.");
            }
            finally
            {
                cancellation.Dispose();
            }

            PluginLog.Info("Haptic HTTP interface stopped.");
        }

        public void Dispose() => this.Stop();

        private async Task AcceptLoopAsync(HttpListener listener, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                HttpListenerContext context;

                try
                {
                    context = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (HttpListenerException)
                {
                    return; // The listener was stopped.
                }
                catch (ObjectDisposedException)
                {
                    return; // The listener was closed.
                }
                catch (Exception ex)
                {
                    PluginLog.Error(ex, "Haptic HTTP interface stopped accepting requests.");
                    return;
                }

                // A failing request must never take down the listener or the plugin.
                try
                {
                    this.HandleRequest(context);
                }
                catch (Exception ex)
                {
                    PluginLog.Error(ex, "Error while handling a haptic HTTP request.");
                    HapticHttpServer.TryWriteStatusOnly(context, 500);
                }
            }
        }

        private void HandleRequest(HttpListenerContext context)
        {
            var path = (context.Request.Url?.AbsolutePath ?? "/").TrimEnd('/');

            if (path.Length == 0)
            {
                path = "/";
            }

            if (path.Equals("/health", StringComparison.OrdinalIgnoreCase))
            {
                if (HapticHttpServer.RequireMethod(context, "GET", "HEAD"))
                {
                    HapticHttpServer.WriteJson(context, 200, "{\"ok\":true}");
                }

                return;
            }

            if (path.Equals("/waveforms", StringComparison.OrdinalIgnoreCase))
            {
                if (HapticHttpServer.RequireMethod(context, "GET", "HEAD"))
                {
                    HapticHttpServer.WriteJson(context, 200, HapticHttpServer.WaveformsJsonArray());
                }

                return;
            }

            if (path.StartsWith(HapticHttpServer.HapticPathPrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (!HapticHttpServer.RequireMethod(context, "GET", "POST"))
                {
                    return;
                }

                var name = Uri.UnescapeDataString(path.Substring(HapticHttpServer.HapticPathPrefix.Length));

                if (!HapticWaveforms.IsKnown(name))
                {
                    PluginLog.Warning($"Haptic HTTP request for unknown waveform '{name}'.");

                    var error = "{\"error\":\"unknown waveform\",\"waveform\":" + HapticHttpServer.JsonString(name)
                        + ",\"available\":" + HapticHttpServer.WaveformsJsonArray() + "}";

                    HapticHttpServer.WriteJson(context, 404, error);
                    return;
                }

                this._raiseWaveform(name);
                HapticHttpServer.WriteStatusOnly(context, 204);
                return;
            }

            HapticHttpServer.WriteJson(context, 404, "{\"error\":\"not found\",\"path\":" + HapticHttpServer.JsonString(path) + "}");
        }

        // Answers 405 and returns false when the request verb is not one of the accepted ones.
        private static Boolean RequireMethod(HttpListenerContext context, params String[] acceptedMethods)
        {
            foreach (var method in acceptedMethods)
            {
                if (context.Request.HttpMethod.Equals(method, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            var allowed = String.Join(", ", acceptedMethods);

            context.Response.AddHeader("Allow", allowed);
            HapticHttpServer.WriteJson(
                context,
                405,
                "{\"error\":\"method not allowed\",\"allowed\":" + HapticHttpServer.JsonString(allowed) + "}");
            return false;
        }

        private static String WaveformsJsonArray()
        {
            var json = new StringBuilder("[");

            for (var i = 0; i < HapticWaveforms.Names.Length; i++)
            {
                if (i > 0)
                {
                    json.Append(',');
                }

                json.Append(HapticHttpServer.JsonString(HapticWaveforms.Names[i]));
            }

            return json.Append(']').ToString();
        }

        // Minimal JSON string escaping, enough to echo request-supplied values back safely.
        private static String JsonString(String value)
        {
            if (value == null)
            {
                return "null";
            }

            var json = new StringBuilder(value.Length + 2);
            json.Append('"');

            foreach (var c in value)
            {
                switch (c)
                {
                    case '"':
                        json.Append("\\\"");
                        break;
                    case '\\':
                        json.Append("\\\\");
                        break;
                    case '\b':
                        json.Append("\\b");
                        break;
                    case '\f':
                        json.Append("\\f");
                        break;
                    case '\n':
                        json.Append("\\n");
                        break;
                    case '\r':
                        json.Append("\\r");
                        break;
                    case '\t':
                        json.Append("\\t");
                        break;
                    default:
                        if (c < ' ' || c > '~')
                        {
                            json.Append("\\u").Append(((Int32)c).ToString("x4"));
                        }
                        else
                        {
                            json.Append(c);
                        }

                        break;
                }
            }

            return json.Append('"').ToString();
        }

        private static void WriteJson(HttpListenerContext context, Int32 statusCode, String json)
        {
            var body = Encoding.UTF8.GetBytes(json);

            context.Response.StatusCode = statusCode;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength64 = body.Length;

            // A HEAD response must not carry a body.
            if (!context.Request.HttpMethod.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.OutputStream.Write(body, 0, body.Length);
            }

            context.Response.Close();
        }

        private static void WriteStatusOnly(HttpListenerContext context, Int32 statusCode)
        {
            context.Response.StatusCode = statusCode;
            context.Response.ContentLength64 = 0;
            context.Response.Close();
        }

        private static void TryWriteStatusOnly(HttpListenerContext context, Int32 statusCode)
        {
            try
            {
                HapticHttpServer.WriteStatusOnly(context, statusCode);
            }
            catch (Exception)
            {
                // The response was most likely already sent, or the client is gone.
            }
        }
    }
}
