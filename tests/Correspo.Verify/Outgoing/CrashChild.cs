using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Correspo.Outgoing;
using Correspo.Verify.OutgoingFakes;

namespace Correspo.Verify;

/// <summary>
/// The process that gets killed. It runs only when a crash check starts this program again with <see cref="Variable"/> set.
/// In an ordinary run it does nothing and records nothing.
/// </summary>
public sealed class OutgoingCrashChild : IChecks
{
    internal const string Variable = "CORRESPO_OUTGOING_CRASH";
    public string Area => nameof(OutgoingCrashChild);
    public int Minimum => 0;
    public int Order => 1000;

    public async Task RunAsync(Suite suite)
    {
        if (Environment.GetEnvironmentVariable(Variable)?.Split('|') is not [var job, var directory]) return;
        if (job == "save") await SaveForeverAsync(directory);
        else await SendAndHangAsync(directory);
    }

    internal static string Html(int revision)
    {
        var html = new StringBuilder($"<p>المراجعة رقم {revision}</p>");
        for (int i = 0; i < 4000; i++) html.Append("<p>r").Append(revision).Append(" line ").Append(i).Append("</p>");
        return html.ToString();
    }
    internal static byte[] File(int revision)
    {
        var bytes = new byte[300_000];
        new Random(revision).NextBytes(bytes);
        return bytes;
    }

    static async Task SaveForeverAsync(string directory)
    {
        using var store = new DraftStore(directory, TimeProvider.System);
        var draft = (await store.AllAsync(default)).FirstOrDefault() ?? new Draft { Id = Guid.NewGuid(), Account = "studio", From = People.Mira };
        while (true)
        {
            int next = draft.Revision + 1;
            var file = await store.AttachBytesAsync($"proof {next}.pdf", "application/pdf", File(next), false, null, default);
            draft = await store.SaveAsync(draft with { Subject = "r" + next, Html = Html(next), Attachments = [file] }, default);
            Console.WriteLine("SAVED " + draft.Revision);
        }
    }

    /// <summary>The service accepts the message and writes it down, then the acknowledgement never arrives.</summary>
    static async Task SendAndHangAsync(string directory)
    {
        using var store = new DraftStore(Path.Combine(directory, "drafts"), TimeProvider.System);
        var provider = new FakeProvider(People.Account);
        provider.Script.Enqueue(async (s, _) =>
        {
            await System.IO.File.WriteAllTextAsync(Path.Combine(directory, "accepted.txt"), s.Token);
            Console.WriteLine("ACCEPTED " + s.Token);
            await Task.Delay(Timeout.Infinite, CancellationToken.None);
            return new SubmitResult(SubmitOutcome.Unknown);
        });
        using var outbox = new Outbox(provider, store, new FakeFormats(), Path.Combine(directory, "outbox"), TimeProvider.System);
        var draft = await store.SaveAsync(new Draft { Id = Guid.NewGuid(), Account = "studio", From = People.Mira, To = [People.Layla], Subject = "Proof", Html = "<p>Hello</p>" }, default);
        await outbox.QueueAsync(draft.Id, TimeSpan.Zero, default);
        await Task.Delay(Timeout.Infinite);
    }

    /// <summary>Starts the child and kills it at the given moment after the first line that satisfies the condition. Returns every line it printed.</summary>
    internal static async Task<List<string>> RunAndKillAsync(string job, string directory, string scratch, Func<string, bool> enough, TimeSpan after)
    {
        var dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet.exe"));
        var start = new ProcessStartInfo(dotnet) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var argument in new[] { Path.Combine(AppContext.BaseDirectory, "Correspo.Verify.dll"), "--area", nameof(OutgoingCrashChild), "--workspace", scratch, "--evidence", scratch })
            start.ArgumentList.Add(argument);
        start.Environment[Variable] = job + "|" + directory;
        using var child = Process.Start(start)!;
        var lines = new List<string>();
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            while (await child.StandardOutput.ReadLineAsync(limit.Token) is { } line)
            {
                lines.Add(line);
                if (enough(line)) break;
            }
            await Task.Delay(after);
        }
        finally { child.Kill(); }
        lines.AddRange((await child.StandardOutput.ReadToEndAsync()).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        await child.WaitForExitAsync();
        return lines;
    }
}
