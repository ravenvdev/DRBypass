using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DRBypass
{
    /// <summary>
    /// Tarayicilar icin Windows "kurulum betigi" (PAC) ayari. PAC sadece Discord/Roblox alan
    /// adlarini yerel proxy'ye, digerlerini DIRECT gonderir. Program kapaninca onceki ayar geri
    /// yuklenir. Program cokse bile PAC adresine ulasilamayan tarayicilar dogrudan baglanir.
    /// </summary>
    internal static class SystemProxy
    {
        private const int INTERNET_OPTION_PER_CONNECTION_OPTION = 75;
        private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
        private const int INTERNET_OPTION_REFRESH = 37;

        private const int INTERNET_PER_CONN_FLAGS = 1;
        private const int INTERNET_PER_CONN_PROXY_SERVER = 2;
        private const int INTERNET_PER_CONN_AUTOCONFIG_URL = 4;

        private const int PROXY_TYPE_DIRECT = 0x1;
        private const int PROXY_TYPE_PROXY = 0x2;
        private const int PROXY_TYPE_AUTO_PROXY_URL = 0x4;

        private const string SettingsKey = @"Software\DRBypass";
        private static readonly string BackupFile = Path.Combine(Log.Dir, "proxy-backup.txt");

        [DllImport("wininet.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool InternetSetOptionW(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        [DllImport("wininet.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool InternetQueryOptionW(IntPtr hInternet, int dwOption, IntPtr lpBuffer, ref int lpdwBufferLength);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        public static string PacUrl(int port) => $"http://127.0.0.1:{port}/proxy.pac";

        public static bool BrowserEnabled
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(SettingsKey))
                    return !(k?.GetValue("Browser") is int v) || v != 0;
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(SettingsKey))
                    k.SetValue("Browser", value ? 1 : 0, RegistryValueKind.DWord);
            }
        }

        /// <summary>Kullanicinin onceden elle ayarladigi proxy (PAC'te diger siteler icin zincirlenir).</summary>
        public static string UpstreamProxy { get; private set; }

        public static void Enable(int port)
        {
            var cur = Query();
            bool alreadyOurs = cur.Item2 != null && cur.Item2.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase)
                                                 && cur.Item2.EndsWith("/proxy.pac", StringComparison.OrdinalIgnoreCase);
            if (!alreadyOurs)
            {
                Directory.CreateDirectory(Log.Dir);
                File.WriteAllLines(BackupFile, new[] { cur.Item1.ToString(), cur.Item2 ?? "", cur.Item3 ?? "" });
            }
            var backup = ReadBackup();
            UpstreamProxy = backup != null && (backup.Item1 & PROXY_TYPE_PROXY) != 0 && IsSimpleHostPort(backup.Item3)
                ? backup.Item3 : null;

            Set(PROXY_TYPE_DIRECT | PROXY_TYPE_AUTO_PROXY_URL, PacUrl(port));
            Log.Info("Tarayici PAC ayari acildi: " + PacUrl(port));
        }

        /// <summary>Onceki ayari geri yukler. PAC bizim degilse dokunmaz.</summary>
        public static void Disable()
        {
            var cur = Query();
            bool ours = cur.Item2 != null && cur.Item2.EndsWith("/proxy.pac", StringComparison.OrdinalIgnoreCase)
                                         && cur.Item2.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase);
            if (!ours) return;
            var b = ReadBackup();
            // Sadece bizim degistirdigimiz alanlari (bayraklar + PAC adresi) geri yaz.
            if (b != null) Set(b.Item1, b.Item2);
            else Set(PROXY_TYPE_DIRECT, "");
            try { File.Delete(BackupFile); } catch { }
            Log.Info("Tarayici PAC ayari geri alindi");
        }

        private static bool IsSimpleHostPort(string s) =>
            !string.IsNullOrEmpty(s) && s.IndexOf('=') < 0 && s.IndexOf(';') < 0 && s.IndexOf(':') > 0;

        private static Tuple<int, string, string> ReadBackup()
        {
            try
            {
                if (!File.Exists(BackupFile)) return null;
                var l = File.ReadAllLines(BackupFile);
                if (l.Length < 3 || !int.TryParse(l[0], out int flags)) return null;
                return Tuple.Create(flags, l[1], l[2]);
            }
            catch { return null; }
        }

        // INTERNET_PER_CONN_OPTION: { DWORD dwOption; union { DWORD; LPWSTR; FILETIME } Value; }
        private static int OptSize => IntPtr.Size == 8 ? 16 : 12;
        private static int ValOff => IntPtr.Size == 8 ? 8 : 4;
        // INTERNET_PER_CONN_OPTION_LIST: { DWORD dwSize; LPWSTR pszConnection; DWORD dwOptionCount; DWORD dwOptionError; LPINTERNET_PER_CONN_OPTIONW pOptions; }
        private static int ListSize => IntPtr.Size == 8 ? 32 : 20;

        private static IntPtr BuildList(IntPtr options, int count)
        {
            IntPtr list = Marshal.AllocHGlobal(ListSize);
            int p = 0;
            Marshal.WriteInt32(list, p, ListSize); p += IntPtr.Size == 8 ? 8 : 4;
            Marshal.WriteIntPtr(list, p, IntPtr.Zero); p += IntPtr.Size; // LAN baglantisi
            Marshal.WriteInt32(list, p, count); p += 4;
            Marshal.WriteInt32(list, p, 0); p += 4;
            Marshal.WriteIntPtr(list, p, options);
            return list;
        }

        /// <summary>Doner: (bayraklar, autoconfig url, proxy sunucu).</summary>
        private static Tuple<int, string, string> Query()
        {
            IntPtr opts = Marshal.AllocHGlobal(OptSize * 3);
            for (int i = 0; i < OptSize * 3; i++) Marshal.WriteByte(opts, i, 0);
            Marshal.WriteInt32(opts, 0, INTERNET_PER_CONN_FLAGS);
            Marshal.WriteInt32(opts, OptSize, INTERNET_PER_CONN_AUTOCONFIG_URL);
            Marshal.WriteInt32(opts, OptSize * 2, INTERNET_PER_CONN_PROXY_SERVER);
            IntPtr list = BuildList(opts, 3);
            try
            {
                int size = ListSize;
                if (!InternetQueryOptionW(IntPtr.Zero, INTERNET_OPTION_PER_CONNECTION_OPTION, list, ref size))
                    return Tuple.Create(PROXY_TYPE_DIRECT, (string)null, (string)null);
                int flags = Marshal.ReadInt32(opts, ValOff);
                string url = TakeString(Marshal.ReadIntPtr(opts, OptSize + ValOff));
                string server = TakeString(Marshal.ReadIntPtr(opts, OptSize * 2 + ValOff));
                return Tuple.Create(flags, url, server);
            }
            finally
            {
                Marshal.FreeHGlobal(list);
                Marshal.FreeHGlobal(opts);
            }
        }

        private static string TakeString(IntPtr p)
        {
            if (p == IntPtr.Zero) return null;
            string s = Marshal.PtrToStringUni(p);
            GlobalFree(p);
            return s;
        }

        private static void Set(int flags, string autoConfigUrl, string proxyServer = null)
        {
            int count = proxyServer == null ? 2 : 3;
            IntPtr opts = Marshal.AllocHGlobal(OptSize * count);
            for (int i = 0; i < OptSize * count; i++) Marshal.WriteByte(opts, i, 0);
            IntPtr urlPtr = Marshal.StringToHGlobalUni(autoConfigUrl ?? "");
            IntPtr srvPtr = proxyServer == null ? IntPtr.Zero : Marshal.StringToHGlobalUni(proxyServer);
            Marshal.WriteInt32(opts, 0, INTERNET_PER_CONN_FLAGS);
            Marshal.WriteInt32(opts, ValOff, flags);
            Marshal.WriteInt32(opts, OptSize, INTERNET_PER_CONN_AUTOCONFIG_URL);
            Marshal.WriteIntPtr(opts, OptSize + ValOff, urlPtr);
            if (proxyServer != null)
            {
                Marshal.WriteInt32(opts, OptSize * 2, INTERNET_PER_CONN_PROXY_SERVER);
                Marshal.WriteIntPtr(opts, OptSize * 2 + ValOff, srvPtr);
            }
            IntPtr list = BuildList(opts, count);
            try
            {
                if (!InternetSetOptionW(IntPtr.Zero, INTERNET_OPTION_PER_CONNECTION_OPTION, list, ListSize))
                    Log.Warn("InternetSetOption hata: " + Marshal.GetLastWin32Error());
                InternetSetOptionW(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
                InternetSetOptionW(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
            }
            finally
            {
                Marshal.FreeHGlobal(list);
                Marshal.FreeHGlobal(opts);
                Marshal.FreeHGlobal(urlPtr);
                if (srvPtr != IntPtr.Zero) Marshal.FreeHGlobal(srvPtr);
            }
        }
    }
}
