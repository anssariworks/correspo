using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Correspo.Formats;
using static Correspo.Verify.StoreWorld;

namespace Correspo.Verify;

/// <summary>What is learned from the user's own sent mail, and what is suggested from it.</summary>
public sealed class PhraseChecks : IChecks
{
    public string Area => "Writing suggestions";
    public int Minimum => 88;

    public async Task RunAsync(Suite suite)
    {
        Text(suite);
        await Habits(suite);
        await Greetings(suite);
        await Private(suite);
        await Whose(suite);
        await Answers(suite);
        await Switch(suite);
        await Table(suite);
        await Pace(suite);
    }

    internal static string Folder(StoreWorld w) => Path.Combine(w.Directory, "typing");
    internal static PhraseBook Book(StoreWorld w) => new(w.Box, new MessageFormats(), w.Drafts, Folder(w), w.Clock) { Pause = TimeSpan.Zero, Quiet = TimeSpan.Zero };
    static async Task<PhraseBook> Learn(Suite suite, StoreWorld w)
    {
        await w.OpenAsync(suite); var book = Book(w); await book.UseAsync(true); await suite.Until(() => book.Rounds > 0, "the sent mail to be learned", 30); return book;
    }
    /// <summary>Fetches what was added since, and lets the book notice it.</summary>
    static async Task More(Suite suite, StoreWorld w, PhraseBook book)
    {
        int before = book.Rounds; await w.Box.SyncAsync(None); await suite.Until(() => w.Box.Status.IndexComplete, "the new text");
        await suite.Until(() => { w.Clock.Advance(TimeSpan.FromSeconds(11)); return book.Rounds > before; }, "the new mail to be learned", 20);
    }
    static Task<string?> Ask(PhraseBook book, string line, params MailAddress[] to) => book.SuggestAsync(line, to.Length > 0 ? to : [Nora], None);
    static void Send(StoreWorld w, int times, string body, MailAddress? to = null, DateTimeOffset? date = null)
    {
        for (int i = 0; i < times; i++) w.Mail("Subject " + Guid.NewGuid().ToString("N")[..6], Me, [to ?? Nora], body, date: date?.AddSeconds(i));
    }
    /// <summary>Every word the file holds, read past the code under test.</summary>
    internal static List<string> Words(StoreWorld w)
    {
        using var file = new SqliteConnection($"Data Source={Path.Combine(Folder(w), "words.db")};Mode=ReadOnly;Pooling=False"); file.Open();
        using var command = file.CreateCommand(); command.CommandText = "SELECT text FROM word WHERE id > 2"; using var reader = command.ExecuteReader(); var all = new List<string>();
        while (reader.Read()) all.Add(reader.GetString(0)); return all;
    }

    static void Text(Suite suite)
    {
        var formats = new MessageFormats();
        suite.Equal("Thanks, that works.", formats.Unquoted("Thanks, that works.\n\nFrom: Nora Haddad <nora@cove.example>\nSent: Tuesday, 3 March 2026 10:12\nTo: Sara Mansour\nSubject: Proof\n\nPlease check page nine."), "an Outlook header ends what somebody wrote");
        suite.Equal("Agreed.", formats.Unquoted("Agreed.\n\nOn Tue, 3 Mar 2026 at 10:12, Nora Haddad <nora@cove.example> wrote:\n> Shall we?"), "an 'On … wrote' line ends it");
        suite.Equal("Agreed.", formats.Unquoted("Agreed.\n________________________________\nFrom: Nora Haddad\nSent: Tuesday, 3 March 2026 10:12\nSubject: Proof\n\nسطر"), "the line above a quoted email goes with it");
        suite.Equal("Agreed.\n________________________________\nسطر", formats.Unquoted("Agreed.\n________________________________\nسطر"), "a line that somebody drew quotes nobody");
        suite.Equal("Agreed.", formats.Unquoted("Agreed.\n-----Original Message-----\nHello"), "'Original Message' ends it");
        suite.Equal("A line.\n\nFrom: here on we wait.", formats.Unquoted("A line.\n\nFrom: here on we wait."), "a sentence that only begins like a header stays");
        var own = PhraseText.Own("Hi Nora,\nThe proof is ready.\n\nKind regards,\nSara Mansour\nHead of Studio\nBeacon", Me, new HashSet<string>());
        suite.Equal("Hi Nora,|The proof is ready.|Kind regards,", string.Join('|', own), "what stands under the closing line is a signature");
        suite.Equal("The proof is ready.", string.Join('|', PhraseText.Own("The proof is ready.\nHead of Studio\nBeacon House", Me, new HashSet<string> { "head of studio" })), "a line of a known signature ends the text");
        suite.Equal("The proof is ready and it can go to the printer as soon as you have agreed to the cover.", string.Join('|', PhraseText.Own("The proof is ready and it can go to the printer as soon as you\nhave agreed to the cover.", Me, new HashSet<string>())), "a sentence broken at a fixed width is one sentence");
        string Runs(string line, params MailAddress[] to) => string.Join(" / ", PhraseText.Runs(line, Names.Of(to), true).Where(r => r.Count > (r.ElementAtOrDefault(0) == PhraseText.Start ? 1 : 0)).Select(r => string.Join(' ', r.Select(p => p == PhraseText.Start ? "^" : p == PhraseText.First ? "<first>" : p == PhraseText.Last ? "<last>" : p))));
        suite.Equal("^ Hi <first> , how are you ?", Runs("Hi Nora, how are you?", Nora), "the name of the recipient is a place, not a word");
        suite.Equal("^ Hi / how are you ?", Runs("Hi Marek, how are you?", Nora), "another name in a greeting isn't kept");
        suite.Equal("^ Dear Dr. <last> ,", Runs("Dear Dr. Haddad,", Nora), "a title keeps its full stop and ends no sentence");
        suite.Equal("^ Pay / to / today .", Runs("Pay 4,500 to SA4420000001234567891234 today.", Nora), "numbers end what belongs together");
        suite.Equal("^ See / or write to", Runs("See https://files.example/a?b=c or write to nora@cove.example.", Nora), "links and addresses are left out");
    }

