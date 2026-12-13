// Vibe Cleaner - what gets cleaned, and how.
// Written for the C# 5 compiler that ships with Windows (no SDK needed).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VibeCleaner
{
    class Result
    {
        public long Bytes;
        public int Items;
        public int Skipped;
        public string Note;
    }

    abstract class CleanTask
    {
        public string Id, Name, Group, Description;
        public bool DefaultOn, NeedsAdmin;
        public string[] Processes;   // if any of these are running, cleaning is skipped
        public string AppName;       // friendly name for the message above

        public bool Available { get { return !NeedsAdmin || App.IsAdmin; } }
        public virtual bool IsPresent() { return true; }
        protected abstract Result Run(bool dryRun);

        public virtual string Describe(Result r)
        {
            return App.FormatBytes(r.Bytes) + "  (" + r.Items.ToString("N0") + " files)";
        }

        string RunningProcess()
        {
            if (Processes == null) return null;
            foreach (var p in Processes)
            {
                var procs = Process.GetProcessesByName(p);
                bool running = procs.Length > 0;
                foreach (var x in procs) x.Dispose();
                if (running) return AppName ?? p;
            }
            return null;
        }

        public Result Execute(bool dryRun)
        {
            if (!Available) return new Result { Note = "Requires administrator" };
            string running = RunningProcess();
            if (!dryRun && running != null) return new Result { Note = "Skipped - close " + running + " first" };
            Result r;
            try { r = Run(dryRun); }
            catch (Exception ex) { r = new Result { Note = "Error: " + ex.Message }; }
            if (dryRun && running != null && r.Note == null) r.Note = "Close " + running + " before cleaning";
            return r;
        }
    }

    // One folder (optionally with a '*' directory wildcard) + file pattern.
    class Spec
    {
        public string Path;
        public bool Recurse;
        public Regex[] Patterns;
        public bool MatchAll;

        public Spec(string path, string pattern, bool recurse)
        {
            Path = path;
            Recurse = recurse;
            MatchAll = pattern == "*";
            Patterns = pattern.Split(';').Select(p => new Regex(
                "^" + Regex.Escape(p.Trim()).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                RegexOptions.IgnoreCase)).ToArray();
        }

        public bool Matches(string fileName)
        {
            if (MatchAll) return true;
            foreach (var r in Patterns) if (r.IsMatch(fileName)) return true;
            return false;
        }
    }

    class DirTask : CleanTask
    {
        public Spec[] Specs;
        public double MinAgeHours;   // only delete files older than this (protects files in use by installers etc.)
        public bool PruneEmptyDirs;  // remove emptied sub-folders (never the root itself)

        IEnumerable<KeyValuePair<string, Spec>> Roots()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in Specs)
                foreach (var d in PathUtil.Expand(Environment.ExpandEnvironmentVariables(s.Path)))
                    if (Directory.Exists(d) && seen.Add(d + "|" + s.GetHashCode()) && PathUtil.IsSafeRoot(d, s))
                        yield return new KeyValuePair<string, Spec>(d, s);
        }

        public override bool IsPresent() { return !Available || Roots().Any(); }

        protected override Result Run(bool dryRun)
        {
            var r = new Result();
            DateTime cutoff = DateTime.Now.AddHours(-MinAgeHours);
            foreach (var kv in Roots()) Walk(new DirectoryInfo(kv.Key), kv.Value, cutoff, dryRun, r);
            return r;
        }

        void Walk(DirectoryInfo dir, Spec spec, DateTime cutoff, bool dryRun, Result r)
        {
            FileSystemInfo[] entries;
            try { entries = dir.GetFileSystemInfos(); }
            catch { r.Skipped++; return; }

            foreach (var e in entries)
            {
                // Never follow junctions/symlinks - they can point anywhere on the system.
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;

                var sub = e as DirectoryInfo;
                if (sub != null)
                {
                    if (!spec.Recurse) continue;
                    Walk(sub, spec, cutoff, dryRun, r);
                    if (!dryRun && PruneEmptyDirs)
                    {
                        try
                        {
                            sub.Refresh();
                            if (sub.LastWriteTime < cutoff && !sub.EnumerateFileSystemInfos().Any()) sub.Delete();
                        }
                        catch { }
                    }
                    continue;
                }

                var f = (FileInfo)e;
                if (!spec.Matches(f.Name)) continue;
                if (MinAgeHours > 0)
                {
                    DateTime newest = f.LastWriteTime > f.CreationTime ? f.LastWriteTime : f.CreationTime;
                    if (newest > cutoff) continue;
                }
                long len;
                try { len = f.Length; } catch { continue; }

                if (dryRun) { r.Bytes += len; r.Items++; continue; }
                try
                {
                    if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes = FileAttributes.Normal;
                    f.Delete();
                    r.Bytes += len; r.Items++;
                }
                catch { r.Skipped++; }   // in use / no permission: leave it alone
            }
        }
    }

    class RecycleBinTask : CleanTask
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint flags);

        public override string Describe(Result r)
        {
            return App.FormatBytes(r.Bytes) + "  (" + r.Items.ToString("N0") + " items)";
        }

        protected override Result Run(bool dryRun)
        {
            var info = new SHQUERYRBINFO();
            info.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
            SHQueryRecycleBin(null, ref info);
            var r = new Result { Bytes = info.i64Size, Items = (int)info.i64NumItems };
            if (!dryRun && info.i64NumItems > 0)
            {
                // 0x1 no confirmation, 0x2 no progress UI, 0x4 no sound
                int hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x7);
                if (hr != 0) r.Note = "Could not empty (0x" + hr.ToString("X") + ")";
            }
            return r;
        }
    }

    // Privacy: clears Explorer history lists in HKCU, after exporting a .reg backup.
    class RegClearTask : CleanTask
    {
        public string[] Keys;   // relative to HKCU

        public override string Describe(Result r) { return r.Items.ToString("N0") + " entries"; }

        static int CountValues(RegistryKey k)
        {
            int n = k.ValueCount;
            foreach (var name in k.GetSubKeyNames())
                using (var s = k.OpenSubKey(name)) if (s != null) n += CountValues(s);
            return n;
        }

        protected override Result Run(bool dryRun)
        {
            var r = new Result();
            var existing = new List<string>();
            foreach (var path in Keys)
                using (var k = Registry.CurrentUser.OpenSubKey(path))
                    if (k != null) { int n = CountValues(k); if (n > 0) { r.Items += n; existing.Add(path); } }

            if (dryRun || existing.Count == 0) return r;

            string err;
            if (RegBackup.Export(existing.Select(p => @"HKCU\" + p), "history", out err) == null)
            {
                return new Result { Note = "Backup failed, nothing changed: " + err };
            }
            foreach (var path in existing)
                using (var k = Registry.CurrentUser.OpenSubKey(path, true))
                {
                    if (k == null) continue;
                    foreach (var v in k.GetValueNames()) k.DeleteValue(v, false);
                    foreach (var s in k.GetSubKeyNames()) k.DeleteSubKeyTree(s, false);
                }
            return r;
        }
    }

    static class Catalog
    {
        static Spec S(string path) { return new Spec(path, "*", true); }
        static Spec S(string path, string pattern, bool recurse) { return new Spec(path, pattern, recurse); }

        static DirTask Dir(string id, string group, string name, string desc, bool on, bool admin, double minAge, bool prune, params Spec[] specs)
        {
            return new DirTask { Id = id, Group = group, Name = name, Description = desc, DefaultOn = on, NeedsAdmin = admin, MinAgeHours = minAge, PruneEmptyDirs = prune, Specs = specs };
        }

        static Spec[] Chromium(string userData)
        {
            return new[] {
                S(userData + @"\*\Cache"), S(userData + @"\*\Code Cache"), S(userData + @"\*\GPUCache"),
                S(userData + @"\ShaderCache"), S(userData + @"\GrShaderCache"), S(userData + @"\GraphiteDawnCache")
            };
        }

        // Deliberately NOT included (they cause problems or slow Windows down):
        //  - Prefetch: Windows uses it to start apps faster.
        //  - C:\Windows\Installer: needed to repair/uninstall software.
        //  - SoftwareDistribution: use the DISM tool instead (Tools tab).
        //  - Cookies, saved passwords, browser history: users rarely want these gone.
        //  - Downloads folder: that's user data.
        public static List<CleanTask> Build()
        {
            const string sys = "Windows", priv = "Privacy", web = "Browsers (cache only - logins and history are kept)", apps = "Applications";
            var L = new List<CleanTask>();

            L.Add(Dir("temp-user", sys, "Temporary files", "Files in your %TEMP% folder older than 24 hours.", true, false, 24, true,
                S(@"%TEMP%")));
            L.Add(Dir("temp-win", sys, "Windows temporary files", @"Files in C:\Windows\Temp older than 24 hours.", true, true, 24, true,
                S(@"%WINDIR%\Temp")));
            L.Add(new RecycleBinTask { Id = "recycle", Group = sys, Name = "Recycle Bin", Description = "Empties the Recycle Bin on all drives.", DefaultOn = true });
            L.Add(Dir("wer-user", sys, "Crash dumps and error reports", "Application crash dumps and queued Windows Error Reporting files for your account.", true, false, 0, true,
                S(@"%LOCALAPPDATA%\CrashDumps"),
                S(@"%LOCALAPPDATA%\Microsoft\Windows\WER\ReportArchive"),
                S(@"%LOCALAPPDATA%\Microsoft\Windows\WER\ReportQueue")));
            L.Add(Dir("wer-sys", sys, "System error reports and memory dumps", "System-wide error reports, minidumps and MEMORY.DMP (can be several GB after a blue screen).", true, true, 0, true,
                S(@"%ProgramData%\Microsoft\Windows\WER\ReportArchive"),
                S(@"%ProgramData%\Microsoft\Windows\WER\ReportQueue"),
                S(@"%ProgramData%\Microsoft\Windows\WER\Temp"),
                S(@"%WINDIR%\Minidump"),
                S(@"%WINDIR%\LiveKernelReports", "*.dmp", true),
                S(@"%WINDIR%", "MEMORY.DMP", false)));
            L.Add(Dir("thumbs", sys, "Thumbnail cache", "Rebuilt automatically, but picture folders load slower the first time afterwards. Files Explorer is using are skipped.", false, false, 0, false,
                S(@"%LOCALAPPDATA%\Microsoft\Windows\Explorer", "thumbcache_*.db", false)));
            L.Add(Dir("shaders", sys, "DirectX / GPU shader cache", "Games may stutter briefly while shaders rebuild. Worth cleaning after a GPU driver update.", false, false, 0, false,
                S(@"%LOCALAPPDATA%\D3DSCache"), S(@"%LOCALAPPDATA%\NVIDIA\DXCache"), S(@"%LOCALAPPDATA%\NVIDIA\GLCache"),
                S(@"%LOCALAPPDATA%\AMD\DxCache"), S(@"%LOCALAPPDATA%\AMD\DxcCache"), S(@"%LOCALAPPDATA%\AMD\GLCache")));
            L.Add(Dir("winlogs", sys, "Old Windows log files", @"*.log and *.cab files in C:\Windows\Logs older than 7 days.", false, true, 24 * 7, false,
                S(@"%WINDIR%\Logs", "*.log;*.cab", true)));

            L.Add(Dir("recent", priv, "Recent files list", "Shortcuts in your Recent Items list. Pinned items and jump lists are kept.", false, false, 0, false,
                S(@"%APPDATA%\Microsoft\Windows\Recent", "*.lnk", false)));
            L.Add(new RegClearTask { Id = "reg-mru", Group = priv, Name = "Run box and Explorer address bar history", DefaultOn = false,
                Description = "Clears Win+R history, typed File Explorer paths and the recent-documents list. A .reg backup is saved first.",
                Keys = new[] {
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU",
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\TypedPaths",
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\RecentDocs" } });

            var chrome = Dir("chrome", web, "Google Chrome", "Web cache, code cache and GPU cache for every profile.", true, false, 0, false,
                Chromium(@"%LOCALAPPDATA%\Google\Chrome\User Data"));
            chrome.Processes = new[] { "chrome" }; chrome.AppName = "Chrome"; L.Add(chrome);
            var edge = Dir("edge", web, "Microsoft Edge", "Web cache, code cache and GPU cache for every profile.", true, false, 0, false,
                Chromium(@"%LOCALAPPDATA%\Microsoft\Edge\User Data"));
            edge.Processes = new[] { "msedge" }; edge.AppName = "Edge"; L.Add(edge);
            var brave = Dir("brave", web, "Brave", "Web cache, code cache and GPU cache for every profile.", true, false, 0, false,
                Chromium(@"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data"));
            brave.Processes = new[] { "brave" }; brave.AppName = "Brave"; L.Add(brave);
            var firefox = Dir("firefox", web, "Mozilla Firefox", "Web cache and startup cache for every profile.", true, false, 0, false,
                S(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\cache2"),
                S(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\startupCache"));
            firefox.Processes = new[] { "firefox" }; firefox.AppName = "Firefox"; L.Add(firefox);

            var discord = Dir("discord", apps, "Discord cache", "Cached images and scripts.", true, false, 0, false,
                S(@"%APPDATA%\discord\Cache"), S(@"%APPDATA%\discord\Code Cache"), S(@"%APPDATA%\discord\GPUCache"));
            discord.Processes = new[] { "Discord" }; discord.AppName = "Discord"; L.Add(discord);
            var code = Dir("vscode", apps, "Visual Studio Code cache", "Cached web content and compiled extension data.", true, false, 0, false,
                S(@"%APPDATA%\Code\Cache"), S(@"%APPDATA%\Code\CachedData"), S(@"%APPDATA%\Code\Code Cache"), S(@"%APPDATA%\Code\GPUCache"));
            code.Processes = new[] { "Code" }; code.AppName = "VS Code"; L.Add(code);

            return L;
        }
    }

    static class PathUtil
    {
        // Expands '*' directory segments, e.g. "...\User Data\*\Cache".
        public static List<string> Expand(string path)
        {
            if (path.IndexOf('*') < 0) return new List<string> { path };
            string[] parts = path.Split('\\');
            var cur = new List<string> { parts[0] + "\\" };
            for (int i = 1; i < parts.Length; i++)
            {
                if (parts[i].Length == 0) continue;
                var next = new List<string>();
                foreach (var c in cur)
                {
                    if (parts[i].IndexOf('*') >= 0)
                    {
                        try { next.AddRange(Directory.GetDirectories(c, parts[i])); } catch { }
                    }
                    else next.Add(System.IO.Path.Combine(c, parts[i]));
                }
                cur = next;
            }
            return cur;
        }

        // Guard against a misconfigured %TEMP% (e.g. set to C:\ or the user profile):
        // a recursive "delete everything" spec may never target an important folder.
        public static bool IsSafeRoot(string dir, Spec spec)
        {
            if (!spec.Recurse || !spec.MatchAll) return true;
            return IsSpecificFolder(dir);
        }

        static string[] protectedFolders;

        // True only for a folder that is not a drive root, not an important Windows/user folder,
        // and not a parent of one. Used before deleting or recycling whole folders.
        public static bool IsSpecificFolder(string dir)
        {
            string full;
            try { full = System.IO.Path.GetFullPath(dir).TrimEnd('\\'); } catch { return false; }
            if (full.Length <= 3) return false;
            if (protectedFolders == null)
            {
                var sf = new[] {
                    Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Windows, Environment.SpecialFolder.System,
                    Environment.SpecialFolder.SystemX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                    Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86,
                    Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.LocalApplicationData,
                    Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop,
                    Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu,
                    Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos,
                };
                var list = sf.Select(f => Environment.GetFolderPath(f)).ToList();
                list.Add(Downloads);
                list.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
                protectedFolders = list.Where(f => !string.IsNullOrEmpty(f)).Select(f => f.TrimEnd('\\')).ToArray();
            }
            foreach (var f in protectedFolders)
            {
                if (string.Equals(f, full, StringComparison.OrdinalIgnoreCase)) return false;
                if (f.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase)) return false;   // a parent of a protected folder
            }
            return true;
        }

        // A real local disk. Excludes USB/network drives and cloud drives such as Google Drive,
        // which mounts as a "fixed" FAT32 drive but fetches files over the network.
        public static bool IsLocalDisk(string path)
        {
            try
            {
                var d = new DriveInfo(System.IO.Path.GetPathRoot(path));
                return d.DriveType == DriveType.Fixed && d.IsReady && (d.DriveFormat == "NTFS" || d.DriveFormat == "ReFS");
            }
            catch { return false; }
        }

        // Cloud "online-only" placeholders (OneDrive, Google Drive, Dropbox): touching their contents downloads them.
        const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x40000 /*RecallOnOpen*/ | (FileAttributes)0x400000 /*RecallOnDataAccess*/;
        public static bool IsCloudPlaceholder(FileSystemInfo f) { return (f.Attributes & CloudOnly) != 0; }

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);

        // The real Downloads folder, even if the user moved it.
        public static string Downloads
        {
            get
            {
                IntPtr p;
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0)
                {
                    string s = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    return s;
                }
                return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            }
        }
    }
}
