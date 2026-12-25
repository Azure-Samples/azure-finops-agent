using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.AI;

using AzureFinOps.Dashboard.Auth;
using AzureFinOps.Dashboard.Infrastructure;

namespace AzureFinOps.Dashboard.AI.Tools;

/// <summary>
/// The single HTTP evidence tool. The model authors the URL, method and body for every supported API;
/// the host resolves the service from the exact URL host, attaches only that service's delegated token
/// and enforces its method, scope, throttling and pagination rules; a LINQ query crops large responses. Unknown hosts
/// are public, credential-free GETs. All calls are traced via OpenTelemetry → Application Insights.
///
/// Security model: DELETE is blocked everywhere. ARM POST is restricted to known read-only
/// query/report/calculation/diagnostic endpoints; ARM PUT/PATCH and the documented Microsoft 365 Copilot cost management
/// POST/PATCH operations run only through ApplyAzureChange, which Agent Framework holds until the user approves it in the
/// UI. Storage, Retail Prices, GitHub billing and public pages are GET-only. Beyond that the user's Entra RBAC and
/// delegated consent, and for GitHub the user's own GitHub roles, are the security boundary.
/// </summary>
public sealed partial class AzureQueryTools(UserTokens tokens, bool gitHubConnection = false)
{
    internal enum Service { Arm, Graph, LogAnalytics, Storage, RetailPrices, GitHub, PublicWeb }

    private const string ArmHost = "management.azure.com";
    private const string RetailBase = "https://prices.azure.com/api/retail/prices";
    private const string StorageVersion = "2026-02-06";
    internal const int MaxStorageBytes = 6 * 1024 * 1024;
    private const int RetailAttempts = 4;