    static async Task Habits(Suite suite)
    {
        await using var w = new StoreWorld(suite, "habits"); var start = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        Send(w, 4, "Thank you for your patience. Please let me know if you have any questions."); Send(w, 1, "Remember the lighthouse keeper at noon.");
        Send(w, 3, "We could meet on Monday."); Send(w, 3, "We could talk by phone.");
        Send(w, 5, "Our office stays closed in winter.", date: start.AddYears(-5)); Send(w, 3, "Our office stays open in winter.");
        Send(w, 3, "شكرا جزيلا على ردكم السريع.");
        await using var book = await Learn(suite, w);
        suite.Equal("nk you for your patience.", await Ask(book, "Tha"), "three letters bring back a sentence that is always the same");
        suite.Equal(" for your patience.", await Ask(book, "Thank you"), "a finished word is followed by the rest");
        suite.Equal("for your patience.", await Ask(book, "Thank you "), "and so is a space");
        suite.Equal(" let me know if you have any questions.", await Ask(book, "Thanks. Please"), "a new sentence starts afresh");
        suite.Equal("ank you for your patience.", await Ask(book, "th"), "small letters find it too");
        suite.Equal(null, await Ask(book, "T"), "one letter is too little"); suite.Equal(null, await Ask(book, ""), "an empty line is too little");
        suite.Equal(null, await Ask(book, "Remember the"), "a sentence written once is no habit");
        suite.Equal(null, await Ask(book, "We could "), "two ways to go on that are as likely as each other suggest nothing");
        suite.Equal("et on Monday.", await Ask(book, "We could me"), "the next letters settle it");
        suite.Equal("open in winter.", await Ask(book, "Our office stays "), "what was written lately counts more than what was written years ago");
        suite.Equal(null, await Ask(book, "Invoice 4471 "), "nothing follows from a number"); suite.Equal(null, await Ask(book, "Invoice 4471 for "), "one common word after it says too little");
        suite.Equal(null, await Ask(book, "xyzzy "), "an unknown word is followed by nothing");
        suite.Equal("يلا على ردكم السريع.", await Ask(book, "شكرا جز"), "Arabic works the same way");
        suite.Check(await Ask(book, "Thank you for your ") is { } rest && !rest.StartsWith(' '), "no second space is put in");
    }

