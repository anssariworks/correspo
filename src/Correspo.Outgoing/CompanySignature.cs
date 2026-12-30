using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Correspo.Outgoing;

/// <summary>
/// A company's signature, described in one file by the people who look after it: the layout, which parts fall away without a value, and which addresses have a signature of their own.
/// Correspo fills in the sender from the company's directory. The layout itself is never changed by Correspo, not by a space. Its writer may change it.
/// </summary>
public sealed partial class CompanySignature
{
    /// <summary>What the id of a company signature starts with wherever a draft or a preference names one.</summary>
    public const string Prefix = "company:";
    /// <summary>The same for one that its writer has changed by hand. From then on it is text like any other, in a message as well.</summary>
    public const string Changed = "changed:";
    /// <summary>The company signature behind any of these ids, or null for one's own.</summary>
    public static string? Behind(string? id) => id == null ? null : id.StartsWith(Prefix, StringComparison.Ordinal) ? id : id.StartsWith(Changed, StringComparison.Ordinal) ? Prefix + id[Changed.Length..].Split('|')[0] : null;
    /// <summary>Under which name the changed one of this address is kept. Another address of the same company has other details in it.</summary>
    public static string ChangedFor(string id, string address) => Changed + id[Prefix.Length..] + "|" + address.Trim().ToLowerInvariant();
    const int Largest = 256 << 10;
    static readonly string[] Places = ["NAME", "TITLE", "MOBILE", "EMAIL"];

    public string Id { get; }
    public string Name { get; }
    /// <summary>The company's own domains. Everybody who writes from one signs with their own details.</summary>
    public IReadOnlyList<string> People { get; }
    /// <summary>Addresses that sign in their own way, whoever writes from them.</summary>
    public IReadOnlyList<Fixed> Addresses { get; }
    readonly Document file;
    readonly string layout;

