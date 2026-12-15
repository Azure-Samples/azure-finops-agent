using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AzureFinOps.Dashboard.Auth;

/// <summary>
/// Settings of the optional GitHub connection (configuration section <c>GitHub</c>): the client ID and client secret
/// of a GitHub App whose user access tokens read GitHub's billing API. Without both, the connection is off.
/// </summary>
public sealed class GitHubOAuthOptions
{
    public string ClientId { get; init; } = "";
    public string ClientSecret { get; init; } = "";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>
/// The GitHub account a browser session connected and where its GitHub App is installed. <c>Owner</c> is the app user
/// that connected it: a connection never follows a session to another identity.
/// </summary>
internal sealed record GitHubAccount(
    long Owner, string Login, string[] Organizations, string[] Enterprises, bool InstallationsKnown, bool InstallationsTruncated);

/// <summary>
/// A user's GitHub connection. Its user access token lives only in the ASP.NET session (server memory) of the browser
/// that connected it: it is never written to disk, never returned to the browser, never refreshed (GitHub issues it for
/// eight hours, the session's own lifetime) and belongs to the app user that connected it, so signing in to Azure,
/// switching the Azure account or a new session ends it.
/// </summary>
internal static partial class GitHubConnection
{
    internal const string TokenKey = "github_token";
    internal const string ExpiryKey = "github_token_expiry";
    internal const string AccountKey = "github_user";

    /// <summary>The GitHub REST API version this app's GitHub requests were written against.</summary>
    internal const string ApiVersion = "2026-03-10";
    internal const string MediaType = "application/vnd.github+json";

    /// <summary>How many organizations and enterprises the connection context names; more are reported as truncated.</summary>
    internal const int MaxNames = 30;

    internal static void Save(ISession session, string token, DateTimeOffset? expiry, GitHubAccount account)
    {
        session.SetString(TokenKey, token);
        if (expiry is { } until) session.SetString(ExpiryKey, until.ToString("o", CultureInfo.InvariantCulture));
        else session.Remove(ExpiryKey);
        session.SetString(AccountKey, JsonSerializer.Serialize(account));
    }

    internal static void Clear(ISession session)
    {
        session.Remove(TokenKey);
        session.Remove(ExpiryKey);
        session.Remove(AccountKey);
    }

    /// <summary>
    /// The session's GitHub connection when it belongs to this app user, its token has not expired and GitHub has not
    /// refused that token (<paramref name="refused"/>); otherwise null, and what remains of an unusable connection is removed.
    /// </summary>
    internal static (GitHubAccount Account, string Token, DateTimeOffset? Expiry)? Read(ISession session, long userId, string? refused = null)
    {
        var token = session.GetString(TokenKey);
        var json = session.GetString(AccountKey);
        if (string.IsNullOrEmpty(token) && string.IsNullOrEmpty(json)) return null;
        GitHubAccount? account = null;
        try
        {
            if (!string.IsNullOrEmpty(json)) account = JsonSerializer.Deserialize<GitHubAccount>(json);
        }
        catch (JsonException) { }
        var expiryText = session.GetString(ExpiryKey);
        DateTimeOffset? expiry = null;
        var readable = expiryText is null;
        if (expiryText is not null
            && DateTimeOffset.TryParse(expiryText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var until))
            (expiry, readable) = (until, true);
        if (string.IsNullOrEmpty(token) || account is null || !IsName(account.Login) || account.Owner != userId
            || !readable || expiry <= DateTimeOffset.UtcNow || token == refused)
        {
            Clear(session);
            return null;
        }
        return (account, token, expiry);
    }

    /// <summary>Copies the session's connection, or its absence, into the user's token bag and returns the account.</summary>
    internal static GitHubAccount? Apply(ISession session, long userId, UserTokens tokens)
    {
        var connection = Read(session, userId, tokens.GitHubTokenRefused);
        // A connection made since then carries another token, so the refused one need not be remembered.
        if (connection is not null) tokens.GitHubTokenRefused = null;
        tokens.GitHubToken = connection?.Token;
        tokens.GitHubTokenExpiry = connection?.Expiry;
        return connection?.Account;
    }

    /// <summary>
    /// The organizations and enterprises of a <c>GET /user/installations</c> response: where this GitHub App is installed
    /// and the connected user has access. Suspended installations and names that are not plain GitHub names are left out.
    /// </summary>
    internal static (string[] Organizations, string[] Enterprises, bool Truncated) Installations(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("installations", out var list)
            || list.ValueKind != JsonValueKind.Array) return ([], [], false);
        var organizations = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var enterprises = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var installation in list.EnumerateArray())
        {
            if (installation.ValueKind != JsonValueKind.Object
                || installation.TryGetProperty("suspended_at", out var suspended) && suspended.ValueKind == JsonValueKind.String
                || !installation.TryGetProperty("account", out var account) || account.ValueKind != JsonValueKind.Object) continue;
            var target = Text(installation, "target_type");
            if (target == "Organization" && Text(account, "login") is { } login && IsName(login)) organizations.Add(login);
            else if (target == "Enterprise" && Text(account, "slug") is { } slug && IsName(slug)) enterprises.Add(slug);
        }
        var listed = list.GetArrayLength();
        var total = root.TryGetProperty("total_count", out var count) && count.ValueKind == JsonValueKind.Number
            && count.TryGetInt32(out var number) ? number : listed;
        return ([.. organizations.Take(MaxNames)], [.. enterprises.Take(MaxNames)],
            total > listed || organizations.Count > MaxNames || enterprises.Count > MaxNames);
    }

    /// <summary>
    /// What the connection context tells the model about the user's GitHub connection: the account, and the
    /// organizations and enterprises its billing reads can name without asking the user.
    /// </summary>
    internal static string? ContextHint(GitHubAccount? account)
    {
        if (account is null || !IsName(account.Login)) return null;
        var hint = $"GitHub IS connected as {account.Login}: read GitHub's billing API with QueryAzure, which needs no Azure connection.";
        if (!account.InstallationsKnown) return hint;
        var organizations = account.Organizations.Where(IsName).ToArray();
        var enterprises = account.Enterprises.Where(IsName).ToArray();
        if (organizations.Length + enterprises.Length == 0)
            return hint + $" Its GitHub App is installed on no organization or enterprise that {account.Login} can reach, so only that account's own usage can be read until an owner installs it.";
        var reach = new List<string>(2);
        if (organizations.Length > 0)
            reach.Add($"{(organizations.Length == 1 ? "organization" : "organizations")} {string.Join(", ", organizations)}");
        if (enterprises.Length > 0)
            reach.Add($"{(enterprises.Length == 1 ? "enterprise" : "enterprises")} {string.Join(", ", enterprises)}");
        return hint + $" Its GitHub App is installed on {string.Join(" and ", reach)}"
            + (account.InstallationsTruncated ? ", and on more that GET https://api.github.com/user/installations lists." : ".");
    }

    /// <summary>
    /// A GitHub login or enterprise slug: letters, digits, hyphens and (managed users) underscores. Names reach the
    /// model's context and the page, so anything else is dropped rather than shown.
    /// </summary>
    internal static bool IsName(string? value) => value is not null && Name().IsMatch(value);

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_-]{0,99}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
