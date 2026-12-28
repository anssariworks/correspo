using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Correspo.Shell;

/// <summary>Every file somebody chooses to open or attach is chosen through here: with Foldera's Quick Picker where that is switched on, in Windows' own dialog otherwise.</summary>
internal static class FilePick
{
    /// <summary>The chosen files, or none.</summary>
    /// <param name="start">A folder this choice has to begin in. Quick Picker begins where Foldera is, so such a choice stays with Windows.</param>
    public static string[] Open(FrameWindow owner, string title, string filter, bool many = false, string? start = null)
    {
        // Windows' dialog lists only the files that fit, and only one where one is asked for. Quick Picker knows neither.
        if (start == null && QuickPick.Ask(owner, title) is { } chosen)
        {
            string? wrong = chosen.FirstOrDefault(f => !File.Exists(f)) is { } gone ? $"{Path.GetFileName(gone)} is no longer there."
                : chosen.FirstOrDefault(f => !Fits(filter, f)) is { } other ? $"{Path.GetFileName(other)} can't be used here. Choose a file that ends in {string.Join(", ", Kinds(filter).Select(k => k.TrimStart('*')))}."
                : !many && chosen.Length > 1 ? "Choose one file." : null;
            if (wrong == null) return chosen;
            owner.Desk.Say(wrong, problem: true); return [];
        }
        var d = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, Multiselect = many };
        if (start != null) d.InitialDirectory = start;
        return d.ShowDialog(owner) == true ? d.FileNames : [];
    }

    /// <summary>The file to write, or null. Somebody who chooses one that is there already has agreed to replace it.</summary>
    /// <param name="filter">The kinds of file it can be, as Windows' dialogs name them. Which one was chosen shows in the end of the name.</param>
    public static string? Save(FrameWindow owner, string title, string name, string filter = "All files|*.*", Naming? naming = null)
    {
        var parts = filter.Split('|'); var kinds = parts.Chunk(2).Where(p => p.Length == 2 && !p[1].EndsWith(".*", StringComparison.Ordinal)).Select(p => (Name: p[0].Split(" (")[0], End: p[1].TrimStart('*'))).ToList();
        if (Place(owner, new(title, name, kinds, "Save", naming), out var chosen, out bool file))
        {
            if (chosen == null || !file) return chosen;
            // A file opened in the picker is one to write over. Nothing has said so yet.
            if (kinds.Count > 0 && !kinds.Any(k => chosen.EndsWith(k.End, StringComparison.OrdinalIgnoreCase))) { string ends = string.Join(" or ", kinds.Select(k => k.End)); owner.Desk.Say($"{Path.GetFileName(chosen)} isn't a {ends} file. Choose a folder, or a file that ends in {ends}.", problem: true); return null; }
            return Dialog.Ask(owner, "Replace the file?", $"{Path.GetFileName(chosen)} is replaced by what you are saving.", "Replace", "Cancel") == 0 ? chosen : null;
        }
        var d = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = filter, Title = title, OverwritePrompt = true };
        return d.ShowDialog(owner) == true ? d.FileName : null;
    }
    /// <summary>A folder to save several files in, or null.</summary>
    /// <param name="naming">Says afterwards whether the date and the sender are to be added to the names of the files.</param>
    public static string? Folder(FrameWindow owner, string title, Naming? naming = null)
    {
        if (Place(owner, new(title, null, [], "Save here", naming), out var chosen, out bool file)) return file ? Path.GetDirectoryName(chosen) : chosen;
        var d = new Microsoft.Win32.OpenFolderDialog { Title = title }; return d.ShowDialog(owner) == true ? d.FolderName : null;
    }
    /// <summary>Asks in Quick Picker. False when it didn't come about, and Windows' own dialog has to ask.</summary>
    /// <param name="file">A file was opened in the picker instead of a folder being chosen.</param>
    static bool Place(FrameWindow owner, FolderBar bar, out string? chosen, out bool file)
    {
        chosen = null; file = false;
        if (QuickPick.Ask(owner, bar.Title, bar) is not { } files) return false;
        file = bar.Chosen == null && files.Length > 0; chosen = file ? files[0] : bar.Chosen; return true;
    }
    static IEnumerable<string> Kinds(string filter) => filter.Split('|').Where((_, i) => i % 2 == 1).SelectMany(p => p.Split(';'));
    internal static bool Fits(string filter, string file) => Kinds(filter).Any(k => k is "*.*" or "*" || file.EndsWith(k.TrimStart('*'), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Quick Picker fills in the file name of the dialog that is in front when Ctrl+Alt+P is pressed. Correspo puts a small window there that has what Quick Picker looks for in a dialog and nothing to see,
/// asks Foldera the way that shortcut does, and reads the name once the picker is gone. Windows' own dialog, which can take seconds to load its parts, only opens when Foldera doesn't answer.
/// </summary>
internal sealed class QuickPick
{
    enum Step { Placed, Requested, Picking }
    /// <summary>Only a name for the list of problems, which keeps no words.</summary>
    sealed class FolderaSilent : Exception;
    sealed class NotInFront : Exception;
    const string Main = "Foldera", Picker = "Foldera \u00B7 Quick Picker";
    /// <summary>The number Foldera gives its shortcut, and the shortcut itself.</summary>
    const int Shortcut = 0x4644, ControlAlt = 3, NoRepeat = 0x4000, P = 0x50;
    /// <summary>How long a Foldera that is busy may take to show its picker, and one that Windows calls stuck.</summary>
    const int Stuck = 1500;
#if CHECKS
    internal static int Answer = 6000;
    /// <summary>The process that stands in for Foldera. It needn't own the shortcut, and nothing needs to be in front.</summary>
    internal static uint? Stand;
#else
    const int Answer = 6000;
#endif
    readonly uint program; readonly nint main; readonly DispatcherFrame frame = new();
    readonly DispatcherTimer timer = new(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(20) };
    Step step; long since = App.Clock.ElapsedMilliseconds; nint dialog, editor, picker; bool came;
    /// <summary>What lies over the picker's last row while a folder is asked for.</summary>
    readonly FolderBar? bar;

    QuickPick((uint Program, nint Main) foldera, FolderBar? bar) => ((program, main), this.bar) = (foldera, bar);

    /// <summary>The files chosen in Quick Picker, none after Cancel, and null when it didn't come about and Windows has to ask.</summary>
    /// <param name="bar">Asks for a folder with this over the picker's last row. A file is asked for without it.</param>
    public static string[]? Ask(FrameWindow owner, string title, FolderBar? bar = null)
    {
        try
        {
            if (Find() is not { } foldera) return null;
            if (FileManager.Above()) { owner.Desk.Say(FileManager.Away, problem: true); return null; }
            if (Windows(foldera.Program, Picker) != 0) { owner.Desk.Say("Foldera's picker is already open somewhere else, so this is Windows' own window."); return null; }
            var pick = new QuickPick(foldera, bar); if (pick.Run(owner, title) is { } files) return files;
            owner.Desk.Say("Foldera didn't answer, so this is Windows' own window."); owner.Desk.Record(pick.step == Step.Placed ? new NotInFront() : new FolderaSilent()); return null;
        }
        finally { bar?.Close(); }
    }
    /// <summary>Whether a choice would be made in Foldera right now.</summary>
    public static bool There => Find() != null;
    /// <summary>Null when Foldera isn't open or its Quick Picker is switched off.</summary>
    internal static (uint Program, nint Main)? Find()
    {
        try
        {
#if CHECKS
            if (Stand is { } stand) return Windows(stand, Main) is not 0 and var there ? (stand, there) : null;
            // A check that forgets the stand-in must not reach the Foldera on the PC it runs on.
            if (App.Embedded) return null;
#endif
            var all = Process.GetProcessesByName("Foldera");
            try
            {
                if (all.Length == 0 || !Taken()) return null;
                using var me = Process.GetCurrentProcess();
                foreach (var p in all) if (p.SessionId == me.SessionId && Windows((uint)p.Id, Main) is not 0 and var window) return ((uint)p.Id, window);
                return null;
            }
            finally { foreach (var p in all) p.Dispose(); }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
    /// <summary>Foldera owns Ctrl+Alt+P exactly while its Quick Picker is switched on. Whether somebody owns it shows without asking Foldera or reading its settings.</summary>
    static bool Taken()
    {
        if (!RegisterHotKey(0, Shortcut, ControlAlt | NoRepeat, P)) return true;
        UnregisterHotKey(0, Shortcut); return false;
    }

    string[]? Run(FrameWindow owner, string title)
    {
        nint under = new System.Windows.Interop.WindowInteropHelper(owner).Handle; if (!Place(under, title)) return null;
        // The window that asks waits, as it does behind any dialog.
        System.Windows.Interop.ComponentDispatcher.PushModal(); EnableWindow(under, false);
        try
        {
            Go(); timer.Tick += (_, _) => Go(); timer.Start(); Dispatcher.PushFrame(frame);
            return came ? Names(Text(editor)) : null;
        }
        finally { timer.Stop(); EnableWindow(under, true); System.Windows.Interop.ComponentDispatcher.PopModal(); DestroyWindow(dialog); owner.Activate(); }
    }
    /// <summary>What Quick Picker asks of a dialog: Windows' class for dialogs, a list of files, and a box for the name with the number such a box has. All of it is invisible and lets the mouse through.</summary>
    bool Place(nint under, string title)
    {
        const uint layered = 0x80000, through = 0x20, tool = 0x80, popup = 0x80000000, child = 0x40000000, visible = 0x10000000, wide = 0x80;
        var lists = new Controls { Size = 8, Which = 1 }; InitCommonControlsEx(ref lists); GetWindowRect(under, out var at);
        dialog = CreateWindowEx(layered | through | tool, "#32770", title, popup, (at.Left + at.Right) / 2, (at.Top + at.Bottom) / 2, 8, 8, under, 0, 0, 0); if (dialog == 0) return false;
        SetLayeredWindowAttributes(dialog, 0, 0, 2); nint list = CreateWindowEx(0, "SysListView32", "", child | visible, 0, 0, 4, 4, dialog, 1, 0, 0);
        editor = CreateWindowEx(0, "Edit", "", child | visible | wide, 0, 4, 4, 4, dialog, 0x480, 0, 0); if (list == 0 || editor == 0) { DestroyWindow(dialog); return false; }
        ShowWindow(dialog, 8); return true;
    }
    /// <summary>One name as it is, or several, each in quotation marks.</summary>
    internal static string[] Names(string text) => text.Trim() is not { Length: > 0 } t ? [] : t[0] == '"' ? [.. t.Split('"').Where(n => n.Trim().Length > 0)] : [t];

    /// <summary>Foldera fills in the window that is in front when it is asked, and nothing at all when that is another one.</summary>
    bool InFront()
    {
#if CHECKS
        if (Stand != null) return true;
#endif
        if (GetForegroundWindow() == dialog) return true;
        SetForegroundWindow(dialog); return GetForegroundWindow() == dialog;
    }
    void Go()
    {
        if (step == Step.Placed)
        {
            if (InFront()) { AllowSetForegroundWindow(program); PostMessage(main, 0x0312, Shortcut, P << 16 | ControlAlt); since = App.Clock.ElapsedMilliseconds; step = Step.Requested; }
            else if (App.Clock.ElapsedMilliseconds - since > Stuck) frame.Continue = false;
            return;
        }
        if (step == Step.Requested)
        {
            long waited = App.Clock.ElapsedMilliseconds - since;
            if ((picker = Windows(program, Picker)) != 0) { opened = LastInput() ?? 0; step = Step.Picking; Look(); }
            else if (waited > Answer || waited > Stuck && IsHungAppWindow(main) || !IsWindow(main)) frame.Continue = false;
            return;
        }
        bool filled = GetWindowTextLength(editor) > 0;
        if (IsWindow(picker))
        {
            // A click on Correspo brings the window that waits here to the front. What stands for it is Quick Picker.
            if (!filled && GetForegroundWindow() == dialog) { if (bar is { IsVisible: true } && Holds(bar)) bar.Claim(); else { if (IsIconic(picker)) ShowWindow(picker, 9); SetForegroundWindow(picker); } }
            if (bar != null) Follow(bar);
            return;
        }
        bar?.Lie(default, 1, false);
        // A Foldera that is gone altogether has answered nothing.
        came = filled || IsWindow(main) || bar?.Chosen != null; frame.Continue = false;
    }

    // ---- A folder -----------------------------------------------------------------------------------------------------

    PickerView? view; FolderBar.Edges read; bool looking, led; long looked; uint seen, opened; int again, tones;
    /// <summary>Keeps the bar over the picker's last row, and ends the choice once the bar has its answer.</summary>
    void Follow(FolderBar over)
    {
        if (over.Chosen != null || over.Refused) { over.Lie(default, 1, false); PostMessage(picker, 0x0010, 0, 0); return; }
        if (view != null && FolderBar.GetWindowRect(picker, out var now))
        {
            // The row keeps its place at the bottom while the picker is moved or made larger. What it shows is read again after that.
            int left = (int)view.Row.Left + now.Left - read.Left, right = (int)view.Row.Right + now.Right - read.Right, top = (int)view.Row.Top + now.Bottom - read.Bottom;
            nint front = GetForegroundWindow(); GetWindowThreadProcessId(front, out uint owner);
            bool near = front == picker || owner == program && front != main || front == new System.Windows.Interop.WindowInteropHelper(over).Handle || !Alone;
            over.Lie(new(left, top, Math.Max(1, right - left), (int)view.Row.Height), view.Size, near && !IsIconic(picker) && right - left > 100);
            nint own = new System.Windows.Interop.WindowInteropHelper(over).Handle;
            // The name gets the keyboard once the row is there. Windows may refuse that for a moment, so it is asked again, but never after the person has begun to do something in the picker.
            if (over.Writes && over.IsVisible && !led && Alone)
            {
                if (front == own) { led = true; over.Box.Focus(); } else if (LastInput() is { } touched && (int)(touched - opened) > 0) led = true; else if (front == picker) { over.Claim(); over.Box.Focus(); }
            }
            // Pressed, and yet the keyboard went elsewhere without anything else being touched.
            if (over.IsVisible && front != own && front == picker && Holds(over)) over.Claim();
        }
        if (over.Pressed) { if (!looking) Look(over.Settle); return; }
        // Asking costs the picker a moment, so it is asked once the person pauses and once more after a slow folder has had time to open, and not at all while nothing happens.
        if (LastInput() is not { } last) return;
        long at = App.Clock.ElapsedMilliseconds; if (last != seen) { seen = last; again = 2; }
        uint quiet = (uint)Environment.TickCount - last;
        if (!looking && (again == 2 && quiet > 120 || again == 1 && quiet > 700 || view == null && at - looked > 200 || !Alone && at - looked > 100)) { if (again > 0) again--; Look(); }
    }
    static uint? LastInput() { var last = new Input { Size = (uint)Marshal.SizeOf<Input>() }; return GetLastInputInfo(ref last) ? last.Time : null; }
    /// <summary>The row was pressed, and nothing was touched since but perhaps the release of that press.</summary>
    static bool Holds(FolderBar over) => over.Held is { } held && LastInput() is { } last && (int)(last - held) < 350 && (uint)Environment.TickCount - held < 3000;
    void Look(Action? then = null)
    {
        if (bar is not { } over || looking) return;
        looking = true; looked = App.Clock.ElapsedMilliseconds; nint window = picker; var ui = Dispatcher.CurrentDispatcher; FolderBar.GetWindowRect(window, out var edges);
        Task.Run(() =>
        {
            var now = PickerView.Read(window);
            // A picker that has only just opened may not have drawn everything yet.
            var tone = now == null || tones >= 4 ? null : PickerTone.Read(window, now); if (now != null) tones = tone != null ? 4 : tones + 1;
            ui.BeginInvoke(() => { looking = false; if (step != Step.Picking) return; if (tone != null) over.Dress(tone); if (now != null) { view = now; read = edges; over.Into(now.Folder); } then?.Invoke(); });
        });
    }
    /// <summary>False when another program stands in for Foldera, which has neither the keyboard nor a person.</summary>
#if CHECKS
    static bool Alone => Stand == null;
#else
    static bool Alone => true;
#endif
    /// <summary>A window of a program by its whole title.</summary>
    static nint Windows(uint program, string title)
    {
        nint found = 0;
        EnumWindows((h, _) => { GetWindowThreadProcessId(h, out uint owner); if (owner == program && Text(h) == title && Class(h).StartsWith("HwndWrapper[", StringComparison.Ordinal)) found = h; return found == 0; }, 0);
        return found;
    }
    static string Class(nint window) { var name = new StringBuilder(128); GetClassName(window, name, name.Capacity); return name.ToString(); }
    /// <summary>The words of a window. The box of Correspo's own gives all of them; another program's window gives its title without being asked, so one that hangs holds nothing up.</summary>
    static string Text(nint window) { var text = new StringBuilder(GetWindowTextLength(window) + 1); GetWindowText(window, text, text.Capacity); return text.ToString(); }

    struct Input { public uint Size, Time; }
    struct Controls { public uint Size, Which; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref Input input);
    delegate bool Each(nint window, nint data);
    [DllImport("comctl32.dll")] static extern bool InitCommonControlsEx(ref Controls which);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)] static extern nint CreateWindowEx(uint extended, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint id, nint module, nint data);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] static extern bool EnableWindow(nint window, bool on);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(nint window);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out FolderBar.Edges edges);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint window, int id, int modifiers, int key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(nint window, int message, nint w, nint l);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint id);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int how);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] static extern bool EnumWindows(Each each, nint data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint id);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder name, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint window, StringBuilder text, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")] static extern int GetWindowTextLength(nint window);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);
}
