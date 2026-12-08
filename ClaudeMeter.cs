// Claude Meter - a small always-on-top usage meter for Claude plans (Pro/Max/Team/Enterprise/Education).
//
// Build (no admin needed; uses the C# compiler that ships with Windows):
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /out:ClaudeMeter.exe
//     /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll ClaudeMeter.cs
//
// Data source: the usage endpoint Claude Code itself uses for /usage:
//   GET https://api.anthropic.com/api/oauth/usage   -> five_hour / seven_day / ... utilization + resets_at
// Authenticated with the sign-in Claude Code stores in %USERPROFILE%\.claude\.credentials.json.
// The meter only READS that file. The token lasts ~8 hours; when it expires the meter runs
// `claude -p "/usage"` hidden, which makes Claude Code renew it without calling the model.
// The endpoint is undocumented and may change.
//
// Settings (window position, hidden state) live in %APPDATA%\ClaudeMeter\config.txt.
// "Start at login" writes HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ClaudeMeter (per-user, no admin).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Claude Meter")]
[assembly: System.Reflection.AssemblyProduct("Claude Meter")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]

namespace ClaudeMeter
{
    class Limit
    {
        public string Label;
        public double Pct;
        public DateTime? ResetsAt;
    }

    static class Config
    {
        static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeMeter");
        static readonly string FilePath = Path.Combine(Dir, "config.txt");
        static readonly Dictionary<string, string> Values = new Dictionary<string, string>();

        public static void Load()
        {
            if (!File.Exists(FilePath)) return;
            foreach (string line in File.ReadAllLines(FilePath))
            {
                int i = line.IndexOf('=');
                if (i > 0) Values[line.Substring(0, i)] = line.Substring(i + 1);
            }
        }

        static void Save()
        {
            Directory.CreateDirectory(Dir);
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in Values) sb.AppendLine(kv.Key + "=" + kv.Value);
            File.WriteAllText(FilePath, sb.ToString());
        }

        public static string Get(string k)
        {
            string v;
            return Values.TryGetValue(k, out v) ? v : null;
        }

