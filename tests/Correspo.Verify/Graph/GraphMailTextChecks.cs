using Correspo.Formats;
using Correspo.Outgoing;
using Correspo.Graph;
using MimeKit;

namespace Correspo.Verify.GraphMail;

/// <summary>An opened message asks for its text and the names of its files, and looks the same as if it had been read whole.</summary>
public sealed class GraphMailTextChecks : IChecks
{
    public string Area => "Graph mail · text first";
    public int Minimum => 24;
    static CancellationToken None => World.None;
    static readonly MessageFormats formats = new();
    static byte[] Noise(int seed, int size) { var bytes = new byte[size]; new Random(seed).NextBytes(bytes); return bytes; }

    static Action<MimeMessage> Rich(int pictures, int file, string text = "Façade <b>study</b>") => m =>
    {
        var body = new BodyBuilder { TextBody = "plain form", HtmlBody = $"<html><body><p>{text}</p>{string.Concat(Enumerable.Range(1, pictures).Select(p => $"<img src=\"cid:image{p:000}.png@01DC0000.{p:X8}\">"))}</body></html>" };
        for (int p = 1; p <= pictures; p++) { var part = body.LinkedResources.Add($"image{p:000}.png", Noise(p, 2000 + p), new ContentType("image", "png")); part.ContentId = $"image{p:000}.png@01DC0000.{p:X8}"; }
        if (file > 0) body.Attachments.Add("Section A.pdf", Noise(77, file));
        m.Body = body.ToMessageBody();
    };

    public async Task RunAsync(Suite suite)
    {
        await using var world = new World(); var graph = world.Graph;
        int Whole() => graph.Count("GET", @"me/messages/(?!.*/attachments/).+/\$value");
        var letter = world.Mail("Study", mime: Rich(2, 700_000)); var key = world.Key(letter);
        var text = await world.Run(world.Provider.TextAsync(key, true, None));
        suite.Check(text is { Mime: null, Native: BodyFormat.Html } && text.Html!.Contains("Façade") && Whole() == 0, "The text comes without the complete message");
        suite.Equal(1, graph.Requests.Count(r => !r.Inner && r.Method == "POST" && r.Path == "$batch"), "In one question");
        suite.Check(graph.Requests.Where(r => r.Inner && r.Path.EndsWith("/attachments", StringComparison.Ordinal)).All(r => !Uri.UnescapeDataString(r.Query).Contains("contentBytes")) && graph.Requests.Any(r => r.Prefer.Contains("allow-unsafe-html")), "Which asks for the names of the files and not their bytes, and for the text as it was written");
        var whole = await world.Run(world.Provider.ContentAsync(key, None)); MessageContent one = formats.Read(key, text), two = formats.Read(key, whole);
        suite.Equal(two.Html, one.Html, "Read either way, the page is the same to the letter");
        static string Told(MessageContent c) => string.Join("; ", c.Attachments.OrderBy(a => a.Name).Select(a => $"{a.Name} {a.ContentType} {a.Size} {a.Inline} {a.ContentId} {a.Kind}"));
        suite.Equal(Told(two), Told(one), "And its files have the same names, sizes and places"); suite.Check(one.Parted && !two.Parted && one.InternetHeaders!.Contains("Subject: Study") && one.Attachments.Count == 3, "The headers are there as well");
        int before = Whole(); foreach (var file in one.Attachments) suite.Check((await world.Run(world.Provider.AttachmentAsync(key, file.Id, None))).AsSpan().SequenceEqual(formats.Attachment(whole, two.Attachments.Single(a => a.Name == file.Name).Id)), $"{file.Name} is fetched by itself, byte for byte");
        suite.Equal(before, Whole(), "Without the message around it");

        // What this form would show differently is read whole.
        async Task Complete(string what, Item item) { int asked = Whole(); var raw = await world.Run(world.Provider.TextAsync(world.Key(item), true, None)); suite.Check(raw.Mime != null && Whole() == asked + 1, what + " is read whole"); }
        await Complete("Plain text", world.Mail("Words", text: "a < b\r\n  indented"));
        await Complete("A page that shows nothing beside a plain text", world.Mail("Blank", mime: m => m.Body = new BodyBuilder { TextBody = "The words", HtmlBody = "<html><body><p>&nbsp;</p></body></html>" }.ToMessageBody()));
        await Complete("An invitation", world.Meeting("Harbour walk", "Request", "eventMessageRequest", "meetingRequest"));
        await Complete("Sealed mail", world.Mail("Sealed", mime: m => m.Body = new MimePart("application", "pkcs7-mime") { Content = new MimeContent(new MemoryStream(Noise(5, 900))), FileName = "smime.p7m" }));
        await Complete("Outlook's own envelope", world.Mail("Envelope", mime: m => m.Body = new Multipart("mixed") { new TextPart("html") { Text = "<p>see</p>" }, new MimePart("application", "ms-tnef") { Content = new MimeContent(new MemoryStream(Noise(6, 900))), FileName = "winmail.dat" } }));
        var heavy = await world.Run(world.Provider.TextAsync(world.Key(world.Mail("Heavy words", mime: m => m.Body = new BodyBuilder { TextBody = "The drawings", Attachments = { { "all.zip", Noise(8, 900_000) } } }.ToMessageBody())), true, None));
        suite.Check(heavy.Mime == null && formats.Read(key, heavy) is { Attachments: [{ Name: "all.zip" }] } big && formats.PlainText(big.Html).Contains("The drawings"), "Plain text with a heavy file isn't held up by the file");

        suite.Equal(MailError.NotFound, (await world.Fails(() => world.Provider.TextAsync(new(World.Owner.Id, "nothing"), true, None)))?.Error, "A message that is gone is said to be gone");
        suite.Equal(MailError.NotFound, (await world.Fails(() => world.Provider.AttachmentAsync(key, "~nothing", None)))?.Error, "And so is a file");

        // Somebody waits in front of the screen while the service has asked the others to wait.
        graph.Trouble = r => r.Path.Contains("mailFolders", StringComparison.Ordinal) ? new(Status: 429, Wait: 40) : null; var folders = world.Provider.FoldersAsync(World.Owner.Id, None);
        while (graph.All("GET", @"me/mailFolders.*").Length == 0) await Task.Delay(1); await Task.Delay(50);
        var start = world.Clock.GetUtcNow(); var opened = await world.Provider.TextAsync(world.Key(world.Mail("Now", mime: Rich(0, 0))), true, None).WaitAsync(TimeSpan.FromSeconds(10 * Suite.Patience));
        suite.Check(opened.Html != null && world.Clock.GetUtcNow() == start && !folders.IsCompleted, "An opened message asks at once while the others have to wait"); graph.Trouble = _ => null; await world.Run(folders);

        List<string> told = []; world.Provider.Timed += told.Add; await world.Run(world.Provider.TextAsync(key, true, None)); suite.Check(told is [var line] && line.StartsWith("asked text, 200, ", StringComparison.Ordinal) && !line.Contains("Study") && !line.Contains(key.Id), "How long it took is told in figures, with no word of the message", string.Join(" | ", told));

        // A service that doesn't know this question is asked it once.
        await using var older = new World(); older.Graph.FileCasts = false; var plain = older.Key(older.Mail("Study", mime: Rich(1, 0)));
        suite.Check((await older.Run(older.Provider.TextAsync(plain, true, None))).Mime != null && (await older.Run(older.Provider.TextAsync(plain, true, None))).Mime != null && older.Graph.Requests.Count(r => r.Path == "$batch") == 1, "A service that refuses the question is asked for complete messages from then on");
        suite.Check(graph.Offences.Count == 0 && older.Graph.Offences.Count == 0, "Every request kept to the rules", string.Join("; ", graph.Offences.Concat(older.Graph.Offences).Distinct()));

        // With the index on top, a chain full of pictures.
        await using var chain = new World(); var first = chain.Mail("Chain", at: World.Start.AddDays(-21), mime: Rich(12, 0)); string home = suite.Folder("graph-chain"); using var drafts = new DraftStore(Path.Combine(home, "drafts"), chain.Clock);
        await using (var box = new Mailbox(chain.Provider, formats, drafts, Path.Combine(home, "index"), chain.Clock))
        {
            await box.StartAsync(None); await chain.Until(() => box.Status.IndexComplete, "the index"); suite.Equal(0, chain.Graph.Count("GET", @"me/messages/(?!.*/attachments/).+/\$value"), "The search reads the text alone");
            async Task<bool> Shows(Item item, int count) { var content = await box.ContentAsync(chain.Key(item), None); var bytes = await Task.WhenAll(content.Attachments.Select(a => box.AttachmentAsync(chain.Key(item), a.Id, None))); return bytes.Length == count && content.Attachments.Select((a, i) => bytes[i].AsSpan().SequenceEqual(Noise(int.Parse(a.Name.AsSpan(5, 3)), bytes[i].Length)) && bytes[i].Length == a.Size).All(r => r); }
            suite.Check(await chain.Run(Shows(first, 12)) && chain.Graph.Count("GET", @"me/messages/(?!.*/attachments/).+/\$value") == 1 && chain.Graph.Count("GET", @"me/messages/.+/attachments/.+/\$value") == 0, "Twelve pictures come together in one answer");
            var reply = chain.Mail("Re: Chain", at: World.Start.AddDays(-20), mime: Rich(13, 0)); await chain.Run(box.SyncAsync(None)); await chain.Until(() => box.Status.IndexComplete, "the reply"); int asked = chain.Graph.Requests.Count;
            suite.Check(await chain.Run(Shows(reply, 13)) && chain.Graph.Count("GET", @"me/messages/(?!.*/attachments/).+/\$value") == 1 && chain.Graph.Count("GET", @"me/messages/.+/attachments/.+/\$value") == 1, "A reply that repeats them asks only for its new one", string.Join(", ", chain.Graph.Requests.Skip(asked).Select(r => r.Path)));
        }
    }
}
