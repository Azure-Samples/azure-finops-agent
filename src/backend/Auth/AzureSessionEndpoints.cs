using System.Net.Http.Headers;
using System.Text.Json;
using AzureFinOps.Dashboard.Observability;

namespace AzureFinOps.Dashboard.Auth;

/// <summary>
/// Azure connection status, tenant discovery, disconnect and revoke endpoints.
/// All operate on the user's session-scoped tokens.
/// </summary>
public static class AzureSessionEndpoints
{
    /// <summary>One subscription from GET /subscriptions as shown to the UI and cached for the agent's scope context.</summary>
    internal static object Subscription(JsonElement sub) => new
    {
        id = sub.GetProperty("subscriptionId").GetString(),
        name = sub.GetProperty("displayName").GetString(),
        state = sub.GetProperty("state").GetString(),
        tenantId = sub.TryGetProperty("tenantId", out var tid) ? tid.GetString() : null,
        // The offer type: Cost Management has no data for some offers, such as Sponsored_2016-01-01.
        quotaId = sub.TryGetProperty("subscriptionPolicies", out var policies) && policies.ValueKind == JsonValueKind.Object
            && policies.TryGetProperty("quotaId", out var quota) ? quota.GetString() : null
    };

    /// <summary>The subscriptions and management groups the token can read, as the UI and the agent's scope context show them.</summary>
    internal static async Task<(List<object> Subscriptions, List<object> ManagementGroups)> DiscoverScopesAsync(
        HttpClient http, string token, ILogger logger, CancellationToken cancellationToken = default)
    {
        var subscriptions = new List<object>();
        try
        {
            using var subReq = new HttpRequestMessage(HttpMethod.Get, "https://management.azure.com/subscriptions?api-version=2022-12-01");
            subReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            subReq.Headers.Add("User-Agent", "FinOps-Dashboard/1.0");
            var subRes = await http.SendAsync(subReq, cancellationToken);
            var subBody = await subRes.Content.ReadAsStringAsync(cancellationToken);
            var subJson = JsonSerializer.Deserialize<JsonElement>(subBody);
            if (subJson.TryGetProperty("value", out var subs))
            {
                foreach (var sub in subs.EnumerateArray())
                    subscriptions.Add(Subscription(sub));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Failed to list Azure subscriptions");
        }

        var managementGroups = new List<object>();
        try
        {
            using var mgReq = new HttpRequestMessage(HttpMethod.Get, "https://management.azure.com/providers/Microsoft.Management/managementGroups?api-version=2021-04-01");
            mgReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            mgReq.Headers.Add("User-Agent", "FinOps-Dashboard/1.0");
            var mgRes = await http.SendAsync(mgReq, cancellationToken);
            var mgBody = await mgRes.Content.ReadAsStringAsync(cancellationToken);
            var mgJson = JsonSerializer.Deserialize<JsonElement>(mgBody);
            if (mgJson.TryGetProperty("value", out var mgs))
            {
                foreach (var mg in mgs.EnumerateArray())
                {
                    managementGroups.Add(new
                    {
                        id = mg.GetProperty("id").GetString(),
                        name = mg.TryGetProperty("properties", out var props) && props.TryGetProperty("displayName", out var dn) ? dn.GetString() : mg.GetProperty("name").GetString()
                    });
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Failed to list management groups");
        }
        return (subscriptions, managementGroups);
    }

    /// <summary>
    /// The consented add-on tiers, without any whose token is missing while a failed refresh backs off (consent revoked,
    /// or scopes added since it was granted): the page then offers that consent again instead of showing it as granted.
    /// </summary>
    internal static string UsableGraphTiers(ISession session)
    {
        var tiers = (session.GetString("graph_tier") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(",", tiers.Where(tier =>
        {
            var tokenKey = tier switch
            {
                "licenses" or "chargeback" => "graph_token",
                "loganalytics" => "loganalytics_token",
                "storage" => "storage_token",
                "copilotcost" => "copilotcost_token",
                "copilotchanges" => "copilotchanges_token",
                _ => null
            };
            return tokenKey is null
                || session.GetString(tokenKey) is not null
                || !DateTimeOffset.TryParse(session.GetString(tokenKey + "_unavailable_until"), out var until)
                || until <= DateTimeOffset.UtcNow;
        }));
    }

    /// <summary>
    /// The scopes the agent's connection context names, bounded so very large estates do not bloat every model prompt.
    /// The owner fields bind a cached copy to its Entra principal and are never shown to the model.
    /// </summary>
    internal static string ScopeContext(List<object> subscriptions, List<object> managementGroups, string? ownerObjectId = null, string? ownerTenantId = null)
    {
        var scope = new Dictionary<string, object?>();
        if (ownerObjectId is not null || ownerTenantId is not null)
        {
            scope["ownerObjectId"] = ownerObjectId;
            scope["ownerTenantId"] = ownerTenantId;
        }
        scope["subscriptionCount"] = subscriptions.Count;
        scope["subscriptions"] = subscriptions.Take(500);
        scope["subscriptionsTruncated"] = subscriptions.Count > 500;
        scope["managementGroups"] = managementGroups.Take(50);
        scope["managementGroupsTruncated"] = managementGroups.Count > 50;
        return JsonSerializer.Serialize(scope);
    }

    public static void MapAzureSessionEndpoints(
        this IEndpointRouteBuilder app,
        SessionTokenStore tokenStore,
        AiTelemetry telemetry,
        PersistentIdentity persistentIdentity,
        ILogger logger)
    {
        app.MapGet("/auth/azure/status", async (HttpContext ctx, IHttpClientFactory httpFactory) =>
        {
            var token = await tokenStore.GetAzureTokenAsync(ctx, httpFactory);
            if (token is null)
                return Results.Json(new { connected = false });

            var azureUserJson = ctx.Session.GetString("azure_user");
            object? azureUser = azureUserJson is not null ? JsonSerializer.Deserialize<JsonElement>(azureUserJson) : null;

            // Last-resort fallback: if azure_user wasn't populated by the OAuth
            // callback or the persistent-identity middleware, decode the JWT
            // access-token claims directly. Guarantees the sidebar always
            // shows the signed-in email when a valid token exists.
            // SECURITY NOTE: we deliberately do NOT verify the JWT signature here.
            // This path runs AFTER the same `token` has already been used
            // successfully upstream (the caller fetched it via OAuth refresh and
            // is about to call ARM with it). The Bearer call to management.azure.com
            // below would fail with 401 if the token were forged, so an attacker
            // can't get a spoofed identity past the sidebar. We're just reading
            // claims for display.
            if (azureUser is null)
            {
                try
                {
                    var parts = token.Split('.');
                    if (parts.Length >= 2)
                    {
                        var payload = parts[1].Replace('-', '+').Replace('_', '/');
                        switch (payload.Length % 4) { case 2: payload += "=="; break; case 3: payload += "="; break; }
                        var claims = JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(payload));
                        string? upn = null, name = null, oid = null, tid = null;
                        if (claims.TryGetProperty("upn", out var u)) upn = u.GetString();
                        else if (claims.TryGetProperty("preferred_username", out var pu)) upn = pu.GetString();
                        else if (claims.TryGetProperty("unique_name", out var un)) upn = un.GetString();
                        if (claims.TryGetProperty("name", out var n)) name = n.GetString();
                        if (claims.TryGetProperty("oid", out var o)) oid = o.GetString();
                        if (claims.TryGetProperty("tid", out var t)) tid = t.GetString();
                        if (upn is not null || name is not null)
                        {
                            var derived = new Dictionary<string, string?>
                            {
                                ["tenantId"] = tid,
                                ["objectId"] = oid,
                                ["name"] = name,
                                ["email"] = upn,
                            };
                            azureUser = JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(derived));
                            // Persist so subsequent /status calls don't re-decode.
                            ctx.Session.SetString("azure_user", JsonSerializer.Serialize(derived));
                        }
                    }
                }
                catch (Exception jwtEx)
                {
                    logger.LogWarning(jwtEx, "Failed to decode Azure access-token claims for /status fallback");
                }
            }

            // The discovery below takes a second or two, and the session middleware writes a changed session back whole
            // when the request ends. What this request changed so far (a refreshed token, the derived user) is written
            // now, so that late write cannot undo what another request did meanwhile, such as connecting GitHub.
            await ctx.Session.CommitAsync();
            var (subscriptions, managementGroups) = await DiscoverScopesAsync(httpFactory.CreateClient(), token, logger);

            var connectedApis = new List<string>
            {
                "Cost Management", "Billing", "Advisor", "Resource Graph",
                "Azure Monitor", "Resource Health", "Subscriptions"
            };

            string? scopeOwnerOid = null;
            string? scopeTenantId = null;
            if (azureUser is JsonElement azureIdentity && azureIdentity.ValueKind == JsonValueKind.Object)
            {
                if (azureIdentity.TryGetProperty("objectId", out var oid)) scopeOwnerOid = oid.GetString();
                if (azureIdentity.TryGetProperty("tenantId", out var tid)) scopeTenantId = tid.GetString();
            }

            // Cache a bounded copy for the next chat turn. The frontend already
            // pays for these discovery calls while hydrating connection status;
            // exposing the result to the agent avoids another GET /subscriptions
            // and enables one cross-subscription cost tool call. Keep the cache
            // bounded so very large estates do not bloat every model prompt.
            // Written only when it changed: an unchanged page load then leaves the session alone.
            var scopeContext = ScopeContext(subscriptions, managementGroups, scopeOwnerOid, scopeTenantId);
            if (ctx.Session.GetString("azure_scope_context") != scopeContext)
                ctx.Session.SetString("azure_scope_context", scopeContext);

            return Results.Json(new
            {
                connected = true,
                user = azureUser,
                subscriptions,
                managementGroups,
                apis = connectedApis,
                graphEnabled = ctx.Session.GetString("graph_token") is not null,
                graphTier = UsableGraphTiers(ctx.Session),
                logAnalyticsEnabled = ctx.Session.GetString("loganalytics_token") is not null,
                storageEnabled = ctx.Session.GetString("storage_token") is not null
            });
        });

        app.MapGet("/auth/azure/tenants", async (HttpContext ctx, IHttpClientFactory httpFactory) =>
        {
            var token = await tokenStore.GetAzureTokenAsync(ctx, httpFactory);
            if (token is null)
                return Results.Json(new { tenants = Array.Empty<object>() });

            var http = httpFactory.CreateClient();
            var tenants = new List<object>();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://management.azure.com/tenants?api-version=2022-12-01");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Add("User-Agent", "FinOps-Dashboard/1.0");
                var res = await http.SendAsync(req);
                var body = await res.Content.ReadAsStringAsync();
                var json = JsonSerializer.Deserialize<JsonElement>(body);
                if (json.TryGetProperty("value", out var vals))
                {
                    foreach (var t in vals.EnumerateArray())
                    {
                        tenants.Add(new
                        {
                            tenantId = t.GetProperty("tenantId").GetString(),
                            displayName = t.TryGetProperty("displayName", out var dn) ? dn.GetString() : null,
                            defaultDomain = t.TryGetProperty("defaultDomain", out var dd) ? dd.GetString() : null
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to list tenants");
            }

            var currentTenantId = SessionIdentity.EntraPrincipal(ctx.Session).TenantId ?? "";

            return Results.Json(new { tenants, currentTenantId });
        });

        app.MapPost("/auth/azure/disconnect", (HttpContext ctx) =>
        {
            ClearTokensForUser(ctx, telemetry, logger, fullClear: false);
            ClearSessionTokenKeys(ctx, includeForceConsent: false);
            // Keep the encrypted identity file, but remove the browser pointer
            // to it. Otherwise the hydration middleware restores azure_user +
            // refresh token on the very next request and "Disconnect" is a
            // no-op from the user's perspective.
            persistentIdentity.Clear(ctx, tenantId: null, oid: null);
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/auth/azure/revoke", (HttpContext ctx) =>
        {
            var (tenantId, oid) = SessionIdentity.EntraPrincipal(ctx.Session);
            ClearTokensForUser(ctx, telemetry, logger, fullClear: true);
            ClearSessionTokenKeys(ctx, includeForceConsent: true);
            // Revoke means no silent restoration: remove both the cookie and
            // encrypted refresh-token record. Entra grants themselves remain
            // user-manageable at myapps.microsoft.com; force_consent ensures
            // the next explicit connection displays a fresh consent screen.
            persistentIdentity.Clear(ctx, tenantId, oid);
            return Results.Ok(new { ok = true });
        });
    }

    private static void ClearTokensForUser(HttpContext ctx, AiTelemetry telemetry, ILogger logger, bool fullClear)
    {
        if (!SessionIdentity.TryResolve(ctx, out var uid, out _, out _, out _))
        {
            logger.LogInformation("Azure {Action} (no user context)", fullClear ? "revoked" : "disconnected");
            return;
        }
        if (telemetry.UserTokens.TryGetValue(uid, out var tokens))
        {
            // Expiries too: TenantTokenRefresher refreshes any token whose expiry is set, and the identity record
            // survives a disconnect, so a kept expiry would mint the cleared tokens again.
            tokens.AzureToken = null;
            tokens.AzureTokenExpiry = null;
            tokens.GraphToken = null;
            tokens.GraphTokenExpiry = null;
            tokens.LogAnalyticsToken = null;
            tokens.LogAnalyticsTokenExpiry = null;
            tokens.StorageToken = null;
            tokens.StorageTokenExpiry = null;
            tokens.CopilotCostToken = null;
            tokens.CopilotCostTokenExpiry = null;
            tokens.CopilotChangesToken = null;
            tokens.CopilotChangesTokenExpiry = null;
        }
        if (fullClear)
        {
            foreach (var (_, session) in telemetry.DetachLiveSessions(uid))
            {
                // Fire-and-forget; a failed dispose must not fail the sign-out.
                _ = Task.Run(async () =>
                {
                    try { await session.DisposeAsync(); } catch { }
                });
            }
            telemetry.CurrentSessionId.TryRemove(uid, out _);
            telemetry.UserTools.TryRemove(uid, out _);
        }
        logger.LogInformation("Azure {Action} for user {UserId}", fullClear ? "revoked" : "disconnected", uid);
    }

    private static void ClearSessionTokenKeys(HttpContext ctx, bool includeForceConsent)
    {
        ctx.Session.Remove("azure_token");
        ctx.Session.Remove("azure_refresh_token");
        ctx.Session.Remove("azure_token_expiry");
        ctx.Session.Remove("azure_user");
        ctx.Session.Remove("graph_token");
        ctx.Session.Remove("graph_token_expiry");
        ctx.Session.Remove("graph_tier");
        ctx.Session.Remove("loganalytics_token");
        ctx.Session.Remove("loganalytics_token_expiry");
        ctx.Session.Remove("storage_token");
        ctx.Session.Remove("storage_token_expiry");
        ctx.Session.Remove("copilotcost_token");
        ctx.Session.Remove("copilotcost_token_expiry");
        ctx.Session.Remove("copilotchanges_token");
        ctx.Session.Remove("copilotchanges_token_expiry");
        ctx.Session.Remove("graph_token_unavailable_until");
        ctx.Session.Remove("loganalytics_token_unavailable_until");
        ctx.Session.Remove("storage_token_unavailable_until");
        ctx.Session.Remove("copilotcost_token_unavailable_until");
        ctx.Session.Remove("copilotchanges_token_unavailable_until");
        ctx.Session.Remove("azure_scope_context");
        if (!includeForceConsent)
            ctx.Session.Remove("auth_tenant");
        else
            ctx.Session.SetString("force_consent", "1");
    }
}