    static async Task Greetings(Suite suite)
    {
        await using var w = new StoreWorld(suite, "greetings"); MailAddress haddad = new("Haddad, Dana", "dana.haddad@cove.example"), desk = new("Cove Accounts", "accounts@cove.example"), firm = new("Meridian Energy", "hello.you@meridian.example"), bare = new("", "rami.odeh@cove.example");
        Send(w, 2, "Hi Nora,\n\nThe proof is ready."); Send(w, 2, "Hi Omar,\n\nThe proof is ready.", Omar); Send(w, 2, "Hi Tala,\n\nThe proof is ready.", Tala);
        await using var book = await Learn(suite, w);
        suite.Equal(" Nora,", await Ask(book, "Hi", Nora), "a greeting takes its name from the To line");
        suite.Equal(" Dana,", await Ask(book, "Hi", haddad), "also for somebody never written to, whose family name stands first");
        suite.Equal("na,", await Ask(book, "Hi Da", haddad), "the name is completed too");
        suite.Equal(" Rami,", await Ask(book, "Hi", bare), "an address with both names is enough");
        suite.Equal(null, await Ask(book, "Hi", Nora, Omar), "two recipients: no name"); suite.Equal(null, await Ask(book, "Hi", desk), "a shared address: no name");
        suite.Equal(null, await Ask(book, "Hi", firm), "a company: no name"); suite.Equal(null, await book.SuggestAsync("Hi", [], None), "nobody in To: no name");
        suite.Check(!Words(w).Any(t => t is "Nora" or "Omar" or "Tala"), "the names themselves aren't kept");
    }

    static async Task Private(Suite suite)
    {
        await using var w = new StoreWorld(suite, "private");
        w.Drafts.Signatures = [new("s", "Work", "<div>Falcon Tower, Level Nine</div>", [])];
        Send(w, 5, "The door code is marigold.\nPlease keep it safe.\nWe start tomorrow morning.");
        Send(w, 5, "My password: tangerine\nsaffron\nSend it to nora@cove.example or see www.cove.example/plan today.");
        Send(w, 5, "Transfer to SA4420000001234567891234, reference AB-1029, phone +966 55 010 0199.");
        Send(w, 5, "Use hX9kQzPw and QWERTZUIOP there.");
        Send(w, 5, "كلمة المرور هي زعفران\nسنبدأ غدا.");
        Send(w, 5, "We agree to the change.\n\nFalcon Tower, Level Nine\nSwitchboard");
        Send(w, 5, "We agree to the change.\n\nFrom: Omar Nasser <omar@meridian.example>\nSent: Tuesday, 3 March 2026 10:12\nTo: Sara Mansour\nSubject: Change\n\nPlease authorise the pelican.");
        await using var book = await Learn(suite, w); var words = Words(w);
        suite.Equal(" agree to the change.", await Ask(book, "We"), "ordinary sentences beside them are learned");
        foreach (var (word, id) in ((string, string)[])[("marigold", "a door code"), ("safe", "the line after a secret"), ("tangerine", "a password"), ("saffron", "the line after a password"), ("زعفران", "an Arabic password"), ("hX9kQzPw", "a mixed-up code"),
            ("QWERTZUIOP", "a code in capitals"), ("Falcon", "the signature"), ("Switchboard", "what follows the signature"), ("pelican", "a quoted email")]) suite.Check(!words.Contains(word), "never kept: " + id);
        suite.Check(!words.Any(t => t.Any(char.IsDigit) || t.Contains('@') || t.Contains('/') || t.Contains("www") || t.Contains("cove.example")), "never kept: anything with a digit, an address or a link", string.Join(' ', words.Where(t => t.Any(char.IsDigit) || t.Contains('@'))));
    }

    static async Task Whose(Suite suite)
    {
        await using var w = new StoreWorld(suite, "whose"); w.AddAccount("team", new("Studio", "studio@beacon.example"), shared: true);
        for (int i = 0; i < 4; i++)
        {
            w.Mail("In " + i, Nora, [Me], "Received sentences belong to others."); w.Mail("Team " + i, new("Studio", "studio@beacon.example"), [Nora], "Colleagues wrote this together.", account: "team");
            w.Mail("Behalf " + i, Me, [Nora], "Somebody else typed these words.", with: h => h with { Sender = Hadi }); w.Mail("Private " + i, Me, [Nora], "Confidential matters stay unread.", with: h => h with { Sensitivity = Sensitivity.Confidential });
            w.Mail("Draft " + i, Me, [Nora], "Unsent thoughts can change.", folder: "drafts", with: h => h with { Draft = true }); w.Mail("Mine " + i, Me, [Nora], "Looking forward to your answer.");
        }
        for (int i = 0; i < 4; i++) w.Mail("Copy", Me, [Nora], "Copies of one email count once.", mid: "<same@mail.example>");
        await using var book = await Learn(suite, w);
        suite.Equal("king forward to your answer.", await Ask(book, "Loo"), "the user's own sent mail is learned");
        foreach (var (line, id) in ((string, string)[])[("Received", "mail from others"), ("Colleagues", "a shared mailbox"), ("Somebody", "mail sent on the user's behalf"), ("Confidential", "mail marked confidential"), ("Unsent", "drafts"), ("Copies", "copies of one email")])
            suite.Equal(null, await Ask(book, line), "not learned: " + id);
        await using var other = new StoreWorld(suite, "other"); Send(other, 3, "Greetings from the other mailbox."); await using var second = await Learn(suite, other);
        suite.Equal("etings from the other mailbox.", await Ask(second, "Gre"), "a second mailbox learns from its own mail"); suite.Equal(null, await Ask(book, "Greet"), "and tells the first one nothing");
        suite.Equal(null, await Ask(second, "Looking"), "nor is it told anything");
    }

