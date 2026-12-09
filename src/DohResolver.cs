using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DRBypass
{
    /// <summary>
    /// DNS-over-HTTPS cozumleyici. ISS 53. portu ele gecirdigi icin (1.1.1.1 dahil)
    /// sistem DNS'i engellenen alan adlarina sahte IP doner; bu sinif dogrudan IP ile
    /// Cloudflare/Google DoH sunucularina HTTPS uzerinden sorar.
    /// </summary>
    internal sealed class DohResolver
    {
        private static readonly string[] Endpoints =
        {
            "https://1.1.1.1/dns-query?name={0}&type=A",
            "https://8.8.8.8/resolve?name={0}&type=A",
            "https://1.0.0.1/dns-query?name={0}&type=A",
            "https://8.8.4.4/resolve?name={0}&type=A",
        };

        private sealed class Entry
        {
            public IPAddress[] Addresses;
            public DateTime Expires;
        }

        private readonly HttpClient _http;
        private readonly ConcurrentDictionary<string, Entry> _cache = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Task<IPAddress[]>> _inflight = new ConcurrentDictionary<string, Task<IPAddress[]>>(StringComparer.OrdinalIgnoreCase);
        private int _preferred;

        public DohResolver()
        {
            var handler = new HttpClientHandler { UseProxy = false };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            _http.DefaultRequestHeaders.Add("Accept", "application/dns-json");
        }

        public Task<IPAddress[]> ResolveAsync(string host)
        {
            if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
                return Task.FromResult(new[] { ip });
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new[] { IPAddress.Loopback });

            if (_cache.TryGetValue(host, out var e) && e.Expires > DateTime.UtcNow)
                return Task.FromResult(e.Addresses);

            return _inflight.GetOrAdd(host, h =>
            {
                var t = LookupAsync(h);
                t.ContinueWith(_ => _inflight.TryRemove(h, out var _ignored));
                return t;
            });
        }

        private async Task<IPAddress[]> LookupAsync(string host)
        {
            int start = _preferred;
            for (int i = 0; i < Endpoints.Length; i++)
            {
                int idx = (start + i) % Endpoints.Length;
                try
                {
                    string url = string.Format(Endpoints[idx], Uri.EscapeDataString(host));
                    string json = await _http.GetStringAsync(url).ConfigureAwait(false);
                    var (addrs, ttl) = Parse(json);
                    if (addrs.Length > 0)
                    {
                        _preferred = idx;
                        _cache[host] = new Entry
                        {
                            Addresses = addrs,
                            Expires = DateTime.UtcNow.AddSeconds(Math.Max(60, Math.Min(ttl, 3600))),
                        };
                        return addrs;
                    }
                    // Kayit yok (NXDOMAIN vb.) - diger saglayiciyi da dene.
                }
                catch (Exception ex)
                {
                    Log.Warn($"DoH {host} saglayici {idx} hata: {ex.GetBaseException().Message}");
                }
            }

            // Tum DoH saglayicilari basarisiz: eski cache varsa onu kullan.
            if (_cache.TryGetValue(host, out var stale))
                return stale.Addresses;

            // Son care: sistem DNS'i (engelli olmayan alan adlari icin calisir).
            try
            {
                var sys = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
                return sys.Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).ToArray();
            }
            catch
            {
                return new IPAddress[0];
            }
        }

        private static (IPAddress[], int) Parse(string json)
        {
            var list = new List<IPAddress>();
            int ttl = 300;
            var root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (root != null && root.TryGetValue("Answer", out var ansObj) && ansObj is IEnumerable answers)
            {
                foreach (var a in answers)
                {
                    if (!(a is Dictionary<string, object> rec)) continue;
                    if (!rec.TryGetValue("type", out var type) || Convert.ToInt32(type) != 1) continue;
                    if (rec.TryGetValue("data", out var data) && IPAddress.TryParse(Convert.ToString(data), out var addr))
                    {
                        list.Add(addr);
                        if (rec.TryGetValue("TTL", out var t)) ttl = Math.Min(ttl, Convert.ToInt32(t));
                    }
                }
            }
            return (list.ToArray(), ttl);
        }
    }
}
