using System.Diagnostics;
using System.Runtime.CompilerServices;
using Correspo.Shell;

namespace Correspo.Verify;

/// <summary>A fault that ends the program before it can write anything down still leaves the names of the functions behind, and no word of what they worked on.</summary>
sealed class LastWordsChecks : IChecks
{
    public string Area => "Last words";
    public int Minimum => 7;

    public async Task RunAsync(Suite suite)
    {
        string folder = suite.Folder("fall");
        async Task<int> FallAsync(string how) { using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--fall", folder, how } })!; await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60)); return p.ExitCode; }
        int code = await FallAsync("endless"); suite.Check(code == unchecked((int)0xC00000FD), "two functions that call each other without end end the program", $"{code:X8}");
        string? found = LastWords.Begin(folder); string log = File.Exists(Path.Combine(folder, "problems.log")) ? File.ReadAllText(Path.Combine(folder, "problems.log")) : "";
        suite.Check(found?.Contains("LastWordsChecks.There", StringComparison.Ordinal) == true && found.Contains("LastWordsChecks.Back", StringComparison.Ordinal), "the next start knows which functions they were", found);
        suite.Check(log.Contains("LastWordsChecks.There", StringComparison.Ordinal) && log.Contains("Correspo ended by itself", StringComparison.Ordinal), "and it stands in the log of problems"); suite.Check(found?.Split('\n').Length <= 170 && !log.Contains(":line ", StringComparison.Ordinal), "in a few lines, without a place on the PC it was built on", found?.Split('\n').Length.ToString());
        await FallAsync("message"); string again = Path.Combine(folder, "last-words.txt"); found = LastWords.Begin(folder);
        suite.Check(found?.Contains("InvalidOperationException", StringComparison.Ordinal) == true && found.Contains("Fall", StringComparison.Ordinal), "a fault on a thread of its own is kept as well", found);
        suite.Check(found?.Contains("priya", StringComparison.OrdinalIgnoreCase) == false && !File.ReadAllText(Path.Combine(folder, "problems.log")).Contains("priya", StringComparison.OrdinalIgnoreCase), "without its message, which can quote an email");
        suite.Check(LastWords.Begin(suite.Folder("calm")) == null && LastWords.Begin(suite.Folder("calm")) == null, "a program that ended as it should leaves nothing");
    }
    /// <summary>Runs in a program of its own.</summary>
    internal static int Fall(string folder, string how)
    {
        LastWords.Begin(folder); if (how == "endless") return There(1);
        var t = new Thread(() => throw new InvalidOperationException("The email from priya@northline.example is odd")); t.Start(); t.Join(); return 0;
    }
    [MethodImpl(MethodImplOptions.NoInlining)] static int There(int n) => Back(n + 1) + n;
    [MethodImpl(MethodImplOptions.NoInlining)] static int Back(int n) => There(n + 1) - n;
}
