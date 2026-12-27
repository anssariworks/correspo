namespace Correspo.Controlled;

/// <summary>The only addresses this service will ever accept: names reserved so that they can't belong to anyone.</summary>
static class Reserved
{
    public const string Refusal = "The practice mailbox only sends to reserved test domains, such as names ending in .example.";
    static readonly string[] Endings = [".example", ".test", ".invalid"], Names = ["example.com", "example.org", "example.net"];

    public static bool Allows(string? address)
    {
        if (address is not { Length: > 2 and <= 320 } || address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '<' or '>' or ',' or ';' or '"')) return false;
        int at = address.IndexOf('@');
        if (at < 1 || at != address.LastIndexOf('@')) return false;
        var domain = address[(at + 1)..].ToLowerInvariant();
        if (domain.Split('.').Any(label => label.Length is 0 or > 63 || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))) return false;
        return Endings.Any(domain.EndsWith) || Names.Any(n => domain == n || domain.EndsWith("." + n, StringComparison.Ordinal));
    }
}
