using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace XProtectAssistant;

/// <summary>Runs the app without a console window: output goes to a log file and the app lives in the system tray
/// (Open, Settings, Open log, Start with Windows, Quit).</summary>
public static class Tray
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "XProtectAssistant";

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint threadId, EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    /// <summary>Puts a window in front of the browser. Windows normally stops a background (tray) program from doing
    /// that, so this marks it always-on-top and taps Alt, which lets SetForegroundWindow through.</summary>
    private static void ForceToFront(IntPtr hwnd)
    {
        const uint noSizeMove = 0x0001 | 0x0002 | 0x0040;   // SWP_NOSIZE | SWP_NOMOVE | SWP_SHOWWINDOW
        SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, noSizeMove);   // HWND_TOPMOST
        keybd_event(0x12, 0, 0, UIntPtr.Zero);                        // Alt down
        keybd_event(0x12, 0, 0x0002, UIntPtr.Zero);                   // Alt up
        SetForegroundWindow(hwnd);
        BringWindowToTop(hwnd);
    }

    /// <summary>For command-line use (--selftest, --version): print to the console that started the exe, if any.</summary>
    public static void AttachParentConsole()
    {
        try
        {
            if (!OperatingSystem.IsWindows() || !AttachConsole(-1)) return;
            var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            Console.SetOut(stdout);
            Console.SetError(stdout);
        }
        catch (Exception) { }
    }

    public static string LogPath(Settings s) => Path.Combine(s.UserDir, "logs", "XProtectAssistant.log");

    /// <summary>Sends everything the app prints to %LOCALAPPDATA%\XProtectAssistant\logs\XProtectAssistant.log
    /// (the previous run is kept as .old.log).</summary>
    public static void LogToFile(Settings s)
    {
        try
        {
            var path = LogPath(s);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var old = Path.ChangeExtension(path, ".old.log");
            if (File.Exists(path)) File.Move(path, old, true);
            var w = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false))
                { AutoFlush = true };
            var sync = TextWriter.Synchronized(new TimestampWriter(w));
            Console.SetOut(sync);
            Console.SetError(sync);
        }
        catch (Exception) { }
    }

    private sealed class TimestampWriter(TextWriter inner) : TextWriter
    {
        private bool _lineStart = true;
        public override Encoding Encoding => inner.Encoding;
        public override void Write(char value)
        {
            if (_lineStart && value != '\n') inner.Write(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss "));
            inner.Write(value);
            _lineStart = value == '\n';
        }
        public override void Write(string? value) { foreach (var c in value ?? "") Write(c); }
        public override void Flush() => inner.Flush();
    }

    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --no-browser");
            else key.DeleteValue(RunValue, false);
        }
    }

    /// <summary>Keeps the Start with Windows entry pointing at this copy of the exe (after an install moves it).</summary>
    public static void RefreshStartupEntry()
    {
        try { if (StartsWithWindows) StartsWithWindows = true; } catch (Exception) { }
    }

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch (Exception) { }
    }

    /// <summary>The settings file itself, for what the settings window does not have.</summary>
    public static void OpenSettingsFile(Settings s)
    {
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{s.UserEnvPath}\"") { UseShellExecute = false }); } catch (Exception) { }
    }

    private static System.Windows.Forms.NotifyIcon? _icon;
    /// <summary>Takes the icon away. Windows keeps showing it when the app just ends.</summary>
    public static void HideIcon() { try { if (_icon is { } i) i.Visible = false; } catch (Exception) { } }

    /// <summary>Shows the tray icon on its own UI thread. quit is called when the user chooses Quit.</summary>
    public static Thread Run(Settings s, string url, string iconPath, Action quit, Func<string> status)
    {
        var t = new Thread(() =>
        {
            System.Windows.Forms.Application.EnableVisualStyles();
            using var icon = File.Exists(iconPath) ? new System.Drawing.Icon(iconPath) : System.Drawing.SystemIcons.Application;
            var menu = new System.Windows.Forms.ContextMenuStrip();
            var header = new System.Windows.Forms.ToolStripMenuItem($"XProtect Assistant {Settings.Version}") { Enabled = false };
            var openItem = new System.Windows.Forms.ToolStripMenuItem("Open XProtect Assistant", null, (_, _) => Open(url))
                { Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold) };
            var startup = new System.Windows.Forms.ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
            try { startup.Checked = StartsWithWindows; } catch (Exception) { }
            startup.CheckedChanged += (_, _) => { try { StartsWithWindows = startup.Checked; } catch (Exception) { } };
            menu.Items.AddRange(new System.Windows.Forms.ToolStripItem[]
            {
                header, new System.Windows.Forms.ToolStripSeparator(), openItem,
                new System.Windows.Forms.ToolStripMenuItem("Settings", null, (_, _) =>
                {
                    Open(url + "/#settings");
                }),
                new System.Windows.Forms.ToolStripMenuItem("Open log", null, (_, _) => Open(LogPath(s))),
                startup, new System.Windows.Forms.ToolStripSeparator(),
                new System.Windows.Forms.ToolStripMenuItem("Quit", null, (_, _) => { quit(); System.Windows.Forms.Application.ExitThread(); }),
            });
            using var notify = new System.Windows.Forms.NotifyIcon
            {
                Icon = icon, ContextMenuStrip = menu, Visible = true, Text = "XProtect Assistant",
            };
            _icon = notify;
            notify.DoubleClick += (_, _) => Open(url);
            menu.Opening += (_, _) =>
            {
                var text = $"XProtect Assistant: {status()}";
                notify.Text = text.Length > 63 ? text[..63] : text;
            };
            System.Windows.Forms.Application.Run();
            notify.Visible = false;
        })
        { IsBackground = true, Name = "Tray" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return t;
    }

    /// <summary>Windows' own folder picker, for the schedule wizard's Browse button (the browser cannot pick a folder
    /// path). Shown on top of other windows; returns null when cancelled.</summary>
    public static Task<string?> BrowseFolder(string? start, string title = "Choose where XProtect Assistant saves scheduled reports") => Browse(owner =>
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = title,
            UseDescriptionForTitle = true, ShowNewFolderButton = true,
        };
        if (!string.IsNullOrEmpty(start) && Directory.Exists(start)) dlg.InitialDirectory = start;
        return dlg.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : null;
    });

    /// <summary>Windows' own file picker; returns null when cancelled.</summary>
    public static Task<string?> BrowseFile(string title, string filter) => Browse(owner =>
    {
        using var dlg = new System.Windows.Forms.OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dlg.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK ? dlg.FileName : null;
    });

    private static Task<string?> Browse(Func<System.Windows.Forms.Form, string?> show)
    {
        var tcs = new TaskCompletionSource<string?>();
        var t = new Thread(() =>
        {
            try
            {
                using var owner = new System.Windows.Forms.Form
                {
                    TopMost = true, ShowInTaskbar = false, Width = 0, Height = 0,
                    StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen,
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, Opacity = 0,
                };
                owner.Show();
                ForceToFront(owner.Handle);
                // Once the picker window exists (it is created on this thread, owned by the hidden form), bring it
                // in front of the browser; otherwise it opens behind it and the Browse button seems to do nothing.
                var tid = GetCurrentThreadId();
                var tries = 0;
                using var timer = new System.Windows.Forms.Timer { Interval = 100 };
                timer.Tick += (_, _) =>
                {
                    var found = IntPtr.Zero;
                    EnumThreadWindows(tid, (h, _) =>
                    {
                        if (h != owner.Handle && IsWindowVisible(h) && GetWindow(h, 4) == owner.Handle) { found = h; return false; }   // GW_OWNER
                        return true;
                    }, IntPtr.Zero);
                    if (found != IntPtr.Zero) { ForceToFront(found); timer.Stop(); }
                    else if (++tries > 50) timer.Stop();
                };
                timer.Start();
                tcs.TrySetResult(show(owner));
            }
            catch (Exception e) { tcs.TrySetException(e); }
        }) { IsBackground = true, Name = "Picker" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    public static void ShowError(string message)
    {
        try
        {
            System.Windows.Forms.MessageBox.Show(message, "XProtect Assistant", System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Warning);
        }
        catch (Exception) { }
    }
}
