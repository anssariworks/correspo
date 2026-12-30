using System.Windows.Threading;

namespace Correspo.Verify;

/// <summary>Runs the suite on an STA thread with a dispatcher, so UI and non-UI areas share one runner.</summary>
static class Host
{
    public static int Run(Func<Task<int>> body)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        int code = 1; bool done = false;
        dispatcher.InvokeAsync(async () =>
        {
            try { code = await body(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); code = 3; }
            finally { done = true; dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        });
        dispatcher.Hooks.OperationStarted += (_, _) => HeldKeys.Clear();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { if (!done) Console.Error.WriteLine($"The program ended before its checks did, window thread shut down: {dispatcher.HasShutdownStarted}, by way of {Environment.StackTrace}"); };
        Dispatcher.Run();
        // Nobody but the checks themselves may end the window thread. A program that loses it vanishes without a word.
        if (!done) { Console.Error.WriteLine($"The window thread ended before the checks did, asked to: {dispatcher.HasShutdownStarted}"); code = 4; }
        return code;
    }
}

/// <summary>
/// Which of Ctrl, Shift, Alt and Windows this thread takes for held. The person at this PC may hold one for something of their own while the checks run,
/// and Windows tells every program. So each step starts without them, and a simulated key holds exactly what it names. The real keyboard is never touched.
/// </summary>
static class HeldKeys
{
    static readonly int[] modifiers = [0x10, 0x11, 0x12, 0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5];
    /// <summary>Holds these and no others, and returns what to put back.</summary>
    public static byte[] Only(params int[] held)
    {
        var before = new byte[256]; GetKeyboardState(before); var state = (byte[])before.Clone();
        foreach (int key in modifiers) state[key] &= 0x7F;
        foreach (int key in held) state[key] = 0x80;
        SetKeyboardState(state); return before;
    }
    public static void Put(byte[] state) => SetKeyboardState(state);
    public static void Clear() { var state = new byte[256]; if (GetKeyboardState(state) && modifiers.Any(k => state[k] >= 0x80)) Only(); }
    [System.Runtime.InteropServices.DllImport("user32")] static extern bool GetKeyboardState(byte[] state);
    [System.Runtime.InteropServices.DllImport("user32")] static extern bool SetKeyboardState(byte[] state);
}
