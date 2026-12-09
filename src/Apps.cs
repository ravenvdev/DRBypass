using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace DRBypass
{
    /// <summary>Discord ve Roblox'u bulur ve proxy ayariyla baslatir.</summary>
    internal static class Apps
    {
        public static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string DiscordRoot = Path.Combine(LocalAppData, "Discord");
        public static readonly string RobloxVersions = Path.Combine(LocalAppData, "Roblox", "Versions");

        public const string DiscordExeName = "Discord.exe";
        public const string RobloxExeName = "RobloxPlayerBeta.exe";

        public static string ProxyUrl(int port) => $"http://127.0.0.1:{port}";
        public static string DiscordProxyFlag(int port) => $"--proxy-server={ProxyUrl(port)}";

        /// <summary>
        /// En yeni app-x.y.z\Discord.exe. Kok dizindeki Discord.exe sadece baslaticidir ve
        /// ortam degiskenlerini aktarmaz, o yuzden dogrudan uygulama exe'si kullanilir.
        /// </summary>
        public static string FindDiscordExe()
        {
            if (!Directory.Exists(DiscordRoot)) return null;
            return Directory.GetDirectories(DiscordRoot, "app-*")
                .Select(d => new { Dir = d, Ver = ParseVersion(Path.GetFileName(d).Substring(4)) })
                .Where(x => x.Ver != null && File.Exists(Path.Combine(x.Dir, DiscordExeName)))
                .OrderByDescending(x => x.Ver)
                .Select(x => Path.Combine(x.Dir, DiscordExeName))
                .FirstOrDefault();
        }

        public static string FindRobloxExe()
        {
            if (!Directory.Exists(RobloxVersions)) return null;
            return Directory.GetDirectories(RobloxVersions, "version-*")
                .Select(d => Path.Combine(d, RobloxExeName))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }

        public static bool IsDiscordAppPath(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            string dir = Path.GetDirectoryName(exePath) ?? "";
            return dir.StartsWith(DiscordRoot, StringComparison.OrdinalIgnoreCase) &&
                   Path.GetFileName(dir).StartsWith("app-", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsUnderDiscordRoot(string exePath) =>
            !string.IsNullOrEmpty(exePath) && exePath.StartsWith(DiscordRoot + "\\", StringComparison.OrdinalIgnoreCase);

        /// <summary>Discord'u proxy ile baslatir. extraArgs icindeki eski --proxy-server atilir.</summary>
        public static int LaunchDiscord(int port, string extraArgs)
        {
            string exe = FindDiscordExe();
            if (exe == null)
            {
                Log.Warn("Discord kurulu degil");
                return 0;
            }
            string args = Regex.Replace(extraArgs ?? "", @"--proxy-server=\S+", "").Trim();
            string full = (DiscordProxyFlag(port) + " " + args).Trim();
            Log.Info($"Discord baslatiliyor: {exe} {full}");
            return Native.StartProcess(exe, full, Path.GetDirectoryName(exe), ProxyEnv(port));
        }

        public static int LaunchRoblox(int port, string args)
        {
            string exe = FindRobloxExe();
            if (exe == null)
            {
                Log.Warn("Roblox kurulu degil");
                return 0;
            }
            Log.Info($"Roblox baslatiliyor: {exe} {(string.IsNullOrEmpty(args) ? "" : "(argumanli)")}");
            return Native.StartProcess(exe, args ?? "", Path.GetDirectoryName(exe), ProxyEnv(port));
        }

        /// <summary>
        /// Discord'un guncelleyicisi (Rust/reqwest) ve Roblox (libcurl) bu degiskenleri okur.
        /// Sadece baslatilan surece verilir, sistem geneline yazilmaz.
        /// </summary>
        private static Dictionary<string, string> ProxyEnv(int port)
        {
            string url = ProxyUrl(port);
            return new Dictionary<string, string>
            {
                ["HTTPS_PROXY"] = url,
                ["HTTP_PROXY"] = url,
                ["ALL_PROXY"] = url,
                ["NO_PROXY"] = "localhost,127.0.0.1,::1",
            };
        }

        private static Version ParseVersion(string s) => Version.TryParse(s, out var v) ? v : null;
    }
}
