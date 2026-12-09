using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DRBypass
{
    /// <summary>
    /// 127.0.0.1 uzerinde calisan HTTP CONNECT proxy. Sadece Discord ve Roblox bu proxy'ye
    /// yonlendirilir. Engelli alan adlarinda TLS ClientHello bolunur; diger alan adlari
    /// (odeme sayfalari, Stripe, banka 3DS vb.) oldugu gibi gecer.
    /// </summary>
    internal sealed class ProxyServer
    {
        // Bu son eklerle biten alan adlarinda her zaman TLS kaydi bolunur.
        internal static readonly string[] SplitSuffixes =
        {
            "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media",
            "discordcdn.com", "discord.dev", "discord.new", "discord.gift", "discordstatus.com",
            "dis.gd", "discord.co", "discordsays.com", "discord.store", "discord.tools",
            "discordactivities.com", "discord.design", "discordmerch.com", "discordpartygames.com",
            "roblox.com", "rbxcdn.com", "rbx.com", "robloxlabs.com", "roblox.qq.com", "rbxinfra.com",
        };

        private const int ConnectTimeoutMs = 7000;
        private const int FirstByteTimeoutMs = 8000;
        private const int BufferSize = 64 * 1024;

        private readonly DohResolver _dns = new DohResolver();
        // Listede olmayip ilk denemede RST alan alan adlari burada ogrenilir.
        private readonly ConcurrentDictionary<string, bool> _learned = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private int _active;

        public int Port { get; private set; }
        public int ActiveConnections => Volatile.Read(ref _active);

        public void Start(int preferredPort)
        {
            for (int p = preferredPort; p < preferredPort + 20; p++)
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, p);
                    l.Start(512);
                    _listener = l;
                    Port = p;
                    break;
                }
                catch (SocketException)
                {
                    // Port dolu, sonrakini dene.
                }
            }
            if (_listener == null) throw new InvalidOperationException("Bos port bulunamadi");

            _cts = new CancellationTokenSource();
            Task.Run(AcceptLoop);
            Log.Info($"Proxy 127.0.0.1:{Port} uzerinde dinliyor");
        }

        public void Stop()
        {
            try { _cts?.Cancel(); _listener?.Stop(); } catch { }
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { return; }
                catch (Exception ex) { Log.Warn("Accept: " + ex.Message); await Task.Delay(100).ConfigureAwait(false); continue; }
                _ = Task.Run(() => HandleClient(client));
            }
        }

        private static bool ShouldSplit(string host) =>
            SplitSuffixes.Any(s => host.Equals(s, StringComparison.OrdinalIgnoreCase) ||
                                   host.EndsWith("." + s, StringComparison.OrdinalIgnoreCase));

        private async Task HandleClient(TcpClient client)
        {
            Interlocked.Increment(ref _active);
            TcpClient upstream = null;
            string target = "?";
            try
            {
                client.NoDelay = true;
                var cs = client.GetStream();

                var head = await ReadHeader(cs).ConfigureAwait(false);
                if (head == null) return;
                string headerText = Encoding.ASCII.GetString(head.Item1, 0, head.Item2);
                int lineEnd = headerText.IndexOf("\r\n", StringComparison.Ordinal);
                string[] reqLine = headerText.Substring(0, lineEnd).Split(' ');
                if (reqLine.Length < 3) return;
                byte[] leftover = head.Item3;

                if (reqLine[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                {
                    target = reqLine[1];
                    var (host, port) = SplitHostPort(target, 443);
                    await HandleConnect(cs, client.Client, host, port, leftover, u => upstream = u).ConfigureAwait(false);
                }
                else if (reqLine[1].StartsWith("/"))
                {
                    target = reqLine[1];
                    await ServeLocal(cs, reqLine[1]).ConfigureAwait(false);
                }
                else
                {
                    target = reqLine[1];
                    await HandlePlainHttp(cs, client.Client, reqLine, headerText, lineEnd, leftover, u => upstream = u).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
            {
                // Normal baglanti kapanmasi.
            }
            catch (Exception ex)
            {
                Log.Warn($"{target}: {ex.GetBaseException().Message}");
            }
            finally
            {
                try { upstream?.Close(); } catch { }
                try { client.Close(); } catch { }
                Interlocked.Decrement(ref _active);
            }
        }

        private async Task HandleConnect(NetworkStream cs, Socket clientSock, string host, int port, byte[] leftover, Action<TcpClient> setUpstream)
        {
            var ips = await _dns.ResolveAsync(host).ConfigureAwait(false);
            var up = await ConnectAny(ips, port).ConfigureAwait(false);
            if (up == null)
            {
                Log.Warn($"Baglanilamadi: {host}:{port}");
                await WriteAscii(cs, "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n").ConfigureAwait(false);
                return;
            }
            setUpstream(up);
            await WriteAscii(cs, "HTTP/1.1 200 Connection established\r\n\r\n").ConfigureAwait(false);

            // Istemcinin ilk mesajini (TLS ClientHello) tam olarak oku.
            byte[] first = await ReadFirstMessage(cs, leftover).ConfigureAwait(false);
            if (first == null) return;
            bool isTls = TlsSplit.LooksLikeTls(first, first.Length);
            bool split = isTls && (ShouldSplit(host) || _learned.ContainsKey(host));

            var us = up.GetStream();
            await SendFirst(us, first, host, split).ConfigureAwait(false);

            if (isTls && !split)
            {
                // Listede olmayan alan adi: sunucu cevap vermeden RST gelirse bolerek tekrar dene.
                var resp = await ReadWithTimeout(us, FirstByteTimeoutMs).ConfigureAwait(false);
                if (resp.Item1 == ReadResult.Failed)
                {
                    Log.Info($"{host} engelli gorunuyor, TLS bolme ile tekrar deneniyor");
                    try { up.Close(); } catch { }
                    up = await ConnectAny(ips, port).ConfigureAwait(false);
                    if (up == null) return;
                    setUpstream(up);
                    us = up.GetStream();
                    await SendFirst(us, first, host, true).ConfigureAwait(false);
                    resp = await ReadWithTimeout(us, FirstByteTimeoutMs).ConfigureAwait(false);
                    if (resp.Item1 == ReadResult.Data) _learned[host] = true;
                }
                if (resp.Item1 == ReadResult.Failed) return;
                if (resp.Item1 == ReadResult.Data)
                    await cs.WriteAsync(resp.Item2, 0, resp.Item2.Length).ConfigureAwait(false);
            }

            await Pump(cs, us, up.Client, clientSock).ConfigureAwait(false);
        }

        private async Task HandlePlainHttp(NetworkStream cs, Socket clientSock, string[] reqLine, string headerText, int lineEnd, byte[] leftover, Action<TcpClient> setUpstream)
        {
            if (!Uri.TryCreate(reqLine[1], UriKind.Absolute, out var uri) || uri.Scheme != "http")
            {
                await WriteAscii(cs, "HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n").ConfigureAwait(false);
                return;
            }
            var ips = await _dns.ResolveAsync(uri.Host).ConfigureAwait(false);
            var up = await ConnectAny(ips, uri.Port).ConfigureAwait(false);
            if (up == null)
            {
                await WriteAscii(cs, "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n").ConfigureAwait(false);
                return;
            }
            setUpstream(up);

            // Mutlak URL'yi yol bicimine cevir, proxy basliklarini at, tek istek/baglanti.
            var sb = new StringBuilder();
            sb.Append(reqLine[0]).Append(' ').Append(uri.PathAndQuery).Append(' ').Append(reqLine[2]).Append("\r\n");
            foreach (var line in headerText.Substring(lineEnd + 2).Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                if (line.Length == 0) continue;
                if (line.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase)) continue;
                sb.Append(line).Append("\r\n");
            }
            sb.Append("Connection: close\r\n\r\n");

            var us = up.GetStream();
            var hb = Encoding.ASCII.GetBytes(sb.ToString());
            await us.WriteAsync(hb, 0, hb.Length).ConfigureAwait(false);
            if (leftover.Length > 0) await us.WriteAsync(leftover, 0, leftover.Length).ConfigureAwait(false);
            await Pump(cs, us, up.Client, clientSock).ConfigureAwait(false);
        }

        /// <summary>Tarayicilar icin PAC betigi: sadece Discord/Roblox proxy'ye, gerisi DIRECT.</summary>
        public string BuildPac()
        {
            string other = SystemProxy.UpstreamProxy != null ? $"PROXY {SystemProxy.UpstreamProxy}; DIRECT" : "DIRECT";
            var list = string.Join(",", SplitSuffixes.Select(d => "\"" + d + "\""));
            return "function FindProxyForURL(url, host) {\n" +
                   "  host = host.toLowerCase();\n" +
                   $"  var d = [{list}];\n" +
                   "  for (var i = 0; i < d.length; i++) {\n" +
                   $"    if (host == d[i] || dnsDomainIs(host, \".\" + d[i])) return \"PROXY 127.0.0.1:{Port}; DIRECT\";\n" +
                   "  }\n" +
                   $"  return \"{other}\";\n" +
                   "}\n";
        }

        private async Task ServeLocal(NetworkStream cs, string path)
        {
            if (path.Split('?')[0].Equals("/proxy.pac", StringComparison.OrdinalIgnoreCase))
            {
                var body = Encoding.ASCII.GetBytes(BuildPac());
                await WriteAscii(cs, "HTTP/1.1 200 OK\r\nContent-Type: application/x-ns-proxy-autoconfig\r\n" +
                                     $"Cache-Control: no-cache\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                await cs.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
                return;
            }
            await WriteAscii(cs, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
        }

        private static async Task SendFirst(NetworkStream us, byte[] first, string host, bool split)
        {
            if (!split)
            {
                await us.WriteAsync(first, 0, first.Length).ConfigureAwait(false);
                return;
            }
            var parts = TlsSplit.Split(first, first.Length, host);
            for (int i = 0; i < parts.Count; i++)
            {
                await us.WriteAsync(parts[i].Array, parts[i].Offset, parts[i].Count).ConfigureAwait(false);
                await us.FlushAsync().ConfigureAwait(false);
                if (i < parts.Count - 1) await Task.Delay(5).ConfigureAwait(false);
            }
        }

        private enum ReadResult { Data, Failed }

        private static async Task<Tuple<ReadResult, byte[]>> ReadWithTimeout(NetworkStream s, int timeoutMs)
        {
            var buf = new byte[BufferSize];
            var readTask = s.ReadAsync(buf, 0, buf.Length);
            var done = await Task.WhenAny(readTask, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (done != readTask)
            {
                // Cevap gecikiyor ama baglanti acik: engel degil, normal akisa devam et.
                // Bekleyen okuma kaybolmasin diye sonucu Pump yerine burada bekleriz.
                try
                {
                    int late = await readTask.ConfigureAwait(false);
                    if (late <= 0) return Tuple.Create(ReadResult.Failed, (byte[])null);
                    var data = new byte[late];
                    Buffer.BlockCopy(buf, 0, data, 0, late);
                    return Tuple.Create(ReadResult.Data, data);
                }
                catch { return Tuple.Create(ReadResult.Failed, (byte[])null); }
            }
            try
            {
                int n = await readTask.ConfigureAwait(false);
                if (n <= 0) return Tuple.Create(ReadResult.Failed, (byte[])null);
                var data = new byte[n];
                Buffer.BlockCopy(buf, 0, data, 0, n);
                return Tuple.Create(ReadResult.Data, data);
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException)
            {
                return Tuple.Create(ReadResult.Failed, (byte[])null);
            }
        }

        /// <summary>Iki yonlu kopyalama; bir taraf kapanirsa digerinin yazma yonunu kapatir.</summary>
        private static async Task Pump(NetworkStream client, NetworkStream upstream, Socket upSock, Socket clientSock)
        {
            var t1 = Copy(client, upstream, upSock);
            var t2 = Copy(upstream, client, clientSock);
            await Task.WhenAny(t1, t2).ConfigureAwait(false);
            // Biri bitti; digerine kisa sure taniyip kapat.
            var all = Task.WhenAll(t1, t2);
            await Task.WhenAny(all, Task.Delay(30000)).ConfigureAwait(false);
        }

        private static async Task Copy(NetworkStream from, NetworkStream to, Socket toSock)
        {
            var buf = new byte[BufferSize];
            try
            {
                int n;
                while ((n = await from.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
                    await to.WriteAsync(buf, 0, n).ConfigureAwait(false);
            }
            catch { }
            finally
            {
                try { toSock.Shutdown(SocketShutdown.Send); } catch { }
            }
        }

        private static async Task<TcpClient> ConnectAny(IPAddress[] ips, int port)
        {
            foreach (var ip in ips.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Concat(ips.Where(a => a.AddressFamily != AddressFamily.InterNetwork)))
            {
                var c = new TcpClient(ip.AddressFamily) { NoDelay = true };
                try
                {
                    var t = c.ConnectAsync(ip, port);
                    if (await Task.WhenAny(t, Task.Delay(ConnectTimeoutMs)).ConfigureAwait(false) == t)
                    {
                        await t.ConfigureAwait(false);
                        return c;
                    }
                    _ = t.ContinueWith(x => { var _e = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                }
                catch { }
                try { c.Close(); } catch { }
            }
            return null;
        }

        /// <summary>HTTP basligini okur. Doner: (buffer, baslik uzunlugu, artan baytlar).</summary>
        private static async Task<Tuple<byte[], int, byte[]>> ReadHeader(NetworkStream s)
        {
            var buf = new byte[16 * 1024];
            int len = 0;
            while (len < buf.Length)
            {
                var t = s.ReadAsync(buf, len, buf.Length - len);
                if (await Task.WhenAny(t, Task.Delay(15000)).ConfigureAwait(false) != t) return null;
                int n = await t.ConfigureAwait(false);
                if (n <= 0) return null;
                len += n;
                for (int i = Math.Max(0, len - n - 3); i <= len - 4; i++)
                {
                    if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                    {
                        int headLen = i + 4;
                        var rest = new byte[len - headLen];
                        Buffer.BlockCopy(buf, headLen, rest, 0, rest.Length);
                        return Tuple.Create(buf, headLen, rest);
                    }
                }
            }
            return null;
        }

        /// <summary>TLS ise ilk kaydin tamamini, degilse ilk gelen veriyi okur.</summary>
        private static async Task<byte[]> ReadFirstMessage(NetworkStream s, byte[] leftover)
        {
            var buf = new byte[BufferSize];
            int len = leftover.Length;
            Buffer.BlockCopy(leftover, 0, buf, 0, len);
            while (true)
            {
                if (len > 0)
                {
                    if (!TlsSplit.LooksLikeTls(buf, len) && len >= 3) break;
                    int need = TlsSplit.FullRecordLength(buf, len);
                    if (need > 0 && (len >= need || need > buf.Length)) break;
                }
                var t = s.ReadAsync(buf, len, buf.Length - len);
                if (await Task.WhenAny(t, Task.Delay(20000)).ConfigureAwait(false) != t)
                {
                    if (len > 0) break;
                    return null;
                }
                int n = await t.ConfigureAwait(false);
                if (n <= 0)
                {
                    if (len > 0) break;
                    return null;
                }
                len += n;
            }
            var result = new byte[len];
            Buffer.BlockCopy(buf, 0, result, 0, len);
            return result;
        }

        private static (string, int) SplitHostPort(string target, int defPort)
        {
            if (target.StartsWith("["))
            {
                int end = target.IndexOf(']');
                string h = target.Substring(1, end - 1);
                int p = defPort;
                if (end + 2 < target.Length && target[end + 1] == ':') int.TryParse(target.Substring(end + 2), out p);
                return (h, p);
            }
            int colon = target.LastIndexOf(':');
            if (colon > 0 && int.TryParse(target.Substring(colon + 1), out int port))
                return (target.Substring(0, colon), port);
            return (target, defPort);
        }

        private static Task WriteAscii(NetworkStream s, string text)
        {
            var b = Encoding.ASCII.GetBytes(text);
            return s.WriteAsync(b, 0, b.Length);
        }
    }
}
