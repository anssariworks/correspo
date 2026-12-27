using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Correspo.Verify.ImapFakes;

enum Fault { CutBefore, CutAfter, CutInAnswer, Refuse, Slow, Watch }

/// <summary>One message as the pretend SMTP server took it over: the envelope it was given, and the data byte for byte.</summary>
sealed record Delivery(string From, IReadOnlyList<string> To, byte[] Data)
{
    public string Text => Encoding.UTF8.GetString(Data);
}

/// <summary>
/// A small IMAP and SMTP server on 127.0.0.1, as Gmail or as an ordinary service. It writes down every command and every delivery, and breaks where a check tells it to.
/// </summary>
sealed class StandIn : IAsyncDisposable
{
    sealed record Trap(string Match, Fault What, string Answer, int Skip, Action? Then) { public int Left { get; set; } public int Passed { get; set; } }

    readonly TcpListener imap = new(IPAddress.Loopback, 0), smtp = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource stop = new();
    readonly ConcurrentDictionary<int, TcpClient> open = [];
    readonly List<Trap> traps = [];
    readonly List<string> log = [];
    readonly List<Task> loops = [];
    int sessions;

    public Traits Traits { get; }
    public StandInStore Mail { get; }
    public string Password { get; set; } = "correct horse";
    public HashSet<string> Tokens { get; } = ["fresh"];
    /// <summary>What the server says instead of letting anyone in, for example that IMAP is switched off.</summary>
    public string? Closed { get; set; }
    /// <summary>Set when the server offers an encrypted connection, with a certificate nobody trusts.</summary>
    public X509Certificate2? Certificate { get; set; }
    /// <summary>Who signed in by password, at the incoming ("in") or the outgoing ("out") server.</summary>
    public List<string> Names { get; } = [];
    public bool Immediate { get; init; }
    public TimeSpan Pause { get; set; } = TimeSpan.FromMilliseconds(700);
    public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string RefusedWith { get; set; } = "550 5.1.1 no such user";
    public List<Delivery> Deliveries { get; } = [];
    /// <summary>Mistakes of the stand-in itself. A check must not mistake one for a broken connection.</summary>
    public List<string> Problems { get; } = [];
    public DateTimeOffset Now { get; set; } = new(2026, 3, 2, 12, 0, 0, TimeSpan.Zero);
    public int ImapPort => ((IPEndPoint)imap.LocalEndpoint).Port;
    public int SmtpPort => ((IPEndPoint)smtp.LocalEndpoint).Port;
    volatile bool deaf;
    int turned;
    /// <summary>How often somebody knocked while the server was down.</summary>
    public int Turned => turned;
    /// <summary>Refuses new connections while set, as a PC without a network would see it.</summary>
    public bool Down { get => deaf; set { deaf = value; if (value) CutAll(); } }

    public StandIn(Traits traits)
    {
        Traits = traits;
        Mail = new(traits);
        imap.Start(); smtp.Start();
        loops.Add(ListenAsync(imap, s => new StandInImap(this, s).RunAsync(stop.Token)));
        loops.Add(ListenAsync(smtp, s => new StandInSmtp(this, s).RunAsync(stop.Token)));
    }

