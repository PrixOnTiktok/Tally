// TallySetup.exe: double-click installs Tally for this user, without questions or admin rights. Tally.exe lies inside it.
// Also compiled into Tally.exe for --check and for the names the two share.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

#if SETUP
[assembly: System.Reflection.AssemblyTitle("Tally Setup")]
[assembly: System.Reflection.AssemblyProduct("Tally")]
[assembly: System.Reflection.AssemblyVersion("2.2.0.0")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
#endif

static class Setup {
    public class Places {
        public string Dir, StartMenu, Desktop, Home, Entry, RunKey;                  // Entry and RunKey are under HKEY_CURRENT_USER
        public string Exe { get { return Path.Combine(Dir, "Tally.exe"); } }
        public string Uninstaller { get { return Path.Combine(Dir, "TallySetup.exe"); } }
        public string[] Shortcuts { get { return new[] { Path.Combine(StartMenu, "Tally.lnk"), Path.Combine(Desktop, "Tally.lnk") }; } }
    }
    static Func<Environment.SpecialFolder, string> Folder = Environment.GetFolderPath;

    // The name under which a running Tally holds its log folder.
    public static string Name(string home) { return "Tally-" + home.ToLowerInvariant().Replace('\\', '/'); }

    [STAThread] static int Main(string[] a) {
        // TALLY_SETUP_ROOT (tests): everything goes into that folder and a harmless registry key, and nothing is asked
        string root = Environment.GetEnvironmentVariable("TALLY_SETUP_ROOT"), home = Environment.GetEnvironmentVariable("TALLY_HOME");
        bool test = root != null, remove = a.Length > 0 && a[0] == "/uninstall";
        if (test && home == null) Environment.SetEnvironmentVariable("TALLY_HOME", home = Path.Combine(root, "home"));   // the Tally started below gets it too
        var p = new Places {
            Dir = Path.Combine(test ? root : Folder(Environment.SpecialFolder.LocalApplicationData), @"Programs\Tally"),
            StartMenu = test ? Path.Combine(root, "StartMenu") : Folder(Environment.SpecialFolder.Programs),
            Desktop = test ? Path.Combine(root, "Desktop") : Folder(Environment.SpecialFolder.DesktopDirectory),
            Home = home ?? Path.Combine(Folder(Environment.SpecialFolder.UserProfile), ".tally"),
            Entry = test ? @"Software\TallyTest\Uninstall\Tally" : @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Tally",
            RunKey = test ? @"Software\TallyTest" : @"Software\Microsoft\Windows\CurrentVersion\Run" };
        Action<string> say = text => { if (test) Console.WriteLine(text); else MessageBox.Show(text, "Tally"); };
        try {
            if (remove && !test && MessageBox.Show("Remove Tally from this PC?\n\nYour usage log in " + p.Home + " is kept.", "Tally", MessageBoxButtons.OKCancel) != DialogResult.OK) return 1;
            while (!Stop(p.Home, 15000))
                if (test || MessageBox.Show("Tally is running. Quit it from its icon next to the clock, then press Retry.", "Tally Setup", MessageBoxButtons.RetryCancel) != DialogResult.Retry) {
                    if (test) Console.WriteLine("Tally is running.");
                    return 1;
                }
            if (remove) {
                Uninstall(p, Application.ExecutablePath);
                say("Tally was removed. Your usage log in " + p.Home + " was kept.");
            } else {
                using (var tally = typeof(Setup).Assembly.GetManifestResourceStream("Tally.exe")) Install(p, tally, Application.ExecutablePath);
                Process.Start(new ProcessStartInfo(p.Exe, test ? "--tray" : "") { UseShellExecute = false, WorkingDirectory = p.Dir });
                if (test) Console.WriteLine("Installed.");
            }
            return 0;
        } catch (Exception e) {
            say("Tally could not be " + (remove ? "removed" : "installed") + ".\n\n" + e.Message);
            return 1;
        }
    }

    // Asks a running Tally to quit. false = it is still running (it did not answer, or is a version without the quit signal).
    public static bool Stop(string home, int wait) {
        EventWaitHandle quit;
        for (var until = DateTime.UtcNow.AddMilliseconds(wait); Running(home); Thread.Sleep(100)) {
            if (!EventWaitHandle.TryOpenExisting(Name(home) + "-quit", out quit)) return !Running(home);
            using (quit) quit.Set();
            if (DateTime.UtcNow > until) return false;
        }
        return true;
    }
    static bool Running(string home) { Mutex m; if (!Mutex.TryOpenExisting(Name(home), out m)) return false; m.Dispose(); return true; }

    public static void Install(Places p, Stream tally, string self) {
        Directory.CreateDirectory(p.Dir);
        using (var f = File.Create(p.Exe + ".new")) tally.CopyTo(f);
        // a program that has just quit stays locked for a moment
        Retry(() => { if (File.Exists(p.Exe)) File.Replace(p.Exe + ".new", p.Exe, null); else File.Move(p.Exe + ".new", p.Exe); });
        if (!Same(self, p.Uninstaller)) Retry(() => File.Copy(self, p.Uninstaller, true));
        foreach (var link in p.Shortcuts) if (!File.Exists(link) || Same(Target(link), p.Exe)) {   // someone else's shortcut stays as it is
            Directory.CreateDirectory(Path.GetDirectoryName(link)); Shortcut(link, p.Exe);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(p.Entry)) {
            k.SetValue("DisplayName", "Tally"); k.SetValue("Publisher", "Tally"); k.SetValue("DisplayIcon", p.Exe); k.SetValue("InstallLocation", p.Dir);
            k.SetValue("DisplayVersion", FileVersionInfo.GetVersionInfo(p.Exe).FileVersion ?? "");
            k.SetValue("UninstallString", "\"" + p.Uninstaller + "\" /uninstall");
            k.SetValue("EstimatedSize", (int)((new FileInfo(p.Exe).Length + new FileInfo(p.Uninstaller).Length) / 1024), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord); k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    // Removes only what Install made. The log folder is never touched.
    public static void Uninstall(Places p, string self) {
        foreach (var link in p.Shortcuts) if (File.Exists(link) && Same(Target(link), p.Exe)) File.Delete(link);
        using (var k = Registry.CurrentUser.OpenSubKey(p.RunKey, true))
            if (k != null && ((k.GetValue("Tally") as string) ?? "").StartsWith("\"" + p.Exe + "\"", StringComparison.OrdinalIgnoreCase)) k.DeleteValue("Tally", false);
        Retry(() => { File.Delete(p.Exe); File.Delete(p.Exe + ".new"); });
        Registry.CurrentUser.DeleteSubKeyTree(p.Entry, false);
        if (Same(self, p.Uninstaller))                                               // a running program cannot delete itself: a hidden command does it a moment later
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "/c ping -n 4 127.0.0.1 >nul & del \"" + p.Uninstaller + "\" & rmdir \"" + p.Dir + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory });
        else { File.Delete(p.Uninstaller); if (Directory.Exists(p.Dir) && Directory.GetFileSystemEntries(p.Dir).Length == 0) Directory.Delete(p.Dir); }
    }

    static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    static void Retry(Action what) {
        for (int i = 0; ; i++)
            try { what(); return; }
            catch (IOException) { if (i == 50) throw; Thread.Sleep(100); }
            catch (UnauthorizedAccessException) { if (i == 50) throw; Thread.Sleep(100); }
    }

    // ---- shortcuts, through the shell's own object (also right with any letters in the path) ----

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink {                                                           // the order is Windows'; unused ones are only placeholders
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, IntPtr data, int flags);
        void GetIDList(); void SetIDList(); void GetDescription(); void SetDescription(); void GetWorkingDirectory();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments(); void SetArguments(); void GetHotkey(); void SetHotkey(); void GetShowCmd(); void SetShowCmd(); void GetIconLocation(); void SetIconLocation(); void SetRelativePath(); void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
    public static void Shortcut(string link, string target) {
        var s = (IShellLink)new ShellLink(); s.SetPath(target); s.SetWorkingDirectory(Path.GetDirectoryName(target)); ((IPersistFile)s).Save(link, true);
    }
    public static string Target(string link) {
        var s = (IShellLink)new ShellLink(); var path = new StringBuilder(1024);
        try { ((IPersistFile)s).Load(link, 0); } catch (COMException) { return ""; } catch (IOException) { return ""; }
        s.GetPath(path, path.Capacity, IntPtr.Zero, 0); return path.ToString();
    }
}
