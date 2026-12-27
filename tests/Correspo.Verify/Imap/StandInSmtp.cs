using System.Text;

namespace Correspo.Verify.ImapFakes;

/// <summary>Takes messages over, or refuses them, and writes down exactly what it was given.</summary>
sealed class StandInSmtp(StandIn server, Wire wire)
{
    string? from;
    readonly List<string> to = [];
    bool signedIn;

    public async Task RunAsync(CancellationToken cancel)
    {
        if (server.Immediate) await wire.EncryptAsync();
        wire.Say("220 mail.cove.example ESMTP");
        await wire.FlushAsync(cancel);
        while (await wire.LineAsync(cancel) is { } line)
        {
            wire.Log(line.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase) ? string.Join(' ', line.Split(' ').Take(2)) : line);
            var trap = server.Trapped(line);
            if (trap is { What: Fault.CutBefore }) { wire.Cut(); return; }
            if (trap is { What: Fault.Slow }) await Task.Delay(server.Pause, cancel);
            if (trap is { What: Fault.Refuse } refused) wire.Say(refused.Answer);
            else if (!await DoAsync(line, cancel)) return;
            if (trap is { What: Fault.CutAfter }) { wire.Cut(); return; }
            await wire.FlushAsync(cancel);
        }
    }

    async Task<bool> DoAsync(string line, CancellationToken cancel)
    {
        string verb = line.Split(' ')[0].ToUpperInvariant();
        switch (verb)
        {
            case "EHLO":
                wire.Say("250-mail.cove.example"); wire.Say("250-PIPELINING"); wire.Say("250-8BITMIME");
                if (server.Certificate != null && !wire.Secure) wire.Say("250-STARTTLS");
                if (server.Traits.Utf8Mail) wire.Say("250-SMTPUTF8");
                wire.Say("250-AUTH " + (server.Traits.Gmail ? "PLAIN LOGIN XOAUTH2 OAUTHBEARER" : server.Traits.TokensOnly ? "OAUTHBEARER" : "PLAIN LOGIN"));
                wire.Say("250 SIZE " + server.Traits.SizeLimit);
                break;
            case "STARTTLS":
                wire.Say("220 go ahead"); await wire.FlushAsync(cancel); await wire.EncryptAsync(); break;
            case "AUTH":
                if (await StandInSignIn.CheckAsync(server, wire, line, cancel)) { signedIn = true; wire.Say("235 2.7.0 Accepted"); }
                else wire.Say(server.Closed != null ? "454 4.7.0 Temporary authentication failure" : "535 5.7.8 Username and Password not accepted");
                break;
            case "MAIL" when !signedIn: wire.Say("530 5.7.0 Authentication required"); break;
            case "MAIL": from = Address(line); to.Clear(); wire.Say("250 2.1.0 OK"); break;
            case "RCPT" when from == null: wire.Say("503 5.5.1 MAIL first"); break;
            case "RCPT":
                if (server.Refused.Contains(Address(line))) wire.Say(server.RefusedWith);
                else { to.Add(Address(line)); wire.Say("250 2.1.5 OK"); }
                break;
            case "DATA" when from == null || to.Count == 0: wire.Say("503 5.5.1 RCPT first"); break;
            case "DATA": return await DataAsync(cancel);
            case "RSET": from = null; to.Clear(); wire.Say("250 2.1.5 Flushed"); break;
            case "NOOP": wire.Say("250 OK"); break;
            case "QUIT": wire.Say("221 bye"); await wire.FlushAsync(cancel); wire.Cut(); return false;
            default: wire.Say("502 5.5.1 Unknown command"); break;
        }
        return true;
    }

    static string Address(string line) => line.IndexOf('<') is >= 0 and var at ? line[(at + 1)..line.IndexOf('>')] : "";

    async Task<bool> DataAsync(CancellationToken cancel)
    {
        wire.Say("354 Go ahead");
        await wire.FlushAsync(cancel);
        var data = new MemoryStream();
        int lines = 0;
        while (true)
        {
            if (++lines == 6 && server.Trapped("BODY") is { What: Fault.CutBefore or Fault.CutAfter }) { wire.Log("cut inside the message"); wire.Cut(); return false; }
            var line = await wire.RawLineAsync(cancel);
            if (line == null) { wire.Log("lost before the dot"); return false; }
            if (line is [(byte)'.']) break;
            data.Write(line is [(byte)'.', ..] ? line.AsSpan(1) : line); data.Write("\r\n"u8);
        }
        wire.Log("DOT");
        var trap = server.Trapped("DOT");
        if (trap is { What: Fault.CutBefore }) { wire.Cut(); return false; }
        if (trap is { What: Fault.Slow }) await Task.Delay(server.Pause, cancel);
        if (trap is { What: Fault.Refuse } refused) { wire.Say(refused.Answer); return true; }
        lock (server.Deliveries) server.Deliveries.Add(new(from!, [.. to], data.ToArray()));
        server.Mail.Sent(data.ToArray(), server.Now);
        from = null; to.Clear();
        if (trap is { What: Fault.CutAfter }) { wire.Cut(); return false; }
        wire.Say("250 2.0.0 OK");
        return true;
    }
}

/// <summary>Both servers judge a sign-in the same way.</summary>
static class StandInSignIn
{
    public static async Task<bool> CheckAsync(StandIn server, Wire wire, string line, CancellationToken cancel)
    {
        var words = line.Split(' ');
        int at = Array.FindIndex(words, w => w.ToUpperInvariant() is "AUTH" or "AUTHENTICATE");
        bool imap = words[at].Length > 4;
        string how = words[at + 1].ToUpperInvariant();
        string Prompt(string text) => imap ? "+ " + text : "334 " + text;
        async Task<string> AskAsync(string prompt)
        {
            wire.Say(Prompt(prompt)); await wire.FlushAsync(cancel);
            return Decode(await wire.LineAsync(cancel) ?? "");
        }
        string answer = words.Length > at + 2 ? Decode(words[at + 2]) : how == "LOGIN" ? "" : await AskAsync("");
        if (server.Closed != null) return false;
        if (how == "LOGIN") return await AskAsync("VXNlcm5hbWU6") is { Length: > 0 } && await AskAsync("UGFzc3dvcmQ6") == server.Password;
        if (how == "PLAIN")
        {
            if (answer.Split('\0') is not [_, { Length: > 0 } user, var secret] || secret != server.Password) return false;
            lock (server.Names) server.Names.Add((imap ? "in " : "out ") + user); return true;
        }
        lock (server.Tokens) if (server.Tokens.Any(t => answer.Contains("auth=Bearer " + t + "\u0001", StringComparison.Ordinal))) return true;
        await AskAsync(Convert.ToBase64String("""{"status":"401","schemes":"Bearer","scope":"https://mail.example/"}"""u8));
        return false;
    }
    static string Decode(string text)
    {
        if (text is "=" or "*") return "";
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(text)); } catch (FormatException) { return ""; }
    }
}