    async Task ListenAsync(TcpListener listener, Func<Wire, Task> serve)
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                if (deaf) { Interlocked.Increment(ref turned); client.Close(); continue; }
                int number = Interlocked.Increment(ref sessions);
                open[number] = client;
                _ = Task.Run(async () =>
                {
                    try { await serve(new Wire(this, client, number, listener == imap ? "I" : "S")); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException) { }
                    catch (Exception ex) { lock (Problems) Problems.Add(ex.ToString()); }
                    finally { open.TryRemove(number, out _); client.Close(); }
                });
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }

    public int Open => open.Count;
    public void CutAll() { foreach (var client in open.Values) client.Close(); }

    public void Write(string line) { lock (log) log.Add(line); }
    public IReadOnlyList<string> Log { get { lock (log) return log.ToArray(); } }
    public void ClearLog() { lock (log) log.Clear(); }
    /// <summary>How often a command reached the server, by a part of its text.</summary>
    public int Said(string part) => Log.Count(l => l.Contains(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>Breaks the next command that contains these words. The final dot of a message is called DOT.</summary>
    /// <param name="then">Runs at that very moment, for example to let another program change the mailbox.</param>
    public void Break(string match, Fault what, int times = 1, int skip = 0, string answer = "NO Try again later", Action? then = null)
    {
        lock (traps) traps.Add(new(match, what, answer, skip, then) { Left = times });
    }
    public void Mend() { lock (traps) traps.Clear(); }

    public (Fault What, string Answer)? Trapped(string command)
    {
        Trap? found;
        lock (traps)
        {
            found = traps.FirstOrDefault(t => t.Left > 0 && command.Contains(t.Match, StringComparison.OrdinalIgnoreCase));
            if (found == null) return null;
            if (found.Passed++ < found.Skip) return null;
            found.Left--;
        }
        found.Then?.Invoke();
        return found.What == Fault.Watch ? null : (found.What, found.Answer);
    }

    public static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        imap.Stop(); smtp.Stop();
        CutAll();
        await Task.WhenAll(loops);
        stop.Dispose();
    }
}

/// <summary>Lines and counted bytes over one connection.</summary>
sealed class Wire(StandIn server, TcpClient client, int number, string kind)
{
    readonly byte[] buffer = new byte[8192];
    Stream stream = client.GetStream();
    int start, end;
    public StringBuilder Answer { get; } = new();
    public bool Secure { get; private set; }

    public void Log(string line) => server.Write($"{kind}{number} {line}");
    public void Cut() => client.Close();

    public async Task EncryptAsync()
    {
        var secure = new SslStream(stream);
        await secure.AuthenticateAsServerAsync(server.Certificate!, false, false);
        (stream, start, end, Secure) = (secure, 0, 0, true);
    }

    async Task<bool> FillAsync(CancellationToken cancel)
    {
        (start, end) = (0, await stream.ReadAsync(buffer, cancel));
        return end > 0;
    }
    public async Task<string?> LineAsync(CancellationToken cancel)
    {
        var line = await RawLineAsync(cancel);
        return line == null ? null : Encoding.UTF8.GetString(line);
    }
    public async Task<byte[]?> RawLineAsync(CancellationToken cancel)
    {
        var line = new MemoryStream();
        while (true)
        {
            if (start == end && !await FillAsync(cancel)) return null;
            int at = Array.IndexOf(buffer, (byte)'\n', start, end - start);
            line.Write(buffer, start, (at < 0 ? end : at) - start);
            start = at < 0 ? end : at + 1;
            if (at < 0) continue;
            var bytes = line.ToArray();
            return bytes.Length > 0 && bytes[^1] == '\r' ? bytes[..^1] : bytes;
        }
    }
    public async Task<byte[]> BytesAsync(int count, CancellationToken cancel)
    {
        var result = new byte[count];
        for (int done = 0; done < count;)
        {
            if (start == end && !await FillAsync(cancel)) throw new IOException("closed");
            int take = Math.Min(count - done, end - start);
            Array.Copy(buffer, start, result, done, take);
            start += take; done += take;
        }
        return result;
    }
    /// <summary>Data waits here until the answer is complete, so a check can cut it in the middle. One char is one byte.</summary>
    public void Say(string line) => Answer.Append(line).Append("\r\n");
    public static string Raw(byte[] bytes) => Encoding.Latin1.GetString(bytes);
    public async Task FlushAsync(CancellationToken cancel, bool half = false)
    {
        if (Answer.Length == 0) return;
        var bytes = Encoding.Latin1.GetBytes(Answer.ToString());
        Answer.Clear();
        await stream.WriteAsync(half ? bytes.AsMemory(0, bytes.Length / 2) : bytes, cancel);
        await stream.FlushAsync(cancel);
    }
}
