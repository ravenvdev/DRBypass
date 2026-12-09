using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace DRBypass
{
    /// <summary>
    /// Discord ve Roblox sureclerini izler. Bypass'siz acilan bir kopya (gorev cubugu,
    /// Windows acilisi, guncelleme sonrasi yeniden baslama, tarayici baglantisi) gorulurse
    /// kapatip ayni argumanlarla proxy ayariyla yeniden baslatir. Baska hicbir surece dokunmaz.
    /// </summary>
    internal sealed class Watcher : IDisposable
    {
        private const int TickMs = 700;
        private const int MaxRestartsPerWindow = 4;
        private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(2);

        private readonly int _port;
        private readonly object _gate = new object();
        private readonly Timer _timer;
        private int _busy;

        // Bizim baslattigimiz Roblox ve onun alt surecleri (guncelleyici dahil). pid -> son gorulme
        private readonly Dictionary<int, DateTime> _tracked = new Dictionary<int, DateTime>();
        // Incelenmis Discord surecleri. pid -> (yol, komut satiri)
        private readonly Dictionary<int, Tuple<string, string>> _discordSeen = new Dictionary<int, Tuple<string, string>>();
        private readonly Queue<DateTime> _discordRestarts = new Queue<DateTime>();
        private readonly Queue<DateTime> _robloxRestarts = new Queue<DateTime>();
        private DateTime _lastProtocolCheck = DateTime.MinValue;

        public bool DiscordRunning { get; private set; }
        public bool RobloxRunning { get; private set; }
        public event Action<string> Notify;
        public event Action StatusChanged;

        public Watcher(int port)
        {
            _port = port;
            _timer = new Timer(_ => Tick(), null, 500, TickMs);
        }

        public void LaunchDiscord(string args = "")
        {
            lock (_gate)
            {
                var running = FindDiscordMain();
                if (running != null && running.Item2.Contains(Apps.DiscordProxyFlag(_port)))
                {
                    // Zaten bypass ile acik: tekrar baslatmak pencereyi one getirir.
                    Apps.LaunchDiscord(_port, args);
                    return;
                }
                if (running != null) KillDiscord();
                Apps.LaunchDiscord(_port, args);
            }
        }

        public void LaunchRoblox(string args = "")
        {
            lock (_gate)
            {
                int pid = Apps.LaunchRoblox(_port, args);
                if (pid != 0) _tracked[pid] = DateTime.UtcNow;
            }
        }

        private void Tick()
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return;
            try
            {
                lock (_gate) TickLocked();
            }
            catch (Exception ex)
            {
                Log.Warn("Izleyici: " + ex.Message);
            }
            finally
            {
                Volatile.Write(ref _busy, 0);
            }
        }

        private void TickLocked()
        {
            var snap = Native.Snapshot();
            var now = DateTime.UtcNow;
            var alive = new HashSet<int>(snap.Select(p => p.Pid));

            // --- Roblox: bizim agacimizdaki surecleri takip et ---
            for (int pass = 0; pass < 3; pass++)
                foreach (var p in snap)
                    if (!_tracked.ContainsKey(p.Pid) && _tracked.ContainsKey(p.ParentPid))
                        _tracked[p.Pid] = now;
            foreach (var pid in _tracked.Keys.ToList())
            {
                if (alive.Contains(pid)) _tracked[pid] = now;
                else if (now - _tracked[pid] > TimeSpan.FromMinutes(2)) _tracked.Remove(pid);
            }

            bool robloxRunning = false;
            foreach (var p in snap.Where(p => p.Name.Equals(Apps.RobloxExeName, StringComparison.OrdinalIgnoreCase)))
            {
                robloxRunning = true;
                if (_tracked.ContainsKey(p.Pid)) continue;
                RestartRoblox(p.Pid);
            }

            // --- Discord: ana surec --proxy-server bayragini tasimiyorsa yeniden baslat ---
            foreach (var pid in _discordSeen.Keys.ToList())
                if (!alive.Contains(pid)) _discordSeen.Remove(pid);

            Tuple<string, string> unbypassedMain = null;
            bool discordRunning = false;
            foreach (var p in snap.Where(p => p.Name.Equals(Apps.DiscordExeName, StringComparison.OrdinalIgnoreCase)))
            {
                if (!_discordSeen.TryGetValue(p.Pid, out var info))
                {
                    info = Native.GetPathAndCommandLine(p.Pid) ?? Tuple.Create("", "");
                    _discordSeen[p.Pid] = info;
                    if (IsDiscordMain(info) && !info.Item2.Contains(Apps.DiscordProxyFlag(_port)))
                        unbypassedMain = info;
                }
                if (IsDiscordMain(info)) discordRunning = true;
            }
            if (unbypassedMain != null) RestartDiscord(unbypassedMain.Item2);

            if (discordRunning != DiscordRunning || robloxRunning != RobloxRunning)
            {
                DiscordRunning = discordRunning;
                RobloxRunning = robloxRunning;
                StatusChanged?.Invoke();
            }

            if (now - _lastProtocolCheck > TimeSpan.FromSeconds(10))
            {
                _lastProtocolCheck = now;
                Integration.EnsureRobloxProtocol();
            }
        }

        private static bool IsDiscordMain(Tuple<string, string> info) =>
            Apps.IsDiscordAppPath(info.Item1) && info.Item2.IndexOf("--type=", StringComparison.OrdinalIgnoreCase) < 0;

        private Tuple<string, string> FindDiscordMain()
        {
            foreach (var p in Native.Snapshot().Where(p => p.Name.Equals(Apps.DiscordExeName, StringComparison.OrdinalIgnoreCase)))
            {
                var info = Native.GetPathAndCommandLine(p.Pid);
                if (info != null && IsDiscordMain(info)) return info;
            }
            return null;
        }

        private bool AllowRestart(Queue<DateTime> q, string app)
        {
            var now = DateTime.UtcNow;
            while (q.Count > 0 && now - q.Peek() > RestartWindow) q.Dequeue();
            if (q.Count >= MaxRestartsPerWindow)
            {
                Log.Warn($"{app} cok sik yeniden basladi, bir sure dokunulmayacak");
                return false;
            }
            q.Enqueue(now);
            return true;
        }

        private void RestartDiscord(string commandLine)
        {
            if (!AllowRestart(_discordRestarts, "Discord")) return;
            string args = Native.StripExe(commandLine);
            Log.Info("Bypass'siz Discord yakalandi, yeniden baslatiliyor");
            KillDiscord();
            Apps.LaunchDiscord(_port, args);
            Notify?.Invoke("Discord bypass ile yeniden başlatıldı");
        }

        private void KillDiscord()
        {
            var procs = new List<Process>();
            foreach (var p in Native.Snapshot().Where(p => p.Name.Equals(Apps.DiscordExeName, StringComparison.OrdinalIgnoreCase)))
            {
                if (!_discordSeen.TryGetValue(p.Pid, out var info))
                    info = Native.GetPathAndCommandLine(p.Pid) ?? Tuple.Create("", "");
                if (!Apps.IsUnderDiscordRoot(info.Item1)) continue;
                try { procs.Add(Process.GetProcessById(p.Pid)); } catch { }
            }
            foreach (var pr in procs)
                try { pr.Kill(); } catch { }
            foreach (var pr in procs)
                try { pr.WaitForExit(5000); } catch { }
            _discordSeen.Clear();
        }

        private void RestartRoblox(int pid)
        {
            if (!AllowRestart(_robloxRestarts, "Roblox"))
            {
                _tracked[pid] = DateTime.UtcNow; // dongu olmasin diye birak
                return;
            }
            var info = Native.GetPathAndCommandLine(pid);
            string args = info == null ? "" : Native.StripExe(info.Item2);
            Log.Info("Bypass'siz Roblox yakalandi, yeniden baslatiliyor");
            try
            {
                var pr = Process.GetProcessById(pid);
                pr.Kill();
                pr.WaitForExit(5000);
            }
            catch { }
            int np = Apps.LaunchRoblox(_port, args);
            if (np != 0) _tracked[np] = DateTime.UtcNow;
            Notify?.Invoke("Roblox bypass ile yeniden başlatıldı");
        }

        public void Dispose() => _timer.Dispose();
    }
}