    static async Task Answers(Suite suite)
    {
        await using var w = new StoreWorld(suite, "answers"); Send(w, 4, "Please find the file attached."); Send(w, 5, "We will come tomorrow."); Send(w, 4, "We will wait here.");
        await using var book = await Learn(suite, w); const string rest = " find the file attached.";
        suite.Equal(rest, await Ask(book, "Please"), "offered before anybody objects");
        async Task Answer(string line, string words, int taken, params MailAddress[] to) { book.Answer(line, words, taken, to); await book.Store!.WriteAsync(_ => true, None); }
        await Answer("Please", rest, 0, Nora); suite.Equal(rest, await Ask(book, "Please"), "passing over it once changes nothing");
        await Answer("Please", rest, 0, Nora); await Answer("Please", rest, 0, Nora); suite.Equal(null, await Ask(book, "Please"), "after three times it stays away");
        suite.Equal(" file attached.", await Ask(book, "Please find the"), "only there, not further on");
        w.Clock.Advance(TimeSpan.FromDays(300)); suite.Check(await Ask(book, "Please") != null, "and comes back after some months");
        suite.Equal(null, await Ask(book, "We will "), "two near equals suggest nothing");
        for (int i = 0; i < 3; i++) await Answer("We will c", "ome tomorrow.", 13, Nora);
        suite.Equal("come tomorrow.", await Ask(book, "We will "), "what is taken weighs more");
        await Answer("4471", " nothing", 0, Nora); await Answer("", "", 5); suite.Check(await Ask(book, "We will ") != null, "an answer about nothing does no harm");
    }

    static async Task Switch(Suite suite)
    {
        await using var w = new StoreWorld(suite, "switch"); Send(w, 3, "Apples grow in the garden.");
        var book = await Learn(suite, w); suite.Check(await Ask(book, "Apples") != null, "on: it suggests");
        await book.UseAsync(false); suite.Equal(null, await Ask(book, "Apples"), "off: nothing is suggested");
        w.Clock.Advance(TimeSpan.FromMinutes(1)); Send(w, 3, "Bananas never grow in here.", date: w.Clock.GetUtcNow()); await w.Box.SyncAsync(None); await suite.Until(() => w.Box.Status.IndexComplete, "the text"); w.Clock.Advance(TimeSpan.FromHours(1));
        suite.Check(!Words(w).Contains("Bananas"), "off: nothing is learned");
        long Weight() { using var file = new SqliteConnection($"Data Source={Path.Combine(Folder(w), "words.db")};Mode=ReadOnly;Pooling=False"); file.Open(); using var command = file.CreateCommand(); command.CommandText = "SELECT sum(n) FROM follow"; return (long)command.ExecuteScalar()!; }
        long once = Weight(); await book.UseAsync(true); await suite.Until(() => book.Rounds > 1, "another round"); suite.Equal(once, Weight(), "an email is learned once");
        suite.Check(await Ask(book, "Apples") != null, "on again: what was known is still known"); suite.Check(!Words(w).Contains("Bananas"), "mail sent while it was off stays unknown");
        w.Clock.Advance(TimeSpan.FromMinutes(1)); Send(w, 3, "Cherries ripen in the summer.", date: w.Clock.GetUtcNow()); await More(suite, w, book);
        suite.Equal("rries ripen in the summer.", await Ask(book, "Che"), "mail sent from then on is learned");

        w.Clock.Advance(TimeSpan.FromMinutes(1)); int before = book.Rounds; await book.ForgetAsync(); await suite.Until(() => book.Rounds > before, "the round after forgetting");
        suite.Equal(null, await Ask(book, "Apples"), "forgotten: nothing is suggested"); suite.Equal(0, Words(w).Count, "forgotten: no word is left in the file");
        await book.DisposeAsync(); suite.Equal(null, await Ask(book, "Che"), "closed: nothing is suggested, and nothing breaks");
        suite.Check(!Directory.EnumerateFiles(Folder(w)).Any(f => File.ReadAllText(f).Contains("herries")), "forgotten: not in what is left of the files either");
        await using (var again = Book(w))
        {
            await again.UseAsync(true); await suite.Until(() => again.Rounds > 0, "the round after a restart"); suite.Equal(0, Words(w).Count, "old mail isn't learned again after a restart");
            w.Clock.Advance(TimeSpan.FromMinutes(1)); Send(w, 3, "Dates are sweet and brown.", date: w.Clock.GetUtcNow()); await More(suite, w, again); suite.Equal("tes are sweet and brown.", await Ask(again, "Da"), "new mail is learned after forgetting");
        }
        await PhraseBook.ForgetAsync(Folder(w), w.Clock.GetUtcNow()); suite.Equal(0, Words(w).Count, "a mailbox that isn't open can be forgotten too");
        File.WriteAllText(Path.Combine(Folder(w), "words.db"), new string('x', 9000)); await using var mended = Book(w); await mended.UseAsync(true); await suite.Until(() => mended.Rounds > 0, "a round after damage");
        suite.Check(await Ask(mended, "Apples") != null, "a damaged file is replaced and learned anew");
    }

