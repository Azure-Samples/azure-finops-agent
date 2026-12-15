using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AzureFinOps.Dashboard.Feedback;
using AzureFinOps.Dashboard.Observability;

namespace AzureFinOps.Dashboard.Auth;

/// <summary>
/// The optional GitHub connection: a GitHub App's OAuth web application flow (state and PKCE) that gives the signed-in
/// GitHub user's own access token, limited to the read-only permissions the app was registered with. The token stays in
/// the session; these endpoints never return or log it, a response body or GitHub's error text.
/// </summary>
public static partial class GitHubAuthEndpoints
{
    private const string StateKey = "github_oauth_state";
    private const string VerifierKey = "github_pkce_verifier";
    private const string UserAgent = "FinOps-Dashboard/1.0 (+https://github.com/Azure-Samples/azure-finops-agent)";

    public static void MapGitHubAuthEndpoints(
        this IEndpointRouteBuilder app,
        GitHubOAuthOptions options,
        AiTelemetry telemetry,
        ILogger logger)
    {
        app.MapGet("/auth/github", (HttpContext ctx) =>
        {
            if (!options.IsConfigured) return Results.Redirect("/?github_error=not_configured");

            var state = RandomHex(16);
            var verifier = RandomHex(48);
            ctx.Session.SetString(StateKey, state);
            ctx.Session.SetString(VerifierKey, verifier);
            // A GitHub App's user token takes its permissions from the app registration, so no scope is requested.
            var url = "https://github.com/login/oauth/authorize"
                + $"?client_id={Uri.EscapeDataString(options.ClientId)}"
                + $"&redirect_uri={Uri.EscapeDataString(CallbackUrl(ctx))}"
                + $"&state={state}"
                + $"&code_challenge={Challenge(verifier)}"
                + "&code_challenge_method=S256";
            logger.LogInformation("GitHub OAuth redirect initiated");
            return Results.Redirect(url);
        });

        app.MapGet("/auth/github/callback", async (HttpContext ctx, IHttpClientFactory httpFactory, CancellationToken cancellationToken) =>
        {
            var expectedState = ctx.Session.GetString(StateKey);
            var verifier = ctx.Session.GetString(VerifierKey);
            ctx.Session.Remove(StateKey);
            ctx.Session.Remove(VerifierKey);
            if (!options.IsConfigured || string.IsNullOrEmpty(expectedState) || string.IsNullOrEmpty(verifier)
                || !SameText(ctx.Request.Query["state"].ToString(), expectedState)
                || !SessionIdentity.TryResolve(ctx, out var userId, out _, out _, out _))
            {
                logger.LogWarning("GitHub OAuth state mismatch — possible CSRF attempt");
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var error = ctx.Request.Query["error"].ToString();
            if (error.Length > 0)
            {
                logger.LogWarning("GitHub OAuth authorization failed: {Error}", ErrorCode(error));
                return Failed(ErrorCode(error));
            }
            var code = ctx.Request.Query["code"].ToString();
            if (code.Length == 0) return Failed("no_code");

            try
            {
                using var http = httpFactory.CreateClient(GitHubAppClient.HttpClientName);
                using var exchange = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/oauth/access_token")
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = options.ClientId,
                        ["client_secret"] = options.ClientSecret,
                        ["code"] = code,
                        ["redirect_uri"] = CallbackUrl(ctx),
                        ["code_verifier"] = verifier,
                    }),
                };
                exchange.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                exchange.Headers.UserAgent.ParseAdd(UserAgent);
                using var exchanged = await http.SendAsync(exchange, cancellationToken);
                using var grant = await ReadJsonAsync(exchanged, cancellationToken);
                // GitHub answers a refused code with HTTP 200 and an error field instead of a token.
                var token = grant is not null && grant.RootElement.ValueKind == JsonValueKind.Object ? Text(grant.RootElement, "access_token") : null;
                if (!exchanged.IsSuccessStatusCode || string.IsNullOrEmpty(token))
                {
                    logger.LogWarning("GitHub token exchange failed: status={Status} error={Error}", (int)exchanged.StatusCode,
                        grant is not null && grant.RootElement.ValueKind == JsonValueKind.Object
                            ? ErrorCode(Text(grant.RootElement, "error") ?? "") : "unreadable");
                    return Failed("token_exchange_failed");
                }
                // The refresh token GitHub may add is never read: the connection ends with its token or the session.
                DateTimeOffset? expiry = grant!.RootElement.TryGetProperty("expires_in", out var expiresIn)
                    && expiresIn.ValueKind == JsonValueKind.Number && expiresIn.TryGetInt32(out var seconds) && seconds > 0
                        ? DateTimeOffset.UtcNow.AddSeconds(Math.Max(seconds - 60, 1)) : null;

                using var user = await GetAsync(http, "https://api.github.com/user", token, cancellationToken);
                var login = user is not null && user.RootElement.ValueKind == JsonValueKind.Object ? Text(user.RootElement, "login") : null;
                if (!GitHubConnection.IsName(login))
                {
                    logger.LogWarning("GitHub did not return the connected account");
                    return Failed("profile_unavailable");
                }

                // Where the app is installed is context for the agent, so a failed listing does not fail the connection.
                using var installations = await GetAsync(http, "https://api.github.com/user/installations?per_page=100", token, cancellationToken);
                var (organizations, enterprises, truncated) = installations is null
                    ? ([], [], false) : GitHubConnection.Installations(installations.RootElement);
                GitHubConnection.Save(ctx.Session, token, expiry,
                    new GitHubAccount(userId, login!, organizations, enterprises, installations is not null, truncated));
                // A new sign-in replaces whatever GitHub refused before.
                if (telemetry.UserTokens.TryGetValue(userId, out var bag)) bag.GitHubTokenRefused = null;
                logger.LogInformation("GitHub connected; organizations={Organizations} enterprises={Enterprises}",
                    organizations.Length, enterprises.Length);
                return Results.Redirect("/");
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException
                || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("GitHub connection failed: {ErrorType}", exception.GetType().Name);
                return Failed("unavailable");
            }
        });

        app.MapGet("/auth/github/status", (HttpContext ctx) =>
        {
            if (!options.IsConfigured) return Results.Json(new { configured = false, connected = false });
            GitHubAccount? account = null;
            if (SessionIdentity.TryResolve(ctx, out var userId, out _, out _, out _))
            {
                telemetry.UserTokens.TryGetValue(userId, out var tokens);
                account = GitHubConnection.Read(ctx.Session, userId, tokens?.GitHubTokenRefused)?.Account;
            }
            return account is null
                ? Results.Json(new { configured = true, connected = false })
                : Results.Json(new
                {
                    configured = true,
                    connected = true,
                    login = account.Login,
                    organizations = account.Organizations,
                    enterprises = account.Enterprises,
                });
        });

        app.MapPost("/auth/github/disconnect", (HttpContext ctx) =>
        {
            GitHubConnection.Clear(ctx.Session);
            if (SessionIdentity.TryResolve(ctx, out var userId, out _, out _, out _)
                && telemetry.UserTokens.TryGetValue(userId, out var tokens))
            {
                tokens.GitHubToken = null;
                tokens.GitHubTokenExpiry = null;
            }
            logger.LogInformation("GitHub disconnected");
            return Results.Ok(new { ok = true });
        });
    }

    private static IResult Failed(string code) => Results.Redirect("/?github_error=" + code);

    private static string CallbackUrl(HttpContext ctx) => $"{MicrosoftOAuthOptions.NormalizeCallbackHost(ctx)}/auth/github/callback";

    private static string RandomHex(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();

    /// <summary>RFC 7636 PKCE code_challenge from a code_verifier (SHA-256, base64url).</summary>
    internal static string Challenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool SameText(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));

    /// <summary>An OAuth error code as GitHub writes them (access_denied, bad_verification_code), or "failed" for anything else.</summary>
    internal static string ErrorCode(string error) => OAuthError().IsMatch(error) ? error : "failed";

    private static async Task<JsonDocument?> GetAsync(HttpClient http, string url, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(GitHubConnection.MediaType));
        request.Headers.Add("X-GitHub-Api-Version", GitHubConnection.ApiVersion);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        using var response = await http.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode ? await ReadJsonAsync(response, cancellationToken) : null;
    }

    private static async Task<JsonDocument?> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try { return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken)); }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"^[a-z][a-z_]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OAuthError();
}
