using System;
using Microsoft.Win32;

namespace DRBypass
{
    /// <summary>Windows acilisinda baslatma ve roblox:// baglanti yonlendirmesi (sadece HKCU, yonetici gerekmez).</summary>
    internal static class Integration
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "DRBypass";
        private static readonly string[] RobloxSchemes = { "roblox-player", "roblox" };

        public static string ExePath => System.Reflection.Assembly.GetExecutingAssembly().Location;

        public static bool IsAutostartEnabled()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                var v = k?.GetValue(RunValue) as string;
                return v != null && v.IndexOf(ExePath, StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        public static void SetAutostart(bool enabled)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) k.SetValue(RunValue, $"\"{ExePath}\" --autostart");
                else if (k.GetValue(RunValue) != null) k.DeleteValue(RunValue);
            }
            Log.Info("Otomatik baslatma: " + (enabled ? "acik" : "kapali"));
        }

        private static string OurRobloxCommand => $"\"{ExePath}\" --roblox \"%1\"";

        /// <summary>
        /// roblox-player:// ve roblox:// baglantilarini bu programa yonlendirir.
        /// Roblox her guncellemede bunu kendine geri yazar; izleyici periyodik olarak duzeltir.
        /// </summary>
        public static void EnsureRobloxProtocol()
        {
            if (Apps.FindRobloxExe() == null) return;
            foreach (var scheme in RobloxSchemes)
            {
                try
                {
                    using (var k = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{scheme}\shell\open\command"))
                    {
                        if (!string.Equals(k.GetValue(null) as string, OurRobloxCommand, StringComparison.OrdinalIgnoreCase))
                        {
                            k.SetValue(null, OurRobloxCommand);
                            Log.Info($"{scheme}:// bu programa yonlendirildi");
                        }
                    }
                    using (var root = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{scheme}"))
                    {
                        if (root.GetValue("URL Protocol") == null) root.SetValue("URL Protocol", "");
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn($"{scheme} protokolu yazilamadi: {ex.Message}");
                }
            }
        }

        /// <summary>roblox:// baglantilarini tekrar dogrudan Roblox'a verir.</summary>
        public static void RestoreRobloxProtocol()
        {
            string roblox = Apps.FindRobloxExe();
            if (roblox == null) return;
            foreach (var scheme in RobloxSchemes)
            {
                try
                {
                    using (var k = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{scheme}\shell\open\command"))
                        k.SetValue(null, $"\"{roblox}\" %1");
                }
                catch (Exception ex)
                {
                    Log.Warn($"{scheme} geri alinamadi: {ex.Message}");
                }
            }
            Log.Info("roblox:// baglantilari Roblox'a geri verildi");
        }
    }
}
