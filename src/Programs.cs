// Vibe Cleaner - Programs: installed programs, apps that don't show up in Add/Remove Programs,
// and installer files sitting in Downloads.
//
// How "hidden" apps are found:
//   Add/Remove Programs is just a list of registry entries (the Uninstall keys). Anything that was
//   unzipped, copied, self-updated into AppData or left behind by a bad uninstaller has no entry.
//   We look at the places programs live (Program Files, AppData, AppData\Local\Programs, Downloads,
//   the top level of every fixed drive). A folder counts as "registered" when any uninstall entry
//   mentions its path, or its name matches a registered program or publisher. Folders that contain
//   only Microsoft programs are ignored. Everything else is listed with its measured size.
//
// Removal of unregistered items always goes to the Recycle Bin, so it can be undone.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace VibeCleaner
{
    enum ProgKind { Installed = 0, Unregistered = 1, Installer = 2 }

    class ProgEntry
    {
        public ProgKind Kind;
        public string Name, Publisher, Version, Status, Location;
        public long Size = -1;
        public DateTime Date;
        public string UninstallCmd;
        public RegistryHive Hive;
        public string RegKey;
        public bool BrokenUninstaller;
        public string Path;   // file or folder that gets recycled (Unregistered / Installer)

        public string FullRegKey { get { return (Hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM") + "\\" + RegKey; } }
    }

    static class ProgramScanner
    {
        static readonly string[] InstallerExt = { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".iso" };

        // Folder names that belong to Windows itself or hold data rather than programs.
        static readonly HashSet<string> SkipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users", "Recovery", "System Volume Information",
            "PerfLogs", "Documents and Settings", "OneDriveTemp", "Config.Msi", "MSOCache", "Common Files", "Internet Explorer",
            "ModifiableWindowsApps", "Reference Assemblies", "Uninstall Information", "MSBuild", "dotnet", "WindowsApps",
            "Packages", "Temp", "Programs", "VirtualStore", "CrashDumps", "D3DSCache", "VibeCleaner", "Package Cache",
        };

        // Well-known unregistered folders that deserve an explanation.
        static readonly Dictionary<string, string> Hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "EasyAntiCheat", "Anti-cheat used by games (games reinstall it)" },
            { "BattlEye", "Anti-cheat used by games (games reinstall it)" },
            { "ms-playwright", "Browsers downloaded by the Playwright dev tool" },
            { "electron-builder", "Build cache from electron-builder (dev tool)" },
        };

        public static List<ProgEntry> ScanAll(IProgress<string> progress)
        {
            var hay = new StringBuilder();
            var names = new List<string>();
            var all = ScanInstalled(hay, names, progress);
            all.AddRange(ScanUnregistered(hay.ToString().ToLowerInvariant(), names, progress));
            all.AddRange(ScanInstallers());
            return all;
        }

        // ---------- installed (Add/Remove Programs) ----------

        static List<ProgEntry> ScanInstalled(StringBuilder hay, List<string> names, IProgress<string> progress)
        {
            progress.Report("Reading installed programs...");
            var list = new List<ProgEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sources = new[] {
                new { Hive = RegistryHive.LocalMachine, Path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" },
                new { Hive = RegistryHive.LocalMachine, Path = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" },
                new { Hive = RegistryHive.CurrentUser,  Path = @"Software\Microsoft\Windows\CurrentVersion\Uninstall" },
                new { Hive = RegistryHive.CurrentUser,  Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" },
            };
            foreach (var src in sources)
                using (var root = RegistryKey.OpenBaseKey(src.Hive, RegistryView.Registry64))
                using (var k = root.OpenSubKey(src.Path))
                {
                    if (k == null) continue;
                    foreach (var sub in k.GetSubKeyNames())
                        using (var s = k.OpenSubKey(sub))
                        {
                            if (s == null) continue;
                            // Every path mentioned by any entry (even hidden ones) marks that folder as "known".
                            foreach (var vn in s.GetValueNames())
                            {
                                var v = s.GetValue(vn) as string;
                                if (v != null) hay.Append(Environment.ExpandEnvironmentVariables(v)).Append('\n');
                            }
                            string name = s.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            string pub = s.GetValue("Publisher") as string;
                            names.Add(Norm(name));
                            if (!string.IsNullOrWhiteSpace(pub)) names.Add(Norm(pub));

                            // Same filtering rules as Windows' own list.
                            if (ToInt(s.GetValue("SystemComponent")) == 1 || s.GetValue("ParentKeyName") != null) continue;
                            string rt = s.GetValue("ReleaseType") as string;
                            if (rt != null && (rt.IndexOf("Update", StringComparison.OrdinalIgnoreCase) >= 0 || rt == "Hotfix")) continue;
                            string uninst = s.GetValue("UninstallString") as string;
                            if (string.IsNullOrWhiteSpace(uninst)) continue;
                            string ver = s.GetValue("DisplayVersion") as string;
                            if (!seen.Add(name + "|" + ver)) continue;

                            var e = new ProgEntry
                            {
                                Kind = ProgKind.Installed, Name = name.Trim(), Publisher = pub, Version = ver,
                                UninstallCmd = uninst, Hive = src.Hive, RegKey = src.Path + "\\" + sub, Status = "Installed"
                            };
                            e.Location = ResolveLocation(s, uninst);
                            int kb = ToInt(s.GetValue("EstimatedSize"));
                            if (kb > 0) e.Size = (long)kb * 1024;
                            string d = s.GetValue("InstallDate") as string;
                            DateTime dt;
                            if (d != null && DateTime.TryParseExact(d.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) e.Date = dt;
                            string exe = RegScanner.ExtractPath(uninst);
                            if (exe != null && RegScanner.IsDefinitelyMissing(exe)) { e.BrokenUninstaller = true; e.Status = "Uninstaller missing"; }
                            list.Add(e);
                        }
                }

            // Measure programs that don't report their own size (in parallel; local disks only).
            var toMeasure = list.Where(x => x.Size < 0 && x.Location != null && PathUtil.IsLocalDisk(x.Location)).ToList();
            progress.Report("Measuring " + toMeasure.Count + " programs that don't report their size...");
            Parallel.ForEach(toMeasure, new ParallelOptions { MaxDegreeOfParallelism = 4 }, e => e.Size = DirSize(e.Location));
            return list;
        }

        static string ResolveLocation(RegistryKey s, string uninst)
        {
            string loc = s.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(loc))
            {
                loc = Environment.ExpandEnvironmentVariables(loc.Trim().Trim('"')).TrimEnd('\\');
                if (Directory.Exists(loc) && PathUtil.IsSpecificFolder(loc)) return loc;
            }
            string icon = s.GetValue("DisplayIcon") as string;
            if (!string.IsNullOrWhiteSpace(icon))
            {
                string p = icon.Trim().Trim('"');
                int comma = p.LastIndexOf(',');
                if (comma > 2) p = p.Substring(0, comma).Trim('"');
                string dir = DirOf(p);
                if (dir != null) return dir;
            }
            string ex = RegScanner.ExtractPath(uninst);
            return ex != null ? DirOf(ex) : null;
        }

        static string DirOf(string file)
        {
            try
            {
                file = Environment.ExpandEnvironmentVariables(file);
                if (!System.IO.Path.IsPathRooted(file)) return null;
                string dir = System.IO.Path.GetDirectoryName(file);
                if (dir == null || !Directory.Exists(dir)) return null;
                string low = dir.ToLowerInvariant() + "\\";
                if (low.Contains(@"\windows\") || low.Contains(@"\package cache\") || low.Contains(@"\installer\")) return null;
                return PathUtil.IsSpecificFolder(dir) ? dir : null;
            }
            catch { return null; }
        }

        // ---------- not in Add/Remove ----------

        static List<ProgEntry> ScanUnregistered(string hay, List<string> names, IProgress<string> progress)
        {
            var result = new List<ProgEntry>();
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string ownDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

            var roots = new List<Tuple<string, string, bool>>();   // folder, label, requireExe
            roots.Add(Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files", false));
            roots.Add(Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files (x86)", false));
            roots.Add(Tuple.Create(System.IO.Path.Combine(la, "Programs"), @"AppData\Local\Programs", false));
            roots.Add(Tuple.Create(la, @"AppData\Local", true));
            roots.Add(Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"AppData\Roaming", true));
            roots.Add(Tuple.Create(PathUtil.Downloads, "Downloads", true));
            foreach (var d in DriveInfo.GetDrives())
                if (PathUtil.IsLocalDisk(d.Name)) roots.Add(Tuple.Create(d.RootDirectory.FullName, "Drive " + d.Name.TrimEnd('\\'), true));

            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root.Item1) || !Directory.Exists(root.Item1)) continue;
                DirectoryInfo[] subs;
                try { subs = new DirectoryInfo(root.Item1).GetDirectories(); } catch { continue; }
                foreach (var dir in subs)
                {
                    string full = dir.FullName.TrimEnd('\\');
                    string name = dir.Name;
                    if (!done.Add(full)) continue;
                    if ((dir.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                    if (SkipNames.Contains(name) || name.StartsWith("$") || name.StartsWith(".")) continue;
                    if (name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(full, ownDir, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!PathUtil.IsSpecificFolder(full)) continue;
                    if (IsRegistered(full.ToLowerInvariant(), name, hay, names)) continue;

                    progress.Report("Checking " + full + "...");
                    var exes = FindExes(full, 3, 40);
                    if (root.Item3 && exes.Count == 0) continue;
                    // Windows components (e.g. WSL) aren't always registered: skip folders whose main program is Microsoft's.
                    if (exes.Count > 0 && IsMicrosoft(exes.OrderByDescending(x => x.Length).First())) continue;

                    long size = DirSize(full);
                    if (size == 0) continue;
                    var e = new ProgEntry { Kind = ProgKind.Unregistered, Name = name, Path = full, Location = full, Size = size };
                    if (exes.Count == 0)
                    {
                        e.Status = "Leftover folder (no program inside)";
                        try { e.Date = dir.LastWriteTime; } catch { }
                    }
                    else
                    {
                        var main = exes.OrderByDescending(x => x.Length).First();
                        e.Status = root.Item2 == "Downloads" ? "Portable app in Downloads" : "Not in Add/Remove (" + root.Item2 + ")";
                        if (name.EndsWith("-updater", StringComparison.OrdinalIgnoreCase))
                            e.Status = "Update cache for an app (re-downloaded if needed)";
                        foreach (var h in Hints)
                            if (name.IndexOf(h.Key, StringComparison.OrdinalIgnoreCase) >= 0) e.Status = h.Value;
                        e.Date = exes.Max(x => x.LastWriteTime);
                        try
                        {
                            var vi = FileVersionInfo.GetVersionInfo(main.FullName);
                            e.Publisher = vi.CompanyName;
                            if (!string.IsNullOrWhiteSpace(vi.ProductName) && Norm(vi.ProductName) != Norm(name)) e.Name = name + "  -  " + vi.ProductName.Trim();
                        }
                        catch { }
                    }
                    result.Add(e);
                }
            }
            return result;
        }

        static bool IsRegistered(string folderLower, string name, string hay, List<string> names)
        {
            if (hay.Contains(folderLower + "\\") || hay.Contains(folderLower + "\"") || hay.Contains(folderLower + "\n")) return true;
            string n = Norm(name);
            if (n.Length < 4) return false;
            foreach (var nm in names)
                if (nm.Contains(n) || (nm.Length >= 4 && n.Contains(nm))) return true;
            return false;
        }

        static bool IsMicrosoft(FileInfo f)
        {
            try
            {
                string c = FileVersionInfo.GetVersionInfo(f.FullName).CompanyName;
                return c != null && c.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        static List<FileInfo> FindExes(string dir, int maxDepth, int max)
        {
            var found = new List<FileInfo>();
            var q = new Queue<KeyValuePair<DirectoryInfo, int>>();
            q.Enqueue(new KeyValuePair<DirectoryInfo, int>(new DirectoryInfo(dir), 0));
            while (q.Count > 0 && found.Count < max)
            {
                var cur = q.Dequeue();
                FileSystemInfo[] items;
                try { items = cur.Key.GetFileSystemInfos(); } catch { continue; }
                foreach (var i in items)
                {
                    if ((i.Attributes & FileAttributes.ReparsePoint) != 0 || PathUtil.IsCloudPlaceholder(i)) continue;
                    var fi = i as FileInfo;
                    if (fi != null) { if (fi.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) found.Add(fi); }
                    else if (cur.Value < maxDepth) q.Enqueue(new KeyValuePair<DirectoryInfo, int>((DirectoryInfo)i, cur.Value + 1));
                }
            }
            return found;
        }

        // ---------- installers in Downloads ----------

        static List<ProgEntry> ScanInstallers()
        {
            var list = new List<ProgEntry>();
            string dl = PathUtil.Downloads;
            if (!Directory.Exists(dl)) return list;
            FileInfo[] files;
            try { files = new DirectoryInfo(dl).GetFiles(); } catch { return list; }
            foreach (var f in files)
            {
                if (!InstallerExt.Contains(f.Extension.ToLowerInvariant())) continue;
                var e = new ProgEntry { Kind = ProgKind.Installer, Name = f.Name, Path = f.FullName, Location = dl, Size = f.Length, Date = f.LastWriteTime, Status = "Installer file" };
                if (f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !PathUtil.IsCloudPlaceholder(f))
                    try { e.Publisher = FileVersionInfo.GetVersionInfo(f.FullName).CompanyName; } catch { }
                list.Add(e);
            }
            return list;
        }

        // ---------- helpers ----------

        public static long DirSize(string dir)
        {
            long total = 0;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(dir));
            while (stack.Count > 0)
            {
                FileSystemInfo[] items;
                try { items = stack.Pop().GetFileSystemInfos(); } catch { continue; }
                foreach (var i in items)
                {
                    if ((i.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var fi = i as FileInfo;
                    if (fi != null) total += fi.Length;   // a placeholder's size is known without downloading it
                    else if (!PathUtil.IsCloudPlaceholder(i)) stack.Push((DirectoryInfo)i);
                }
            }
            return total;
        }

        static string Norm(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        static int ToInt(object o)
        {
            if (o is int) return (int)o;
            int v;
            return o != null && int.TryParse(o.ToString(), out v) ? v : 0;
        }

        // ---------- actions ----------

        public static Process LaunchUninstaller(ProgEntry e)
        {
            string cmd = Environment.ExpandEnvironmentVariables(e.UninstallCmd.Trim());
            // Some MSI entries say "/I{GUID}" (modify); "/X{GUID}" is the actual uninstall.
            if (cmd.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0)
                cmd = Regex.Replace(cmd, @"/I\s*(\{[0-9A-Fa-f\-]+\})", "/X$1", RegexOptions.IgnoreCase);
            string exe, args;
            if (cmd.StartsWith("\"") && cmd.IndexOf('"', 1) > 0)
            {
                int end = cmd.IndexOf('"', 1);
                exe = cmd.Substring(1, end - 1); args = cmd.Substring(end + 1).Trim();
            }
            else
            {
                int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (i >= 0) { exe = cmd.Substring(0, i + 4); args = cmd.Substring(i + 4).Trim(); }
                else { exe = cmd; args = ""; }
            }
            App.Log("Uninstall: " + e.Name + " -> " + exe + " " + args);
            return Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
        }

        public static bool EntryExists(ProgEntry e)
        {
            using (var root = RegistryKey.OpenBaseKey(e.Hive, RegistryView.Registry64))
            using (var k = root.OpenSubKey(e.RegKey))
                return k != null;
        }

        public static string RemoveEntry(ProgEntry e)
        {
            string err;
            string backup = RegBackup.Export(new[] { e.FullRegKey }, "uninstall-entry", out err);
            if (backup == null) return "backup failed, nothing changed: " + err;
            try
            {
                int cut = e.RegKey.LastIndexOf('\\');
                using (var root = RegistryKey.OpenBaseKey(e.Hive, RegistryView.Registry64))
                using (var parent = root.OpenSubKey(e.RegKey.Substring(0, cut), true))
                    parent.DeleteSubKeyTree(e.RegKey.Substring(cut + 1), false);
                App.Log("Removed uninstall entry " + e.FullRegKey + " (backup " + backup + ")");
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Moves a folder or file to the Recycle Bin. Must be called on the UI thread (shell dialogs).
        public static string Recycle(string path, bool isFile)
        {
            try
            {
                if (isFile)
                {
                    FileSystem.DeleteFile(path, UIOption.AllDialogs, RecycleOption.SendToRecycleBin);
                    App.Log("Recycled " + path);
                    return null;
                }
                if (!PathUtil.IsSpecificFolder(path)) return "protected folder";
                string running = RunningFrom(path);
                if (running != null) return running + " is running from this folder - close it first";
                var shortcuts = ShortcutsInto(path);
                FileSystem.DeleteDirectory(path, UIOption.AllDialogs, RecycleOption.SendToRecycleBin);
                foreach (var s in shortcuts)
                {
                    try
                    {
                        FileSystem.DeleteFile(s, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        string parent = System.IO.Path.GetDirectoryName(s);
                        if (IsStartMenuSubfolder(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
                    }
                    catch { }
                }
                App.Log("Recycled " + path + " and " + shortcuts.Count + " shortcut(s)");
                return null;
            }
            catch (OperationCanceledException) { return "cancelled"; }
            catch (UnauthorizedAccessException) { return App.IsAdmin ? "access denied" : "needs administrator - use Restart as administrator"; }
            catch (Exception ex) { return ex.Message; }
        }

        static string RunningFrom(string folder)
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string f = p.MainModule.FileName;
                    if (f.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) return p.ProcessName;
                }
                catch { }
                finally { p.Dispose(); }
            }
            return null;
        }

        static string[] ShortcutRoots()
        {
            return new[] {
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            };
        }

        static bool IsStartMenuSubfolder(string dir)
        {
            foreach (var r in ShortcutRoots().Take(2))
            {
                string programs = System.IO.Path.Combine(r, "Programs");
                if (dir.StartsWith(programs + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // Start Menu and Desktop shortcuts that point into a folder.
        static List<string> ShortcutsInto(string folder)
        {
            var result = new List<string>();
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return result;
            object shell = Activator.CreateInstance(t);
            foreach (var root in ShortcutRoots())
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                IEnumerable<string> links;
                try { links = Directory.GetFiles(root, "*.lnk", System.IO.SearchOption.AllDirectories); } catch { continue; }
                foreach (var lnk in links)
                {
                    try
                    {
                        object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                        string target = (string)sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null);
                        if (target != null && target.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) result.Add(lnk);
                    }
                    catch { }
                }
            }
            return result;
        }
    }

    // ---------- Programs tab ----------

    partial class MainForm
    {
        ListView lvProg;
        TextBox txtProgFilter;
        ComboBox cboProgShow;
        Button btnProgScan, btnUninstall, btnRecycle, btnOpenLoc;
        List<ProgEntry> progs = new List<ProgEntry>();
        int progSortCol = 1;
        bool progSortDesc = true;

        static readonly string[] ProgGroupTitles = {
            "Installed programs (shown in Add/Remove Programs)",
            "Not in Add/Remove Programs - portable apps, unregistered installs and leftovers",
            "Installer files in Downloads"
        };

        Panel BuildProgramsTab()
        {
            var page = new Panel();

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(0, 0, 0, Px(6)) };
            top.Controls.Add(new Label { Text = "Show:", AutoSize = true, Margin = new Padding(0, Px(7), Px(4), 0) });
            cboProgShow = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Px(270) };
            cboProgShow.Items.AddRange(new object[] { "Everything", "Installed programs", "Not in Add/Remove Programs", "Installer files in Downloads" });
            cboProgShow.SelectedIndex = 0;
            cboProgShow.SelectedIndexChanged += (s, e) => PopulatePrograms();
            top.Controls.Add(cboProgShow);
            top.Controls.Add(new Label { Text = "Search:", AutoSize = true, Margin = new Padding(Px(16), Px(7), Px(4), 0) });
            txtProgFilter = new TextBox { Width = Px(240) };
            txtProgFilter.TextChanged += (s, e) => PopulatePrograms();
            top.Controls.Add(txtProgFilter);

            lvProg = new DarkListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, ShowItemToolTips = true, HideSelection = false };
            var cols = new[] { "Name", "Size", "Publisher", "Status", "Location", "Date" };
            var widths = new[] { 260, 85, 150, 200, 300, 85 };
            for (int i = 0; i < cols.Length; i++) lvProg.Columns.Add(cols[i], Px(widths[i]));
            lvProg.Columns[1].TextAlign = HorizontalAlignment.Right;
            Theme.StyleListView(lvProg, Px);
            lvProg.ColumnClick += (s, e) =>
            {
                if (progSortCol == e.Column) progSortDesc = !progSortDesc;
                else { progSortCol = e.Column; progSortDesc = e.Column == 1 || e.Column == 5; }
                PopulatePrograms();
            };
            lvProg.SelectedIndexChanged += (s, e) => UpdateProgButtons();
            lvProg.DoubleClick += (s, e) => OpenSelectedLocation();

            var bar = ButtonBar();
            btnProgScan = Btn("Scan", async (s, e) => await ScanProgramsAsync(null));
            btnUninstall = Btn("Uninstall...", async (s, e) => await UninstallSelectedAsync()); Theme.MarkPrimary(btnUninstall);
            btnRecycle = Btn("Move to Recycle Bin...", (s, e) => RecycleSelected());
            btnOpenLoc = Btn("Open location", (s, e) => OpenSelectedLocation());
            var hint = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(Px(12), Px(9), 0, 0), Text = "Click a column header to sort." };
            bar.Controls.AddRange(new Control[] { btnProgScan, btnUninstall, btnRecycle, btnOpenLoc, hint });

            page.Controls.Add(lvProg);
            page.Controls.Add(top);
            page.Controls.Add(bar);
            UpdateProgButtons();
            return page;
        }

        List<ProgEntry> SelectedProgs()
        {
            return lvProg.SelectedItems.Cast<ListViewItem>().Select(i => (ProgEntry)i.Tag).ToList();
        }

        void UpdateProgButtons()
        {
            if (lvProg == null || busy) return;
            var sel = SelectedProgs();
            btnUninstall.Enabled = sel.Count == 1 && sel[0].Kind == ProgKind.Installed;
            btnUninstall.Text = sel.Count == 1 && sel[0].BrokenUninstaller ? "Remove from list..." : "Uninstall...";
            btnRecycle.Enabled = sel.Count > 0 && sel.All(p => p.Kind != ProgKind.Installed);
            btnOpenLoc.Enabled = sel.Count == 1 && sel[0].Location != null;
        }

        void PopulatePrograms()
        {
            if (lvProg == null) return;
            string f = txtProgFilter.Text.Trim();
            int show = cboProgShow.SelectedIndex;
            var list = progs.Where(p => show == 0 || (int)p.Kind == show - 1)
                            .Where(p => f.Length == 0 || Has(p.Name, f) || Has(p.Publisher, f) || Has(p.Location, f)).ToList();

            Comparison<ProgEntry> cmp;
            switch (progSortCol)
            {
                case 1: cmp = (a, b) => a.Size.CompareTo(b.Size); break;
                case 2: cmp = (a, b) => string.Compare(a.Publisher, b.Publisher, StringComparison.OrdinalIgnoreCase); break;
                case 3: cmp = (a, b) => string.Compare(a.Status, b.Status, StringComparison.OrdinalIgnoreCase); break;
                case 4: cmp = (a, b) => string.Compare(a.Location, b.Location, StringComparison.OrdinalIgnoreCase); break;
                case 5: cmp = (a, b) => a.Date.CompareTo(b.Date); break;
                default: cmp = (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); break;
            }
            list.Sort(cmp);
            if (progSortDesc) list.Reverse();

            lvProg.BeginUpdate();
            lvProg.Items.Clear();
            lvProg.Groups.Clear();
            var groups = ProgGroupTitles.Select(t => new ListViewGroup(t)).ToArray();
            lvProg.Groups.AddRange(groups);
            foreach (var p in list)
            {
                var it = new ListViewItem(new[] {
                    p.Name, p.Size >= 0 ? App.FormatBytes(p.Size) : "?", p.Publisher ?? "", p.Status ?? "",
                    p.Location ?? "", p.Date == default(DateTime) ? "" : p.Date.ToString("yyyy-MM-dd")
                }, groups[(int)p.Kind]) { Tag = p, ToolTipText = p.Path ?? p.Location ?? p.Name };
                if (p.BrokenUninstaller || p.Kind == ProgKind.Unregistered) it.ForeColor = Theme.Warning;
                lvProg.Items.Add(it);
            }
            lvProg.EndUpdate();
            UpdateProgButtons();
        }

        static bool Has(string s, string f) { return s != null && s.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0; }

        string ProgSummary()
        {
            var parts = new List<string>();
            string[] labels = { "installed", "not in Add/Remove", "installers in Downloads" };
            for (int k = 0; k < 3; k++)
            {
                var g = progs.Where(p => (int)p.Kind == k).ToList();
                parts.Add(g.Count + " " + labels[k] + " (" + App.FormatBytes(g.Where(p => p.Size > 0).Sum(p => p.Size)) + ")");
            }
            return string.Join("  |  ", parts);
        }

        async Task ScanProgramsAsync(string prefix)
        {
            if (busy) return;
            SetBusy(true);
            var progress = new Progress<string>(SetStatus);
            progs = await Task.Run(() => ProgramScanner.ScanAll(progress));
            SetBusy(false);
            PopulatePrograms();
            SetStatus((prefix != null ? prefix + "  " : "") + ProgSummary());
        }

        async Task UninstallSelectedAsync()
        {
            var sel = SelectedProgs();
            if (sel.Count != 1 || sel[0].Kind != ProgKind.Installed) return;
            var p = sel[0];

            if (p.BrokenUninstaller)
            {
                if (p.Hive == RegistryHive.LocalMachine && !App.IsAdmin)
                {
                    DarkMessageBox.Show(this, "This entry is system-wide. Restart Vibe Cleaner as administrator to remove it.", "Vibe Cleaner", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (DarkMessageBox.Show(this, p.Name + "'s uninstaller no longer exists, so it can't be uninstalled normally.\n\nRemove it from the programs list? A .reg backup is saved first.",
                        "Vibe Cleaner", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                string err = ProgramScanner.RemoveEntry(p);
                if (err != null) DarkMessageBox.Show(this, "Couldn't remove the entry: " + err, "Vibe Cleaner", MessageBoxButtons.OK, MessageBoxIcon.Error);
                else { progs.Remove(p); PopulatePrograms(); SetStatus("Removed " + p.Name + " from the list. " + ProgSummary()); }
                return;
            }

            if (DarkMessageBox.Show(this, "Run the uninstaller for " + p.Name + "?", "Vibe Cleaner", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Process proc;
            try { proc = ProgramScanner.LaunchUninstaller(p); }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223)   // 1223 = UAC prompt cancelled
                    DarkMessageBox.Show(this, "Couldn't start the uninstaller: " + ex.Message, "Vibe Cleaner", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            SetBusy(true);
            SetStatus("Waiting for the " + p.Name + " uninstaller to finish...");
            if (proc != null) { await Task.Run(() => proc.WaitForExit()); proc.Dispose(); }
            await Task.Delay(1500);
            SetBusy(false);

            bool stillInstalled = ProgramScanner.EntryExists(p);
            if (!stillInstalled && p.Location != null && Directory.Exists(p.Location) && PathUtil.IsSpecificFolder(p.Location))
            {
                long left = await Task.Run(() => ProgramScanner.DirSize(p.Location));
                if (left > 0 && DarkMessageBox.Show(this, p.Name + " was uninstalled, but it left " + App.FormatBytes(left) + " behind in:\n\n" + p.Location +
                        "\n\nMove that folder to the Recycle Bin?", "Vibe Cleaner", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    string err = ProgramScanner.Recycle(p.Location, false);
                    if (err != null) DarkMessageBox.Show(this, "Couldn't remove the leftover folder: " + err, "Vibe Cleaner", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            await ScanProgramsAsync(stillInstalled
                ? p.Name + " is still installed - if its uninstaller is still open, finish it and click Scan."
                : p.Name + " was uninstalled.");
        }

        void RecycleSelected()
        {
            var sel = SelectedProgs().Where(p => p.Kind != ProgKind.Installed).ToList();
            if (sel.Count == 0) return;
            long total = sel.Sum(p => Math.Max(0, p.Size));
            string names = string.Join("\n", sel.Take(12).Select(p => "  - " + p.Path));
            if (sel.Count > 12) names += "\n  ... and " + (sel.Count - 12) + " more";
            string q = "Move " + sel.Count + " item(s), " + App.FormatBytes(total) + ", to the Recycle Bin?\n\n" + names +
                       "\n\nStart Menu and Desktop shortcuts pointing to these folders are removed too. Check what each one is first - " +
                       "you can restore anything from the Recycle Bin.";
            if (DarkMessageBox.Show(this, q, "Vibe Cleaner", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            var errors = new List<string>();
            long freed = 0;
            UseWaitCursor = true;
            foreach (var p in sel)
            {
                SetStatus("Moving " + p.Name + " to the Recycle Bin...");
                Application.DoEvents();
                string err = ProgramScanner.Recycle(p.Path, p.Kind == ProgKind.Installer);
                if (err == null) { progs.Remove(p); freed += Math.Max(0, p.Size); }
                else if (err != "cancelled") errors.Add(p.Name + ": " + err);
            }
            UseWaitCursor = false;
            PopulatePrograms();
            SetStatus("Moved " + App.FormatBytes(freed) + " to the Recycle Bin (empty it from the Cleaner tab to free the space).  " + ProgSummary());
            if (errors.Count > 0)
                DarkMessageBox.Show(this, "Some items weren't moved:\n\n" + string.Join("\n", errors), "Vibe Cleaner", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void OpenSelectedLocation()
        {
            var sel = SelectedProgs();
            if (sel.Count != 1) return;
            var p = sel[0];
            if (p.Path != null && File.Exists(p.Path)) App.Shell("explorer.exe", "/select,\"" + p.Path + "\"");
            else if (p.Location != null && Directory.Exists(p.Location)) App.Shell(p.Location);
        }
    }
}
