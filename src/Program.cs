// Vibe Cleaner - entry point, UI and helpers.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Vibe Cleaner")]
[assembly: System.Reflection.AssemblyProduct("Vibe Cleaner")]
[assembly: System.Reflection.AssemblyVersion("1.1.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.1.1.0")]

namespace VibeCleaner
{
    static class App
    {
        public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VibeCleaner");
        public static readonly string BackupDir = Path.Combine(DataDir, "Backups");
        static readonly string LogFile = Path.Combine(DataDir, "cleaner.log");
        static readonly string SettingsFile = Path.Combine(DataDir, "selection.txt");
        public const string TaskName = "Vibe Cleaner Weekly";

        public static readonly bool IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Any(a => a.Equals("/auto", StringComparison.OrdinalIgnoreCase) || a.Equals("--auto", StringComparison.OrdinalIgnoreCase)))
                return RunAuto();

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Theme.EnableDarkControls();
            Application.Run(new MainForm());
            return 0;
        }

        // Silent mode for Task Scheduler: cleans the saved selection (or the recommended defaults).
        static int RunAuto()
        {
            var saved = LoadSelection();
            long total = 0;
            Log("Automatic clean started" + (IsAdmin ? " (administrator)" : ""));
            foreach (var t in Catalog.Build())
            {
                bool selected = saved != null ? saved.Contains(t.Id) : t.DefaultOn;
                if (!selected || !t.Available || !t.IsPresent()) continue;
                var r = t.Execute(false);
                total += r.Bytes;
                Log("  " + t.Name + ": " + t.Describe(r) + (r.Note != null ? " - " + r.Note : "") + (r.Skipped > 0 ? ", " + r.Skipped + " in use" : ""));
            }
            Log("Automatic clean finished: freed " + FormatBytes(total));
            return 0;
        }

        public static HashSet<string> LoadSelection()
        {
            try { if (File.Exists(SettingsFile)) return new HashSet<string>(File.ReadAllLines(SettingsFile).Where(l => l.Trim().Length > 0)); }
            catch { }
            return null;
        }

        public static void SaveSelection(IEnumerable<string> ids)
        {
            try { Directory.CreateDirectory(DataDir); File.WriteAllLines(SettingsFile, ids.ToArray()); } catch { }
        }

        public static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 2 * 1024 * 1024) File.Delete(LogFile);   // keep the log small
                File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
            }
            catch { }
        }

        public static string FormatBytes(long b)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            double v = b; int i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return (i == 0 ? v.ToString("0") : v.ToString("0.0")) + " " + u[i];
        }

        public static int RunHidden(string exe, string args, out string output)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                output = o + err.Result;
                return p.ExitCode;
            }
        }

        // Opens a visible console so the user can watch long-running Windows tools.
        public static void RunConsole(string command)
        {
            Process.Start(new ProcessStartInfo("cmd.exe", "/c " + command + " & echo. & pause") { UseShellExecute = true });
        }

        public static void Shell(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
        }

        public static void Shell(string target, string args)
        {
            try { Process.Start(new ProcessStartInfo(target, args) { UseShellExecute = true }); } catch { }
        }

        public static bool CreateRestorePoint(out string output)
        {
            return RunHidden("powershell.exe",
                "-NoProfile -NonInteractive -Command \"Checkpoint-Computer -Description 'Vibe Cleaner registry fix' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop\"",
                out output) == 0;
        }

        public static void RestartElevated()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true, Verb = "runas" });
                Application.Exit();
            }
            catch (System.ComponentModel.Win32Exception) { }   // UAC prompt cancelled
        }
    }

    partial class MainForm : Form
    {
        readonly float scale;
        ListView lvClean, lvReg;
        Button btnAnalyze, btnClean, btnScan, btnFix, btnRestore;
        CheckBox chkRestorePoint;
        Label lblStatus;
        bool busy;

        int Px(int v) { return (int)Math.Round(v * scale); }

        public MainForm()
        {
            Font = SystemFonts.MessageBoxFont;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            Text = "Vibe Cleaner" + (App.IsAdmin ? "  (Administrator)" : "");
            ClientSize = new Size(Px(880), Px(600));
            MinimumSize = new Size(Px(640), Px(440));
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Theme.TitleBar(this);

            lblStatus = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(Px(14), 0, 0, 0), ForeColor = Theme.Muted };
            var statusBar = new Panel { Dock = DockStyle.Bottom, Height = Px(32), BackColor = Theme.Panel };
            statusBar.Paint += (s, e) => { using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, statusBar.Width, 0); };
            statusBar.Controls.Add(lblStatus);

            // Custom tab strip + page host (the stock TabControl can't be themed dark).
            var pages = new[] { Page(BuildCleanerTab()), Page(BuildProgramsTab()), Page(BuildRegistryTab()), Page(BuildToolsTab()) };
            var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Px(16), Px(14), Px(16), Px(12)) };
            foreach (var p in pages) host.Controls.Add(p);
            var strip = new TabStrip(Px, Font);
            foreach (var t in new[] { "Cleaner", "Programs", "Registry", "Tools" }) strip.AddTab(t);
            strip.SelectedChanged += async i =>
            {
                for (int k = 0; k < pages.Length; k++) pages[k].Visible = k == i;
                // Scan programs the first time the tab is opened.
                if (i == 1 && progs.Count == 0 && !busy) await ScanProgramsAsync(null);
            };
            strip.SelectedIndex = 0;

            Controls.Add(host);                       // Fill first, edges after (WinForms docks in reverse order)
            if (!App.IsAdmin) Controls.Add(BuildAdminBanner());
            Controls.Add(strip);
            Controls.Add(statusBar);
            Theme.Apply(this);

            SetStatus("Ready. Click Analyze to see how much space can be freed.");
            FormClosing += (s, e) => SaveSelection();
        }

        // ---------- shared UI helpers ----------

        ListView NewListView(string[] cols, int[] widths)
        {
            var lv = new DarkListView
            {
                Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true,
                ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable
            };
            for (int i = 0; i < cols.Length; i++) lv.Columns.Add(cols[i], Px(widths[i]));
            Theme.StyleListView(lv, Px);
            return lv;
        }

        // Wraps a tab's content so it can be shown/hidden by the tab strip.
        static Panel Page(Control content)
        {
            content.Dock = DockStyle.Fill;
            var p = new Panel { Dock = DockStyle.Fill, Visible = false };
            p.Controls.Add(content);
            return p;
        }

        FlowLayoutPanel ButtonBar()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Padding = new Padding(0, Px(10), 0, 0) };
        }

        Button Btn(string text, EventHandler onClick)
        {
            var b = new Button { Text = text, AutoSize = true, Padding = new Padding(Px(12), Px(4), Px(12), Px(4)), Margin = new Padding(0, 0, Px(8), 0) };
            b.Click += onClick;
            return b;
        }

        void SetStatus(string s) { lblStatus.Text = s; }

        void SetBusy(bool b)
        {
            busy = b;
            foreach (var c in new Control[] { btnAnalyze, btnClean, btnScan, btnFix, btnRestore, btnProgScan, btnUninstall, btnRecycle, btnOpenLoc })
                if (c != null) c.Enabled = !b;
            UseWaitCursor = b;
            if (!b) UpdateProgButtons();
        }

        Panel BuildAdminBanner()
        {
            var p = new Panel { Dock = DockStyle.Top, Height = Px(42), BackColor = Theme.AccentSoft, Padding = new Padding(Px(16), Px(6), Px(16), Px(6)) };
            var btn = Btn("Restart as administrator", (s, e) => App.RestartElevated());
            btn.Dock = DockStyle.Right;
            Theme.MarkPrimary(btn);
            var lbl = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Text,
                Text = "Running without admin rights - system-wide items (Windows temp, system error reports, HKLM registry, Tools) are disabled." };
            p.Controls.Add(lbl);
            p.Controls.Add(btn);
            return p;
        }

        // ---------- Cleaner tab ----------

        Panel BuildCleanerTab()
        {
            var page = new Panel();
            lvClean = NewListView(new[] { "Item", "Size", "Notes" }, new[] { 320, 190, 320 });
            lvClean.ItemCheck += (s, e) =>
            {
                if (!((CleanTask)lvClean.Items[e.Index].Tag).Available) e.NewValue = CheckState.Unchecked;
            };

            var bar = ButtonBar();
            btnAnalyze = Btn("Analyze", async (s, e) => await RunCleanerAsync(true));
            btnClean = Btn("Clean selected", async (s, e) => await RunCleanerAsync(false)); Theme.MarkPrimary(btnClean);
            var lnk = new LinkLabel { Text = "Reset to recommended", AutoSize = true, Margin = new Padding(Px(12), Px(9), 0, 0) };
            lnk.LinkClicked += (s, e) => { foreach (ListViewItem it in lvClean.Items) it.Checked = ((CleanTask)it.Tag).DefaultOn; };
            bar.Controls.AddRange(new Control[] { btnAnalyze, btnClean, lnk });

            page.Controls.Add(lvClean);
            page.Controls.Add(bar);
            LoadTasks();
            return page;
        }

        void LoadTasks()
        {
            var saved = App.LoadSelection();
            var groups = new Dictionary<string, ListViewGroup>();
            lvClean.BeginUpdate();
            foreach (var t in Catalog.Build().Where(t => t.IsPresent()))
            {
                ListViewGroup g;
                if (!groups.TryGetValue(t.Group, out g)) { g = new ListViewGroup(t.Group, t.Group); groups[t.Group] = g; lvClean.Groups.Add(g); }
                var it = new ListViewItem(new[] { t.Name, "", t.Available ? "" : "Requires administrator" }, g) { Tag = t, ToolTipText = t.Description };
                if (!t.Available) it.ForeColor = Theme.Faint;
                lvClean.Items.Add(it);
                it.Checked = t.Available && (saved != null ? saved.Contains(t.Id) : t.DefaultOn);
            }
            lvClean.EndUpdate();
        }

        void SaveSelection()
        {
            App.SaveSelection(lvClean.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => ((CleanTask)i.Tag).Id));
        }

        async Task RunCleanerAsync(bool dryRun)
        {
            if (busy) return;
            var selected = lvClean.Items.Cast<ListViewItem>().Where(i => i.Checked).ToList();
            if (selected.Count == 0) { SetStatus("Nothing selected."); return; }
            if (!dryRun)
            {
                string msg = "Clean " + selected.Count + " selected item(s)?\n\nFiles are deleted permanently (not moved to the Recycle Bin).";
                if (DarkMessageBox.Show(this, msg, "Vibe Cleaner", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                SaveSelection();
                App.Log("Manual clean started");
            }

            SetBusy(true);
            long bytes = 0; int skipped = 0;
            foreach (var it in selected) { it.SubItems[1].Text = ""; it.SubItems[2].Text = ""; }
            foreach (var it in selected)
            {
                var t = (CleanTask)it.Tag;
                SetStatus((dryRun ? "Analyzing " : "Cleaning ") + t.Name + "...");
                it.SubItems[1].Text = "working...";
                var r = await Task.Run(() => t.Execute(dryRun));
                it.SubItems[1].Text = t.Describe(r);
                it.SubItems[2].Text = r.Note ?? (!dryRun && r.Skipped > 0 ? r.Skipped.ToString("N0") + " in use - skipped" : "");
                bytes += r.Bytes;
                if (!dryRun)
                {
                    skipped += r.Skipped;
                    App.Log("  " + t.Name + ": " + t.Describe(r) + (r.Note != null ? " - " + r.Note : ""));
                }
            }
            SetBusy(false);

            if (dryRun) SetStatus("Analysis complete: " + App.FormatBytes(bytes) + " can be freed. Hover an item for details.");
            else
            {
                SetStatus("Done - freed " + App.FormatBytes(bytes) + (skipped > 0 ? " (" + skipped.ToString("N0") + " files in use were left alone)." : "."));
                App.Log("Manual clean finished: freed " + App.FormatBytes(bytes));
            }
        }

        // ---------- Registry tab ----------

        Panel BuildRegistryTab()
        {
            var page = new Panel();
            var info = new Label
            {
                Dock = DockStyle.Top, Height = Px(70), ForeColor = Theme.Muted,
                Text = "Scans only a few low-risk locations for leftovers that point to programs which no longer exist: startup entries, " +
                       "App Paths, 'Open with' registrations and the program-name cache. Anything uncertain (USB/network drives, unreadable paths) is ignored. " +
                       "Every fix is exported to a .reg backup first and can be undone with 'Restore a backup'. " +
                       "Note: this is tidy-up only - it frees no real space and won't make Windows noticeably faster."
            };
            lvReg = NewListView(new[] { "Entry", "Registry key", "Missing file" }, new[] { 220, 360, 270 });

            var bar = ButtonBar();
            btnScan = Btn("Scan", async (s, e) => await ScanRegistryAsync(null));
            btnFix = Btn("Fix selected...", async (s, e) => await FixRegistryAsync()); Theme.MarkPrimary(btnFix);
            btnRestore = Btn("Restore a backup...", (s, e) => RestoreBackup());
            chkRestorePoint = new CheckBox
            {
                Text = "Also create a System Restore point", AutoSize = true, Checked = App.IsAdmin, Visible = App.IsAdmin,
                Margin = new Padding(Px(12), Px(8), 0, 0)
            };
            bar.Controls.AddRange(new Control[] { btnScan, btnFix, btnRestore, chkRestorePoint });

            page.Controls.Add(lvReg);
            page.Controls.Add(info);
            page.Controls.Add(bar);
            return page;
        }

        async Task ScanRegistryAsync(string doneMessage)
        {
            SetBusy(true);
            SetStatus("Scanning registry...");
            var issues = await Task.Run(() => RegScanner.Scan());
            lvReg.BeginUpdate();
            lvReg.Items.Clear();
            lvReg.Groups.Clear();
            var groups = new Dictionary<string, ListViewGroup>();
            foreach (var i in issues)
            {
                ListViewGroup g;
                if (!groups.TryGetValue(i.Category, out g)) { g = new ListViewGroup(i.Category, i.Category); groups[i.Category] = g; lvReg.Groups.Add(g); }
                var it = new ListViewItem(new[] { i.Entry, i.FullKey, i.Target }, g) { Tag = i, Checked = true, ToolTipText = i.FullKey };
                lvReg.Items.Add(it);
            }
            lvReg.EndUpdate();
            SetBusy(false);
            string found = issues.Count == 0 ? "No problems found." : issues.Count + " leftover entr" + (issues.Count == 1 ? "y" : "ies") + " found. Review them, then click Fix selected.";
            SetStatus(doneMessage != null ? doneMessage + " " + found : found + (App.IsAdmin ? "" : " (HKLM not scanned - not running as administrator.)"));
        }

        async Task FixRegistryAsync()
        {
            if (busy) return;
            var sel = lvReg.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (RegIssue)i.Tag).ToList();
            if (sel.Count == 0) { SetStatus("Nothing selected - run Scan first."); return; }
            string q = "Remove " + sel.Count + " registry entr" + (sel.Count == 1 ? "y" : "ies") + "?\n\nA backup will be saved to:\n" + App.BackupDir;
            if (DarkMessageBox.Show(this, q, "Vibe Cleaner", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            SetBusy(true);
            if (chkRestorePoint.Checked)
            {
                SetStatus("Creating a System Restore point (this can take a minute)...");
                string rpOut = null;
                bool ok = await Task.Run(() => App.CreateRestorePoint(out rpOut));
                if (!ok)
                {
                    App.Log("Restore point failed: " + rpOut);
                    var a = DarkMessageBox.Show(this, "Windows could not create a restore point (System Protection may be turned off for C:).\n\nContinue with the .reg backup only?",
                        "Vibe Cleaner", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (a != DialogResult.Yes) { SetBusy(false); SetStatus("Cancelled - nothing changed."); return; }
                }
            }

            SetStatus("Backing up...");
            string err = null;
            string backup = await Task.Run(() => RegBackup.Export(sel.Select(i => i.FullKey), "registry", out err));
            if (backup == null)
            {
                SetBusy(false);
                DarkMessageBox.Show(this, "The backup failed, so nothing was changed.\n\n" + err, "Vibe Cleaner", MessageBoxButtons.OK, MessageBoxIcon.Error);
                SetStatus("Backup failed - nothing changed.");
                return;
            }
            int done = await Task.Run(() => sel.Count(RegScanner.Fix));
            SetBusy(false);
            await ScanRegistryAsync("Removed " + done + " of " + sel.Count + ". Backup: " + Path.GetFileName(backup) + ".");
        }

        void RestoreBackup()
        {
            Directory.CreateDirectory(App.BackupDir);
            using (var dlg = new OpenFileDialog { InitialDirectory = App.BackupDir, Filter = "Registry backup (*.reg)|*.reg", Title = "Choose a Vibe Cleaner backup to restore" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (DarkMessageBox.Show(this, "Import " + Path.GetFileName(dlg.FileName) + " back into the registry?", "Vibe Cleaner",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                string output;
                bool ok = RegBackup.Import(dlg.FileName, out output);
                App.Log("Registry restore " + (ok ? "OK: " : "FAILED: ") + dlg.FileName);
                DarkMessageBox.Show(this, ok ? "Backup restored." : "Restore failed:\n" + output.Trim() + (App.IsAdmin ? "" : "\n\nBackups that contain HKLM keys need administrator rights."),
                    "Vibe Cleaner", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
            }
        }

        // ---------- Tools tab ----------

        Panel BuildToolsTab()
        {
            var page = new Panel();
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(Px(12)) };

            AddTool(flow, "Clean up Windows Update files", "Runs DISM /StartComponentCleanup, Microsoft's supported way to remove superseded update components. Often frees several GB; takes 5-15 minutes.", true,
                (s, e) => App.RunConsole("Dism.exe /Online /Cleanup-Image /StartComponentCleanup"));
            AddTool(flow, "Clear Delivery Optimization cache", "Removes downloaded update files that Windows keeps to share with other PCs.", true,
                (s, e) => App.RunConsole("powershell.exe -NoProfile -Command \"Delete-DeliveryOptimizationCache -Force; 'Done.'\""));
            AddTool(flow, "Manage startup apps", "Turning off apps that start with Windows is the biggest real speed-up for most PCs.", false,
                (s, e) => App.Shell("ms-settings:startupapps"));
            AddTool(flow, "Open Storage Sense", "Windows' built-in automatic cleanup. Also removes Windows.old after a feature update.", false,
                (s, e) => App.Shell("ms-settings:storagesense"));
            AddTool(flow, "Schedule a weekly automatic clean", "Adds a Task Scheduler job that runs Vibe Cleaner /auto every Sunday at 12:00 with your current Cleaner selection. Results go to the log.", false,
                (s, e) => ScheduleWeekly(true));
            AddTool(flow, "Remove the weekly schedule", "Deletes the Task Scheduler job created above.", false,
                (s, e) => ScheduleWeekly(false));
            AddTool(flow, "Open log and backup folder", App.DataDir, false,
                (s, e) => { Directory.CreateDirectory(App.DataDir); App.Shell(App.DataDir); });

            page.Controls.Add(flow);
            return page;
        }

        void AddTool(FlowLayoutPanel f, string title, string desc, bool admin, EventHandler onClick)
        {
            var b = Btn(title, onClick);
            b.MinimumSize = new Size(Px(300), 0);
            b.Enabled = !admin || App.IsAdmin;
            var l = new Label
            {
                Text = desc + (admin && !App.IsAdmin ? "  (Requires administrator.)" : ""),
                AutoSize = true, MaximumSize = new Size(Px(780), 0), ForeColor = SystemColors.GrayText,
                Margin = new Padding(Px(4), Px(2), 0, Px(12))
            };
            f.Controls.Add(b);
            f.Controls.Add(l);
        }

        void ScheduleWeekly(bool create)
        {
            string output;
            int code;
            if (create)
            {
                SaveSelection();
                string tr = "\\\"" + Application.ExecutablePath + "\\\" /auto";
                code = App.RunHidden("schtasks.exe", "/Create /F /SC WEEKLY /D SUN /ST 12:00 /TN \"" + App.TaskName + "\" /TR \"" + tr + "\"", out output);
            }
            else code = App.RunHidden("schtasks.exe", "/Delete /F /TN \"" + App.TaskName + "\"", out output);

            DarkMessageBox.Show(this, code == 0
                    ? (create ? "Scheduled. Vibe Cleaner will clean your current selection every Sunday at 12:00.\n\nKeep VibeCleaner.exe in its current folder." : "Schedule removed.")
                    : "Task Scheduler reported an error:\n" + output.Trim(),
                "Vibe Cleaner", MessageBoxButtons.OK, code == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        }
    }
}
