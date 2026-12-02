using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace EdgeIconOnly
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    internal sealed class ProfileInfo
    {
        public string Folder;
        public string DisplayName;
        public string Account;
        public string BookmarksPath;
        public int BarCount;
        public int IconOnlyCount;
        public string Error;
    }

    internal static class EdgeData
    {
        public static readonly string UserDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Microsoft\Edge\User Data");

        public static readonly string BackupDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"EdgeIconOnlyFavorites\Backups");

        private static JavaScriptSerializer NewSerializer() =>
            new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 10000 };

        private static string ReadShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                return sr.ReadToEnd();
        }

        public static List<ProfileInfo> LoadProfiles()
        {
            var list = new List<ProfileInfo>();
            if (!Directory.Exists(UserDataDir)) return list;

            // Friendly names come from "Local State" -> profile.info_cache
            var names = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var localState = Path.Combine(UserDataDir, "Local State");
                if (File.Exists(localState))
                {
                    var root = NewSerializer().Deserialize<Dictionary<string, object>>(ReadShared(localState));
                    if (root.TryGetValue("profile", out var p) && p is Dictionary<string, object> prof &&
                        prof.TryGetValue("info_cache", out var ic) && ic is Dictionary<string, object> cache)
                    {
                        foreach (var kv in cache)
                            if (kv.Value is Dictionary<string, object> info) names[kv.Key] = info;
                    }
                }
            }
            catch { /* fall back to folder names */ }

            var folders = new HashSet<string>(names.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Directory.GetDirectories(UserDataDir))
                if (File.Exists(Path.Combine(dir, "Bookmarks"))) folders.Add(Path.GetFileName(dir));

            foreach (var folder in folders.OrderBy(f => f == "Default" ? "" : f, StringComparer.OrdinalIgnoreCase))
            {
                var pi = new ProfileInfo
                {
                    Folder = folder,
                    DisplayName = folder,
                    BookmarksPath = Path.Combine(UserDataDir, folder, "Bookmarks")
                };
                if (names.TryGetValue(folder, out var info))
                {
                    if (info.TryGetValue("name", out var n) && n is string ns && ns.Length > 0) pi.DisplayName = ns;
                    if (info.TryGetValue("user_name", out var u) && u is string us) pi.Account = us;
                }
                if (!File.Exists(pi.BookmarksPath)) continue;
                try
                {
                    var bar = GetBarItems(NewSerializer().Deserialize<Dictionary<string, object>>(ReadShared(pi.BookmarksPath)));
                    pi.BarCount = bar.Count;
                    pi.IconOnlyCount = bar.Count(b => b.TryGetValue("show_icon", out var v) && v is bool bv && bv);
                }
                catch (Exception ex) { pi.Error = ex.Message; }
                list.Add(pi);
            }
            return list;
        }

        private static List<Dictionary<string, object>> GetBarItems(Dictionary<string, object> root)
        {
            var result = new List<Dictionary<string, object>>();
            if (root.TryGetValue("roots", out var r) && r is Dictionary<string, object> roots &&
                roots.TryGetValue("bookmark_bar", out var b) && b is Dictionary<string, object> bar &&
                bar.TryGetValue("children", out var c) && c is IEnumerable children)
            {
                foreach (var item in children)
                    if (item is Dictionary<string, object> d && d.TryGetValue("type", out var t) && (t as string) == "url")
                        result.Add(d);
            }
            return result;
        }

        /// <summary>Sets show_icon on every bookmark directly on the bar. Returns how many changed.</summary>
        public static int Apply(ProfileInfo profile, bool iconOnly, out string backupPath)
        {
            backupPath = null;
            var ser = NewSerializer();
            var json = ReadShared(profile.BookmarksPath);
            var root = ser.Deserialize<Dictionary<string, object>>(json);

            int changed = 0;
            foreach (var bm in GetBarItems(root))
            {
                bool current = bm.TryGetValue("show_icon", out var v) && v is bool bv && bv;
                if (current != iconOnly) { bm["show_icon"] = iconOnly; changed++; }
            }
            if (changed == 0) return 0;

            Directory.CreateDirectory(BackupDir);
            var safeFolder = string.Concat(profile.Folder.Split(Path.GetInvalidFileNameChars()));
            backupPath = Path.Combine(BackupDir, $"{safeFolder}-Bookmarks-{DateTime.Now:yyyyMMdd-HHmmss}");
            File.Copy(profile.BookmarksPath, backupPath, true);

            root.Remove("checksum"); // no longer valid; Edge recalculates it
            var tmp = profile.BookmarksPath + ".icononly-tmp";
            File.WriteAllText(tmp, ser.Serialize(root), new UTF8Encoding(false));
            File.Copy(tmp, profile.BookmarksPath, true);
            File.Delete(tmp);
            return changed;
        }

        public static bool IsEdgeRunning() => Process.GetProcessesByName("msedge").Length > 0;

        /// <summary>Closes Edge windows politely, then ends leftover background processes.</summary>
        public static bool CloseEdge(Func<bool> askForceClose)
        {
            var deadline = DateTime.Now.AddSeconds(15);
            while (DateTime.Now < deadline)
            {
                var withWindows = Process.GetProcessesByName("msedge").Where(p => SafeHandle(p) != IntPtr.Zero).ToList();
                if (withWindows.Count == 0) break;
                foreach (var p in withWindows) { try { p.CloseMainWindow(); } catch { } }
                Thread.Sleep(700);
            }

            if (Process.GetProcessesByName("msedge").Any(p => SafeHandle(p) != IntPtr.Zero))
            {
                // A window is still open, probably a "Close all tabs?" prompt.
                if (!askForceClose()) return false;
            }

            Thread.Sleep(1500); // let Edge finish writing its files
            foreach (var p in Process.GetProcessesByName("msedge")) { try { p.Kill(); } catch { } }

            var wait = DateTime.Now.AddSeconds(10);
            while (IsEdgeRunning() && DateTime.Now < wait) Thread.Sleep(300);
            return !IsEdgeRunning();
        }

        private static IntPtr SafeHandle(Process p)
        {
            try { return p.MainWindowHandle; } catch { return IntPtr.Zero; }
        }

        public static void StartEdge()
        {
            try { Process.Start(new ProcessStartInfo("msedge.exe") { UseShellExecute = true }); }
            catch { try { Process.Start("microsoft-edge:"); } catch { } }
        }
    }

    internal sealed class MainForm : Form
    {
        private readonly ListView _list;
        private readonly CheckBox _reopen;
        private readonly Label _status;
        private readonly Button _iconsBtn, _namesBtn, _refreshBtn, _backupsBtn;

        public MainForm()
        {
            Text = "Edge Icon-Only Favorites";
            Font = new Font("Segoe UI", 9.5f);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(640, 380);
            MinimumSize = new Size(560, 320);
            AutoScaleMode = AutoScaleMode.Dpi;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var header = new Label
            {
                Text = "Choose the Edge profiles to change. Only bookmarks sitting directly on the favorites bar are affected; folders and their contents are left alone.",
                Dock = DockStyle.Top, Height = 44, Padding = new Padding(10, 8, 10, 0)
            };

            _list = new ListView
            {
                View = View.Details, CheckBoxes = true, FullRowSelect = true, GridLines = false,
                Dock = DockStyle.Fill, HideSelection = false
            };
            _list.Columns.Add("Profile", 190);
            _list.Columns.Add("Account", 170);
            _list.Columns.Add("Folder", 90);
            _list.Columns.Add("On bar", 65, HorizontalAlignment.Right);
            _list.Columns.Add("Icon only", 75, HorizontalAlignment.Right);

            var listHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 4) };
            listHost.Controls.Add(_list);

            _iconsBtn = new Button { Text = "Icons only", Width = 110, Height = 30 };
            _namesBtn = new Button { Text = "Show names", Width = 110, Height = 30 };
            _refreshBtn = new Button { Text = "Refresh", Width = 90, Height = 30 };
            _backupsBtn = new Button { Text = "Open backups", Width = 110, Height = 30 };
            _reopen = new CheckBox { Text = "Reopen Edge when finished", Checked = true, AutoSize = true, Margin = new Padding(12, 8, 0, 0) };

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8, 6, 8, 0) };
            buttons.Controls.AddRange(new Control[] { _iconsBtn, _namesBtn, _refreshBtn, _backupsBtn, _reopen });

            _status = new Label { Dock = DockStyle.Bottom, Height = 26, Padding = new Padding(10, 4, 10, 0), ForeColor = SystemColors.GrayText };

            Controls.Add(listHost);
            Controls.Add(header);
            Controls.Add(buttons);
            Controls.Add(_status);

            _iconsBtn.Click += (s, e) => Run(true);
            _namesBtn.Click += (s, e) => Run(false);
            _refreshBtn.Click += (s, e) => LoadList();
            _backupsBtn.Click += (s, e) =>
            {
                Directory.CreateDirectory(EdgeData.BackupDir);
                Process.Start("explorer.exe", "\"" + EdgeData.BackupDir + "\"");
            };

            Load += (s, e) => LoadList();
        }

        private void LoadList()
        {
            _list.Items.Clear();
            List<ProfileInfo> profiles;
            try { profiles = EdgeData.LoadProfiles(); }
            catch (Exception ex) { _status.Text = "Couldn't read Edge profiles: " + ex.Message; return; }

            if (profiles.Count == 0)
            {
                _status.Text = "No Edge profiles found in " + EdgeData.UserDataDir;
                return;
            }
            foreach (var p in profiles)
            {
                var item = new ListViewItem(p.DisplayName) { Tag = p, Checked = p.Error == null && p.BarCount > 0 };
                item.SubItems.Add(p.Account ?? "");
                item.SubItems.Add(p.Folder);
                item.SubItems.Add(p.Error == null ? p.BarCount.ToString() : "error");
                item.SubItems.Add(p.Error == null ? p.IconOnlyCount.ToString() : "");
                if (p.Error != null) item.ToolTipText = p.Error;
                _list.Items.Add(item);
            }
            _status.Text = EdgeData.IsEdgeRunning()
                ? "Edge is running. It will be closed (after you confirm) when you apply a change."
                : "Edge is closed. Ready.";
        }

        private void Run(bool iconOnly)
        {
            var selected = _list.CheckedItems.Cast<ListViewItem>().Select(i => (ProfileInfo)i.Tag).Where(p => p.Error == null).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "Tick at least one profile first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            bool wasRunning = EdgeData.IsEdgeRunning();
            if (wasRunning)
            {
                var answer = MessageBox.Show(this,
                    "Edge has to be closed for this change to stick (it rewrites the bookmarks file when it exits).\n\n" +
                    "Close Edge now? Your tabs come back when it reopens if Edge is set to continue where you left off.",
                    Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (answer != DialogResult.OK) return;

                SetBusy(true, "Closing Edge…");
                bool closed = EdgeData.CloseEdge(() =>
                    (bool)Invoke(new Func<bool>(() => MessageBox.Show(this,
                        "Edge didn't close on its own. It may be showing a \"Close all tabs?\" prompt.\n\nForce Edge to close?",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)));
                if (!closed)
                {
                    SetBusy(false, "Edge is still running. Nothing was changed.");
                    return;
                }
            }

            SetBusy(true, "Updating bookmarks…");
            var report = new StringBuilder();
            foreach (var p in selected)
            {
                try
                {
                    int n = EdgeData.Apply(p, iconOnly, out _);
                    report.AppendLine(n == 0
                        ? $"{p.DisplayName}: nothing to change."
                        : $"{p.DisplayName}: {n} bookmark(s) set to {(iconOnly ? "icon only" : "show names")}.");
                }
                catch (Exception ex)
                {
                    report.AppendLine($"{p.DisplayName}: FAILED, {ex.Message}");
                }
            }

            if (wasRunning && _reopen.Checked) EdgeData.StartEdge();
            SetBusy(false, "Done.");
            LoadList();
            MessageBox.Show(this, report.ToString() + "\nBackups are kept in:\n" + EdgeData.BackupDir, Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void SetBusy(bool busy, string message)
        {
            _status.Text = message;
            UseWaitCursor = busy;
            _iconsBtn.Enabled = _namesBtn.Enabled = _refreshBtn.Enabled = !busy;
            Application.DoEvents();
        }
    }
}
