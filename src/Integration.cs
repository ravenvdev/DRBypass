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

        private const string TaskName = "DRBypass";
        private static bool? _autostartCache;

        /// <summary>Run kaydi veya zamanlanmis gorev varsa acik sayilir.</summary>
        public static bool IsAutostartEnabled()
        {
            if (_autostartCache.HasValue) return _autostartCache.Value;
            bool run;
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                run = k?.GetValue(RunValue) is string v && v.IndexOf(ExePath, StringComparison.OrdinalIgnoreCase) >= 0;
            _autostartCache = run || TaskExists();
            return _autostartCache.Value;
        }

        /// <summary>
        /// Iki yol birden kullanilir: Gorev Zamanlayici (oturum acilinca) ve yedek olarak Run kaydi.
        /// Windows bazen Run kayitlarini sessizce atliyor; gorev bundan etkilenmez. Ikisi birden
        /// calisirsa ikinci kopya mutex nedeniyle hemen kapanir.
        /// </summary>
        public static void SetAutostart(bool enabled)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) k.SetValue(RunValue, $"\"{ExePath}\" --autostart");
                else if (k.GetValue(RunValue) != null) k.DeleteValue(RunValue);
            }
            bool taskOk = enabled ? CreateTask() : DeleteTask();
            _autostartCache = null;
            Log.Info($"Otomatik baslatma: {(enabled ? "acik" : "kapali")} (gorev: {(taskOk ? "tamam" : "HATA")})");
        }

        /// <summary>Otomatik baslatma aciksa gorevi bu exe yoluyla yeniler (eski surumlerden gecis icin).</summary>
        public static void RefreshAutostart()
        {
            if (IsAutostartEnabled()) SetAutostart(true);
        }

        private static bool TaskExists() => RunSchtasks($"/Query /TN \"{TaskName}\"") == 0;

        private static bool DeleteTask() => !TaskExists() || RunSchtasks($"/Delete /TN \"{TaskName}\" /F") == 0;

        private static bool CreateTask()
        {
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            string esc(string s) => System.Security.SecurityElement.Escape(s);
            string xml =
$@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>DR Bypass: Discord ve Roblox icin yerel baglanti yardimcisi</Description></RegistrationInfo>
  <Triggers>
    <LogonTrigger><Enabled>true</Enabled><UserId>{esc(user)}</UserId></LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author""><UserId>{esc(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>5</Priority>
    <StartWhenAvailable>true</StartWhenAvailable>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{esc(ExePath)}</Command>
      <Arguments>--autostart</Arguments>
      <WorkingDirectory>{esc(System.IO.Path.GetDirectoryName(ExePath))}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
            string file = System.IO.Path.Combine(Log.Dir, "task.xml");
            try
            {
                System.IO.Directory.CreateDirectory(Log.Dir);
                System.IO.File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
                return RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F") == 0;
            }
            catch (Exception ex)
            {
                Log.Warn("Gorev olusturulamadi: " + ex.Message);
                return false;
            }
            finally
            {
                try { System.IO.File.Delete(file); } catch { }
            }
        }

        private static int RunSchtasks(string args)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);
                    if (p.ExitCode != 0 && !args.StartsWith("/Query")) Log.Warn($"schtasks {args.Split(' ')[0]}: {err.Trim()}");
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("schtasks calistirilamadi: " + ex.Message);
                return -1;
            }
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
