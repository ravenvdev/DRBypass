using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DRBypass
{
    internal static class Program
    {
        private const int PreferredPort = 18890;
        private static readonly string InstanceName = "DRBypass-" + Environment.UserName;

        [STAThread]
        private static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; // TLS 1.2 + 1.3
            ServicePointManager.DefaultConnectionLimit = 64;

            string command = BuildCommand(args);

            using (var mutex = new Mutex(true, @"Local\" + InstanceName, out bool isFirst))
            {
                if (!isFirst)
                {
                    // Zaten calisiyor: komutu ana kopyaya ilet.
                    if (command != null) SendToRunning(command);
                    return 0;
                }
                if (command != null && command.StartsWith("quit")) return 0; // calisan kopya yok
                return RunMain(args, command);
            }
        }

        /// <summary>Argumanlari ana kopyaya iletilecek komuta cevirir. Komut yoksa null.</summary>
        private static string BuildCommand(string[] args)
        {
            int i = Array.FindIndex(args, a => a.Equals("--roblox", StringComparison.OrdinalIgnoreCase));
            if (i >= 0) return "roblox\t" + (i + 1 < args.Length ? args[i + 1] : "");
            if (args.Any(a => a.Equals("--discord", StringComparison.OrdinalIgnoreCase))) return "discord\t";
            if (args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase))) return "quit\t";
            return null;
        }

        private static int RunMain(string[] args, string command)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => Log.Error("UI: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error("Beklenmeyen: " + e.ExceptionObject);
            TaskScheduler.UnobservedTaskException += (s, e) => e.SetObserved();

            Log.Info($"Basladi, surum {typeof(Program).Assembly.GetName().Version}, argumanlar: {string.Join(" ", args)}");

            var proxy = new ProxyServer();
            try
            {
                proxy.Start(PreferredPort);
            }
            catch (Exception ex)
            {
                Log.Error("Proxy baslatilamadi: " + ex.Message);
                MessageBox.Show("Yerel proxy başlatılamadı: " + ex.Message, "DR Bypass", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }

            bool manualStart = !args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase)) && command == null;
            if (manualStart && !Integration.IsAutostartEnabled())
                Integration.SetAutostart(true);
            else
                Task.Run(() => Integration.RefreshAutostart());
            Integration.EnsureRobloxProtocol();
            if (SystemProxy.BrowserEnabled) SystemProxy.Enable(proxy.Port);
            Application.ApplicationExit += (s, e) => SystemProxy.Disable();

            var watcher = new Watcher(proxy.Port);
            if (command != null) Execute(watcher, command);
            StartPipeServer(watcher);

            Application.Run(new TrayApp(proxy, watcher, manualStart));
            return 0;
        }

        private static void Execute(Watcher watcher, string command)
        {
            var parts = command.Split(new[] { '\t' }, 2);
            string arg = parts.Length > 1 ? parts[1] : "";
            switch (parts[0])
            {
                case "roblox":
                    watcher.LaunchRoblox(string.IsNullOrEmpty(arg) ? "" : "\"" + arg + "\"");
                    break;
                case "discord":
                    watcher.LaunchDiscord();
                    break;
                case "quit":
                    TrayApp.Current?.Quit();
                    break;
            }
        }

        private static string PipeName => InstanceName + "-cmd";

        private static void StartPipeServer(Watcher watcher)
        {
            var t = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        using (var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1))
                        {
                            server.WaitForConnection();
                            using (var r = new StreamReader(server, Encoding.UTF8))
                            {
                                string cmd = r.ReadLine();
                                if (!string.IsNullOrEmpty(cmd)) Execute(watcher, cmd);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Pipe: " + ex.Message);
                        Thread.Sleep(500);
                    }
                }
            }) { IsBackground = true, Name = "cmd-pipe" };
            t.Start();
        }

        private static void SendToRunning(string command)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    client.Connect(3000);
                    using (var w = new StreamWriter(client, Encoding.UTF8))
                        w.WriteLine(command);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Calisan kopyaya iletilemedi: " + ex.Message);
            }
        }
    }
}