        public static void Set(string k, string v)
        {
            if (v == null) Values.Remove(k); else Values[k] = v;
            Save();
        }
    }

    static class Api
    {
        const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";

        public static string CredentialsPath
        {
            get
            {
                string dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                if (string.IsNullOrEmpty(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
                return Path.Combine(dir, ".credentials.json");
            }
        }

        // Returns the access token, or throws with a message the user can act on.
        // expired is true when the token has expired or will within 2 minutes.
        public static string ReadToken(out string plan, out bool expired)
        {
            plan = null;
            expired = false;
            string path = CredentialsPath;
            if (!File.Exists(path))
                throw new Exception("Claude Code isn't signed in on this PC. Install it, run 'claude', and sign in with your work account.");
            Dictionary<string, object> root = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path))
                as Dictionary<string, object>;
            Dictionary<string, object> o = root != null && root.ContainsKey("claudeAiOauth")
                ? root["claudeAiOauth"] as Dictionary<string, object> : null;
            if (o == null || !o.ContainsKey("accessToken") || o["accessToken"] == null)
                throw new Exception("Claude Code sign-in not found. Run 'claude' and sign in.");
            if (o.ContainsKey("subscriptionType") && o["subscriptionType"] != null)
                plan = Convert.ToString(o["subscriptionType"]);
            if (o.ContainsKey("expiresAt") && o["expiresAt"] != null)
            {
                long ms = Convert.ToInt64(o["expiresAt"]);
                expired = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > ms - 2 * 60 * 1000;
            }
            return Convert.ToString(o["accessToken"]);
        }

        static DateTime lastRenewAttempt = DateTime.MinValue;

        static string FindClaude()
        {
            string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                @".local\bin\claude.exe");
            if (File.Exists(local)) return local;
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string d in path.Split(';'))
            {
                try
                {
                    string p = Path.Combine(d.Trim(), "claude.exe");
                    if (d.Trim().Length > 0 && File.Exists(p)) return p;
                }
                catch { }
            }
            return null;
        }

        // Claude Code's access token lasts about 8 hours and is only renewed when Claude Code runs.
        // `claude -p /usage` renews it and prints usage without calling the model, so it costs no usage.
        // Runs hidden, at most once every 5 minutes. Throws with a message the user can act on.
        public static void RenewSignIn()
        {
            if ((DateTime.UtcNow - lastRenewAttempt).TotalMinutes < 5)
                throw new Exception("Couldn't renew the Claude Code sign-in automatically. Run 'claude' in a terminal; if asked, sign in again.");
            lastRenewAttempt = DateTime.UtcNow;
            string exe = FindClaude();
            if (exe == null)
                throw new Exception("Claude Code sign-in expired and claude.exe wasn't found to renew it. Run 'claude' in a terminal.");
            System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(exe, "-p \"/usage\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = Path.GetTempPath();
            using (System.Diagnostics.Process proc = System.Diagnostics.Process.Start(psi))
            {
                if (!proc.WaitForExit(90 * 1000))
                {
                    try { proc.Kill(); } catch { }
                    throw new Exception("Renewing the Claude Code sign-in timed out. Run 'claude' in a terminal.");
                }
            }
        }

        static string Fetch(string url, string token)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Headers["Authorization"] = "Bearer " + token;
            req.Headers["anthropic-beta"] = "oauth-2025-04-20";
            req.UserAgent = "ClaudeMeter/1.1";
            req.Accept = "application/json";
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.Timeout = 20000;
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream()))
                    return sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                HttpWebResponse r = ex.Response as HttpWebResponse;
                if (r != null)
                {
                    int code = (int)r.StatusCode;
                    if (code == 401) throw new UnauthorizedAccessException("Sign-in rejected. Run 'claude' in a terminal; if asked, sign in again.");
                    if (code == 429) throw new Exception("Usage endpoint is rate limiting; will retry.");
                    throw new Exception("Usage endpoint returned HTTP " + code + ".");
                }
                throw new Exception("Network error: " + ex.Status + ".");
            }
        }

        static string LabelFor(string k)
        {
            switch (k)
            {
                case "five_hour": return "5-hour session";
                case "seven_day": return "Weekly \u00B7 all models";
                case "seven_day_opus": return "Weekly \u00B7 Opus";
                case "seven_day_sonnet": return "Weekly \u00B7 Sonnet";
                case "seven_day_fable": return "Weekly \u00B7 Fable";
                case "seven_day_oauth_apps": return "Weekly \u00B7 OAuth apps";
            }
            string s = k.Replace("seven_day_", "Weekly \u00B7 ").Replace('_', ' ');
            return s.Length > 0 ? char.ToUpper(s[0]) + s.Substring(1) : k;
        }

        public static List<Limit> GetUsage(string token)
        {
            List<Limit> list = new List<Limit>();
            Dictionary<string, object> root =
                new JavaScriptSerializer().DeserializeObject(Fetch(UsageUrl, token)) as Dictionary<string, object>;
            if (root == null) return list;
            foreach (KeyValuePair<string, object> kv in root)
            {
                if (kv.Key == "extra_usage") continue;
                Dictionary<string, object> d = kv.Value as Dictionary<string, object>;
                if (d == null || !d.ContainsKey("utilization") || d["utilization"] == null) continue;
                Limit l = new Limit();
                l.Label = LabelFor(kv.Key);
                l.Pct = Convert.ToDouble(d["utilization"]);
                if (d.ContainsKey("resets_at") && d["resets_at"] != null)
                {
                    DateTimeOffset dto;
                    if (DateTimeOffset.TryParse(Convert.ToString(d["resets_at"]), out dto))
                        l.ResetsAt = dto.UtcDateTime;
                }
                list.Add(l);
            }
            // 5-hour first, then the rest in the order received
            List<Limit> sorted = new List<Limit>();
            foreach (Limit l in list) if (l.Label.StartsWith("5-hour")) sorted.Add(l);
            foreach (Limit l in list) if (!l.Label.StartsWith("5-hour")) sorted.Add(l);
            return sorted;
        }
    }

    class MeterForm : Form
    {
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "ClaudeMeter";

        static readonly Color Bg = Color.FromArgb(30, 30, 30);
        static readonly Color Border = Color.FromArgb(60, 60, 60);
        static readonly Color Fg = Color.FromArgb(235, 235, 235);
        static readonly Color Muted = Color.FromArgb(150, 150, 150);
        static readonly Color Track = Color.FromArgb(55, 55, 55);
        static readonly Color Ok = Color.FromArgb(76, 175, 80);
        static readonly Color Warn = Color.FromArgb(240, 170, 40);
        static readonly Color Bad = Color.FromArgb(230, 80, 70);

        readonly Font headFont = new Font("Segoe UI Semibold", 9f);
        readonly Font font = new Font("Segoe UI", 9f);
        readonly Font boldFont = new Font("Segoe UI Semibold", 9f);
        readonly Font smallFont = new Font("Segoe UI", 8f);

        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem startupItem = new ToolStripMenuItem("Start at login");
        readonly ToolStripMenuItem showItem = new ToolStripMenuItem("Hide meter");
        readonly System.Windows.Forms.Timer fetchTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer tickTimer = new System.Windows.Forms.Timer();

        List<Limit> limits = new List<Limit>();
        string message = "Loading\u2026";
        string status = "";
        string plan;
        bool error;
        bool busy;
        IntPtr iconHandle = IntPtr.Zero;
        float scale = 1f;

        int S(int v) { return (int)Math.Round(v * scale); }

        public MeterForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Bg;
            DoubleBuffered = true;
            Text = "Claude Meter";
            using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
            Width = S(250);

            menu.Items.Add("Refresh now", null, delegate { RefreshUsage(); });
            menu.Items.Add(showItem);
            showItem.Click += delegate { ToggleVisible(); };
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(startupItem);
            startupItem.Click += delegate { ToggleStartup(); };
            menu.Items.Add("Reset position", null, delegate { Config.Set("pos", null); PlaceWindow(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { tray.Visible = false; Application.Exit(); });
            menu.Opening += delegate
            {
                startupItem.Checked = IsStartupEnabled();
                showItem.Text = Visible ? "Hide meter" : "Show meter";
            };
            ContextMenuStrip = menu;

            tray.ContextMenuStrip = menu;
            tray.Text = "Claude Meter";
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ToggleVisible(); };
            UpdateTrayIcon(null);
            tray.Visible = true;

            MouseDown += OnDrag;

            fetchTimer.Interval = 3 * 60 * 1000;
            fetchTimer.Tick += delegate { RefreshUsage(); };
            fetchTimer.Start();
            tickTimer.Interval = 30 * 1000;
            tickTimer.Tick += delegate { Invalidate(); };
            tickTimer.Start();

            LayoutHeight();
            PlaceWindow();
            Shown += delegate
            {
                if (Config.Get("hidden") == "1") Hide();
                RefreshUsage();
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW: keep out of Alt+Tab
                return cp;
            }
        }

        void ToggleVisible()
        {
            if (Visible) Hide(); else { Show(); TopMost = true; }
            Config.Set("hidden", Visible ? null : "1");
        }

        void PlaceWindow()
        {
            string pos = Config.Get("pos");
            if (pos != null)
            {
                string[] p = pos.Split(',');
                int x, y;
                if (p.Length == 2 && int.TryParse(p[0], out x) && int.TryParse(p[1], out y))
                {
                    Rectangle r = new Rectangle(x, y, Width, Height);
                    foreach (Screen sc in Screen.AllScreens)
                        if (sc.WorkingArea.IntersectsWith(r)) { Location = new Point(x, y); return; }
                }
            }
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - S(12), wa.Bottom - Height - S(12));
        }

        void OnDrag(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
            Config.Set("pos", Left + "," + Top);
        }

        void LayoutHeight()
        {
            int rows = limits.Count;
            int h = S(36) + (rows > 0 ? rows * S(48) : S(52)) + S(2);
            if (Height == h) return;
            int bottom = Bottom;
            Height = h;
            // When docked in the default corner, grow upward so it stays above the taskbar.
            if (Config.Get("pos") == null) Top = bottom - h;
            // Never let the window extend past the bottom of its screen (e.g. a saved position
            // near the taskbar, then a new limit row makes it taller).
            Rectangle wa = Screen.FromRectangle(Bounds).WorkingArea;
            if (Bottom > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - h);
        }

        bool IsStartupEnabled()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunName) != null;
        }

        void ToggleStartup()
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (k.GetValue(RunName) != null) k.DeleteValue(RunName, false);
                else k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
            }
        }

        void SetError(string msg)
        {
            error = true;
            message = msg;
            status = "needs attention";
            LayoutHeight();
            if (limits.Count == 0) UpdateTrayIcon(null);
            tray.Text = "Claude Meter: " + (msg.Length > 48 ? msg.Substring(0, 48) + "\u2026" : msg);
            Invalidate();
        }

        // Safe to call from the background thread.
        void ShowStatus(string s)
        {
            try { BeginInvoke((MethodInvoker)delegate { status = s; Invalidate(); }); }
            catch (InvalidOperationException) { }
        }

        void RefreshUsage()
        {
            if (busy) return;
            busy = true;
            status = "updating\u2026";
            Invalidate();
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Limit> result = null;
                string err = null;
                string p = null;
                try
                {
                    bool expired;
                    string token = Api.ReadToken(out p, out expired);
                    if (expired)
                    {
                        ShowStatus("renewing sign-in…");
                        Api.RenewSignIn();
                        token = Api.ReadToken(out p, out expired);
                        if (expired)
                            throw new Exception("Couldn't renew the Claude Code sign-in automatically. Run 'claude' in a terminal; if asked, sign in again.");
                    }
                    try
                    {
                        result = Api.GetUsage(token);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // Token revoked or replaced early: renew once and retry.
                        ShowStatus("renewing sign-in…");
                        Api.RenewSignIn();
                        token = Api.ReadToken(out p, out expired);
                        result = Api.GetUsage(token);
                    }
                    if (result.Count == 0) throw new Exception("No usage limits were reported for this account.");
                }
                catch (Exception ex) { err = ex.Message; }

                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        busy = false;
                        if (err != null) { SetError(err); return; }
                        error = false;
                        plan = p;
                        limits = result;
                        status = "updated " + DateTime.Now.ToString("h:mm tt");
                        LayoutHeight();
                        UpdateTrayIcon(limits[0]);
                        StringBuilder tip = new StringBuilder("Claude");
                        foreach (Limit l in limits) tip.Append("\n" + Short(l.Label) + ": " + Math.Round(l.Pct) + "%");
                        string t = tip.ToString();
                        tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
                        Invalidate();
                    });
                }
                catch (InvalidOperationException) { } // form closed while fetching
            });
        }

        static string Short(string label)
        {
            return label.Replace("5-hour session", "5h").Replace("Weekly \u00B7 ", "Wk ");
        }

        static Color ColorFor(double pct)
        {
            if (pct >= 90) return Bad;
            if (pct >= 70) return Warn;
            return Ok;
        }

        static string ResetText(DateTime? at)
        {
            if (at == null) return "";
            TimeSpan t = at.Value - DateTime.UtcNow;
            if (t.TotalSeconds <= 0) return "resetting\u2026";
            string span;
            if (t.TotalDays >= 1) span = (int)t.TotalDays + "d " + t.Hours + "h";
            else if (t.TotalHours >= 1) span = (int)t.TotalHours + "h " + t.Minutes + "m";
            else span = Math.Max(1, t.Minutes) + "m";
            return "resets in " + span + " \u00B7 " + at.Value.ToLocalTime().ToString("ddd h:mm tt");
        }

        void UpdateTrayIcon(Limit l)
        {
            using (Bitmap bmp = new Bitmap(16, 16))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                Color c = l == null ? (error ? Bad : Muted) : ColorFor(l.Pct);
                using (SolidBrush b = new SolidBrush(c)) g.FillEllipse(b, 0, 0, 15, 15);
                string txt = l == null ? (error ? "!" : "\u2026") : (l.Pct >= 99.5 ? "!" : Math.Round(l.Pct).ToString());
                using (Font f = new Font("Arial", txt.Length > 1 ? 7f : 8.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(txt, f, Brushes.Black, new RectangleF(0, 0, 16, 16.5f), sf);
                }
                IntPtr h = bmp.GetHicon();
                Icon old = tray.Icon;
                tray.Icon = Icon.FromHandle(h);
                if (old != null) old.Dispose();
                if (iconHandle != IntPtr.Zero) DestroyIcon(iconHandle);
                iconHandle = h;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int pad = S(12), w = ClientSize.Width - 2 * pad, y = S(10);

            string title = "Claude" + (string.IsNullOrEmpty(plan) ? "" : " \u00B7 " + plan);
            TextRenderer.DrawText(g, title, headFont, new Point(pad - S(3), y), Fg);
            TextRenderer.DrawText(g, status, smallFont, new Rectangle(pad, y + S(1), w, S(18)),
                error ? Bad : Muted, TextFormatFlags.Right);
            y += S(26);

            if (limits.Count == 0)
            {
                TextRenderer.DrawText(g, message, smallFont, new Rectangle(pad - S(3), y, w, S(48)),
                    error ? Bad : Muted, TextFormatFlags.WordBreak);
            }

            foreach (Limit l in limits)
            {
                TextRenderer.DrawText(g, l.Label, font, new Point(pad - S(3), y), Fg);
                TextRenderer.DrawText(g, Math.Round(l.Pct) + "%", boldFont, new Rectangle(pad, y, w, S(18)),
                    ColorFor(l.Pct), TextFormatFlags.Right);
                y += S(20);
                int bh = S(6);
                using (SolidBrush tb = new SolidBrush(Track)) FillRound(g, tb, pad, y, w, bh);
                int fw = (int)Math.Round(w * Math.Min(100, Math.Max(0, l.Pct)) / 100.0);
                if (fw > 0) using (SolidBrush fb = new SolidBrush(ColorFor(l.Pct))) FillRound(g, fb, pad, y, Math.Max(fw, bh), bh);
                y += S(8);
                TextRenderer.DrawText(g, ResetText(l.ResetsAt), smallFont, new Point(pad - S(3), y), Muted);
                y += S(20);
            }

            using (Pen p = new Pen(Border)) g.DrawRectangle(p, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        static void FillRound(Graphics g, Brush b, int x, int y, int w, int h)
        {
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddArc(x, y, h, h, 90, 180);
                path.AddArc(x + w - h, y, h, h, 270, 180);
                path.CloseFigure();
                g.FillPath(b, path);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tray.Visible = false;
                tray.Dispose();
                if (iconHandle != IntPtr.Zero) DestroyIcon(iconHandle);
            }
            base.Dispose(disposing);
        }
    }

    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            bool created;
            using (Mutex m = new Mutex(true, "ClaudeMeter.SingleInstance", out created))
            {
                if (!created) return;
                try { SetProcessDPIAware(); } catch { }
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                Config.Load();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MeterForm());
            }
        }
    }
}
