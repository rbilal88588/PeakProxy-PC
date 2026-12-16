using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PeakProxyPc
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "PeakProxyPcSingleInstance", out created))
            {
                if (!created)
                {
                    // Doosri copy pehli wali ko ishara bhejti hai ke window samne lao.
                    try
                    {
                        using (var show = EventWaitHandle.OpenExisting("PeakProxyPcShowWindow"))
                            show.Set();
                    }
                    catch
                    {
                        MessageBox.Show("PeakProxy pehle se chal rahi hai. System tray (ghari ke paas wale icon) se kholein.", "PeakProxy");
                    }
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => CrashLog.Write("UI thread", e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                    CrashLog.Write("Unhandled", e.ExceptionObject as Exception);
                CrashLog.WriteLine("App start");
                Application.Run(new MainForm());
                CrashLog.WriteLine("App exit (normal)");
            }
        }
    }

    // Diagnostics: %AppData%\PeakProxy\crash.log mein start/exit aur har
    // unhandled exception likhta hai, taake app chup chaap band ho to wajah mile.
    static class CrashLog
    {
        static readonly object Gate = new object();
        public static string Path
        {
            get
            {
                return System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "PeakProxy", "crash.log");
            }
        }
        public static void WriteLine(string msg)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
                    File.AppendAllText(Path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                }
            }
            catch { }
        }
        public static void Write(string source, Exception ex)
        {
            WriteLine(source + " exception: " + (ex == null ? "(unknown)" : ex.ToString()));
        }
    }

    public class MainForm : Form
    {
        readonly AppData data = Store.Load();
        readonly LocalProxy proxy = new LocalProxy();
        readonly ListBox list = new ListBox();
        readonly TextBox logBox = new TextBox();
        readonly Label status = new Label();
        readonly Label stats = new Label();
        readonly Button startBtn = new Button();
        readonly CheckBox systemProxyCheck = new CheckBox();
        readonly NumericUpDown localPort = new NumericUpDown();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        bool running;
        DateTime startedAt;
        readonly List<string> pendingLogs = new List<string>();
        int logFlushScheduled;
        int droppedLogs;
        static readonly Color Bg = Color.FromArgb(11, 18, 32);
        static readonly Color Card = Color.FromArgb(22, 37, 65);
        static readonly Color Ink = Color.White;
        static readonly Color Accent = Color.FromArgb(16, 76, 255);

        public MainForm()
        {
            Text = "PeakProxy for PC";
            Width = 860; Height = 620;
            MinimumSize = new Size(720, 500);
            BackColor = Bg; ForeColor = Ink;
            Font = new Font("Segoe UI", 10f);
            StartPosition = FormStartPosition.CenterScreen;

            var title = new Label
            {
                Text = "PeakProxy  •  PC", Font = new Font("Segoe UI", 20f, FontStyle.Bold),
                ForeColor = Ink, AutoSize = true, Location = new Point(18, 14)
            };
            Controls.Add(title);
            status.Text = "Disconnected";
            status.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            status.ForeColor = Color.FromArgb(255, 180, 84);
            status.AutoSize = true; status.Location = new Point(20, 52);
            Controls.Add(status);
            stats.AutoSize = true; stats.Location = new Point(20, 78); stats.ForeColor = Ink;
            Controls.Add(stats);

            list.Location = new Point(18, 108);
            list.Size = new Size(400, 300);
            list.BackColor = Card; list.ForeColor = Ink;
            list.BorderStyle = BorderStyle.None;
            list.Font = new Font("Segoe UI", 11f);
            list.DoubleClick += (s, e) => EditSelected();
            Controls.Add(list);

            int x = 434, y = 108;
            AddButton("Add Proxy", x, y, (s, e) => EditProfile(null)); y += 40;
            AddButton("Edit", x, y, (s, e) => EditSelected()); y += 40;
            AddButton("Delete", x, y, (s, e) => DeleteSelected()); y += 40;
            AddButton("Test", x, y, (s, e) => TestSelected()); y += 40;
            AddButton("Test All", x, y, (s, e) => TestAll()); y += 40;
            AddButton("Import profiles", x, y, (s, e) => ImportProfiles()); y += 40;
            AddButton("Export profiles", x, y, (s, e) => ExportProfiles()); y += 50;

            systemProxyCheck.Text = "Windows system proxy set karo (browser/apps ke liye)";
            systemProxyCheck.Checked = data.SetSystemProxy;
            systemProxyCheck.AutoSize = true;
            systemProxyCheck.Location = new Point(x, y);
            systemProxyCheck.ForeColor = Ink;
            Controls.Add(systemProxyCheck); y += 30;
            var portLabel = new Label { Text = "Local port:", AutoSize = true, Location = new Point(x, y + 3), ForeColor = Ink };
            Controls.Add(portLabel);
            localPort.Minimum = 1024; localPort.Maximum = 65535;
            localPort.Value = Math.Max(1024, Math.Min(65535, data.LocalPort));
            localPort.Location = new Point(x + 82, y);
            localPort.Width = 90;
            Controls.Add(localPort);

            startBtn.Text = "Start proxy";
            startBtn.Location = new Point(18, 420);
            startBtn.Size = new Size(400, 52);
            startBtn.BackColor = Accent; startBtn.ForeColor = Color.White;
            startBtn.FlatStyle = FlatStyle.Flat;
            startBtn.Font = new Font("Segoe UI", 14f, FontStyle.Bold);
            startBtn.Click += (s, e) => { if (running) StopProxy(); else StartProxy(); };
            Controls.Add(startBtn);

            logBox.Location = new Point(18, 486);
            logBox.Size = new Size(806, 96);
            logBox.Multiline = true; logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.BackColor = Card; logBox.ForeColor = Ink;
            logBox.BorderStyle = BorderStyle.None;
            logBox.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            Controls.Add(logBox);
            list.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Bottom;

            proxy.Log += msg =>
            {
                // Traffic ke waqt har connection ka log UI ko flood kar sakta hai,
                // is liye messages queue mein jama karke aik hi UI update mein
                // dikhate hain; queue bhar jaye to extra gin kar chhor dete hain.
                lock (pendingLogs)
                {
                    if (pendingLogs.Count >= 200) { droppedLogs++; return; }
                    pendingLogs.Add(msg);
                }
                if (Interlocked.Exchange(ref logFlushScheduled, 1) == 1) return;
                SafeInvoke(FlushLogs);
            };

            tray.Text = "PeakProxy";
            tray.Icon = SystemIcons.Application;
            tray.Visible = true;
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open", null, (s, e) => ShowFromTray());
            menu.Items.Add("Start / Stop", null, (s, e) => { if (running) StopProxy(); else StartProxy(); });
            menu.Items.Add("Exit", null, (s, e) => Close());
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (s, e) => ShowFromTray();

            var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "PeakProxyPcShowWindow");
            var showThread = new Thread(() =>
            {
                while (showEvent.WaitOne()) SafeInvoke(ShowFromTray);
            }) { IsBackground = true };
            showThread.Start();

            timer.Interval = 1000;
            timer.Tick += (s, e) => UpdateStats();
            timer.Start();

            RefreshList();
            Log("PeakProxy PC tayyar hai. Profile add karke Start dabayein.");
            if (data.WeSetProxy)
            {
                // Pichli dafa app band ho gayi thi jab system proxy hamara tha; restore kar do.
                try { SystemProxy.Restore(data); Store.Save(data); Log("Purani system proxy setting restore kar di."); }
                catch { }
            }
        }

        Button AddButton(string text, int x, int y, EventHandler onClick)
        {
            var b = new Button
            {
                Text = text, Location = new Point(x, y), Size = new Size(210, 40),
                BackColor = Card, ForeColor = Ink, FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 11f)
            };
            b.FlatAppearance.BorderSize = 0;
            b.Click += onClick;
            Controls.Add(b);
            return b;
        }

        Profile Selected
        {
            get { return list.SelectedItem as Profile; }
        }

        void RefreshList()
        {
            list.Items.Clear();
            foreach (var p in data.Profiles) list.Items.Add(p);
            int idx = data.Profiles.FindIndex(p => p.Id == data.SelectedId);
            if (idx >= 0) list.SelectedIndex = idx;
            else if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        void SaveAll()
        {
            var sel = Selected;
            if (sel != null) data.SelectedId = sel.Id;
            data.LocalPort = (int)localPort.Value;
            data.SetSystemProxy = systemProxyCheck.Checked;
            Store.Save(data);
        }

        void EditSelected()
        {
            if (Selected == null) { MessageBox.Show("Pehle profile chunein."); return; }
            EditProfile(Selected);
        }

        void EditProfile(Profile existing)
        {
            using (var dlg = new ProfileDialog(existing))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (existing == null) data.Profiles.Add(dlg.Result);
                else
                {
                    int i = data.Profiles.IndexOf(existing);
                    dlg.Result.Id = existing.Id;
                    data.Profiles[i] = dlg.Result;
                }
                data.SelectedId = dlg.Result.Id;
                SaveAll(); RefreshList();
                Log("Profile save ho gaya: " + dlg.Result.Name);
            }
        }

        void DeleteSelected()
        {
            if (Selected == null) return;
            if (MessageBox.Show("Profile delete karein?", "PeakProxy", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            data.Profiles.Remove(Selected);
            SaveAll(); RefreshList();
        }

        void TestSelected()
        {
            var p = Selected;
            if (p == null) { MessageBox.Show("Pehle profile chunein."); return; }
            string user = p.Username ?? "";
            string pass = "";
            try { pass = Vault.Unprotect(p.PasswordProtected); } catch { }
            Log("Test ho raha hai: " + p.Name + " ...");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    using (var s = Upstream.Connect(p, user, pass, "example.com", 80, 15000)) { }
                    sw.Stop();
                    SafeInvoke(() => Log("Test OK: " + p.Name + "  " + sw.ElapsedMilliseconds + " ms"));
                }
                catch (Exception ex)
                {
                    SafeInvoke(() => Log("Test fail: " + p.Name + " — " + ex.Message));
                }
            });
        }

        void TestAll()
        {
            if (data.Profiles.Count == 0) { MessageBox.Show("Pehle profile add karein."); return; }
            var profiles = new List<Profile>(data.Profiles);
            Log("Test All shuru: " + profiles.Count + " profile(s) ...");
            int done = 0, ok = 0;
            foreach (var p in profiles)
            {
                var profile = p;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    string user = profile.Username ?? "";
                    string pass = "";
                    try { pass = Vault.Unprotect(profile.PasswordProtected); } catch { }
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        using (var s = Upstream.Connect(profile, user, pass, "example.com", 80, 15000)) { }
                        sw.Stop();
                        Interlocked.Increment(ref ok);
                        SafeInvoke(() => Log("Test OK: " + profile.Name + "  " + sw.ElapsedMilliseconds + " ms"));
                    }
                    catch (Exception ex)
                    {
                        SafeInvoke(() => Log("Test fail: " + profile.Name + " — " + ex.Message));
                    }
                    if (Interlocked.Increment(ref done) == profiles.Count)
                        SafeInvoke(() => Log("Test All mukammal: " + ok + "/" + profiles.Count + " chal rahe hain."));
                });
            }
        }

        void StartProxy()
        {
            var p = Selected;
            if (p == null) { MessageBox.Show("Pehle profile add/chunein."); return; }
            if (!p.Tls && MessageBox.Show(
                "Ye plain (baghair TLS) proxy hai. Username/password aur websites ke naam network par parhe ja sakte hain. Phir bhi start karein?",
                "Risk warning", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string user = p.Username ?? "";
            string pass = "";
            try { pass = Vault.Unprotect(p.PasswordProtected); }
            catch { MessageBox.Show("Saved password parha nahi gaya. Profile dobara edit karke password likhein."); return; }
            SaveAll();
            try
            {
                proxy.Start(p, user, pass, data.LocalPort);
                if (data.SetSystemProxy) { SystemProxy.Enable(data, data.LocalPort); Store.Save(data); }
                running = true;
                startedAt = DateTime.Now;
                startBtn.Text = "Stop proxy";
                status.Text = "Connected  •  " + p.Name;
                status.ForeColor = Color.FromArgb(103, 233, 187);
                Log("Start: local proxy 127.0.0.1:" + data.LocalPort + " -> " + p.Host + ":" + p.Port
                    + (data.SetSystemProxy ? "  (Windows system proxy set hai)" : ""));
            }
            catch (Exception ex)
            {
                proxy.Stop();
                MessageBox.Show("Start fail: " + ex.Message);
                Log("Start fail: " + ex.Message);
            }
        }

        void StopProxy()
        {
            proxy.Stop();
            try { SystemProxy.Restore(data); } catch { }
            Store.Save(data);
            running = false;
            startBtn.Text = "Start proxy";
            status.Text = "Disconnected";
            status.ForeColor = Color.FromArgb(255, 180, 84);
            Log("Stop ho gaya. System proxy restore kar diya.");
        }

        void ImportProfiles()
        {
            using (var dlg = new OpenFileDialog { Filter = "PeakProxy JSON (*.json)|*.json|All files (*.*)|*.*" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    int skipped;
                    int imported = Store.Import(File.ReadAllText(dlg.FileName), data.Profiles, out skipped);
                    SaveAll(); RefreshList();
                    Log("Import: " + imported + " profile(s), " + skipped + " skip.");
                    MessageBox.Show(imported + " profile(s) import huay, " + skipped + " skip huay.");
                }
                catch (Exception ex) { MessageBox.Show("Import fail: " + ex.Message); }
            }
        }

        void ExportProfiles()
        {
            if (data.Profiles.Count == 0) { MessageBox.Show("Export ke liye profile nahi hai."); return; }
            var answer = MessageBox.Show(
                "Passwords bhi export karein?\n\nYes = passwords plain text mein file mein honge. Jo bhi file parhega wo istemal kar sakega.\nNo = sirf profiles, passwords nahi (recommended).",
                "Export profiles", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (answer == DialogResult.Cancel) return;
            using (var dlg = new SaveFileDialog { Filter = "PeakProxy JSON (*.json)|*.json", FileName = "peakproxy-profiles.json" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(dlg.FileName, Store.Export(data.Profiles, answer == DialogResult.Yes));
                    Log("Export ho gaya: " + dlg.FileName);
                }
                catch (Exception ex) { MessageBox.Show("Export fail: " + ex.Message); }
            }
        }

        void UpdateStats()
        {
            if (!running) { stats.Text = ""; return; }
            var elapsed = DateTime.Now - startedAt;
            stats.Text = string.Format("Time {0:00}:{1:00}:{2:00}   Up {3}   Down {4}   Connections {5}   Errors {6}",
                (int)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds,
                FormatBytes(proxy.UpBytes), FormatBytes(proxy.DownBytes), proxy.Connections, proxy.Errors);
        }

        static string FormatBytes(long b)
        {
            if (b < 1024) return b + " B";
            if (b < 1024 * 1024) return (b / 1024.0).ToString("0.0") + " KB";
            if (b < 1024L * 1024 * 1024) return (b / 1048576.0).ToString("0.0") + " MB";
            return (b / 1073741824.0).ToString("0.00") + " GB";
        }

        void SafeInvoke(Action action)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) { Interlocked.Exchange(ref logFlushScheduled, 0); return; }
                BeginInvoke(action);
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref logFlushScheduled, 0);
                CrashLog.Write("SafeInvoke", ex);
            }
        }

        void ShowFromTray()
        {
            CrashLog.WriteLine("Window tray se samne layi gayi");
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            BringToFront();
            Activate();
        }

        void FlushLogs()
        {
            Interlocked.Exchange(ref logFlushScheduled, 0);
            var lines = new List<string>();
            int dropped;
            lock (pendingLogs)
            {
                lines.AddRange(pendingLogs); pendingLogs.Clear();
                dropped = droppedLogs; droppedLogs = 0;
            }
            foreach (var line in lines) logBox.AppendText(line + Environment.NewLine);
            if (dropped > 0) logBox.AppendText("(" + dropped + " log lines flood ki wajah se chhor di gayein)" + Environment.NewLine);
            if (logBox.TextLength > 60000) logBox.Text = logBox.Text.Substring(30000);
        }

        void Log(string msg)
        {
            CrashLog.WriteLine(msg);
            logBox.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + msg + Environment.NewLine);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized) { CrashLog.WriteLine("Window minimize -> tray"); Hide(); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            CrashLog.WriteLine("Form closing (running=" + running + ")");
            if (running) StopProxy();
            tray.Visible = false;
            base.OnFormClosing(e);
        }
    }

    public class ProfileDialog : Form
    {
        public Profile Result;
        readonly TextBox name = new TextBox();
        readonly TextBox host = new TextBox();
        readonly NumericUpDown port = new NumericUpDown();
        readonly ComboBox protocol = new ComboBox();
        readonly CheckBox tls = new CheckBox();
        readonly TextBox dns = new TextBox();
        readonly CheckBox auth = new CheckBox();
        readonly TextBox user = new TextBox();
        readonly TextBox pass = new TextBox();

        public ProfileDialog(Profile existing)
        {
            Text = existing == null ? "Add Proxy" : "Edit Proxy";
            Width = 480; Height = 700;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(11, 18, 32);
            ForeColor = Color.White;
            Font = new Font("Segoe UI", 10f);

            int y = 12;
            AddField("Name", name, ref y);
            AddField("Host", host, ref y);
            var portLabel = new Label { Text = "Port", Location = new Point(18, y), AutoSize = true };
            Controls.Add(portLabel); y += 20;
            port.Minimum = 1; port.Maximum = 65535; port.Value = 8080;
            port.Location = new Point(18, y); port.Width = 160;
            Controls.Add(port); y += 36;
            var protoLabel = new Label { Text = "Protocol", Location = new Point(18, y), AutoSize = true };
            Controls.Add(protoLabel); y += 20;
            protocol.Items.AddRange(new object[] { "HTTP", "SOCKS5" });
            protocol.DropDownStyle = ComboBoxStyle.DropDownList;
            protocol.SelectedIndex = 0;
            protocol.Location = new Point(18, y); protocol.Width = 200;
            Controls.Add(protocol); y += 36;
            tls.Text = "TLS / SSL (proxy connection encrypted)";
            tls.Checked = true; tls.AutoSize = true; tls.Location = new Point(18, y);
            Controls.Add(tls); y += 28;
            AddField("Test DNS (optional)", dns, ref y);
            auth.Text = "Username / password";
            auth.AutoSize = true; auth.Location = new Point(18, y);
            auth.CheckedChanged += (s, e) => { user.Enabled = pass.Enabled = auth.Checked; };
            Controls.Add(auth); y += 28;
            AddField("Username", user, ref y);
            AddField("Password", pass, ref y);
            pass.UseSystemPasswordChar = true;
            user.Enabled = pass.Enabled = false;

            var save = new Button
            {
                Text = "Save", Location = new Point(18, y + 8), Size = new Size(200, 44),
                BackColor = Color.FromArgb(16, 76, 255), ForeColor = Color.White, FlatStyle = FlatStyle.Flat
            };
            save.Click += (s, e) => SaveProfile();
            AcceptButton = save;
            Controls.Add(save);
            var cancel = new Button
            {
                Text = "Cancel", Location = new Point(232, y + 8), Size = new Size(200, 44),
                BackColor = Color.FromArgb(22, 37, 65), ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
                DialogResult = DialogResult.Cancel
            };
            Controls.Add(cancel);

            if (existing != null)
            {
                name.Text = existing.Name;
                host.Text = existing.Host;
                port.Value = Math.Max(1, Math.Min(65535, existing.Port));
                protocol.SelectedItem = existing.Protocol;
                tls.Checked = existing.Tls;
                dns.Text = existing.Dns ?? "";
                if (existing.HasLogin)
                {
                    auth.Checked = true;
                    user.Text = existing.Username ?? "";
                    try { pass.Text = Vault.Unprotect(existing.PasswordProtected); } catch { }
                }
            }
        }

        void AddField(string label, TextBox box, ref int y)
        {
            Controls.Add(new Label { Text = label, Location = new Point(18, y), AutoSize = true });
            y += 20;
            box.Location = new Point(18, y);
            box.Width = 414;
            box.BackColor = Color.FromArgb(22, 37, 65);
            box.ForeColor = Color.White;
            box.BorderStyle = BorderStyle.None;
            box.Height = 26;
            Controls.Add(box);
            y += 36;
        }

        void SaveProfile()
        {
            var p = new Profile
            {
                Name = name.Text.Trim(),
                Host = host.Text.Trim(),
                Port = (int)port.Value,
                Protocol = protocol.SelectedItem.ToString(),
                Tls = tls.Checked,
                Dns = dns.Text.Trim(),
                Username = auth.Checked ? user.Text : ""
            };
            string password = auth.Checked ? pass.Text : "";
            string error = ProfileRules.Validate(p, p.Username, password);
            if (error != null) { MessageBox.Show(error); return; }
            if (p.Protocol == "SOCKS5" && auth.Checked) p.Tls = true;
            if (!string.IsNullOrEmpty(password)) p.PasswordProtected = Vault.Protect(password);
            Result = p;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