    static async Task Table(Suite suite)
    {
        var folder = Path.Combine(suite.Folder("table"), "typing"); await using var open = await Database.OpenAsync(folder, PhraseModel.Kind); var now = new DateTimeOffset(2026, 3, 18, 9, 0, 0, TimeSpan.Zero); int id = 1;
        void Add(Db db, string text, DateTimeOffset at) { var one = new PhraseModel.Harvest(); one.Add(new(id++, at, Me, [Nora], text), text, new HashSet<string>(), now); PhraseModel.Save(db, one); }
        long rows = await open.WriteAsync(db =>
        {
            for (int i = 0; i < 4; i++) Add(db, "Kind regards from the studio.", now);
            for (int i = 0; i < 300; i++) Add(db, $"Word{(char)('a' + i % 26)}{(char)('a' + i / 26)} appears beside other{(char)('a' + i % 26)}{(char)('a' + i / 26)} once.", now.AddYears(-1));
            return db.Number("SELECT count(*) FROM follow");
        }, None);
        var (left, words, kept) = await open.WriteAsync(db => { PhraseModel.Prune(db, 600); return (db.Number("SELECT count(*) FROM follow"), db.Number("SELECT count(*) FROM word"), PhraseModel.Next(db, now, "Kind", [Nora])); }, None);
        suite.Check(rows > 1500 && left <= 600, "a full table is cut down", $"{rows} to {left}"); suite.Check(words < 300, "words nobody needs go with it", words.ToString(CultureInfo.InvariantCulture)); suite.Equal(" regards from the studio.", kept, "what is written often stays");
        // Whatever an email or a line holds, it must neither stop the learning nor the writing.
        const string odd = "aBé عً1.,:;!?()[]<>\"'’“”*_-–/\\@&|\t\n …\u0002\u0003\u0640\u200F\uD83D\uDE00#$%\u0301"; var random = new Random(7); string Odd() => string.Concat(Enumerable.Range(0, random.Next(60)).Select(_ => odd[random.Next(odd.Length)]));
        string? thrown = null;
        await open.WriteAsync(db =>
        {
            for (int i = 0; i < 3000 && thrown == null; i++)
            {
                var text = Odd();
                try { Add(db, text, now); PhraseModel.Next(db, now, text, [new(Odd(), Odd())]); PhraseModel.Answer(db, now, text, Odd(), random.Next(9), [Nora]); }
                catch (Exception ex) { thrown = ex.GetType().Name + " at " + ex.StackTrace?.Split('\n')[0]; }
            }
            return true;
        }, None);
        suite.Equal(null, thrown, "3,000 lines of odd characters break nothing");
    }

    static async Task Pace(Suite suite)
    {
        await using var w = new StoreWorld(suite, "pace"); Send(w, 30, "Thank you for your patience."); await w.OpenAsync(suite);
        await using var book = new PhraseBook(w.Box, new MessageFormats(), null, Folder(w), TimeProvider.System) { Pause = TimeSpan.FromMilliseconds(2), Quiet = TimeSpan.FromMilliseconds(400) };
        await book.SuggestAsync("Tha", [Nora], None); await book.UseAsync(true); var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 700) { await book.SuggestAsync("Tha", [Nora], None); await Task.Delay(20); }
        suite.Equal(0, book.Rounds, "it doesn't learn while somebody writes"); await suite.Until(() => book.Rounds > 0, "learning after the pause"); suite.Check(await Ask(book, "Tha") != null, "it goes on when they stop");
    }
}