    private static readonly HttpClient StorageHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10) })
    { Timeout = TimeSpan.FromSeconds(60) };
    private static readonly HttpClient RetailHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    internal const string ToolDescription = """
        The one tool for every API. You author url, method and body; the host picks the credential from the exact host (the signed-in user's delegated token, so their RBAC and consent are the boundary). Identical billing and retail reads can reuse an in-memory source response, labelled cached at its original retrieval time. A response up to 32 KB returns in full; a larger one returns its schema instead (the C# shape inferred from its JSON: property names, types, item counts and sample values), so repeat the request with query to receive only what you need. CSV and XML become JSON, and column/row tables (Cost Management, Log Analytics, Resource Graph table format, CSV reports and exports) become lists of row objects read by column name (r.PreTaxCost); HTML and other text become lines (it.lines). The Current UTC time line (or retrievedAtUtc) is the retrieval time, not the source's data-as-of time.
        For a file, project a flat list of objects with the final column names and scalar values using query or combine. Pass its rowsRef to GenerateDataReport instead of copying cells. To recalculate a Cost Management batch use its batchRef with combine alone within two minutes: same ordered scopes and request, no HTTP, failed lines still null. Both references are private to this interactive turn.
        query is a C# LINQ expression (Dynamic LINQ) over the response root it, evaluated by the host; only its JSON result returns (up to 48 KB), beside the response's own coverage fields (complete, pagesRead, _finops). Example: value.Where(x => x.location == "eastus").Select(x => new { x.name, size = x.properties.hardwareProfile.vmSize }).OrderBy(x => x.name).Take(50). Use Where, Select, SelectMany, GroupBy (g.Key, g.Sum(...), g.Count()), OrderBy/OrderByDescending, Skip/Take, Distinct, Count, Sum, Average, Min, Max, Any, All and FirstOrDefault, with string methods (Contains, StartsWith, ToLower, Substring), Math and DateTime. Member names are case-sensitive and spelled as the schema shows them (@odata.nextLink is _odata_nextLink); numbers are double? (write x.cost ?? 0 in arithmetic, Math.Round(x.cost ?? 0, 2) for money); tags and other keyed objects are dictionaries (x.tags["env"], or m.Select(p => new { p.Key, p.Value.threshold }) when an object's keys are data); reads are as forgiving as JSON: a member missing from this response, a missing key and anything read through null are null, an empty list is empty, and the result names the members that were absent; inside a nested lambda the response root is root (root.value.Count()), and the root it is one object, so count or iterate one of its lists (value.Count()), never it itself. Only JSON boolean members are bool? and are compared (x.enabled == true); string tests such as Contains and StartsWith already return bool, so negate them with ! alone: a negated test compared with false cancels the ! and keeps exactly the rows it meant to drop, so the host rejects it before sending. When you know the API's shape, pass query on the first call so one call returns only what you need. Several urls of the same kind (one per region, subscription or scope), one per line and at most 50, are one call: all GET, or all POST with one body sent to each (one Cost Management query per subscription). query runs on each response and results return in url order; combine instead runs once over all responses (responses[i] is url i's response root, null when it failed), so totals, merges and comparisons across them come from the same call. Compute every total, count, share, ranking, difference and date span in query or combine rather than by reading rows or doing arithmetic yourself; query without url is a calculator for a few figures copied exactly from earlier results (new { monthly = Math.Round(0.192 * 730 * 3, 2) }) and sends no request, never for whole tables, which the request itself with query or combine recomputes faster. A query error returns the schema instead of data; correct the query and repeat the request.
        Endpoints and where to look up their contracts (look it up instead of guessing: a failed call does not answer the question; read the learn.microsoft.com references below with microsoft_docs_fetch):
        - Azure Resource Manager: url is an ARM path starting with / (https://management.azure.com is implied). Covers Cost Management, Consumption, Billing, Advisor, Resource Graph, Compute, Monitor, Policy, Network, Resource Health and every provider. Leave api-version out of reads: the host sends the newest stable version ARM names for the resource type and reports it in the root _apiVersion. A provider's resource types, which name its operations: GET /providers/{namespace}. Schemas: the official OpenAPI specs; list folders and versions with https://api.github.com/repos/Azure/azure-rest-api-specs/contents/specification/{service}/resource-manager, then read the spec JSON on raw.githubusercontent.com with query over its paths and definitions. Reference: https://learn.microsoft.com/rest/api/{service}/.
        - Microsoft Graph: https://graph.microsoft.com/v1.0/... or /beta/... Reference: https://learn.microsoft.com/graph/api/{resource}-{verb}?view=graph-rest-1.0 and https://github.com/microsoftgraph/msgraph-metadata. Many endpoints reject OData options: subscribedSkus accepts only $select, report functions accept none of $filter/$top/$select, and most report functions return CSV, converted to a rows table (Copilot reports return JSON). The host sends ConsistencyLevel: eventual, so directory advanced queries work when they also include $count=true (for example users?$filter=assignedLicenses/$count ne 0&$count=true).
        - Log Analytics: POST https://api.loganalytics.io/v1/workspaces/{customerId}/query; Application Insights: POST https://api.applicationinsights.io/v1/apps/{appId}/query; body {"query":"<KQL>","timespan":"P7D"}. KQL: https://learn.microsoft.com/kusto/query/. Discover populated tables with `Usage | summarize GB=sum(Quantity)/1024 by DataType` and columns with `<Table> | getschema`; filter by time first, summarize and project inside KQL, and take/top only after aggregation. FinOps signals: Usage and _BilledSize (ingestion cost), Perf/InsightsMetrics (utilization), Heartbeat and AzureActivity (who changed what).
        - Blob Storage (cost exports): GET https://{account}.blob.core.windows.net/{container}?restype=container&comp=list&prefix={export/period} lists blobs (use the narrowest prefix; a NextMarker means more blobs); GET https://{account}.blob.core.windows.net/{container}/{blob} reads the first 6 MiB of one blob (CSV becomes rows; complete=false when the blob is larger). Never use a SAS or other credential-bearing URL; for complete analysis of a large export ask for an upload and use QueryUploadedFile. Reference: https://learn.microsoft.com/rest/api/storageservices/list-blobs.
        - Azure Retail Prices (public list prices, no auth): GET https://prices.azure.com/api/retail/prices?currencyCode=USD&$filter=<OData>. This entry is its complete contract, so start with the price request itself: no documentation lookup or web search first, and none after it to find a page to cite: the API and its retrieval time are the source, named in the answer without a link; a web search alongside it is only for what prices cannot answer (benchmark scores, release news). currencyCode stays USD unless the prices are compared with or applied to the tenant's own amounts (actual cost, a budget, Advisor savings): then request the currency those rows carry (their Currency column) when it is one of AUD, BRL, CAD, CHF, CNY, DKK, EUR, GBP, INR, JPY, KRW, NOK, NZD, RUB, SEK or TWD, which the API converts from USD at the current exchange rate, so call the converted price an estimate; never compare, add or rank amounts in two currencies. Fields and operators (eq, and, or, contains(field,'x'), tolower(field)): https://learn.microsoft.com/rest/api/cost-management/retail-prices/azure-retail-prices. Values are case-sensitive (meter spellings change case between releases, so match words in meterName with contains(tolower(meterName),'x')); armRegionName is lowercase (eastus); Azure OpenAI and other Foundry models use serviceName 'Foundry Models'. Meter, product and SKU names are not derivable from ARM SKU names: start with structural fields (serviceName, armRegionName, armSkuName, priceType) and read the returned values; returned rows carry priceType as type, so a query selects x.type, never x.priceType; armSkuName is the full ARM size name with its prefix (Standard_D4s_v5, never D4s_v5). Compare regions or SKUs with 'or' in one filter; for a multi-service estimate, fetch every component in the first call as url lines, one structural filter per service, and price the whole estimate with combine (responses[i] holds component i's Items), so no later calculation is needed. Storage and SQL Database publish thousands of rows per region, so their filter also needs a product family term (contains(productName,'Premium SSD'), contains(productName,'General Purpose')) that still returns every billed component: SQL Database 'General Purpose' returns both the '- Compute Gen5' and the '- Storage' products, while a Compute-only term misses storage. Product names abbreviate inconsistently within one service (Azure Database for PostgreSQL bills compute under 'Flexible Server ...' products but storage under 'Azure Database for PostgreSQL Flex Server Storage', meter 'Storage Data Stored' per GB-month), so check that a productName term still matches every billed component, and price each component from its own service's rows, never another service's (a managed disk's P-tier price is not a database's storage price). SQL Database vCore compute rows exclude the SQL Server license: license-included pricing adds the tier's '- SQL License' product, published only under armRegionName 'Global' per single vCore-hour (skuName 'vCore', so multiply it by the vCore count; its DevTestConsumption row is zero), so the SQL filter includes (armRegionName eq '<region>' or armRegionName eq 'Global'); omit the license only for Azure Hybrid Benefit and say so. Storage: General Purpose and Business Critical bill the configured maximum data size plus 30 percent for the log file (500 GB of data bills 650 GB; https://learn.microsoft.com/azure/azure-sql/database/service-tiers-sql-database-vcore#data-and-log-storage), and Hyperscale bills allocated data storage (at least 10 GB) and no log storage. An answer that applies this cites it, so send one microsoft_docs_search for SQL Database vCore data and log storage in the same response as the first price request, which adds no round. A lookup that returns complete=false has missed rows. Some services publish one worldwide rate under armRegionName 'Global' and no per-region rows (Load Balancer has none in any region), so filter those with (armRegionName eq '<region>' or armRegionName eq 'Global') in the first request and label rows returned as Global as worldwide rates, not the region's. The host follows NextPageLink; never send $top. Zero Items means the filter matched nothing, not a zero price; tierMinimumUnits marks volume bands. Identify each rate by its productName, skuName, meterName, unitOfMeasure, currency and retrievedAtUtc (named in plain words in the answer), and state the lookup's coverage (complete or partial, from its complete flag); a sized skuName (for example '4 vCore' with unitOfMeasure '1 Hour') prices that whole size per unit, not each vCore, so say so and never multiply it by the size. Convert units in the same query that selects the rows (per-1M token rates as retailPrice * (unitOfMeasure == "1K" ? 1000 : 1), since older token meters are per '1K' and the newer GPT generations' meters per '1M'; monthly from hourly × 730), never in a later call or a web search.
        - Any other public https URL, GET only and without credentials: GitHub, vendor pricing pages, and the public Azure status feed https://azure.status.microsoft/en-us/status/feed/ (not tenant-specific: an empty feed does not prove a resource is healthy; use ARM Microsoft.ResourceHealth for a named resource). Azure's own pricing pages (azure.microsoft.com/pricing) fill their price tables in the browser, so a GET returns placeholders ($-) instead of prices: take Azure prices from the Retail Prices API and pricing terms (what a price includes, how a meter bills) from Microsoft Learn, never from those pages. Microsoft Learn documentation is searched with microsoft_docs_search and read with microsoft_docs_fetch instead; only when those tools are not available, search https://learn.microsoft.com/api/search?search=<terms>&locale=en-us (locale is required) here and fetch only URLs it returns. Pages become text lines, one per table row (cells separated by |), paragraph, heading or list item, followed by the records the page's scripts embed (the data behind its tables and charts, which its visible rows often show only in part), one per line: "name: …; field: value; …". Read the part you need in the same call with query: lines.Where(l => l.Contains("...")).Take(40) for matching lines, or lines.SkipWhile(l => !l.Contains("...")).Take(60) for the section that starts at the first match (lists have no IndexOf; TakeWhile(...).Count() is its index), never refetching a page to bisect line ranges.
        Host rules:
        - DELETE is blocked. ARM POST is limited to read-only endpoints: Cost Management query/forecast/report generation/pricesheet download, Resource Graph, reservation and savings-plan price calculation, PolicyInsights policy-state summarize/queryResults and policy-event queryResults, management-group entities, carbon reports, Spot placement scores and Network Watcher connectivityCheck from an existing VM (body {source:{resourceId:<VM id>},destination:{address,port}}). Action POSTs such as start, restart, deallocate, power off or return are blocked. QueryAzure never sends PUT or PATCH, nor any change to Copilot cost management: propose an ARM or Copilot cost management change with ApplyAzureChange, which runs only after the user approves it in the UI; never claim a change was applied before its result says so. A 201 or 202 result is accepted, not complete: poll its Azure-AsyncOperation or Location URL with GET, after any Retry-After, until a terminal status. Microsoft Graph is read with GET here (POST only for the read-only getByIds, getMemberGroups, getMemberObjects, checkMemberGroups and checkMemberObjects lookups, never $batch).
        - Cost Management, Consumption and PolicyInsights paths need a scope prefix (/subscriptions/{id}, a resource group, a management group or a billing account). Resource Graph bodies list the requested scope in an explicit subscriptions or managementGroups array, and Resource Graph KQL rejects kind, type and count as assigned column names in project, extend or summarize (write resourceKind='x' or n=count()). A Resource Graph response is {totalRecords, count, data}: data lists the rows, one object per row with the columns the KQL named (data.rows only for explicit resultFormat table). Compute totals, rankings and shares in that request's KQL or query (data.Sum(r => r.total ?? 0)), never in another request for rows already returned. A page with count < totalRecords, resultTruncated true or a $skipToken is partial. Aggregate at source or pass the returned $skipToken in options.$skipToken with the same query and scope until all rows are covered. A type filter that names no real resource type returns zero rows, not an error, so zero rows show absence only for a type name copied from returned data or a provider listing; to find which types exist, summarize count() by type over the scope first.
        - In query arithmetic, use floating-point literals before division or Math.Round (100.0 * part / total, not 100 * (part / total)). Integer division truncates. Check a zero denominator before dividing; a rate with no base is not applicable, not zero.
        - Cost Management query POST: aggregation {"totalCost":{"name":"PreTaxCost","function":"Sum"}} returns PreTaxCost, not totalCost. For already grouped totals, query properties.rows to retain every grouping, amount and Currency without guessing column names. If only the projection failed, keep the URL and body and correct only query or combine against the returned columns. A cached correction retains its original retrieval time; label it cached. A nonempty properties.nextLink means partial: continue the same scoped query and body at the returned ARM link or narrow the request before reporting totals.
        - Negotiated subscription prices: GET /subscriptions/{id}/providers/Microsoft.Consumption/pricesheets/default?$expand=properties/meterDetails. Rows are properties.pricesheets, not value. Omit $top (if used, 1-1000). The host follows properties.nextLink within this price sheet, up to 10 pages. A remaining link or page failure means partial rates, not missing discounts. Never substitute retail for agreed prices.
        - For standard VM reservation comparisons, filter by serviceName, armSkuName and armRegionName together without limiting priceType. For type Reservation, retailPrice covers the full reservationTerm ("1 Year" or "3 Years") even when unitOfMeasure says "1 Hour". Compare with the matching hourly Consumption compute rate, excluding Spot, Low Priority and DevTestConsumption.
        - Send requests of the same kind (one per region, subscription or scope) as several url lines in one call: GETs, or POSTs sharing one body; the host applies the same query to each, or combine once to all of them, runs at most 4 at a time and shows a schema shared by several large responses once. Make other independent calls in parallel in one response instead of one after another. Cost Management /query and /forecast are tenant-throttled: the host runs them one at a time, and when the service throttles one it waits out each cooldown the service names and retries, for up to five minutes, while the user sees the countdown. After a returned 429, make no further Cost Management calls this turn and report the retry deadline.
        - Paginated GET results (nextLink, @odata.nextLink, NextPageLink, including sessions@odata.nextLink on Copilot user usage detail) are followed on the same host for up to 10 pages; complete=false means more pages remained, and a response with no pagesRead or complete had no next page, so its list is complete (say so, never "pagination not reported"). Page coverage is not source freshness. Use the dedicated /sessions collection with $top=100 and id included for full session lists. A session without an identifier may be missing even on a complete read.
        Filter, aggregate and limit at the source ($filter/$top where supported, KQL summarize/project, Cost Management grouping), aggregating before limiting. Preserve scope, dates, currency, cost type, pagination and partial coverage in the answer.
        """;

    private const int Pages = 10;
    internal const int MaxUrls = 50;
    private const int UrlConcurrency = 4;
    private const int FanOutCharacters = 128 * 1024;
    internal const int InlineCharacters = 32 * 1024;
    internal const int QueryCharacters = 48 * 1024;

    internal const string ChangeDescription = """
        Applies one change under the signed-in user's permissions. The host shows the exact method, url, body and ifMatch to the user and runs the call only after they approve it in the UI; a rejection returns without sending anything.
        - Azure Resource Manager: one PUT or PATCH (tags, SKU or size, autoscale, budgets, schedules, diagnostic settings and similar non-destructive changes). Read the current resource with QueryAzure first and send the complete intended body for PUT or only the changed properties for PATCH, with the api-version that read used (its _apiVersion.used when the host chose it). A 201 or 202 result is accepted, not complete: poll its Azure-AsyncOperation or Location URL with QueryAzure GET until a terminal status.
        - Microsoft 365 Copilot cost management, url https://graph.microsoft.com/beta/copilot/costManagement/{operation}, sent with the user's Copilot cost changes consent: POST spendingPolicies creates a spending policy; PATCH spendingPolicies/{id}, POST spendingPolicies/{id}/serviceSettings, PATCH spendingPolicies/{id}/serviceSettings/{serviceId} (state disabled turns a service off), PATCH spendingPolicies/{id}/emailThresholdSettings, POST spendingPolicies/{id}/microsoft.graph.selectedGroupsSpendingPolicy/assignedGroups/$ref and POST spendingPolicies/{id}/emailThresholdSettings/recipients/$ref change one and need ifMatch, the policy's current ETag copied exactly as the read returned it: its @odata.etag, the ETag line of a QueryAzure GET of spendingPolicies/{id}, or parentEtag on its service settings; PATCH creditRequests/{id} approves or rejects one credit request (body {"state":"approved"} or {"state":"rejected"}) with ifMatch its own @odata.etag, and POST creditRequests/batchRecordDecisions decides up to 100 (body {"requests":[{"requestId","state","etag"}]}); it is not atomic, so report each item's status, and to retry read the requests again and send only the decisions still wanted. Approving a credit request lets that user consume more credits, so say so before proposing it. A policy's limits are periodLimit (all its users together each month) and perUserLimit (each user each month), each {"@odata.type":"#microsoft.graph.limitedCostManagementQuantity","value":<credits>,"unit":"copilotCredit"}, or {"@odata.type":"#microsoft.graph.unlimitedCostManagementQuantity","unit":"copilotCredit"} for no limit; a PATCH body carries only the fields it changes, never id or the created and lastModified fields. Take other body shapes from the API reference (https://learn.microsoft.com/microsoft-365/copilot/extensibility/api/admin-settings/cost-management/overview) rather than guessing.
        Deletions are never available: put destructive Azure steps in a GenerateScript script for the user to review, and the user deletes a Copilot spending policy or alert setting, or removes a group or recipient, in the Microsoft 365 admin center.
        """;

    public IEnumerable<AIFunction> Create() =>
    [
        AIFunctionFactory.Create(QueryAzure, nameof(QueryAzure), ToolDescription),
        new ApprovalRequiredAIFunction(AIFunctionFactory.Create(ApplyAzureChange, nameof(ApplyAzureChange), ChangeDescription)),
    ];

    private async Task<string> QueryAzure(
        [Description("An ARM path starting with / (api-version may be left out of reads), or a full https URL for Microsoft Graph, Log Analytics, Application Insights, Blob Storage, Retail Prices or a public page. Several urls of the same kind, one per line (at most 50), are one call: all GET, or all POST with one body sent to each (one Cost Management query per subscription); query runs on each response, or combine once over all of them. Omit url to evaluate query alone as a calculation.")] string url = "",
        [Description("GET (default) or POST. PUT and PATCH go through ApplyAzureChange; DELETE is blocked.")] string method = "GET",
        [Description("Request body for POST as a native JSON object, not an escaped string; with several url lines it is sent to each. Omit for GET.")] JsonElement? body = null,
        [Description("Optional C# LINQ expression over the response root it that returns only what you need, for example value.Where(x => x.location == \"eastus\").Select(x => new { x.name, x.id }); with several url lines it runs on each response. Omit to receive a small response whole or a large one's schema.")] string query = "",
        [Description("Instead of query: a C# LINQ expression run once over all responses of the url lines together, where responses is the list of their response roots in url order (null for a failed request). Use it to total, merge or compare the responses in this call instead of a later calculation, for example responses.SelectMany(r => r.properties.rows).GroupBy(x => x.ServiceName).Select(g => new { service = g.Key, cost = Math.Round(g.Sum(x => x.PreTaxCost ?? 0), 2) }).OrderByDescending(x => x.cost).Take(10).")] string combine = "",
        [Description("A returned cost batchRef. Give only this and combine to reproject all original scopes, including corrected reads. Never change filters, dates or scope by copying a subset.")] string batchRef = "",
        CancellationToken cancellationToken = default)
    {
        var urls = Urls(url);
        if (!string.IsNullOrEmpty(batchRef))
        {
            if (urls.Length != 0 || body is not null || !string.IsNullOrWhiteSpace(query) ||
                !string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(combine))
                return "HTTP 400 BadRequest\nUse batchRef with combine alone. No request was sent.";
            return await CostBatch.ReprojectAsync(tokens, batchRef, combine.Trim(), cancellationToken);
        }
        if (urls.Length == 0 && !string.IsNullOrWhiteSpace(combine)) return "HTTP 400 BadRequest\ncombine runs over the responses of the url lines; give url, or use query alone for a calculation. No request was sent.";
        if (urls.Length == 0 && !string.IsNullOrWhiteSpace(query)) return Calculate(query, cancellationToken);
        if (urls.Length == 0) return "HTTP 400 BadRequest\nProvide url, or query alone for a calculation. No request was sent.";
        if (IsWrite(method))
            return "HTTP 405 MethodNotAllowed\nQueryAzure does not send PUT or PATCH. Propose the change with ApplyAzureChange so the user can approve it. No request was sent.";
        if ((JsonQuery.CancelledNegation(query) ?? JsonQuery.CancelledNegation(combine)) is { } cancelled)
            return $"HTTP 400 BadRequest\n{cancelled} No request was sent.";
        var verb = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();
        var text = ModelJson.Text(body);
        async Task<string> Read(string target, CancellationToken token)
        {
            using var activity = HttpHelper.Telemetry.StartActivity("QueryAzure");
            var response = await SendAsync(target, verb, text, activity, token);
            if (urls.Length == 1 && verb == "POST" && IsCostUrl(target))
                CostBatch.RecordCorrection(tokens, target, body, response);
            return response;
        }
        if (urls.Length > 1 || !string.IsNullOrWhiteSpace(combine))
        {
            if (verb == "GET" && urls.Length <= MaxUrls && string.IsNullOrEmpty(text) && string.IsNullOrEmpty(tokens.CopilotCostToken)
                && (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(combine))
                && urls.All(line => ResolveTarget(line) is { } target && Classify(target) == Service.Graph && IsCopilotCostPath(target.AbsolutePath)))
            {
                using var missing = HttpHelper.Telemetry.StartActivity("QueryAzure");
                missing?.SetTag("query.service", "copilotcost");
                return HttpHelper.TokenMissing("CopilotCostToken", missing, "graph");
            }
            if (verb == "POST" && urls.Length > 1 && urls.All(IsCostUrl))
                return await CostBatch.ReadAsync(tokens, urls, body, query, combine, Read, cancellationToken);
            return await FanOutAsync(urls, method, body, query, Read, cancellationToken, combine);
        }
        return Crop(await Read(urls[0], cancellationToken), query, null, cancellationToken);
    }

    private static bool IsCostUrl(string url) => ResolveTarget(url) is { } uri &&
        Classify(uri) == Service.Arm && IsCostQueryPath(uri.AbsolutePath);

    private async Task<string> ApplyAzureChange(
        [Description("PUT or PATCH for Azure Resource Manager; POST or PATCH for Copilot cost management.")] string method,
        [Description("The ARM path starting with /, including the api-version your read of the resource used, or a https://graph.microsoft.com/beta/copilot/costManagement/... URL.")] string url,
        [Description("The request body as a native JSON object.")] JsonElement? body = null,
        [Description("Copilot cost management only: the spending policy's current ETag (its @odata.etag, the ETag line of a QueryAzure GET of the policy, or parentEtag on its service settings; also for its service settings, alert settings, groups and recipients) or the credit request's @odata.etag, copied exactly as returned. Omit it for Azure Resource Manager, for creating a policy and for batchRecordDecisions.")] string ifMatch = "",
        CancellationToken cancellationToken = default)
    {
        if (HasDotSegment(url))
            return "HTTP 400 BadRequest\nurl must not contain . or .. path segments: an approved change is sent exactly as the user saw it. No request was sent.";
        if (ResolveTarget(url) is { } copilotTarget && Classify(copilotTarget) == Service.Graph && IsCopilotCostPath(copilotTarget.AbsolutePath))
            return await CopilotChangeAsync(copilotTarget, method, body, ifMatch, cancellationToken);
        if (!IsWrite(method)) return "HTTP 400 BadRequest\nmethod must be PUT or PATCH for Azure Resource Manager. No request was sent.";
        if (ResolveTarget(url) is not { } target || Classify(target) != Service.Arm)
            return "HTTP 400 BadRequest\nurl must be an Azure Resource Manager path starting with /, or a Copilot cost management URL. No request was sent.";
        if (!string.IsNullOrWhiteSpace(ifMatch))
            return "HTTP 400 BadRequest\nifMatch is only for Copilot cost management changes. No request was sent.";
        if (!HasApiVersion(target.PathAndQuery))
            return "HTTP 400 BadRequest\nA change needs an explicit api-version: use the one your read of this resource used (its _apiVersion.used when the host chose it). No request was sent.";
        using var activity = HttpHelper.Telemetry.StartActivity("ApplyAzureChange");
        return await SendAsync(url, method.Trim().ToUpperInvariant(), ModelJson.Text(body), activity, cancellationToken);
    }

    // The approval card shows the url as written, but Uri removes dot segments, so ".." could send an approved change to
    // another resource or operation than the one the user read (encoded dots and slashes count too).
    internal static bool HasDotSegment(string? url) =>
        (url ?? "").Split('?', 2)[0]
            .Replace("%2e", ".", StringComparison.OrdinalIgnoreCase).Replace("%2f", "/", StringComparison.OrdinalIgnoreCase)
            .Split('/').Any(segment => segment is "." or "..");

    // The documented Copilot cost management writes, whether each changes a resource that carries an ETag, and whether that
    // ETag is strong. Creating a policy has none yet, and batchRecordDecisions carries each request's etag in its body;
    // the reference shows a policy's ETag as weak (W/"6") but live reads return strong ones, so a policy accepts either,
    // while a credit request's is strong. Deleting a policy or alert setting and removing a group or recipient are never
    // available.
    private static readonly (string Method, Regex Path, bool NeedsETag, bool StrongETag)[] CopilotChanges =
    [
        ("POST", CopilotChangePath("spendingPolicies"), false, false),
        ("PATCH", CopilotChangePath("spendingPolicies/[^/]+"), true, false),
        ("POST", CopilotChangePath("spendingPolicies/[^/]+/serviceSettings"), true, false),
        ("PATCH", CopilotChangePath("spendingPolicies/[^/]+/serviceSettings/[^/]+"), true, false),
        ("PATCH", CopilotChangePath("spendingPolicies/[^/]+/emailThresholdSettings"), true, false),
        ("POST", CopilotChangePath(@"spendingPolicies/[^/]+/microsoft\.graph\.selectedGroupsSpendingPolicy/assignedGroups/\$ref"), true, false),
        ("POST", CopilotChangePath(@"spendingPolicies/[^/]+/emailThresholdSettings/recipients/\$ref"), true, false),
        ("PATCH", CopilotChangePath("creditRequests/(?!batchRecordDecisions$)[^/]+"), true, true),
        ("POST", CopilotChangePath("creditRequests/batchRecordDecisions"), false, false),
    ];

    private static Regex CopilotChangePath(string operation) =>
        new($@"^/(v1\.0|beta)/copilot/costManagement/{operation}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static readonly string[] CopilotChangesTiers = ["copilotchanges"];

    /// <summary>
    /// One approved Copilot cost management change: a documented POST or PATCH only, with a JSON body and, where the
    /// service requires it, the If-Match ETag the user saw on the approval card. It is sent once with the separate write
    /// token; a missing token returns that consent's button.
    /// </summary>
    private async Task<string> CopilotChangeAsync(Uri target, string? method, JsonElement? body, string? ifMatch, CancellationToken cancellationToken)
    {
        using var activity = HttpHelper.Telemetry.StartActivity("ApplyAzureChange");
        var verb = method?.Trim().ToUpperInvariant() ?? "";
        activity?.SetTag("graph.method", verb);
        activity?.SetTag("graph.path", target.AbsolutePath);
        if (verb == "DELETE")
            return "HTTP 403 Forbidden\nThis agent never deletes: the user deletes a Copilot spending policy or alert setting, or removes a group or recipient, in the Microsoft 365 admin center (Copilot > Cost management). No request was sent.";
        if (target.Query.Length > 0)
            return "HTTP 400 BadRequest\nA Copilot cost management change takes no query string. No request was sent.";
        var operation = CopilotChanges.FirstOrDefault(change => change.Method == verb && change.Path.IsMatch(target.AbsolutePath));
        if (operation.Path is null)
            return "HTTP 400 BadRequest\nNot a Copilot cost management change this agent sends. The changes are POST spendingPolicies, PATCH spendingPolicies/{id}, POST spendingPolicies/{id}/serviceSettings, PATCH spendingPolicies/{id}/serviceSettings/{serviceId}, PATCH spendingPolicies/{id}/emailThresholdSettings, POST spendingPolicies/{id}/microsoft.graph.selectedGroupsSpendingPolicy/assignedGroups/$ref, POST spendingPolicies/{id}/emailThresholdSettings/recipients/$ref, PATCH creditRequests/{id} and POST creditRequests/batchRecordDecisions, under https://graph.microsoft.com/beta/copilot/costManagement/. No request was sent.";
        var etag = ifMatch?.Trim() ?? "";
        if (!operation.NeedsETag && etag.Length > 0)
            return "HTTP 400 BadRequest\nCreating a spending policy and batchRecordDecisions take no ifMatch (batchRecordDecisions carries each request's etag in its body). No request was sent.";
        if (operation.NeedsETag && etag.Length == 0)
            return "HTTP 400 BadRequest\nThis change needs ifMatch: the spending policy's @odata.etag (also the ETag line of a QueryAzure GET of the policy, or parentEtag on its service settings) or the credit request's @odata.etag, copied exactly. No request was sent.";
        if (etag.Length > 256 || etag.Any(char.IsControl) || etag == "*")
            return "HTTP 400 BadRequest\nifMatch must be the ETag your read returned, copied exactly (never *). No request was sent.";
        if (operation.StrongETag && etag.StartsWith("W/", StringComparison.Ordinal))
            return "HTTP 400 BadRequest\nA credit request's ETag is strong: copy its @odata.etag exactly, without W/. No request was sent.";
        var text = ModelJson.Text(body);
        if (string.IsNullOrWhiteSpace(text) || !text.TrimStart().StartsWith('{'))
            return "HTTP 400 BadRequest\nA Copilot cost management change needs its request body as a JSON object. No request was sent.";
        var token = tokens.CopilotChangesToken;
        if (string.IsNullOrEmpty(token)) return HttpHelper.TokenMissing("CopilotChangesToken", activity, "graph");
        Dictionary<string, string>? headers = etag.Length > 0 ? new(StringComparer.OrdinalIgnoreCase) { ["If-Match"] = etag } : null;
        // Sent once: repeating a change after an ambiguous failure could apply it twice.
        var response = await HttpHelper.SendWithRetryAsync(target.AbsoluteUri, token, activity, "graph", new HttpMethod(verb), text,
            includeTimestamp: true, extraHeaders: headers, maxAttemptsOverride: 1, cancellationToken: cancellationToken);
        return WithGraphAccessNote(ResponseShaper.Normalize(response), token, CopilotChangesTiers);
    }

    // query without url is a calculator over figures the model copies from earlier results; nothing is fetched, so it is not source evidence.
    internal const string CalculationPrefix = "Calculation result (no request was sent):";

    internal static string Calculate(string query, CancellationToken cancellationToken)
    {
        try
        {
            var (json, note) = JsonQuery.Evaluate(new JsonObject(), query.Trim(), QueryCharacters, cancellationToken);
            return $"{CalculationPrefix}\n{json}{(note is null ? "" : "\n" + note)}";
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return $"Error: the calculation failed: {AnonymousType().Replace(exception.Message, "this object")}";
        }
    }

    private static bool IsWrite(string? method) => method?.Trim().ToUpperInvariant() is "PUT" or "PATCH";

    // Several GET urls (one per line, or a JSON array of strings) run as one tool call, at most 4 at a time.
    internal static string[] Urls(string? url)
    {
        var text = url?.Trim() ?? "";
        if (text.StartsWith('['))
        {
            try
            {
                var items = JsonSerializer.Deserialize<string[]>(text);
                if (items is not null && items.All(item => item is not null)) return [.. items.Select(item => item.Trim()).Where(item => item.Length > 0)];
            }
            catch (JsonException) { }
        }
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    internal static async Task<string> FanOutAsync(string[] urls, string? method, JsonElement? body, string? query,
        Func<string, CancellationToken, Task<string>> send, CancellationToken cancellationToken, string? combine = null)
    {
        var verb = string.IsNullOrWhiteSpace(method) ? "GET" : method.Trim().ToUpperInvariant();
        if (urls.Length > MaxUrls || verb is not ("GET" or "POST") || verb == "GET" && ModelJson.Text(body) is { Length: > 0 })
            return $"HTTP 400 BadRequest\nSeveral urls (one per line, at most {MaxUrls} per call) are all GET without body, or all POST with one body sent to each. No request was sent.";
        if (!string.IsNullOrWhiteSpace(query) && !string.IsNullOrWhiteSpace(combine))
            return "HTTP 400 BadRequest\nUse query (run on each response) or combine (run once over all responses), not both. No request was sent.";
        // One invalid shared period otherwise consumes a serialized request for every subscription.
        if (verb == "POST" && urls.Select(ResolveTarget).FirstOrDefault(uri => uri is not null && Classify(uri) == Service.Arm
            && IsCostQueryPath(uri.AbsolutePath)) is { } cost)
        {
            var (canonical, _) = WithoutCurrencyGrouping(cost.AbsolutePath, CanonicalJsonBody(ModelJson.Text(body)));
            if (ValidateCostQueryBody(cost.AbsolutePath, canonical) is { } error) return error;
        }
        if (!string.IsNullOrWhiteSpace(combine)) return await CombineAsync(urls, combine.Trim(), send, cancellationToken);
        var schemas = new ConcurrentDictionary<Type, int>();
        using var gate = new SemaphoreSlim(UrlConcurrency);
        var outputs = await Task.WhenAll(urls.Select(async (url, index) =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var text = Crop(await send(url, cancellationToken), query, (schemas, index + 1), cancellationToken);
                var evidence = EvidenceInspector.Inspect(text);
                return (Text: text, evidence.Success, evidence.Partial, evidence.Fresh);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return (Text: "Error: " + exception.Message, Success: false, Partial: false, Fresh: false);
            }
            finally { gate.Release(); }
        }));
        var failed = outputs.Count(output => !output.Success);
        var partial = outputs.Count(output => output.Success && output.Partial);
        var absent = outputs.Count(output => !output.Success && IsAbsent(output.Text));
        var absentNote = absent == 0 ? ""
            : $" {absent} of them {(absent == 1 ? "is a 404 that says" : "are 404s that say")} the requested item does not exist, which shows it is absent.";
        var result = new StringBuilder(failed == urls.Length ? $"Error: all {urls.Length} requests failed.{absentNote}\n"
            : failed > 0 ? $"PARTIAL RESULT: {failed} of {urls.Length} requests failed; a failed request is unknown, not empty.{absentNote}\n"
            : $"{urls.Length} requests succeeded; results follow in url order.\n");
        // Inline bodies in a batch aren't a JSON document and have no Coverage line for the inspector to re-read.
        if (partial > 0) result.Append($"PARTIAL RESULT: {partial} of {urls.Length} requests returned incomplete evidence.\n");
        if (outputs.Any(output => output.Success && !output.Fresh)) result.Append("Coverage: {\"freshness\":\"unknown\"}\n");
        for (var index = 0; index < urls.Length; index++)
        {
            var output = outputs[index].Text;
            if (result.Length + output.Length > FanOutCharacters)
                output = output.Split('\n')[0] + "\nOutput omitted to keep the combined result small; repeat this url alone or with a narrower query.";
            result.Append('[').Append(index + 1).Append("] ").Append(urls[index]).Append('\n').Append(output).Append("\n\n");
        }
        return result.ToString().TrimEnd();
    }

    /// <summary>
    /// Sends every url and runs <paramref name="combine"/> once over all responses: responses[i] is url i's response root,
    /// null when that request failed. Totals, merges and comparisons across the responses then need no later calculation
    /// round in which the model retypes their figures. Each url's status and coverage stay visible, a failed request is
    /// shown verbatim and reported as unknown, and a combine over only part of the responses is reported as partial.
    /// </summary>
    internal static async Task<string> CombineAsync(string[] urls, string combine, Func<string, CancellationToken, Task<string>> send, CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(UrlConcurrency);
        var raws = await Task.WhenAll(urls.Select(async url =>
        {
            await gate.WaitAsync(cancellationToken);
            try { return await send(url, cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException) { return "Error: " + exception.Message; }
            finally { gate.Release(); }
        }));
        var responses = new JsonArray();
        var lines = new StringBuilder();
        var failed = 0;
        var absent = 0;
        for (var index = 0; index < urls.Length; index++)
        {
            var raw = raws[index];
            var (head, text) = ResponseShaper.SplitPreamble(raw);
            lines.Append('[').Append(index + 1).Append("] ").Append(urls[index]).Append('\n');
            if (!EvidenceInspector.Inspect(raw).Success || head.StartsWith("HTTP 3", StringComparison.Ordinal))
            {
                failed++;
                if (IsAbsent(raw)) absent++;
                responses.Add(null);
                lines.Append(lines.Length + raw.Length > FanOutCharacters ? raw.Split('\n')[0] + "\nOutput omitted to keep the combined result small." : raw).Append("\n\n");
                continue;
            }
            var root = JsonQuery.Parse(text);
            var metadata = JsonQuery.Metadata(root);
            responses.Add(root);
            lines.Append(head.TrimEnd()).Append('\n');
            if (metadata is not null) lines.Append("Coverage: ").Append(metadata.ToJsonString()).Append('\n');
            lines.Append('\n');
        }
        var absentNote = absent == 0 ? ""
            : $" {absent} of them {(absent == 1 ? "is a 404 that says" : "are 404s that say")} the requested item does not exist, which shows it is absent.";
        if (failed == urls.Length) return $"Error: all {urls.Length} requests failed.{absentNote}\n{lines}".TrimEnd();
        var banner = failed > 0
            ? $"PARTIAL RESULT: {failed} of {urls.Length} requests failed; a failed request is unknown, not empty, and combine ran over the other {urls.Length - failed} only.{absentNote}\n"
            : $"{urls.Length} requests succeeded; combine ran once over all of them.\n";
        var all = new JsonObject { ["responses"] = responses };
        try
        {
            var (json, note) = JsonQuery.Evaluate(all, combine, QueryCharacters, cancellationToken);
            var prefix = $"{banner}{lines}";
            var rows = note is null ? ReportTools.RowsReference(json, prefix) : "";
            return $"{prefix}{rows}Combined result:\n{json}{(note is null ? "" : "\n" + note)}";
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var reason = AnonymousType().Replace(exception.Message, "this object");
            return $"Error: the combine query failed: {reason}\nThe responses were received but not returned. Correct combine against this schema and repeat the request.\n{lines}Schema:\n{JsonQuery.Schema(all)}";
        }
    }

    /// <summary>
    /// What the model receives from one response: failures verbatim; with query, only the query's result beside the
    /// response's coverage fields; without it, a small response whole or a large one's schema.
    /// </summary>
    internal static string Crop(string response, string? query, (ConcurrentDictionary<Type, int> Seen, int Index)? schemas, CancellationToken cancellationToken)
    {
        var (head, body) = ResponseShaper.SplitPreamble(response);
        var success = EvidenceInspector.Inspect(response).Success && !head.StartsWith("HTTP 3", StringComparison.Ordinal);
        if (!success || string.IsNullOrWhiteSpace(query) && response.Length <= InlineCharacters) return response;
        var root = JsonQuery.Parse(body);
        var metadata = JsonQuery.Metadata(root);
        var coverage = metadata is null ? "" : $"Coverage: {metadata.ToJsonString()}\n";
        if (string.IsNullOrWhiteSpace(query))
            return $"{head}The {body.Length.ToString("N0", CultureInfo.InvariantCulture)}-character body is too large to return. Repeat the request with query to receive only what you need.\n{coverage}Schema:\n{Schema(root, schemas)}";
        try
        {
            // The result is the model's own projection, so provenance travels on the Coverage line rather than inside it.
            var (json, note) = JsonQuery.Evaluate(root, query.Trim(), QueryCharacters, cancellationToken);
            var rows = note is null ? ReportTools.RowsReference(json, head + coverage) : "";
            return $"{head}{coverage}{rows}Query result:\n{json}{(note is null ? "" : "\n" + note)}";
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var reason = AnonymousType().Replace(exception.Message, "this object");
            return $"Error: the query failed: {reason}\nThe response ({head.Split('\n')[0]}) was received but not returned. Correct the query against this schema and repeat the request.\n{coverage}Schema:\n{Schema(root, schemas)}";
        }
    }

    private static string Schema(JsonNode root, (ConcurrentDictionary<Type, int> Seen, int Index)? schemas)
    {
        if (schemas is not { } shared) return JsonQuery.Schema(root);
        var first = shared.Seen.GetOrAdd(JsonQuery.Shape(root), shared.Index);
        return first == shared.Index ? JsonQuery.Schema(root) : $"the same schema as [{first}].";
    }

    [GeneratedRegex(@"'?<>f__AnonymousType\w*`\d+'?|'?DynamicClass\d+'?", RegexOptions.CultureInvariant)]
    private static partial Regex AnonymousType();

    private async Task<string> SendAsync(string? url, string? method, string? body, Activity? activity, CancellationToken cancellationToken)
    {
        const bool timestamp = true;
        const int maxPages = Pages;
        var uri = ResolveTarget(url);
        if (uri is null)
            return "HTTP 400 BadRequest\nurl must be an ARM path starting with / or an absolute https:// URL without credentials, fragment or custom port. No request was sent.";
        var service = Classify(uri);
        // The GitHub token goes only to a billing path written plainly. Uri resolves dot segments and decodes characters,
        // so a url that becomes a billing path only after that is refused rather than sent to another path than it shows.
        if (service == Service.GitHub && (HasDotSegment(url) || url!.Split('?', 2)[0].Contains('%')))
            return "HTTP 400 BadRequest\nA GitHub billing url is written plainly, without . or .. segments or percent-encoding in its path. No request was sent.";
        var prefix = service.ToString().ToLowerInvariant();
        activity?.SetTag("query.service", prefix);
        var (httpMethod, methodError) = HttpHelper.ResolveMethod(string.IsNullOrWhiteSpace(method) ? "GET" : method, activity, prefix);
        if (methodError is not null) return methodError;
        body = string.IsNullOrWhiteSpace(body) ? null : body;
        return service switch
        {
            Service.Arm => await ArmAsync(uri, httpMethod!, body, maxPages, timestamp, activity, cancellationToken),
            Service.Graph => await GraphAsync(uri, httpMethod!, body, maxPages, timestamp, activity, cancellationToken),
            Service.LogAnalytics => await LogAnalyticsAsync(uri, httpMethod!, body, timestamp, activity, cancellationToken),
            Service.Storage => await StorageAsync(uri, httpMethod!, timestamp, activity, cancellationToken),
            Service.RetailPrices => await RetailAsync(uri, httpMethod!, maxPages, timestamp, activity, cancellationToken),
            Service.GitHub => await GitHubAsync(uri, httpMethod!, timestamp, activity, cancellationToken),
            _ => await PublicAsync(uri, httpMethod!, timestamp, cancellationToken),
        };
    }

    internal static Uri? ResolveTarget(string? url)
    {
        var text = url?.Trim() ?? "";
        if (text.Length == 0 || text.Contains('\\') || text.Contains('#') || text.Any(char.IsControl)) return null;
        if (text[0] == '/')
        {
            if (text.StartsWith("//", StringComparison.Ordinal)) return null;
            text = "https://" + ArmHost + text;
        }
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.UserInfo.Length == 0 && uri.IsDefaultPort && uri.IdnHost.Length > 0 ? uri : null;
    }

    // Credentials are chosen from the exact host only; any other host is a public, credential-free GET. On api.github.com
    // only GitHub's billing reads (and the listing of where the connection reaches) carry the user's GitHub token; every
    // other path there, such as the public Azure REST API specifications, stays credential-free.
    internal static Service Classify(Uri uri) => uri.IdnHost.ToLowerInvariant() switch
    {
        ArmHost => Service.Arm,
        "graph.microsoft.com" => Service.Graph,
        "api.loganalytics.io" or "api.loganalytics.azure.com" or "api.applicationinsights.io" => Service.LogAnalytics,
        "prices.azure.com" => Service.RetailPrices,
        "api.github.com" when GitHubBillingPath().IsMatch(uri.AbsolutePath) => Service.GitHub,
        var host when StorageHost().IsMatch(host) => Service.Storage,
        _ => Service.PublicWeb,
    };

    [GeneratedRegex(@"^[a-z0-9]{3,24}\.blob\.core\.windows\.net$", RegexOptions.CultureInvariant)]
    private static partial Regex StorageHost();

    // GitHub's billing API (usage reports, budgets, cost centers) of one enterprise, organization or user, plus the
    // installations the connected user can reach. Names and segments are plain. Uri has already resolved dot segments and
    // decoded characters in the path this is matched against, so SendAsync refuses a url that was not written that way.
    [GeneratedRegex(@"^/(?:(?:enterprises|organizations|users)/[A-Za-z0-9][A-Za-z0-9_-]*/settings/billing(?:/[A-Za-z0-9_-]+)+|user/installations)/?\z", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubBillingPath();

    private async Task<string> ArmAsync(Uri uri, HttpMethod method, string? body, int maxPages, bool timestamp,
        Activity? activity, CancellationToken cancellationToken)
    {
        var path = uri.PathAndQuery;
        if (IsPriceSheet(uri) && !ValidPriceSheetSize(uri))
            return "HTTP 400 BadRequest\nConsumption price sheet $top must be a single integer from 1 to 1000. Omit it to use server paging. No request was sent.";
        activity?.SetTag("azure.method", method.Method);
        activity?.SetTag("azure.path", path);
        activity?.SetTag("azure.has_body", body is not null);
        var token = tokens.AzureToken;
        if (string.IsNullOrEmpty(token)) return HttpHelper.TokenMissing("AzureToken", activity, "azure");
        var removedCurrencyGrouping = false;

        // Scope-prefix preflight: bare /providers/Microsoft.CostManagement|Consumption|... paths without a
        // {scope} prefix return a precise 400 with the grammar instead of an ARM 404 round-trip.
        if (ValidateScopePrefix(path) is { } scopeError)
        {
            activity?.SetTag("azure.result", "missing_scope");
            activity?.SetStatus(ActivityStatusCode.Error, "Missing scope prefix");
            return scopeError;
        }
        if (method == HttpMethod.Post)
        {
            body = CanonicalJsonBody(body);
            path = CanonicalResourceGraphPath(path, body);
            if (ValidateReadOnlyPostPath(path, activity) is { } postError) return postError;
            (body, removedCurrencyGrouping) = WithoutCurrencyGrouping(path, body);
            if (ValidateQueryBody(path, body) is { } queryError) return queryError;
        }
        var sendBody = method == HttpMethod.Get ? null : body;
        // Every POST reaching here passed the read-only allowlist above, so a hung one is safe to send again.
        Task<string> Send(string requestPath) => HttpHelper.SendWithRetryAsync("https://" + ArmHost + requestPath, token, activity, "azure", method,
            sendBody, timestamp, readOnlyPost: method == HttpMethod.Post, cancellationToken: cancellationToken);
        var (response, sentPath, versionNote) = method == HttpMethod.Get || method == HttpMethod.Post
            ? await SendReadAsync(path, Send, activity)
            : (await Send(path), path, null);
        uri = new Uri("https://" + ArmHost + sentPath);
        var result = method == HttpMethod.Get
            ? await PaginateAsync(response, uri, maxPages, next => HttpHelper.SendWithRetryAsync(next.AbsoluteUri, token, activity, "azure",
                HttpMethod.Get, cancellationToken: cancellationToken))
            : response;
        if (removedCurrencyGrouping)
        {
            activity?.SetTag("azure.currency_grouping_removed", true);
            result = AnnotateRoot(result, "_request", new Dictionary<string, string>
            {
                ["removedGrouping"] = "Currency",
                ["reason"] = "Cost Management rejects Currency as a grouping dimension and every row already carries a Currency column, so the grouping was removed; read each row's Currency.",
            });
        }
        result = WithCostAccessNote(result);
        return versionNote is null ? result : AnnotateRoot(result, "_apiVersion", versionNote);
    }

    // ARM rejects an api-version it does not support by naming the supported ones, and a provider that checks none
    // treats the latest possible date as its newest, so a read without api-version is first sent with this placeholder.
    // The newest stable version ARM names is then kept per resource type for a day: each probe is a failed round trip
    // of about a second before the real read (135 of 138 failed ARM calls in five days of production telemetry), and a
    // version retired sooner is rejected with the supported list, which replaces it.
    internal const string PlaceholderApiVersion = "9999-12-31";
    internal static readonly TimeSpan ChosenApiVersionLifetime = TimeSpan.FromDays(1);
    internal static readonly ConcurrentDictionary<string, (string Version, DateTimeOffset Until)> ChosenApiVersions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Sends one ARM read and returns the response, the path that produced it and the _apiVersion note, if any. A read
    /// without api-version is sent with the version chosen for its resource type, or the placeholder. When the service
    /// rejects the version sent, the read is retried with the newest stable versions ARM names; when the provider names
    /// none, ARM is asked with the placeholder and its older stable versions are tried.
    /// </summary>
    internal static async Task<(string Response, string Path, Dictionary<string, string>? Note)> SendReadAsync(string path,
        Func<string, Task<string>> send, Activity? activity)
    {
        var key = ApiVersionKey(path);
        var chosen = !HasApiVersion(path);
        if (chosen)
            path = WithApiVersion(path, ChosenApiVersions.TryGetValue(key, out var known) && known.Until > DateTimeOffset.UtcNow
                ? known.Version : PlaceholderApiVersion);
        var sent = RequestedVersion(path);
        var response = await send(path);
        List<string> candidates = [.. SupportedApiVersions(path, response)];
        if (candidates.Count == 0 && sent != PlaceholderApiVersion && IsUnlistedApiVersionRejection(response))
        {
            var listing = WithApiVersion(path, PlaceholderApiVersion);
            candidates.AddRange(SupportedApiVersions(listing, await send(listing), int.MaxValue)
                .Where(version => version.Length == 10 && string.CompareOrdinal(version, sent) < 0).Take(2));
        }
        string? lastRejection = null;
        string? lastRejectedPath = null;
        var exhausted = true;
        foreach (var version in candidates)
        {
            var correctedPath = WithApiVersion(path, version);
            var corrected = await send(correctedPath);
            if (IsUnlistedApiVersionRejection(corrected))
            {
                (lastRejection, lastRejectedPath) = (corrected, correctedPath);
                continue;
            }
            ChosenApiVersions[key] = (version, DateTimeOffset.UtcNow + ChosenApiVersionLifetime);
            activity?.SetTag("azure.api_version_corrected", version);
            var success = corrected.StartsWith("HTTP 2", StringComparison.Ordinal);
            if (chosen || success) return (corrected, correctedPath, success ? ApiVersionNote(version, chosen ? null : sent) : null);
            exhausted = false;
            break;
        }
        // Every version tried was rejected: the provider's own last answer, not the placeholder's version listing,
        // says what failed, and the note keeps the model from reading the failed read as empty.
        if (exhausted && lastRejection is not null)
            return (lastRejection, lastRejectedPath!, RejectedApiVersionsNote(chosen ? candidates : [sent, .. candidates]));
        return (response, path, chosen && response.StartsWith("HTTP 2", StringComparison.Ordinal) ? ApiVersionNote(sent, null) : null);
    }

    /// <summary>The _apiVersion note of a read whose every api-version was rejected.</summary>
    internal static Dictionary<string, string> RejectedApiVersionsNote(IEnumerable<string> tried) => new()
    {
        ["tried"] = string.Join(", ", tried),
        ["reason"] = "The service rejected every api-version tried for this resource type, so this read failed: what it holds is unknown, not empty.",
    };

    // Supported api-versions belong to a resource type, so the key drops every name (subscription, group, resource, region).
    internal static string ApiVersionKey(string path) => ResourceTypeOf(path) is { } resource
        ? resource.Namespace + "/" + resource.Type
        : string.Join('/', path.Split('?')[0].Split('/', StringSplitOptions.RemoveEmptyEntries).Where((_, index) => index % 2 == 0));

    private async Task<string> GraphAsync(Uri uri, HttpMethod method, string? body, int maxPages, bool timestamp,
        Activity? activity, CancellationToken cancellationToken)
    {
        activity?.SetTag("graph.method", method.Method);
        activity?.SetTag("graph.path", uri.AbsolutePath);
        // Entra puts every Graph scope the user granted this app into every Graph token, so once the Copilot cost changes
        // consent exists the read tokens can write as well. QueryAzure therefore reads Graph with GET only, plus a few
        // read-only directory lookups (a $batch could wrap any method); changes go through ApplyAzureChange after approval.
        if (method != HttpMethod.Get && !(method == HttpMethod.Post && ReadOnlyGraphPost().IsMatch(uri.AbsolutePath)))
            return "HTTP 405 MethodNotAllowed\nQueryAzure reads Microsoft Graph with GET (POST only for the read-only getByIds, getMemberGroups, getMemberObjects, checkMemberGroups and checkMemberObjects lookups, never $batch). Propose a Copilot cost management change with ApplyAzureChange so the user can approve it. No request was sent.";
        // Copilot cost management has its own consent tier and token; every other Graph path uses the shared one.
        var copilotCost = IsCopilotCostPath(uri.AbsolutePath);
        var token = copilotCost ? tokens.CopilotCostToken : tokens.GraphToken;
        // Profiles, license details, subscribed SKUs and group names need only User.Read, User.ReadBasic.All,
        // LicenseAssignment.Read.All and Group.ReadBasic.All, which the Copilot cost consent includes, so a user who
        // granted only that consent can still build the admin center's Users & groups view (names, Microsoft Copilot
        // license, group names) for the ids its usage records list.
        if (string.IsNullOrEmpty(token) && !copilotCost && CopilotCostDirectoryPath().IsMatch(uri.AbsolutePath)) token = tokens.CopilotCostToken;
        if (string.IsNullOrEmpty(token))
            return HttpHelper.TokenMissing(copilotCost ? "CopilotCostToken" : "GraphToken", activity, "graph");
        if (!uri.AbsolutePath.StartsWith("/v1.0/", StringComparison.OrdinalIgnoreCase) && !uri.AbsolutePath.StartsWith("/beta/", StringComparison.OrdinalIgnoreCase))
            return "HTTP 400 BadRequest\nMicrosoft Graph paths start with /v1.0/ or /beta/. No request was sent.";
        var cacheKey = copilotCost && method == HttpMethod.Get ? CopilotReportCache.KeyFor(token, uri, maxPages, timestamp) : null;
        if (cacheKey is not null && CopilotReportCache.TryGet(cacheKey) is { } cached)
        {
            activity?.SetTag("graph.cache", "hit");
            return cached;
        }
        var response = await HttpHelper.SendWithRetryAsync(uri.AbsoluteUri, token, activity, "graph", method,
            method == HttpMethod.Get ? null : body, timestamp, GraphHeaders(), cancellationToken: cancellationToken);
        if (IsReportServiceAbsent(uri.AbsolutePath, response)) return ReportServiceAbsent(response, activity);
        if (method != HttpMethod.Get) return ResponseShaper.Normalize(response);
        response = await PaginateAsync(response, uri, maxPages, next => HttpHelper.SendWithRetryAsync(next.AbsoluteUri, token, activity, "graph",
            HttpMethod.Get, extraHeaders: GraphHeaders(), cancellationToken: cancellationToken));
        var result = WithGraphAccessNote(ResponseShaper.Normalize(response), token, copilotCost ? CopilotCostTiers : SharedGraphTiers);
        if (cacheKey is not null) CopilotReportCache.Store(cacheKey, result, DateTimeOffset.UtcNow);
        return result;
    }

    internal static bool IsCopilotCostPath(string path) => CopilotCostPath().IsMatch(path);

    [GeneratedRegex(@"^/(v1\.0|beta)/copilot/costManagement(/|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopilotCostPath();

    [GeneratedRegex(@"^/(v1\.0|beta)/(me(/licenseDetails)?|users(/[^/]+(/licenseDetails)?)?|subscribedSkus|groups(/[^/]+)?)/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopilotCostDirectoryPath();

    // The Graph POST actions that only read: resolve directory object ids, and list or check a principal's memberships.
    [GeneratedRegex(@"^/(v1\.0|beta)/(directoryObjects/getByIds|(me|(users|groups|servicePrincipals|devices|directoryObjects)/[^/]+)/(getMemberGroups|getMemberObjects|checkMemberGroups|checkMemberObjects))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReadOnlyGraphPost();

    // Directory advanced queries ($count, $search, assignedLicenses/$count, ne/not/endsWith filters) fail with 400
    // unless this header is present; simple Graph reads return the same result with or without it.
    internal static Dictionary<string, string> GraphHeaders() => new(StringComparer.OrdinalIgnoreCase) { ["ConsistencyLevel"] = "eventual" };

    // Graph answers report functions with 404 UnknownTenantId when Microsoft 365 usage reporting is not
    // provisioned for the tenant. That is a determinate source state, not a failed request.
    internal static bool IsReportServiceAbsent(string path, string result) =>
        result.StartsWith("HTTP 404", StringComparison.Ordinal)
        && result.Contains("UnknownTenantId", StringComparison.Ordinal)
        && path.Contains("/reports/", StringComparison.OrdinalIgnoreCase);

    internal static string ReportServiceAbsent(string result, Activity? activity)
    {
        activity?.SetTag("graph.result", "report_service_absent");
        var retrieved = result.Split('\n').FirstOrDefault(line => line.StartsWith(ResponseShaper.TimestampPrefix, StringComparison.Ordinal))?.Trim();
        return "HTTP 200 OK\n" + (retrieved is null ? "" : retrieved + "\n") +
            """{"reportServiceProvisioned":false,"sourceStatus":404,"sourceCode":"UnknownTenantId","meaning":"Microsoft 365 usage reporting has no data service for this tenant, so no per-user activity rows exist from this source. Activity for licensed users is unknown from reports; combine with subscribedSkus/assignedLicenses to state what is determinate (for example zero assigned seats means zero licensed users to be active or inactive)."}""";
    }

    private async Task<string> LogAnalyticsAsync(Uri uri, HttpMethod method, string? body, bool timestamp,
        Activity? activity, CancellationToken cancellationToken)
    {
        activity?.SetTag("la.host", uri.Host);
        activity?.SetTag("la.query_length", body?.Length ?? 0);
        var token = tokens.LogAnalyticsToken;
        if (string.IsNullOrEmpty(token)) return HttpHelper.TokenMissing("LogAnalyticsToken", activity, "la");
        if (method != HttpMethod.Get && method != HttpMethod.Post)
            return "HTTP 405 MethodNotAllowed\nLog Analytics and Application Insights queries use GET or POST. No request was sent.";
        if (!uri.AbsolutePath.StartsWith("/v1/", StringComparison.Ordinal))
            return "HTTP 400 BadRequest\nUse POST /v1/workspaces/{customerId}/query or /v1/apps/{appId}/query with body {\"query\":\"<KQL>\",\"timespan\":\"P1D\"}. No request was sent.";
        return await HttpHelper.SendWithRetryAsync(uri.AbsoluteUri, token, activity, "la", method,
            method == HttpMethod.Post ? CanonicalJsonBody(body) ?? "{}" : null, timestamp, readOnlyPost: true, cancellationToken: cancellationToken);
    }

    private async Task<string> StorageAsync(Uri uri, HttpMethod method, bool timestamp, Activity? activity, CancellationToken cancellationToken)
    {
        activity?.SetTag("storage.account", uri.Host.Split('.')[0]);
        activity?.SetTag("storage.path", uri.AbsolutePath);
        var token = tokens.StorageToken;
        if (string.IsNullOrEmpty(token)) return HttpHelper.TokenMissing("StorageToken", activity, "storage");
        if (method != HttpMethod.Get)
            return "HTTP 405 MethodNotAllowed\nBlob Storage is read-only here: GET lists or reads blobs. No request was sent.";
        var listing = Regex.IsMatch(uri.Query, @"[?&]comp=list", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ToolExecutionContext.Current?.CancellationToken ?? CancellationToken.None);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd("FinOps-Dashboard/1.0");
        request.Headers.TryAddWithoutValidation("x-ms-version", StorageVersion);
        if (!listing) request.Headers.TryAddWithoutValidation("x-ms-range", $"bytes=0-{MaxStorageBytes - 1}");
        using var response = await StorageHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation.Token);
        var (text, bytes, capped) = await ResponseShaper.ReadBoundedAsync(response.Content, listing ? 16_000_000 : MaxStorageBytes, cancellation.Token);
        var total = response.Content.Headers.ContentRange?.Length;
        var truncated = capped || total > bytes;
        var status = (int)response.StatusCode == 206 && !truncated ? "HTTP 200 OK" : $"HTTP {(int)response.StatusCode} {response.StatusCode}";
        activity?.SetTag("storage.status_code", (int)response.StatusCode);
        activity?.SetTag("storage.bytes", bytes);
        activity?.SetTag("storage.truncated", truncated);
        var result = status + "\n" + (timestamp ? ResponseShaper.TimestampLine() : "");
        if (!response.IsSuccessStatusCode) return result + (text.Length > 4000 ? text[..4000] : text);
        var shaped = ResponseShaper.Normalize(result + text, truncated);
        if (!shaped.EndsWith(text, StringComparison.Ordinal) || !truncated && IsJson(text)) return shaped;
        // Other bodies (truncated JSON, text, binary formats such as Parquet) are never inlined whole.
        const int maxText = 100_000;
        var shown = text.Length > maxText ? text[..maxText] : text;
        return result + shown + (truncated || shown.Length < text.Length
            ? $"\n\n[PARTIAL RESULT: showing {shown.Length} characters of a {(total is { } length ? length.ToString(CultureInfo.InvariantCulture) : "larger")}-byte blob. Aggregate from an export upload or a narrower blob before a complete-coverage claim.]"
            : "");
    }

    private static bool IsJson(string text)
    {
        var lead = text.AsSpan().TrimStart();
        if (lead.IsEmpty || lead[0] is not ('{' or '[')) return false;
        try
        {
            using var document = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException) { return false; }
    }

    internal static async Task<string> RetailAsync(Uri uri, HttpMethod method, int maxPages, bool timestamp,
        Activity? activity, CancellationToken cancellationToken,
        Func<string, Activity?, CancellationToken, Task<(int Status, string Reason, string Body)>>? fetchPage = null)
    {
        if (method != HttpMethod.Get)
            return "HTTP 405 MethodNotAllowed\nThe Retail Prices API is GET only. No request was sent.";
        if (!uri.AbsolutePath.TrimEnd('/').Equals("/api/retail/prices", StringComparison.OrdinalIgnoreCase))
            return "HTTP 400 BadRequest\nUse https://prices.azure.com/api/retail/prices?currencyCode=USD&$filter=<OData>. No request was sent.";
        var query = QueryHelpers.ParseQuery(uri.Query);
        var filter = query.FirstOrDefault(pair => pair.Key.Equals("$filter", StringComparison.OrdinalIgnoreCase)).Value.ToString();
        if (string.IsNullOrWhiteSpace(filter))
            return "HTTP 400 BadRequest\nAdd an OData $filter; the unfiltered catalogue has millions of rows. No request was sent.";
        var currency = query.FirstOrDefault(pair => pair.Key.Equals("currencyCode", StringComparison.OrdinalIgnoreCase)).Value.ToString().Trim('\'', '"', ' ').ToUpperInvariant();
        if (currency.Length == 0) currency = "USD";
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetter))
            return "HTTP 400 BadRequest\ncurrencyCode must be a three-letter ISO code. No request was sent.";

        var first = BuildRetailUrl(query, filter, currency);
        var key = CostQueryCoordinator.RequestKey("", "GET", first, JsonSerializer.Serialize(new { maxPages, timestamp }));
        var context = ToolExecutionContext.Current;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, context?.CancellationToken ?? default);
        var gate = context?.PriceReads.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        if (gate is not null) await gate.WaitAsync(cancellation.Token);
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            if (context?.FindRead(key) is { } cached && CostQueryCoordinator.WithCacheStatus(cached.Response,
                "cached", cached.RetrievedUtc, default, "Reused the same Retail Prices lookup this turn; the retrieval time is unchanged.") is { } reused)
                return reused;

            var (response, retrieved) = await ReadRetailPagesAsync(first, filter, currency, maxPages, timestamp, activity,
                cancellation.Token, fetchPage ?? FetchRetailPageAsync);
            if (retrieved is { } at) context?.RememberRead(key, response, at);
            return response;
        }
        finally { gate?.Release(); }
    }

    private static async Task<(string Response, DateTimeOffset? CacheableAt)> ReadRetailPagesAsync(
        string first, string filter, string currency, int maxPages, bool timestamp, Activity? activity,
        CancellationToken cancellationToken, Func<string, Activity?, CancellationToken, Task<(int Status, string Reason, string Body)>> fetchPage)
    {
        JsonArray items = [];
        string? next = first;
        var visited = new HashSet<string>(StringComparer.Ordinal) { first };
        var pages = 0;
        var unfollowed = false;
        for (; next is not null && pages < maxPages; pages++)
        {
            var (status, reason, body) = await fetchPage(next, activity, cancellationToken);
            if (status is < 200 or >= 300)
                return ($"HTTP {status} {reason}\n{(body.Length > 800 ? body[..800] : body)}", null);
            if (status != 200)
                return ($"Error: the Retail Prices API returned HTTP {status} instead of a complete page. Prices are unknown.", null);
            var root = JsonNode.Parse(body);
            if (root is not JsonObject page || page["Items"] is not JsonArray pageItems)
                return ("Error: the Retail Prices API returned no Items list. Prices are unknown.", null);
            foreach (var item in pageItems.ToArray())
            {
                pageItems.Remove(item);
                items.Add(item);
            }
            (next, unfollowed) = RetailNextPage(root);
            if (next is not null && !visited.Add(next)) (next, unfollowed) = (null, true);
        }
        activity?.SetTag("pricing.pages", pages);
        activity?.SetTag("pricing.rows", items.Count);
        var retrieved = DateTimeOffset.UtcNow;
        var result = new JsonObject
        {
            ["source"] = "Azure Retail Prices API",
            ["sourceUrl"] = "https://prices.azure.com/api/retail/prices",
            ["retrievedAtUtc"] = retrieved.ToString("O", CultureInfo.InvariantCulture),
            ["citation"] = "Azure Retail Prices API, " + retrieved.ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture),
            ["filter"] = filter,
            ["currencyCode"] = currency,
            ["pages"] = pages,
            ["complete"] = next is null && !unfollowed,
            ["count"] = items.Count,
        };
        if (unfollowed)
            result["pageFailure"] = "The next page link was invalid or repeated and was not followed; coverage is partial.";
        result["Items"] = items;
        var response = "HTTP 200 OK\n" + (timestamp ? ResponseShaper.TimestampLine() : "") + result.ToJsonString();
        return (response, next is null && !unfollowed ? retrieved : null);
    }

    /// <summary>
    /// The next page to read, or null when the response has none. The service writes its own origin with an
    /// explicit default port (https://prices.azure.com:443/...), so the link is compared as a URI, never as text;
    /// a present link that is not the pinned endpoint is reported as unfollowed so coverage is never overstated.
    /// </summary>
    internal static (string? Next, bool Unfollowed) RetailNextPage(JsonNode? root)
    {
        if (root?["NextPageLink"] is not { } next) return (null, false);
        if (next is not JsonValue value || !value.TryGetValue<string>(out var text)) return (null, true);
        if (string.IsNullOrWhiteSpace(text)) return (null, false);
        return Uri.TryCreate(text, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps && link.IsDefaultPort
            && link.UserInfo.Length == 0 && link.Fragment.Length == 0 && link.IdnHost.Equals("prices.azure.com", StringComparison.OrdinalIgnoreCase)
            && link.AbsolutePath.TrimEnd('/').Equals("/api/retail/prices", StringComparison.OrdinalIgnoreCase)
                ? (link.AbsoluteUri, false)
                : (null, true);
    }

    // Rebuilds the pinned origin with the model's own filter and options; the host owns paging ($top/$skip).
    internal static string BuildRetailUrl(IDictionary<string, Microsoft.Extensions.Primitives.StringValues> query, string filter, string currency)
    {
        var parameters = new List<KeyValuePair<string, string?>>
        {
            new("api-version", query.FirstOrDefault(pair => pair.Key.Equals("api-version", StringComparison.OrdinalIgnoreCase)).Value.ToString() is { Length: > 0 } version ? version : "2023-01-01-preview"),
            new("currencyCode", currency),
            new("$filter", filter),
        };
        foreach (var pair in query)
            if (pair.Key.ToLowerInvariant() is not ("api-version" or "currencycode" or "$filter" or "$top" or "$skip"))
                parameters.Add(new(pair.Key, pair.Value.ToString()));
        return QueryHelpers.AddQueryString(RetailBase, parameters);
    }

    private static async Task<(int Status, string Reason, string Body)> FetchRetailPageAsync(string url, Activity? activity, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("FinOps-Dashboard/1.0");
            using var response = await RetailHttp.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var status = (int)response.StatusCode;
            if (status is not (429 or >= 500) || attempt == RetailAttempts)
                return (status, response.ReasonPhrase ?? response.StatusCode.ToString(), body);

            var waitSeconds = Math.Max(1, response.Headers.RetryAfter?.Delta?.TotalSeconds
                ?? Math.Min(Math.Pow(2, attempt) + Random.Shared.NextDouble(), 30));
            ToolExecutionContext.MarkRetry();
            activity?.SetTag($"pricing.retry_{attempt}", $"{status}, waiting {waitSeconds:F0}s");
            if (Activity.Current?.GetBaggageItem("finops.turn.id") is { } turnKey
                && HttpHelper.RetryReporters.TryGetValue(turnKey, out var report))
            {
                try { await report(new(attempt, waitSeconds, url, "pricing", status)); }
                catch (Exception ex) { HttpHelper.Logger?.LogWarning(ex, "SSE cooling_down emit failed for pricing attempt={Attempt}", attempt); }
            }
            await Task.Delay(TimeSpan.FromSeconds(waitSeconds), cancellationToken);
        }
    }

    private static async Task<string> PublicAsync(Uri uri, HttpMethod method, bool timestamp, CancellationToken cancellationToken)
    {
        if (method != HttpMethod.Get)
            return "HTTP 405 MethodNotAllowed\nPublic web requests are GET only and never carry credentials. No request was sent.";
        if (PublicWebReader.IsBlockedHost(uri))
            return "HTTP 403 Forbidden\nPrivate, loopback and link-local hosts are not reachable. No request was sent.";
        var cancellation = ToolExecutionContext.Current?.CancellationToken ?? CancellationToken.None;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, cancellation);
        return await PublicWebReader.FetchPageAsync(PublicWebReader.Http, PublicWebReader.Canonicalize(uri), linked.Token, timestamp);
    }

    /// <summary>
    /// One read of GitHub's billing API with the user's own GitHub user access token: GET only, so the user's GitHub
    /// roles and the read-only permissions of the deployment's GitHub App are the boundary. Nothing is sent without a
    /// connection: the result then carries the host's Connect GitHub button, or says why there is none to offer.
    /// </summary>
    private async Task<string> GitHubAsync(Uri uri, HttpMethod method, bool timestamp, Activity? activity, CancellationToken cancellationToken)
    {
        activity?.SetTag("github.path", uri.AbsolutePath);
        if (method != HttpMethod.Get)
            return "HTTP 405 MethodNotAllowed\nGitHub's billing API is read-only here: GET only. No request was sent.";
        if (!gitHubConnection)
        {
            activity?.SetTag("github.result", "not_configured");
            return "HTTP 403 Forbidden\nThis deployment has no GitHub connection, so GitHub's billing API cannot be read here: its operator has not set up a GitHub App for it (GitHub:ClientId and GitHub:ClientSecret, see the README). GitHub charges that an Azure subscription pays for are in Azure Cost Management under service GitHub. No request was sent.";
        }
        if (InScheduledRun())
        {
            activity?.SetTag("github.result", "scheduled_run");
            return "HTTP 403 Forbidden\nA scheduled run cannot read GitHub's billing API: a GitHub connection lives only in the browser session that made it. GitHub charges that an Azure subscription pays for are in Azure Cost Management under service GitHub. No request was sent.";
        }
        var token = tokens.GitHubToken;
        if (string.IsNullOrEmpty(token) || tokens.GitHubTokenExpiry <= DateTimeOffset.UtcNow)
            return HttpHelper.TokenMissing("GitHubToken", activity, "github");
        return AfterGitHubRead(await HttpHelper.SendWithRetryAsync(uri.AbsoluteUri, token, activity, "github", HttpMethod.Get,
            includeTimestamp: timestamp, extraHeaders: GitHubHeaders(), cancellationToken: cancellationToken), token, tokens, activity);
    }

    /// <summary>
    /// GitHub answers 401 when the token was revoked or has expired there, so the connection is over: the token leaves
    /// the user's token bag, which remembers it so that the session still holding it reads as not connected, and the
    /// result offers the Connect GitHub button. Any other refusal gets the note on what to check.
    /// </summary>
    internal static string AfterGitHubRead(string response, string token, UserTokens tokens, Activity? activity)
    {
        if (!response.StartsWith("HTTP 401", StringComparison.Ordinal)) return WithGitHubAccessNote(response);
        tokens.GitHubTokenRefused = token;
        // The bag may already hold the token of a newer sign-in, which this answer says nothing about.
        if (tokens.GitHubToken == token)
        {
            tokens.GitHubToken = null;
            tokens.GitHubTokenExpiry = null;
        }
        return HttpHelper.TokenMissing("GitHubToken", activity, "github", refused: true);
    }

    private static bool InScheduledRun() =>
        ToolExecutionContext.Current?.SessionId is { } sessionId
        && TurnExecution.Active.TryGetValue(sessionId, out var turn) && turn.IsScheduled;

    internal static Dictionary<string, string> GitHubHeaders() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Accept"] = GitHubConnection.MediaType,
        ["X-GitHub-Api-Version"] = GitHubConnection.ApiVersion,
    };

    // GitHub answers a billing read it refuses with 403 or 404 and no reason (a missing app installation, permission or
    // role and a wrong name all look alike), so the note says what to check. The permissions and roles are those of
    // https://docs.github.com/rest/billing/usage. A 401 is no refusal of the read but the end of the connection (AfterGitHubRead).
    internal static readonly IReadOnlyDictionary<string, string> GitHubAccessNote = new Dictionary<string, string>
    {
        ["meaning"] = "GitHub refused this read, so what it holds is unknown, not zero. GitHub answers 403 or 404 without a reason when the connected account may not read this billing data or the name is wrong.",
        ["check"] = "The name is the enterprise slug, organization or user name as GitHub writes it (GET https://api.github.com/user/installations lists the organizations and enterprises this connection reaches). This deployment's GitHub App is installed there with its billing permission: Administration (read) for an organization, Enterprise billing (read) for an enterprise, Plan (read) for the user's own account. The connected GitHub user is an owner or billing manager of that enterprise or an owner of that organization. An organization that enforces SAML single sign-on also needs an active SAML session: the user signs in to it on github.com, then disconnects and connects GitHub again.",
        ["howToGet"] = "An owner of the organization or enterprise installs the GitHub App and assigns the role; connecting GitHub again grants neither.",
        ["source"] = "https://docs.github.com/rest/billing/usage",
    };

    internal static string WithGitHubAccessNote(string response) =>
        (response.StartsWith("HTTP 403", StringComparison.Ordinal) || response.StartsWith("HTTP 404", StringComparison.Ordinal))
        && !response.Contains("rate limit", StringComparison.OrdinalIgnoreCase)
            ? AnnotateRoot(response, "_access", GitHubAccessNote) : response;

    private static bool IsPriceSheet(Uri uri) => Classify(uri) == Service.Arm &&
        uri.AbsolutePath.TrimEnd('/').EndsWith("/providers/Microsoft.Consumption/pricesheets/default", StringComparison.OrdinalIgnoreCase);

    private static bool ValidPriceSheetSize(Uri uri) =>
        !QueryHelpers.ParseQuery(uri.Query).TryGetValue("$top", out var top)
        || top.Count == 1 && int.TryParse(top[0], NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size is >= 1 and <= 1000;

    /// <summary>
    /// Follows same-origin nextLink/@odata.nextLink pages. An expanded session list starts in the detail object;
    /// its continuation is the ordinary child collection. Consumption price sheets nest both rows and link in properties.
    /// A failed later page keeps earlier rows and reports partial coverage instead of failing the call.
    /// </summary>
    internal static async Task<string> PaginateAsync(string response, Uri origin, int maxPages, Func<Uri, Task<string>> fetch)
    {
        var (preamble, body) = ResponseShaper.SplitPreamble(response);
        if (!preamble.StartsWith("HTTP 2", StringComparison.Ordinal) || !body.StartsWith('{')) return response;
        JsonObject? root;
        try { root = JsonNode.Parse(body) as JsonObject; }
        catch (JsonException) { return response; }
        if (root is null) return response;
        var copilot = Classify(origin) == Service.Graph && IsCopilotCostPath(origin.AbsolutePath);
        var detail = copilot && origin.AbsolutePath.Contains("/usageReports/userUsageDetails/", StringComparison.OrdinalIgnoreCase);
        var expanded = detail && (root["sessions"] is JsonArray || root["sessions@odata.nextLink"] is not null);
        var sessions = expanded || (detail && origin.AbsolutePath.TrimEnd('/').EndsWith("/sessions", StringComparison.OrdinalIgnoreCase));
        var priceSheet = IsPriceSheet(origin);
        var collection = priceSheet ? root["properties"] as JsonObject : root;
        if (collection is null) return response;
        var linkName = expanded ? "sessions@odata.nextLink" : new[] { "nextLink", "@odata.nextLink" }
            .FirstOrDefault(name => copilot || priceSheet ? collection[name] is not null : NextLink(collection, name, origin) is not null);
        if (linkName is null) return response;
        var rows = priceSheet ? "pricesheets" : "value";
        if (collection[expanded ? "sessions" : rows] is not JsonArray items)
        {
            if (!copilot && !priceSheet) return response;
            root["complete"] = false;
            root["pageFailure"] = "The collection with a continuation was missing. Coverage is partial.";
            return preamble + root.ToJsonString();
        }
        var expectedPath = origin.AbsolutePath.TrimEnd('/') + (expanded ? "/sessions" : "");
        var pageLink = expanded ? "@odata.nextLink" : linkName;
        var current = collection;
        var currentLink = linkName;
        var visited = new HashSet<string>(StringComparer.Ordinal) { origin.AbsoluteUri };
        var tokensSeen = priceSheet ? new HashSet<string>(StringComparer.Ordinal) : null;
        if (priceSheet && QueryHelpers.ParseQuery(origin.Query).TryGetValue("$skiptoken", out var firstToken))
            tokensSeen!.Add(firstToken.ToString());
        var ids = sessions ? new HashSet<string>(StringComparer.Ordinal) : null;
        var pages = 1;
        string? failure = null;
        if (ids is not null)
        {
            foreach (var item in items.OfType<JsonObject>().ToArray())
                if (RepeatedSession(item)) items.Remove(item);
        }
        Uri? next = null;
        while (current[currentLink] is not null)
        {
            next = NextLink(current, currentLink, origin);
            if (next is null || !visited.Add(next.AbsoluteUri)
                || priceSheet && !ValidPriceSheetPage(origin, next, tokensSeen!)
                || copilot && (!string.Equals(next.AbsolutePath.TrimEnd('/'), expectedPath, StringComparison.OrdinalIgnoreCase)
                    || !SameReportWindow(origin, next)))
            {
                failure = "Invalid or repeated continuation. Earlier pages are included; coverage is partial.";
                next = null;
                break;
            }
            if (pages >= maxPages) break;
            string page;
            try { page = await fetch(next); }
            catch (Exception ex) when (ex is TimeoutException or HttpRequestException)
            {
                failure = "A later page did not respond. Earlier pages are included; coverage is partial.";
                break;
            }
            var (pagePreamble, pageBody) = ResponseShaper.SplitPreamble(page);
            JsonObject? pageRoot = null;
            if (pagePreamble.StartsWith("HTTP 2", StringComparison.Ordinal))
                try { pageRoot = JsonNode.Parse(pageBody) as JsonObject; }
                catch (JsonException) { }
            var pageCollection = priceSheet ? pageRoot?["properties"] as JsonObject : pageRoot;
            if (pageCollection?[rows] is not JsonArray pageItems)
            {
                failure = (pagePreamble.StartsWith("HTTP ", StringComparison.Ordinal) ? pagePreamble.Split('\n')[0] : "Invalid response")
                    + " on a later page; earlier pages are included and coverage is partial.";
                break;
            }
            foreach (var item in pageItems.ToArray())
            {
                if (item is JsonObject row && RepeatedSession(row)) continue;
                pageItems.Remove(item);
                items.Add(item);
            }
            pages++;
            current = pageCollection;
            currentLink = pageLink;
            next = null;
        }
        if (expanded && root["sessionCount"] is JsonValue count && count.TryGetValue<int>(out var expected) && expected != items.Count)
            failure ??= "The returned session count differs from the list. Coverage is partial.";
        if (pages == 1 && next is null && failure is null) return response;
        collection[linkName] = next?.AbsoluteUri;
        root["pagesRead"] = pages;
        root["complete"] = next is null && failure is null;
        if (failure is not null) root["pageFailure"] = failure;
        return preamble + root.ToJsonString();

        bool RepeatedSession(JsonObject row)
        {
            if (ids is null || row["id"] is not JsonValue id || !id.TryGetValue<string>(out var key)
                || string.IsNullOrEmpty(key) || ids.Add(key)) return false;
            failure = "Session rows repeated while paging. Repeated IDs are counted once; coverage is partial.";
            return true;
        }
    }

    private static bool ValidPriceSheetPage(Uri origin, Uri next, HashSet<string> seen)
    {
        if (!string.Equals(origin.AbsolutePath.TrimEnd('/'), next.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            || !ValidPriceSheetSize(next)) return false;
        var query = QueryHelpers.ParseQuery(next.Query);
        var original = QueryHelpers.ParseQuery(origin.Query);
        foreach (var key in new[] { "$filter", "$expand" })
            if (original.GetValueOrDefault(key) != query.GetValueOrDefault(key)) return false;
        return query.TryGetValue("$skiptoken", out var token) && token.Count == 1
            && !string.IsNullOrWhiteSpace(token[0]) && seen.Add(token[0]!);
    }

    private static bool SameReportWindow(Uri origin, Uri next)
    {
        var selectors = QueryHelpers.ParseQuery(origin.Query);
        var continuation = QueryHelpers.ParseQuery(next.Query);
        foreach (var key in new[] { "startDateTime", "endDateTime", "startDate", "endDate", "month" })
            if (selectors.TryGetValue(key, out var original) && continuation.TryGetValue(key, out var value) && original != value)
                return false;
        return true;
    }

    private static Uri? NextLink(JsonObject root, string name, Uri origin) =>
        root[name] is JsonValue value && value.TryGetValue<string>(out var text)
        && Uri.TryCreate(text, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps && link.IsDefaultPort && link.Fragment.Length == 0
        && link.UserInfo.Length == 0 && string.Equals(link.IdnHost, origin.IdnHost, StringComparison.OrdinalIgnoreCase) ? link : null;

    /// <summary>
    /// Returns null if the path is acceptable, otherwise a ready-to-return HTTP 400 message explaining
    /// the missing {scope} prefix. Scope-required providers (Cost Management, Consumption budgets,
    /// PolicyInsights states, etc.) MUST be prefixed with one of the five canonical scope shapes.
    /// Bare /providers/Microsoft.CostManagement/query was 5/27 of all 4xx failures in the last 5 days.
    /// </summary>
    internal static string? ValidateScopePrefix(string path)
    {
        // Strip query string for the check
        var qIdx = path.IndexOf('?');
        var clean = qIdx >= 0 ? path[..qIdx] : path;

        if (clean.Contains("/providers/Microsoft.Consumption/reservationSummaries", StringComparison.OrdinalIgnoreCase)
            && !Regex.IsMatch(clean,
                @"^/providers/(?:Microsoft\.Billing/billingAccounts/[^/]+(?:/billingProfiles/[^/]+)?|Microsoft\.Capacity/reservationOrders/[^/]+(?:/reservations/[^/]+)?)/providers/Microsoft\.Consumption/reservationSummaries/?$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "HTTP 400 BadRequest\nReservation summaries require a discovered billing account/profile or reservation-order/reservation scope. " +
                "Use /providers/Microsoft.Capacity/reservationOrders/{orderId}/providers/Microsoft.Consumption/reservationSummaries?grain=monthly after listing accessible reservation orders. " +
                "A bare tenant-root or subscription path is not supported. No request was sent.";

        // Only enforce on the providers that actually require {scope}. Cost Management is the big one.
        // Consumption/budgets and PolicyInsights/policyStates also require it. ResourceGraph, Capacity,
        // BillingBenefits, Billing, Advisor, etc. live at root and are unaffected.
        string[] scopeRequired =
        [
            "/providers/Microsoft.CostManagement/",
            "/providers/Microsoft.Consumption/budgets",
            "/providers/Microsoft.PolicyInsights/policyStates",
        ];

        foreach (var marker in scopeRequired)
        {
            if (!clean.Contains(marker, StringComparison.OrdinalIgnoreCase)) continue;
            // Acceptable: the marker is preceded by a valid scope segment.
            if (clean.StartsWith("/subscriptions/", StringComparison.OrdinalIgnoreCase)
                || clean.StartsWith("/providers/Microsoft.Management/managementGroups/", StringComparison.OrdinalIgnoreCase)
                || clean.StartsWith("/providers/Microsoft.Billing/billingAccounts/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return "HTTP 400 BadRequest\n" +
                   $"Path is missing the required {{scope}} prefix before '{marker.TrimEnd('/')}'.\n" +
                   "Prepend exactly ONE of:\n" +
                   "  /subscriptions/{subId}\n" +
                   "  /subscriptions/{subId}/resourceGroups/{rgName}\n" +
                   "  /providers/Microsoft.Management/managementGroups/{mgId}\n" +
                   "  /providers/Microsoft.Billing/billingAccounts/{billingAccountId}\n" +
                   "  /providers/Microsoft.Billing/billingAccounts/{billingAccountId}/billingProfiles/{profileId}\n" +
                   "Example: POST /subscriptions/abc-123/providers/Microsoft.CostManagement/query";
        }
        return null;
    }

    internal static string? ValidateReadOnlyPostPath(string path, Activity? activity)
    {
        if (path.Contains('\\')
            || path.Contains('#')
            || Regex.IsMatch(path, "%2f|%5c|%23", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return BlockMutatingPost(activity);

        var qIdx = path.IndexOf('?');
        var clean = (qIdx >= 0 ? path[..qIdx] : path).TrimEnd('/');
        const string subscriptionScope = @"/subscriptions/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}(?:/resourceGroups/[^/]+)?";
        const string managementGroupScope = @"/providers/Microsoft\.Management/managementGroups/[^/]+";
        const string billingScope = @"/providers/Microsoft\.Billing/billingAccounts/[^/]+(?:/billingProfiles/[^/]+)?(?:/invoiceSections/[^/]+)?";
        var scopedCostManagement = $@"^(?:{subscriptionScope}|{managementGroupScope}|{billingScope})/providers/Microsoft\.CostManagement/(?:query|forecast|generateCostDetailsReport|generateReservationDetailsReport|pricesheets/default/download)$";
        string[] allowedPatterns =
        [
            scopedCostManagement,
            @"^/providers/Microsoft\.ResourceGraph/resources$",
            @"^/providers/Microsoft\.Capacity/(?:calculatePrice|calculateExchange)$",
            @"^/providers/Microsoft\.BillingBenefits/(?:calculatePrice|validatePurchase)$",
            @"^/providers/Microsoft\.Carbon/carbonEmissionReports$",
            @"^/providers/Microsoft\.Management/getEntities$",
            // Read-only policy compliance queries; triggerEvaluation stays blocked.
            $@"^(?:{subscriptionScope}|{managementGroupScope})/providers/Microsoft\.PolicyInsights/(?:policyStates/latest/summarize|policyStates/(?:latest|default)/queryResults|policyEvents/default/queryResults)$",
            // Read-only placement-likelihood diagnostic; creates no resources.
            @"^/subscriptions/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/providers/Microsoft\.Compute/locations/[a-z0-9]+/placementScores/spot/generate$",
            // Diagnostic probe from an existing VM; the body is restricted by ValidateConnectivityBody.
            $@"^{ConnectivityCheckPath}$",
        ];
        if (allowedPatterns.Any(pattern => Regex.IsMatch(
                clean,
                pattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
            return null;

        return BlockMutatingPost(activity);
    }

    private static readonly JsonDocumentOptions LenientJson = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    // Model-authored bodies sometimes carry trailing commas or comments; ARM needs strict JSON.
    internal static string? CanonicalJsonBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return body;
        try
        {
            using var strict = JsonDocument.Parse(body);
            return body;
        }
        catch (JsonException) { }
        try
        {
            using var lenient = JsonDocument.Parse(body, LenientJson);
            return JsonSerializer.Serialize(lenient.RootElement);
        }
        catch (JsonException) { return body; }
    }

    [GeneratedRegex(@"[?&]api-version=([^&#]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ApiVersionParameter();

    [GeneratedRegex(@"^/subscriptions/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})(/providers/Microsoft\.ResourceGraph/resources(?:\?.*)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubscriptionScopedResourceGraph();

    /// <summary>
    /// Resource Graph takes its scope from the body, so a subscription path prefix that names a subscription
    /// already listed in the body's subscriptions array is dropped. Any other prefix is left for the allowlist to reject.
    /// </summary>
    internal static string CanonicalResourceGraphPath(string path, string? body)
    {
        var match = SubscriptionScopedResourceGraph().Match(path);
        if (!match.Success || string.IsNullOrWhiteSpace(body)) return path;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("subscriptions", out var subscriptions)
                && subscriptions.ValueKind == JsonValueKind.Array
                && subscriptions.EnumerateArray().Any(subscription => subscription.ValueKind == JsonValueKind.String
                    && string.Equals(subscription.GetString(), match.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
                return match.Groups[2].Value;
        }
        catch (JsonException) { }
        return path;
    }

    [GeneratedRegex(@"supported (?:api-)?versions are '([^']+)'", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SupportedVersionList();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}(-[a-z]+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ApiVersionValue();

    /// <summary>
    /// When ARM rejects the requested api-version and names the supported ones, returns the newest stable
    /// listed version (or newest preview when no stable exists) so a read can be retried once. Otherwise null.
    /// </summary>
    internal static string? SupportedApiVersion(string path, string response) => SupportedApiVersions(path, response).FirstOrDefault();

    /// <summary>
    /// The newest stable listed versions, newest first (previews when no stable exists), three unless count says
    /// otherwise. ARM's list can name versions the provider does not serve yet, so a provider UnsupportedApiVersion
    /// reply moves on to the next one.
    /// </summary>
    internal static IReadOnlyList<string> SupportedApiVersions(string path, string response, int count = 3)
    {
        if (!response.StartsWith("HTTP 400", StringComparison.Ordinal) && !response.StartsWith("HTTP 404", StringComparison.Ordinal)) return [];
        var requested = ApiVersionParameter().Match(path);
        if (!requested.Success) return [];
        string? code, message;
        try
        {
            using var document = JsonDocument.Parse(ResponseShaper.SplitPreamble(response).Body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object) return [];
            code = error.TryGetProperty("code", out var codeValue) && codeValue.ValueKind == JsonValueKind.String ? codeValue.GetString() : null;
            message = error.TryGetProperty("message", out var messageValue) && messageValue.ValueKind == JsonValueKind.String ? messageValue.GetString() : null;
        }
        catch (JsonException) { return []; }
        if (code is null || message is null
            || !(code is "InvalidResourceType" or "NoRegisteredProviderFound" || code.Contains("ApiVersion", StringComparison.OrdinalIgnoreCase)))
            return [];
        var list = SupportedVersionList().Match(message);
        if (!list.Success) return [];
        var versions = list.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(version => ApiVersionValue().IsMatch(version)).ToList();
        var stable = versions.Where(version => version.Length == 10).ToList();
        var ordered = (stable.Count > 0 ? stable : versions).OrderByDescending(version => version, StringComparer.Ordinal).ToList();
        var rejected = Uri.UnescapeDataString(requested.Groups[1].Value);
        // A rejected newest version means the problem is not the version, so nothing is retried.
        return ordered.Count == 0 || ordered[0].Equals(rejected, StringComparison.OrdinalIgnoreCase)
            ? []
            : ordered.Where(version => !version.Equals(rejected, StringComparison.OrdinalIgnoreCase)).Take(count).ToList();
    }

    internal static string WithApiVersion(string path, string version) =>
        ApiVersionParameter().IsMatch(path)
            ? ApiVersionParameter().Replace(path, match => match.Value[..(match.Value.IndexOf('=') + 1)] + Uri.EscapeDataString(version), 1)
            : path + (path.Contains('?') ? '&' : '?') + "api-version=" + Uri.EscapeDataString(version);

    internal static bool HasApiVersion(string path) => RequestedVersion(path).Trim().Length > 0;

    internal static string RequestedVersion(string path) => Uri.UnescapeDataString(ApiVersionParameter().Match(path).Groups[1].Value);

    /// <summary>
    /// True when a resource provider rejects the api-version without naming supported versions: ARM's
    /// UnsupportedApiVersion, or a provider's own bare {"Message": "Invalid api-version query string value."}, which a
    /// Cost Management list read (saved views or exports) answered on 19 November 2026 for the newest version ARM lists.
    /// </summary>
    internal static bool IsUnlistedApiVersionRejection(string response)
    {
        if (!response.StartsWith("HTTP 400", StringComparison.Ordinal)) return false;
        try
        {
            using var document = JsonDocument.Parse(ResponseShaper.SplitPreamble(response).Body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                return error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                    && string.Equals(code.GetString(), "UnsupportedApiVersion", StringComparison.OrdinalIgnoreCase)
                    && !(error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                        && SupportedVersionList().IsMatch(message.GetString()!));
            return (root.TryGetProperty("Message", out var bare) || root.TryGetProperty("message", out bare))
                && bare.ValueKind == JsonValueKind.String
                && bare.GetString()!.Contains("api-version", StringComparison.OrdinalIgnoreCase)
                && !SupportedVersionList().IsMatch(bare.GetString()!);
        }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// True for a 404 whose error code names the missing item (ResourceNotFound, ManagementPolicyNotFound and similar),
    /// which shows it is absent. A bare NotFound (also returned for a wrong path), a wrong resource type, an unregistered
    /// provider or a subscription that may only be inaccessible stays unknown.
    /// </summary>
    internal static bool IsAbsent(string response)
    {
        if (!response.StartsWith("HTTP 404", StringComparison.Ordinal)) return false;
        try
        {
            using var document = JsonDocument.Parse(ResponseShaper.SplitPreamble(response).Body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                && code.GetString() is { } value && value.EndsWith("NotFound", StringComparison.OrdinalIgnoreCase)
                && !value.Equals("NotFound", StringComparison.OrdinalIgnoreCase)
                && !value.Equals("SubscriptionNotFound", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException) { return false; }
    }

    private static string? ErrorCode(string response)
    {
        try
        {
            using var document = JsonDocument.Parse(ResponseShaper.SplitPreamble(response).Body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    // Cost Management answers a user without a cost-reading role at the scope with 401 RBACAccessDenied, which names
    // neither a role nor an action, so the answer had no way forward. The roles are those of
    // https://learn.microsoft.com/azure/cost-management-billing/costs/understand-work-scopes.
    internal static readonly IReadOnlyDictionary<string, string> CostAccessNote = new Dictionary<string, string>
    {
        ["meaning"] = "The signed-in user holds no role that reads cost data at this scope, so its cost is unknown, not zero.",
        ["grantedBy"] = "At a subscription, resource group or management group: Cost Management Reader, Reader, Contributor or Owner assigned on it. At a billing account or billing profile: a billing role that views costs, such as its Reader role.",
        ["howToGet"] = "An Owner of the scope, or an administrator of the billing account, assigns the role; signing in again or granting consent adds no role.",
        ["source"] = "https://learn.microsoft.com/azure/cost-management-billing/costs/understand-work-scopes",
    };

    internal static string WithCostAccessNote(string response) =>
        response.StartsWith("HTTP 401", StringComparison.Ordinal) && ErrorCode(response) == "RBACAccessDenied"
            ? AnnotateRoot(response, "_access", CostAccessNote) : response;

    // Graph answers both a delegated permission this app was not granted and a directory role the user lacks with
    // 403 Authorization_RequestDenied, so the note lists the Graph scopes the connection holds and the consent tiers
    // it has not granted. Only the scope names are read from the token, which is neither validated nor returned.
    // A token belongs to its own tiers: the shared Graph token to licenses and chargeback, the Copilot cost token to
    // copilotcost, so the note never lists another token's scopes as missing.
    internal static readonly string[] SharedGraphTiers = ["licenses", "chargeback"];
    internal static readonly string[] CopilotCostTiers = ["copilotcost"];

    internal static string WithGraphAccessNote(string response, string? token, IReadOnlyList<string>? tiers = null) =>
        response.StartsWith("HTTP 403", StringComparison.Ordinal) && ErrorCode(response) == "Authorization_RequestDenied"
            ? AnnotateRoot(response, "_access", GraphAccessNote(token, tiers)) : response;

    internal static IReadOnlyDictionary<string, string> GraphAccessNote(string? token, IReadOnlyList<string>? tiers = null)
    {
        tiers ??= SharedGraphTiers;
        var granted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!string.IsNullOrEmpty(token) && new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(token).TryGetClaim("scp", out var scopes))
                granted.UnionWith(scopes.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        catch (ArgumentException) { }
        string[] TierScopes(string tier) => [.. MicrosoftOAuthOptions.GetScopesForTier(tier)
            .Select(scope => scope[(scope.LastIndexOf('/') + 1)..]).Where(scope => scope != "User.Read")];
        var note = new Dictionary<string, string>
        {
            ["meaning"] = "Microsoft Graph refused this read: this connection lacks a delegated permission the API requires, or the signed-in user lacks a directory role it requires. The permissions section of the API's Microsoft Learn page names both. Its data is unknown, not zero.",
            ["consentButtons"] = string.Join("; ", tiers.Select(tier => $"{HttpHelper.ConsentLabel(tier)} grants {string.Join(" and ", TierScopes(tier))}"))
                + " (each under Add scopes in the sidebar). No button grants another Microsoft Graph permission or a directory role, which an Entra administrator assigns.",
        };
        // Microsoft Graph tokens are opaque to clients, so an unreadable one leaves only the button map above.
        if (granted.Count == 0) return note;
        note["grantedScopes"] = string.Join(" ", granted.Order(StringComparer.OrdinalIgnoreCase));
        var missing = tiers.Select(tier => (Tier: tier, Scopes: TierScopes(tier).Where(scope => !granted.Contains(scope)).ToArray()))
            .Where(item => item.Scopes.Length > 0)
            .Select(item => $"{string.Join(", ", item.Scopes)} ({HttpHelper.ConsentLabel(item.Tier)})").ToArray();
        note["notGranted"] = missing.Length > 0 ? string.Join("; ", missing)
            : "none of this app's Microsoft Graph permissions, so the user needs the directory role the API lists";
        return note;
    }

    /// The provider namespace and resource type addressed by an ARM path (for example Microsoft.CostManagement and
    /// scheduledActions); null when the path names no provider.
    /// </summary>
    internal static (string Namespace, string Type)? ResourceTypeOf(string path)
    {
        var queryIndex = path.IndexOf('?');
        var clean = queryIndex < 0 ? path : path[..queryIndex];
        var index = clean.LastIndexOf("/providers/", StringComparison.OrdinalIgnoreCase);
        if (index < 0) return null;
        var segments = clean[(index + "/providers/".Length)..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || segments.Any(segment => !ResourceSegment().IsMatch(segment))) return null;
        return (segments[0], string.Join('/', segments.Skip(1).Where((_, position) => position % 2 == 0)));
    }

    [GeneratedRegex(@"^[A-Za-z0-9._()~-]{1,260}$", RegexOptions.CultureInvariant)]
    private static partial Regex ResourceSegment();

    /// <summary>Adds a leading root _apiVersion note to a JSON object body; other bodies are unchanged.</summary>
    internal static string AnnotateApiVersion(string response, string requested, string used) =>
        AnnotateRoot(response, "_apiVersion", ApiVersionNote(used, requested));

    /// <summary>The _apiVersion note: the version that answered and either the rejected one it replaced or how the host chose it.</summary>
    internal static Dictionary<string, string> ApiVersionNote(string used, string? requested) => requested is not null
        ? new()
        {
            ["requested"] = requested,
            ["used"] = used,
            ["reason"] = "The service rejected the requested api-version for this resource type; a supported version (stable preferred) answered.",
        }
        : new()
        {
            ["used"] = used,
            ["source"] = used == PlaceholderApiVersion
                ? "The service names no supported api-version for this resource type and answered the host's newest-possible placeholder."
                : "The newest stable api-version ARM names for this resource type, chosen by the host.",
        };

    /// <summary>Adds a leading root note to a JSON object body; other bodies are unchanged.</summary>
    internal static string AnnotateRoot(string response, string name, IReadOnlyDictionary<string, string> note)
    {
        var (preamble, body) = ResponseShaper.SplitPreamble(response);
        var trimmed = body.TrimStart();
        if (!trimmed.StartsWith('{')) return response;
        var rest = trimmed[1..].TrimStart();
        return preamble + "{" + JsonSerializer.Serialize(name) + ":" + JsonSerializer.Serialize(note) + (rest.StartsWith('}') ? "" : ",") + rest;
    }

    // Cost Management rows always carry a Currency column and the service rejects a Currency dimension grouping,
    // so that grouping is redundant: it is removed (and reported through _request) rather than failing the query.
    // A TagKey grouping named Currency is a real tag and is kept.
    internal static (string? Body, bool Removed) WithoutCurrencyGrouping(string path, string? body)
    {
        if (body is null || !IsCostQueryPath(path)) return (body, false);
        try
        {
            if (JsonNode.Parse(body) is not JsonObject root || root["dataset"] is not JsonObject dataset
                || dataset["grouping"] is not JsonArray grouping) return (body, false);
            static bool Text(JsonNode? node, string expected) =>
                node is JsonValue value && value.TryGetValue<string>(out var text) && text.Equals(expected, StringComparison.OrdinalIgnoreCase);
            var currency = grouping.Where(item => item is JsonObject entry && Text(entry["type"], "Dimension") && Text(entry["name"], "Currency")).ToList();
            if (currency.Count == 0) return (body, false);
            foreach (var item in currency) grouping.Remove(item);
            return (root.ToJsonString(), true);
        }
        catch (JsonException) { return (body, false); }
    }

    private static bool IsCostQueryPath(string path) =>
        path.Split('?', 2)[0].TrimEnd('/').EndsWith("/Microsoft.CostManagement/query", StringComparison.OrdinalIgnoreCase);

    internal static string? ValidateCostQueryBody(string path, string? body)
    {
        if (!IsCostQueryPath(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(body ?? "");
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return "HTTP 400 BadRequest\nCost Management query body must be a JSON object. No request was sent.";
            if (document.RootElement.TryGetProperty("timePeriod", out var period))
            {
                if (period.ValueKind != JsonValueKind.Object || !TryDate(period, "from", out var from)
                    || !TryDate(period, "to", out var to) || from > to)
                    return "HTTP 400 BadRequest\nCost Management timePeriod needs ISO dates from and to in chronological order. No request was sent.";
                if (from.Year < 9999 && to.Date >= from.Date.AddYears(1))
                    return "HTTP 400 BadRequest\nCost Management queries cover at most one year. Split the entire requested range into non-overlapping UTC periods of at most one year each (to is inclusive); combine all periods for each scope. No request was sent.";
            }
            if (document.RootElement.TryGetProperty("dataset", out var dataset)
                && dataset.ValueKind == JsonValueKind.Object && dataset.TryGetProperty("grouping", out var grouping))
            {
                if (grouping.ValueKind != JsonValueKind.Array)
                    return "HTTP 400 BadRequest\nCost Management dataset.grouping must be an array. No request was sent.";
                if (grouping.GetArrayLength() > 2)
                    return "HTTP 400 BadRequest\nCost Management supports at most two grouping dimensions. Use ResourceId plus Meter at subscription scope, or SubscriptionId plus ResourceId at management-group scope. Derive resource-group from ResourceId; do not add a third grouping. No request was sent.";
            }
            return null;
        }
        catch (JsonException)
        {
            return "HTTP 400 BadRequest\nCost Management query body must be valid JSON. No request was sent.";
        }

        static bool TryDate(JsonElement period, string key, out DateTimeOffset date)
        {
            date = default;
            return period.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date);
        }
    }

    internal static string? ValidateQueryBody(string path, string? body)
    {
        var queryIndex = path.IndexOf('?');
        var requestPath = (queryIndex < 0 ? path : path[..queryIndex]).TrimEnd('/');
        if (Regex.IsMatch(requestPath, $"^{ConnectivityCheckPath}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return ValidateConnectivityBody(body);
        if (!requestPath.Equals("/providers/Microsoft.ResourceGraph/resources", StringComparison.OrdinalIgnoreCase))
            return ValidateCostQueryBody(path, body);

        const string error = "HTTP 400 BadRequest\nResource Graph queries must declare exactly one non-empty subscriptions array of GUID strings or managementGroups array of ID strings from the requested connection-context scope. Implicit tenant-wide scope is not supported by this tool. No request was sent.";
        if (string.IsNullOrWhiteSpace(body)) return error;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.EnumerateObject().Count(property => property.Name is "subscriptions" or "managementGroups") != 1)
                return error;
            var subscriptionScope = root.TryGetProperty("subscriptions", out var scopes);
            if (!subscriptionScope) scopes = root.GetProperty("managementGroups");
            if (scopes.ValueKind != JsonValueKind.Array || scopes.GetArrayLength() == 0)
                return error;
            foreach (var scope in scopes.EnumerateArray())
                if (scope.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(scope.GetString())
                    || subscriptionScope && !Guid.TryParse(scope.GetString(), out _))
                    return error;
            return null;
        }
        catch (JsonException)
        {
            return "HTTP 400 BadRequest\nResource Graph query body must be one complete valid JSON object (check closing quotes and braces), with an explicit subscriptions or managementGroups array and a query string. No request was sent.";
        }
    }

    private const string ConnectivityCheckPath =
        @"/subscriptions/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/resourceGroups/[^/?#%]+/providers/Microsoft\.Network/networkWatchers/[^/?#%]+/connectivityCheck";

    [GeneratedRegex(@"^/subscriptions/[0-9a-fA-F-]{36}/resourceGroups/[^/\\?#%]+/providers/Microsoft\.Compute/virtualMachines/[^/\\?#%]+$", RegexOptions.IgnoreCase)]
    private static partial Regex VirtualMachineId();

    // Only a probe from an existing VM to one destination: no other source types, captures or settings.
    internal static string? ValidateConnectivityBody(string? body)
    {
        const string error = "HTTP 400 BadRequest\nconnectivityCheck body must be {\"source\":{\"resourceId\":\"<existing VM resource ID>\"},\"destination\":{\"address\":\"<host or IP>\",\"port\":<1-65535>},\"protocol\":\"Tcp\"}. No request was sent.";
        try
        {
            using var document = JsonDocument.Parse(body ?? "");
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.EnumerateObject().Any(property => property.Name is not ("source" or "destination" or "protocol" or "preferredIPVersion" or "protocolConfiguration"))
                || !root.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object
                || source.EnumerateObject().Any(property => property.Name is not ("resourceId" or "port"))
                || !source.TryGetProperty("resourceId", out var vm) || vm.ValueKind != JsonValueKind.String
                || !VirtualMachineId().IsMatch(vm.GetString() ?? "")
                || !root.TryGetProperty("destination", out var destination) || destination.ValueKind != JsonValueKind.Object
                || destination.EnumerateObject().Any(property => property.Name is not ("address" or "resourceId" or "port"))
                || !destination.TryGetProperty("address", out _) && !destination.TryGetProperty("resourceId", out _))
                return error;
            if (destination.TryGetProperty("port", out var port)
                && !(port.ValueKind == JsonValueKind.Number && port.TryGetInt32(out var number) && number is >= 1 and <= 65535
                    || port.ValueKind == JsonValueKind.String && int.TryParse(port.GetString(), out number) && number is >= 1 and <= 65535))
                return error;
            return null;
        }
        catch (JsonException) { return error; }
    }

    private static string BlockMutatingPost(Activity? activity)
    {
        activity?.SetTag("azure.result", "blocked_mutating_post");
        activity?.SetStatus(ActivityStatusCode.Error, "Mutating POST blocked");
        return "HTTP 403 Forbidden\nThis agent only performs allowlisted read-only Azure POST operations. Mutating actions such as start, restart, deallocate, power off, or return are blocked.";
    }
}