    /// <param name="Note">What the company wants people to know before they send from this address.</param>
    public sealed record Fixed(string Address, string Name, string? Title = null, string? Note = null);
    /// <summary>One value that depends on what is missing: a number that shrinks, a text that appears, or a copy of a place without some characters.</summary>
    sealed record Rule(double? Number, Dictionary<string, double>? Less, string? Text, Dictionary<string, string>? Without, string? Copy, string? Drop);
    sealed record Document(int CorrespoSignature, string? Id, string? Name, string[]? People, JsonElement Html, Dictionary<string, string>? Optional, Dictionary<string, Rule>? Values, string[]? Text, Fixed[]? Addresses);
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip, NumberHandling = JsonNumberHandling.Strict };

    CompanySignature(Document file, string layout)
    {
        (this.file, this.layout, Id, Name) = (file, layout, Prefix + file.Id, file.Name!.Trim());
        People = [.. (file.People ?? []).Select(d => d.Trim().TrimStart('@').ToLowerInvariant())];
        Addresses = file.Addresses ?? [];
    }

    /// <exception cref="MailException">One sentence that says what is wrong with the file.</exception>
    public static CompanySignature Read(string text)
    {
        static MailException Wrong(string why) => new(MailError.Invalid, "This company signature can't be used. " + why);
        if (text.Length > Largest) throw Wrong("The file is too large.");
        Document? file;
        try { file = JsonSerializer.Deserialize<Document>(text, Json); }
        catch (JsonException ex) { throw new MailException(MailError.Invalid, $"This company signature can't be used. The file is not complete near line {ex.LineNumber + 1}.", ex); }
        if (file is not { CorrespoSignature: 1 }) throw Wrong("The file doesn't describe a company signature, or it is made for a later version of Correspo.");
        if (file.Id is null || !IdForm().IsMatch(file.Id)) throw Wrong("Its id may hold small letters, digits and hyphens only.");
        if (string.IsNullOrWhiteSpace(file.Name) || file.Name.Length > 80) throw Wrong("It has no name.");
        // Written over several lines for people. The lines are joined with nothing between them.
        string layout = file.Html.ValueKind switch
        {
            JsonValueKind.String => file.Html.GetString()!, JsonValueKind.Array => string.Concat(file.Html.EnumerateArray().Select(l => l.ValueKind == JsonValueKind.String ? l.GetString() : "")), _ => ""
        };
        layout = layout.Replace("\r", "").Replace("\n", "");
        if (layout.Length == 0) throw Wrong("It has no layout.");
        if (Active().IsMatch(layout)) throw Wrong("Its layout holds a program or a form, which no signature needs.");
        foreach (Match link in Link().Matches(layout))
            if (!(WebUtility.HtmlDecode(link.Groups["to"].Value).TrimStart() is { } to && (to.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || to.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || to.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))))
                throw Wrong("Its links and pictures have to start with https, mailto or tel.");
        var known = Places.Concat(file.Values?.Keys ?? Enumerable.Empty<string>()).ToHashSet(StringComparer.Ordinal);
        foreach (string text2 in (file.Text ?? []).Prepend(layout))
            if (Place().Matches(text2).Select(m => m.Groups[1].Value).FirstOrDefault(p => !known.Contains(p)) is { } unknown) throw Wrong($"It has a place called {unknown} and doesn't say what belongs there.");
        foreach (var (part, place) in file.Optional ?? [])
            if (!Places.Contains(place) || !PartForm().IsMatch(part) || !layout.Contains($"<!--{part}-->", StringComparison.Ordinal) || !layout.Contains($"<!--/{part}-->", StringComparison.Ordinal)) throw Wrong($"Its optional part {part} isn't marked in the layout.");
        foreach (var rule in file.Values?.Values ?? Enumerable.Empty<Rule>())
            if ((rule.Number != null ? 1 : 0) + (rule.Text != null ? 1 : 0) + (rule.Copy != null ? 1 : 0) != 1 || rule.Copy != null && !Places.Contains(rule.Copy)) throw Wrong("One of its values isn't a number, a text or a copy.");
        if (file.Addresses?.Any(a => a is null || !SendRules.IsAddress(a.Address) || string.IsNullOrWhiteSpace(a.Name)) == true) throw Wrong("One of its addresses has no name or isn't an email address.");
        if (file.Text is not { Length: > 0 }) throw Wrong("It has no plain text, which some people's mail programs need.");
        return new(file, layout);
    }

    public Fixed? FixedFor(string address) => Addresses.FirstOrDefault(a => a.Address.Trim().Equals(address.Trim(), StringComparison.OrdinalIgnoreCase));
    /// <summary>Whether mail from this address signs at all.</summary>
    public bool Covers(MailAddress from) => FixedFor(from.Address) != null || People.Contains(from.Domain);
    /// <summary>Whether the directory has to be asked for this address. One with a signature of its own must not show who writes.</summary>
    public bool Personal(MailAddress from) => FixedFor(from.Address) == null && People.Contains(from.Domain);

    /// <summary>Whether this address is one of the layout's own pictures, such as the logo.</summary>
    public bool Shows(string address) => Link().Matches(layout).Select(m => WebUtility.HtmlDecode(m.Groups["to"].Value)).Any(to =>
        to.IndexOf("{{", StringComparison.Ordinal) is var open && open < 0 ? to == address : to.IndexOf('/', "https://".Length) is > 0 and var host && open > host && address.StartsWith(to[..open], StringComparison.Ordinal));

    /// <summary>The signature for mail from this address, or null when it has none.</summary>
    /// <param name="own">What the directory says about the person who writes. Used only for their own address.</param>
    public SealedSignature? For(MailAddress from, PersonDetails? own)
    {
        if (FixedFor(from.Address) is { } shared) return Fill(new(shared.Name, shared.Title ?? "", "", shared.Address.Trim()));
        return Personal(from) && own != null && from.Same(own.Address) && own.Name.Trim().Length > 0 ? Fill(own) : null;
    }

    public SealedSignature Fill(PersonDetails who)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["NAME"] = who.Name, ["TITLE"] = who.Title.Trim(), ["MOBILE"] = who.Mobile.Trim(), ["EMAIL"] = who.Address };
        bool Missing(string place) => values.GetValueOrDefault(place, "").Length == 0;
        string html = layout;
        foreach (var (part, place) in file.Optional ?? [])
        {
            string open = $"<!--{part}-->", close = $"<!--/{part}-->";
            // Every place the part appears, in the order of the layout.
            while (Missing(place) && html.IndexOf(open, StringComparison.Ordinal) is >= 0 and var at && html.IndexOf(close, at, StringComparison.Ordinal) is >= 0 and var end) html = html[..at] + html[(end + close.Length)..];
            html = html.Replace(open, "").Replace(close, "");
        }
        var filled = values.ToDictionary(v => v.Key, v => Escape(v.Value), StringComparer.Ordinal);
        foreach (var (name, rule) in file.Values ?? [])
            filled[name] = rule switch
            {
                { Number: { } start } => (start - (rule.Less ?? []).Where(l => Missing(l.Key)).Sum(l => l.Value)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                { Text: { } text } => rule.Without?.Where(w => Missing(w.Key)).Select(w => w.Value).FirstOrDefault() ?? text,
                _ => rule.Drop is { Length: > 0 } drop ? string.Concat(filled[rule.Copy!].Where(c => !drop.Contains(c))) : filled[rule.Copy!]
            };
        html = Place().Replace(html, m => filled[m.Groups[1].Value]);
        var lines = file.Text!.Where(line => !Place().Matches(line).Any(m => values.ContainsKey(m.Groups[1].Value) && Missing(m.Groups[1].Value)))
            .Select(line => Place().Replace(line, m => values.GetValueOrDefault(m.Groups[1].Value) ?? WebUtility.HtmlDecode(filled[m.Groups[1].Value])));
        return new(html, string.Join("\n", lines));
    }

    static string Escape(string text) => string.Concat(text.Select(c => c switch { '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '"' => "&quot;", '\'' => "&#39;", _ => c.ToString() }));

    [GeneratedRegex(@"\{\{(\w+)\}\}")] private static partial Regex Place();
    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,40}\z")] private static partial Regex IdForm();
    [GeneratedRegex(@"^[A-Za-z0-9]{1,20}\z")] private static partial Regex PartForm();
    [GeneratedRegex(@"<\s*(script|iframe|object|embed|form|meta|link|base|svg)\b|\son\w+\s*=|javascript:|vbscript:", RegexOptions.IgnoreCase)] private static partial Regex Active();
    [GeneratedRegex("""\b(?:href|src|background)\s*=\s*["']?(?<to>[^"'\s>]+)""", RegexOptions.IgnoreCase)] private static partial Regex Link();
}
