using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>
/// The Task board widget's Jira Cloud account (off by default): the site, the account's email and an API token. The token is
/// write-only, like the Trello one: the settings page never gets it back and it never reaches the phone or the log. None of
/// the three goes to the phone.
/// </summary>
public sealed partial class JiraConfig
{
    public bool Enabled { get; set; }
    /// <summary>The site, "https://name.atlassian.net". A Jira behind its own domain has such an address as well.</summary>
    public string? Site { get; set; }
    /// <summary>The Atlassian account's email: the user name of the API token.</summary>
    public string? Email { get; set; }
    /// <summary>Settings may write it but never read it.</summary>
    public string? Token { get; set; }
    /// <summary>
    /// The token was made with scopes (it can be limited to reading), which is the default. Atlassian takes those at
    /// api.atlassian.com only, and tokens without scopes at the site's own address.
    /// </summary>
    public bool Scoped { get; set; } = true;

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex NameShape();

    /// <summary>
    /// "https://name.atlassian.net" from what was typed (the name with its domain, or any address on the site); null for
    /// anything else, http included. The token can so only ever go to Atlassian.
    /// </summary>
    internal static string? CleanSite(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length is 0 or > 500) return null;
        if (!t.Contains("://", StringComparison.Ordinal)) t = "https://" + t;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0) return null;
        const string domain = ".atlassian.net";
        var host = uri.Host.ToLowerInvariant();
        return host.EndsWith(domain, StringComparison.Ordinal) && NameShape().IsMatch(host[..^domain.Length]) ? "https://" + host : null;
    }

    /// <summary>An address that can be the user name of basic authentication: no colon, which would end it early.</summary>
    internal static bool ValidEmail(string? email) =>
        email is { Length: >= 3 and <= 254 } e && e.Contains('@') && !e.Any(ch => ch == ':' || char.IsWhiteSpace(ch) || char.IsControl(ch));

    /// <summary>Atlassian's tokens have no fixed length: printable ASCII without spaces.</summary>
    internal static bool ValidToken(string? token) => token is { Length: >= 8 and <= 2048 } t && t.All(ch => ch is > ' ' and < '\x7f');

    internal static JiraConfig Normalized(JiraConfig? c)
    {
        c ??= new();
        c.Site = CleanSite(c.Site);
        c.Email = string.IsNullOrWhiteSpace(c.Email) ? null : c.Email.Trim();
        c.Token = string.IsNullOrWhiteSpace(c.Token) ? null : c.Token.Trim();
        return c;
    }

    /// <summary>The settings page's copy: "tokenSet" instead of the token.</summary>
    internal static void Redact(JsonObject config)
    {
        if (config["jira"] is not JsonObject jira) return;
        var set = jira["token"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0;
        jira.Remove("token");
        jira["tokenSet"] = set;
    }

    /// <summary>
    /// A save without the token (the page never had it) keeps the stored one; "" clears it. A token stays with its site: with
    /// another site in the save it is not kept, so it is never sent to a site it was not typed for.
    /// </summary>
    internal static bool KeepSecrets(AgentConfig? proposed, JiraConfig stored)
    {
        if (proposed?.Jira is not { Token: null } jira || stored.Token is null || CleanSite(jira.Site) != CleanSite(stored.Site)) return false;
        jira.Token = stored.Token;
        return true;
    }
}
