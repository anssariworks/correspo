using Correspo.Surface;

namespace Correspo.Shell;

/// <summary>The signature of one draft: the one its sender starts with, the one its writer picks, and what becomes of it when the sender changes. It stands in the text and nowhere else.</summary>
sealed class DraftSignature(Desk desk, FrameWindow window, Workspace work, MailEditorView editor, Enclosures enclosed)
{
    string? signature; SealedSignature? company;
    /// <summary>The account whose default signature this message started with, that default, and its own text as the editor holds it.</summary>
    string signedFor = "", signedText = ""; string? standard; bool chosen; Task signing = Task.CompletedTask;
    /// <summary>The draft as it was last saved, and who it is from at this moment.</summary>
    internal required Func<Draft?> Current; internal required Func<string> Account; internal required Func<Identity> From; string account => Account(); Identity identity => From();
    /// <summary>The draft was sent or thrown away, so nothing in it changes any more.</summary>
    internal required Func<bool> Finished; bool finished => Finished();
    internal required Action Touch;
    internal string? Id => signature; internal SealedSignature? Sealed => company;
    /// <summary>A change that another sender has brought. Whoever saves or sends waits for it.</summary>
    internal Task Signing => signing;

    /// <summary>The draft has been read, and its sender is known.</summary>
    internal void Begin(string? id, SealedSignature? filled) { signature = id; company = filled; signedFor = Sender; standard = Standard(Signer); }
    /// <summary>The text stands in the editor.</summary>
    internal void Loaded(string html) { signedText = SignatureIn(html); }
    /// <summary>The mailbox whose signature belongs here: the shared one while writing for it.</summary>
    string Signer => identity.SharedMailbox ?? account;
    /// <summary>Whom the signature is for. A company signature depends on the address as well as on the mailbox.</summary>
    string Sender => Signer + "|" + identity.Address.Address.ToLowerInvariant();
    internal void Follow() { if (signing.IsCompleted) signing = FollowFromAsync(); }
    /// <summary>Another sender brings its own default signature. One the user picked or edited stays.</summary>
    async Task FollowFromAsync()
    {
        while (signedFor != Sender && !finished)
        {
            string? was = standard, next = Standard(Signer); signedFor = Sender; standard = next;
            // The company's own is filled in anew for every address, or goes where the address has none. Whoever picked another one, or none, keeps that.
            if (CompanySignatures.Owns(signature)) { string? stays = chosen || next == null ? signature : next; await desk.Guard(() => PutAsync(stays), "Could not change the signature."); continue; }
            if (chosen || was == next || signature != was) continue;
            if (CompanySignatures.Owns(next) && was == null) { await desk.Guard(() => PutAsync(next), "Could not change the signature."); continue; }
            await desk.Guard(async () =>
            {
                var all = await work.Drafts.SignaturesAsync(work.Life);
                string now = SignatureIn(await editor.HtmlAsync());
                if (was != null && (now != signedText || Plain(now) != Plain(all.FirstOrDefault(s => s.Id == was)?.Html ?? ""))) return;
                if (!chosen) await PutAsync(next);
            }, "Could not change the signature.");
        }
        string Plain(string html) => string.Join(" ", work.Formats.PlainText(html).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
    string? Standard(string id) => work.AccountOf(id)?.ServiceSignature == true ? null : desk.Signed(work, id).For(Current()?.Mode ?? ComposeMode.New);
    static string SignatureIn(string html) => new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html).QuerySelector("[data-signature]")?.InnerHtml ?? "";
    internal async Task SignatureMenuAsync(Button at)
    {
        var all = (await work.Drafts.SignaturesAsync(work.Life)).Where(s => !CompanySignatures.Owns(s.Id)).ToList();
        var items = new List<Control>();
        foreach (var s in desk.Company.All) items.Add(Option(s.Name, () => { chosen = true; _ = desk.Guard(() => PutAsync(s.Id), "Could not add the signature."); }, check: signature == s.Id));
        if (items.Count > 0 && all.Count > 0) items.Add(new Separator());
        foreach (var s in all) items.Add(Option(s.Name, () => _ = SignAsync(s), check: signature == s.Id));
        items.Add(Option("No signature", () => _ = SignAsync(null), check: signature == null));
        items.Add(new Separator()); items.Add(Option("Edit signatures…", () => Preferences.Open(window, "Signatures")));
        Pop(at, items);
    }
    internal Task SignAsync(Signature? s) { chosen = true; return desk.Guard(() => PutSignatureAsync(s), "Could not change the signature."); }
    /// <summary>Puts a signature in by its id. The choice of a company signature stays with the draft where the address has none, because the next address may have one.</summary>
    async Task PutAsync(string? id)
    {
        if (!CompanySignatures.Owns(id)) { await PutSignatureAsync(id == null ? null : (await work.Drafts.SignaturesAsync(work.Life)).FirstOrDefault(s => s.Id == id)); return; }
        // Taken out first: were the directory out of reach, the signature of another sender must not stay.
        if (company != null || CompanySignatures.Owns(signature)) await PutSignatureAsync(null);
        signature = id;
        if (work.AccountOf(account) is { } owner && await desk.Company.ForAsync(work, id!, owner, identity.Address, work.Life) is { } filled) await PutSignatureAsync(filled);
        signature = id; Touch();
    }
    async Task PutSignatureAsync(Signature? s)
    {
        // An earlier message in the quote can carry the same signature with an older logo, so these pictures get ids of their own.
        string html = s?.Html ?? "";
        foreach (var image in s?.Images ?? [])
        {
            string unique = $"{Guid.NewGuid():N}@signature.correspo.invalid";
            if (image.ContentId is not { Length: > 0 } old || !html.Contains("cid:" + old, StringComparison.OrdinalIgnoreCase)) continue;
            html = html.Replace("cid:" + old, "cid:" + unique, StringComparison.OrdinalIgnoreCase);
            enclosed.All.Add(image with { Id = Guid.NewGuid().ToString("N"), Inline = true, ContentId = unique });
        }
        await editor.ReplaceSignatureAsync(s?.Id ?? "", s == null ? "" : work.Formats.Sanitise(html), s?.Above.Trim() ?? "", desk.Company.Above().Trim());
        signature = s?.Id; company = s?.Sealed; signedText = SignatureIn(await editor.HtmlAsync()); Touch();
    }
}
