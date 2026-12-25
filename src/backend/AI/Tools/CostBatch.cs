using System.Text.Json;
using System.Text.Json.Nodes;
using AzureFinOps.Dashboard.Auth;
using AzureFinOps.Dashboard.Infrastructure;
using Microsoft.Extensions.AI;

namespace AzureFinOps.Dashboard.AI.Tools;

// A projection can change, but the ordered inputs to a cost ranking must not.
internal static class CostBatch
{
    private sealed record Sources(string Credential, string[] Urls, Dictionary<string, string> Keys);

    private static string Key(string token, string url, JsonElement? body) =>
        "scope:" + CostQueryCoordinator.RequestKey(token, "POST", AzureQueryTools.ResolveTarget(url)!.AbsoluteUri, ModelJson.Text(body));

    private static string Credential(string token) => CostQueryCoordinator.RequestKey(token, "batch", "", null);

    internal static async Task<string> ReadAsync(UserTokens tokens, string[] urls, JsonElement? body, string? query,
        string? combine, Func<string, CancellationToken, Task<string>> send, CancellationToken cancellationToken)
    {
        if (urls.Length > AzureQueryTools.MaxUrls)
            return $"HTTP 400 BadRequest\nGive at most {AzureQueryTools.MaxUrls} cost query URLs. No request was sent.";
        var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var url in urls)
        {
            if (AzureQueryTools.ResolveTarget(url) is not { } uri || AzureQueryTools.ValidateReadOnlyPostPath(uri.PathAndQuery, null) is not null)
                return "HTTP 400 BadRequest\nInvalid cost query scope. Copy the discovered scope exactly. No request was sent.";
            if (!scopes.Add(uri.AbsoluteUri))
                return "HTTP 400 BadRequest\nDuplicate cost query URL. Include each scope once. No request was sent.";
        }

        var context = ToolExecutionContext.Current;
        if (context is not { Interactive: true } || context.UserId != tokens.UserId || tokens.AzureToken is not { Length: > 0 } token)
            return await AzureQueryTools.FanOutAsync(urls, "POST", body, query, send, cancellationToken, combine);

        var keys = urls.ToDictionary(url => url, url => Key(token, url, body), StringComparer.Ordinal);
        var progress = context.Turn?.ReportCostProgress;
        var call = FunctionInvokingChatClient.CurrentContext?.CallContent.CallId;
        int completed = 0, unavailable = 0;
        var result = await AzureQueryTools.FanOutAsync(urls, "POST", body, query, async (url, ct) =>
        {
            string response;
            try { response = await send(url, ct); }
            catch (Exception error) when (error is TimeoutException or HttpRequestException)
            {
                response = "Error: no response received for this scope. Its cost is unknown.";
            }
            if (tokens.AzureToken == token)
                context.RememberRead(keys[url], response, DateTimeOffset.UtcNow);
            var checkedScopes = Interlocked.Increment(ref completed);
            if (progress is not null && call is not null)
            {
                var evidence = EvidenceInspector.Inspect(response);
                if (!evidence.Success || evidence.Partial) Interlocked.Increment(ref unavailable);
                await progress(call, checkedScopes, urls.Length, Volatile.Read(ref unavailable));
            }
            return response;
        }, cancellationToken, combine);

        if (completed != urls.Length || tokens.AzureToken != token || keys.Values.Any(key => context.FindRead(key) is null)) return result;
        var id = "b_" + Guid.NewGuid().ToString("N")[..16];
        var sources = new Sources(Credential(token), urls, keys);
        return context.Remember(id, sources, keys.Sum(pair => pair.Key.Length + pair.Value.Length))
            ? result.Insert(result.IndexOf('\n') + 1, $"batchRef: {id} (combine over the same scopes this turn)\n")
            : result;
    }

    internal static void RecordCorrection(UserTokens tokens, string url, JsonElement? body, string response)
    {
        if (ToolExecutionContext.Current is not { Interactive: true } context || context.UserId != tokens.UserId
            || tokens.AzureToken is not { Length: > 0 } token || !response.StartsWith("HTTP 200 ", StringComparison.Ordinal)) return;
        var key = Key(token, url, body);
        if (context.FindRead(key) is { } previous && !previous.Response.StartsWith("HTTP 200 ", StringComparison.Ordinal))
            context.RememberRead(key, response, DateTimeOffset.UtcNow);
    }

    internal static async Task<string> ReprojectAsync(UserTokens tokens, string id, string combine, CancellationToken cancellationToken)
    {
        const string unavailable = "Error: cost batch unavailable or expired. Repeat the original read with all scopes and filters. No request was sent.";
        if (ToolExecutionContext.Current is not { Interactive: true } context || context.UserId != tokens.UserId
            || tokens.AzureToken is not { Length: > 0 } token || !id.StartsWith("b_", StringComparison.Ordinal)
            || context.Find<Sources>(id) is not { } batch || batch.Credential != Credential(token)) return unavailable;
        var responses = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (url, key) in batch.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (context.FindRead(key) is not { } input) return unavailable;
            var response = input.Response;
            if (response.StartsWith("HTTP 200 ", StringComparison.Ordinal))
            {
                var (head, text) = ResponseShaper.SplitPreamble(response);
                JsonObject? root;
                try { root = JsonNode.Parse(text) as JsonObject; }
                catch (JsonException) { return unavailable; }
                if (root?["_finops"] is not JsonObject source
                    || source["retrievedAtUtc"] is not JsonValue date || !date.TryGetValue<DateTimeOffset>(out var retrieved)
                    || DateTimeOffset.UtcNow - retrieved > CostQueryCoordinator.FreshLifetime
                    || source["cacheStatus"] is not JsonValue status || !status.TryGetValue<string>(out var state)
                            || state is not ("queried" or "cached")) return unavailable;
                source["cacheStatus"] = "cached";
                response = head + root.ToJsonString();
            }
            responses.Add(url, response);
        }
        return await AzureQueryTools.CombineAsync(batch.Urls, combine,
            (url, _) => Task.FromResult(responses[url]), cancellationToken);
    }
}
