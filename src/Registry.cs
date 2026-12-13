// Vibe Cleaner - conservative registry scanner.
//
// Safety rules:
//  1. Whitelist only: we look at a handful of well-understood locations, never "the whole registry".
//  2. Only flag an entry when it points to a file that is DEFINITELY gone: the path must be absolute,
//     on a fixed drive that is present, and Windows must answer "file/path not found" (an access-denied
//     answer is treated as "exists"). Unplugged/USB/network drives are never flagged.
//  3. If a command line can't be parsed with certainty it is left alone.
//  4. Every fix is exported with reg.exe to a .reg file first. If the backup fails, nothing is changed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace VibeCleaner
{
    class RegIssue
    {
        public RegistryHive Hive;
        public string KeyPath;     // key that holds the value, or the key to delete
        public string ValueName;   // null = delete the whole key
        public string Category;
        public string Target;      // the missing file

        public string FullKey { get { return (Hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM") + "\\" + KeyPath; } }
        public string Entry { get { return ValueName ?? KeyPath.Substring(KeyPath.LastIndexOf('\\') + 1); } }
    }

    static class RegScanner
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributesW(string lpFileName);

        const string MuiCache = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string AppPaths = @"Software\Microsoft\Windows\CurrentVersion\App Paths";

        public static List<RegIssue> Scan()
        {
            var list = new List<RegIssue>();
            using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                ScanValues(hkcu, RegistryHive.CurrentUser, RunKey, "Startup entry for a missing program", list);
                ScanSubkeyDefaults(hkcu, RegistryHive.CurrentUser, AppPaths, null, "App Path for a missing program", list);
                ScanSubkeyDefaults(hkcu, RegistryHive.CurrentUser, @"Software\Classes\Applications", @"shell\open\command", "'Open with' entry for a missing program", list);
                ScanMuiCache(hkcu, list);
                if (App.IsAdmin)
                {
                    ScanValues(hklm, RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "Startup entry for a missing program", list);
                    ScanValues(hklm, RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Startup entry for a missing program", list);
                    ScanSubkeyDefaults(hklm, RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", null, "App Path for a missing program", list);
                    ScanSubkeyDefaults(hklm, RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths", null, "App Path for a missing program", list);
                }
            }
            return list;
        }

        // Values whose data is a command line (Run keys).
        static void ScanValues(RegistryKey root, RegistryHive hive, string path, string category, List<RegIssue> list)
        {
            using (var k = Open(root, path))
            {
                if (k == null) return;
                foreach (var name in k.GetValueNames())
                {
                    if (name.Length == 0) continue;
                    string exe = ExtractPath(k.GetValue(name) as string);
                    if (exe != null && IsDefinitelyMissing(exe))
                        list.Add(new RegIssue { Hive = hive, KeyPath = path, ValueName = name, Category = category, Target = exe });
                }
            }
        }

        // Subkeys whose (optionally nested) default value is a program path. Flagged subkey is deleted.
        static void ScanSubkeyDefaults(RegistryKey root, RegistryHive hive, string path, string nested, string category, List<RegIssue> list)
        {
            using (var k = Open(root, path))
            {
                if (k == null) return;
                foreach (var sub in k.GetSubKeyNames())
                {
                    string keyPath = path + "\\" + sub;
                    using (var s = Open(root, nested == null ? keyPath : keyPath + "\\" + nested))
                    {
                        if (s == null) continue;
                        string exe = ExtractPath(s.GetValue("") as string);
                        if (exe != null && IsDefinitelyMissing(exe))
                            list.Add(new RegIssue { Hive = hive, KeyPath = keyPath, Category = category, Target = exe });
                    }
                }
            }
        }

        // MuiCache value names look like "C:\path\app.exe.FriendlyAppName".
        static void ScanMuiCache(RegistryKey root, List<RegIssue> list)
        {
            using (var k = Open(root, MuiCache))
            {
                if (k == null) return;
                foreach (var name in k.GetValueNames())
                {
                    int dot = Math.Max(name.LastIndexOf(".FriendlyAppName", StringComparison.OrdinalIgnoreCase),
                                       name.LastIndexOf(".ApplicationCompany", StringComparison.OrdinalIgnoreCase));
                    if (dot <= 0) continue;
                    string exe = name.Substring(0, dot);
                    if (IsAbsoluteLocal(exe) && IsDefinitelyMissing(exe))
                        list.Add(new RegIssue { Hive = RegistryHive.CurrentUser, KeyPath = MuiCache, ValueName = name, Category = "Cached name of a missing program", Target = exe });
                }
            }
        }

        static RegistryKey Open(RegistryKey root, string path)
        {
            try { return root.OpenSubKey(path); } catch { return null; }
        }

        // Returns the program path from a command line, or null if not certain.
        public static string ExtractPath(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return null;
            string s = Environment.ExpandEnvironmentVariables(cmd.Trim());
            string p;
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                if (end < 0) return null;
                p = s.Substring(1, end - 1);
            }
            else
            {
                int end = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (end < 0) return null;
                p = s.Substring(0, end + 4);
            }
            return IsAbsoluteLocal(p) ? p : null;
        }

        static bool IsAbsoluteLocal(string p)
        {
            return p.Length > 3 && char.IsLetter(p[0]) && p[1] == ':' && p[2] == '\\' && p.IndexOfAny(Path.GetInvalidPathChars()) < 0;
        }

        public static bool IsDefinitelyMissing(string path)
        {
            try
            {
                var drive = new DriveInfo(path.Substring(0, 3));
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) return false;
            }
            catch { return false; }
            if (GetFileAttributesW(path) != 0xFFFFFFFF) return false;
            int err = Marshal.GetLastWin32Error();
            return err == 2 || err == 3;   // ERROR_FILE_NOT_FOUND / ERROR_PATH_NOT_FOUND
        }

        public static bool Fix(RegIssue i)
        {
            try
            {
                using (var root = RegistryKey.OpenBaseKey(i.Hive, RegistryView.Registry64))
                {
                    if (i.ValueName != null)
                    {
                        using (var k = root.OpenSubKey(i.KeyPath, true))
                            if (k != null) k.DeleteValue(i.ValueName, false);
                    }
                    else
                    {
                        int cut = i.KeyPath.LastIndexOf('\\');
                        using (var parent = root.OpenSubKey(i.KeyPath.Substring(0, cut), true))
                            if (parent != null) parent.DeleteSubKeyTree(i.KeyPath.Substring(cut + 1), false);
                    }
                }
                App.Log("Registry: removed " + i.FullKey + (i.ValueName != null ? " [" + i.ValueName + "]" : "") + " -> " + i.Target);
                return true;
            }
            catch (Exception ex)
            {
                App.Log("Registry: FAILED " + i.FullKey + ": " + ex.Message);
                return false;
            }
        }
    }

    static class RegBackup
    {
        public static string RegExe { get { return Path.Combine(Environment.SystemDirectory, "reg.exe"); } }

        // Exports each key into one combined .reg file. Returns its path, or null on any failure.
        public static string Export(IEnumerable<string> fullKeys, string label, out string error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(App.BackupDir);
                var sb = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n");
                foreach (var key in fullKeys.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string tmp = Path.GetTempFileName();
                    try
                    {
                        string output;
                        int code = App.RunHidden(RegExe, "export \"" + key + "\" \"" + tmp + "\" /y /reg:64", out output);
                        if (code != 0) { error = key + ": " + output.Trim(); return null; }
                        string text = File.ReadAllText(tmp, Encoding.Unicode);
                        int nl = text.IndexOf('\n');
                        sb.Append(nl >= 0 ? text.Substring(nl + 1).TrimStart('\r', '\n') : text);
                        sb.Append("\r\n");
                    }
                    finally { try { File.Delete(tmp); } catch { } }
                }
                string file = Path.Combine(App.BackupDir, label + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".reg");
                File.WriteAllText(file, sb.ToString(), Encoding.Unicode);   // UTF-16 with BOM, as reg.exe expects
                App.Log("Registry backup written: " + file);
                return file;
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        public static bool Import(string file, out string output)
        {
            return App.RunHidden(RegExe, "import \"" + file + "\" /reg:64", out output) == 0;
        }
    }
}
