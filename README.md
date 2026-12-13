# Vibe Cleaner

A small (~60 KB), single-file Windows 11 cleaner. It doesn't need an installer, has no dependencies, doesn't run in the background and sends no telemetry.

## Download

Get `VibeCleaner.exe` from the [latest release](https://github.com/jesusgemmington-sudo/Vibe-Cleaner/releases/latest) and run it. You don't need to install anything; Windows 11 already includes the .NET Framework 4.8 it uses.

The exe isn't code-signed, so Windows SmartScreen may say "Windows protected your PC". To run it anyway, click **More info**, then **Run anyway**. If you'd rather not, you can build it yourself from source (below). You can also compare the exe's SHA-256 with the one listed in the release notes.

## Build

```
build.cmd
```

This uses the C# compiler that ships with Windows (.NET Framework 4.8), so you don't need Visual Studio or the .NET SDK. The output is `VibeCleaner.exe`.

## Use

- **Cleaner tab**: click **Analyze** to see what can be freed, then **Clean selected**. Hover over an item to see exactly what it removes.
- **Registry tab**: click **Scan**, review the list, then click **Fix selected**. Every fix is backed up first.
- **Tools tab**: shortcuts to Windows' own heavy-duty tools (DISM update cleanup, Delivery Optimization, Storage Sense, startup apps) and a weekly schedule.
- `VibeCleaner.exe /auto`: a silent clean of your saved selection, meant for Task Scheduler.

The app starts as a normal user. Use **Restart as administrator** to unlock the system-wide items.

Logs, your saved selection and registry backups are kept in `%LOCALAPPDATA%\VibeCleaner`.

## Safety design

**Files**
- In temp folders it only deletes files older than 24 hours, so it doesn't break installers that are running.
- It skips files that are in use instead of forcing them.
- It never follows junctions or symlinks.
- It skips browser and app caches while that program is running.
- It won't run a recursive "delete everything" on a protected folder (drive root, Windows, Program Files, your profile, Documents, Desktop). This protects you if `%TEMP%` is misconfigured.
- It deliberately leaves these alone: **Prefetch** (helps apps start faster), **C:\Windows\Installer** (needed to repair and uninstall software), **SoftwareDistribution** (use DISM instead), cookies, passwords and history.

**Registry**
- It only checks a few known locations: Run keys, App Paths, `Classes\Applications` and MuiCache.
- It only flags an entry when the file it points to is *definitely* missing:
  - the path is absolute and on a fixed drive that is present;
  - Windows reports "not found". "Access denied" doesn't count as missing.
  - It never flags anything on USB or network drives.
- If it can't parse a command line with certainty, it leaves the entry alone.
- Before any change it exports a `.reg` backup. If the backup fails, nothing is changed. You can also create an optional System Restore point.
- You can undo a fix with **Restore a backup...**.

## License

[MIT](LICENSE). Provided as is, with no warranty. You use it at your own risk.
