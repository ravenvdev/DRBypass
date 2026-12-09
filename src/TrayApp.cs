using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace DRBypass
{
    internal sealed class TrayApp : ApplicationContext
    {
        private readonly ProxyServer _proxy;
        private readonly Watcher _watcher;
        private readonly NotifyIcon _icon;
        private readonly ToolStripMenuItem _status;
        private readonly ToolStripMenuItem _autostart;
        private readonly ToolStripMenuItem _browser;
        private readonly Control _ui;

        public static TrayApp Current { get; private set; }

        public TrayApp(ProxyServer proxy, Watcher watcher, bool firstRun)
        {
            Current = this;
            _proxy = proxy;
            _watcher = watcher;
            _ui = new Control();
            _ui.CreateControl();

            _status = new ToolStripMenuItem { Enabled = false };
            _autostart = new ToolStripMenuItem("Windows açılışında başlat", null, (s, e) => ToggleAutostart());
            _browser = new ToolStripMenuItem("Tarayıcıda da etkin (discord.com, roblox.com)", null, (s, e) => ToggleBrowser());

            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem($"DR Bypass (port {_proxy.Port})") { Enabled = false });
            menu.Items.Add(_status);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Discord'u aç", null, (s, e) => _watcher.LaunchDiscord());
            menu.Items.Add("Roblox'u aç", null, (s, e) => _watcher.LaunchRoblox());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_browser);
            menu.Items.Add(_autostart);
            menu.Items.Add("Log dosyasını aç", null, (s, e) => OpenLog());
            menu.Items.Add("Kaldır (ayarları geri al)", null, (s, e) => Uninstall());
            menu.Items.Add("Çıkış", null, (s, e) => ExitApp());
            menu.Opening += (s, e) => RefreshMenu();

            _icon = new NotifyIcon
            {
                Icon = MakeIcon(),
                Text = "DR Bypass",
                ContextMenuStrip = menu,
                Visible = true,
            };

            _watcher.Notify += msg => OnUi(() => _icon.ShowBalloonTip(2500, "DR Bypass", msg, ToolTipIcon.Info));
            _watcher.StatusChanged += () => OnUi(RefreshMenu);
            RefreshMenu();

            if (firstRun)
                _icon.ShowBalloonTip(4000, "DR Bypass çalışıyor",
                    "Discord ve Roblox açıldığında otomatik devreye girer. Diğer programlara dokunmaz.", ToolTipIcon.Info);
        }

        private void OnUi(Action a)
        {
            try { if (_ui.IsHandleCreated) _ui.BeginInvoke(a); } catch { }
        }

        private void RefreshMenu()
        {
            string d = _watcher.DiscordRunning ? "açık" : "kapalı";
            string r = _watcher.RobloxRunning ? "açık" : "kapalı";
            _status.Text = $"Discord: {d}  |  Roblox: {r}";
            _autostart.Checked = Integration.IsAutostartEnabled();
            _browser.Checked = SystemProxy.BrowserEnabled;
            _icon.Text = $"DR Bypass - Discord {d}, Roblox {r}";
        }

        private void ToggleAutostart()
        {
            Integration.SetAutostart(!Integration.IsAutostartEnabled());
            RefreshMenu();
        }

        private void ToggleBrowser()
        {
            bool on = !SystemProxy.BrowserEnabled;
            SystemProxy.BrowserEnabled = on;
            if (on) SystemProxy.Enable(_proxy.Port);
            else SystemProxy.Disable();
            RefreshMenu();
        }

        private static void OpenLog()
        {
            try { Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true }); } catch { }
        }

        private void Uninstall()
        {
            var ok = MessageBox.Show(
                "Windows açılışında başlatma kapatılacak, tarayıcı proxy ayarı ve roblox:// bağlantıları eski haline dönecek. Program kapanacak.\n\nDevam edilsin mi?",
                "DR Bypass", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (ok != DialogResult.Yes) return;
            Integration.SetAutostart(false);
            Integration.RestoreRobloxProtocol();
            SystemProxy.Disable();
            ExitApp();
        }

        private void ExitApp()
        {
            if (_watcher.DiscordRunning || _watcher.RobloxRunning)
            {
                var ok = MessageBox.Show(
                    "Discord veya Roblox açık. Program kapanırsa bağlantıları kopar.\n\nYine de çıkılsın mı?",
                    "DR Bypass", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (ok != DialogResult.Yes) return;
            }
            Shutdown();
        }

        /// <summary>Sorusuz kapanis (--quit komutu).</summary>
        public void Quit() => OnUi(Shutdown);

        private void Shutdown()
        {
            _icon.Visible = false;
            _watcher.Dispose();
            SystemProxy.Disable();
            _proxy.Stop();
            Log.Info("Cikis");
            ExitThread();
        }

        /// <summary>Marka logosu kullanmadan basit bir simge cizer.</summary>
        private static Icon MakeIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                using (var b = new SolidBrush(Color.FromArgb(46, 160, 67)))
                    g.FillEllipse(b, 1, 1, 30, 30);
                using (var f = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("DR", f, Brushes.White, new RectangleF(0, 0, 32, 32), sf);
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }
}
