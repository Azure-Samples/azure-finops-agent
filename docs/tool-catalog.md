# Agent Tool Catalog

This catalog covers all 16 application tools registered by [AgentSessionFactory.cs](../src/backend/AI/AgentSessionFactory.cs#L1), the two Microsoft Learn MCP tools, their model-facing inputs, and the application's prompt sources. Coverage refreshed 16 December 2026; Copilot cost contracts refreshed 15 December 2026. The linked declarations contain the complete descriptions and JSON examples; source remains authoritative.

## Metadata Model

- All 16 tools are registered on the agent's runs through `ChatClientAgentRunOptions`; there is no deferred loading or tool search. Each turn gets the tools it can use (`AgentSessionFactory.TurnScope`), because every model call carries the definitions of the tools it is given: the tools that need the owner's Azure connection (maturity scoring, its report and history, `ApplyAzureChange`, the savings ledger and `PublishFAQ`) only when an ARM token is present, `ReportJobOutcome` only in scheduled runs and `QueryUploadedFile` only when the conversation has data uploads. Microsoft Learn's public MCP server (`https://learn.microsoft.com/api/mcp`) adds `microsoft_docs_search` and `microsoft_docs_fetch` to every run while it is reachable ([MicrosoftLearnMcp.cs](../src/backend/AI/Tools/MicrosoftLearnMcp.cs#L1), `MicrosoftLearn:Enabled`, default on): the official MCP C# SDK lists them and Agent Framework invokes them unchanged, with the server's own descriptions. The host keeps one connection, gives each call 20 seconds (`MicrosoftLearnMcp.CallTimeout`), reopens the connection after a transport failure or that timeout (retrying the failed call once; a protocol error goes back to the model, and the user's Stop still cancels), passes a structured result's text once instead of also its `structuredContent` copy, and cuts a result longer than 48 KB with a note; it also removes Learn's navigation-only `toc` and `bc` query parameters from a `microsoft_docs_fetch` url (the server rejects links copied from Learn pages that carry them, and reads the same page without them); while they are unavailable, the prompt and the `QueryAzure` description fall back to Learn's own search API (`learn.microsoft.com/api/search`); `microsoft_code_sample_search` is left out because scripts are written without documentation lookups. They run as function calls rather than the Responses API's hosted MCP tool, because `max_tool_calls` counts every built-in tool call, so hosted MCP calls would share the web-search cap below. The agent itself adds only the model's hosted web search tool (`AzureOpenAI:WebSearch`, default on), limited by the prompt to recent public information that no API returns and capped at one hosted call (searches, page opens and finds) per model request through the Responses API `max_tool_calls`; the service stops at about one more, and function calls are not counted. A search only finds pages: the pages it opens are not shown to the user, so the answer takes its facts from the pages it then reads with `QueryAzure` GET (Microsoft Learn pages with `microsoft_docs_fetch`) and cites only those. The host does not filter or gate it otherwise: whether a turn searches is the model's decision under the prompt.
- `AIFunctionFactory.Create` publishes `Name`, `Description`, inferred `JsonSchema`, and parameter-level `[Description]` text. JSON bags such as `paramsJson`, `slidesJson` and report payloads are described in the tool metadata and validated by their implementations.
- Tools are plain `AIFunction`s built per turn from the owner's tokens and invoked by Agent Framework's `FunctionInvokingChatClient`; there is no host wrapper. Its `FunctionInvoker` hook only normalizes arguments ([ModelJson.cs](../src/backend/AI/Tools/ModelJson.cs#L1)), and [TurnExecution.cs](../src/backend/AI/TurnExecution.cs#L1) records evidence from each streamed result. `ApplyAzureChange` is an `ApprovalRequiredAIFunction`: Agent Framework holds the call until the user's next turn carries an explicit approval, so write approval is enforced by the runtime, not by descriptions alone.
- Public means no delegated Azure-service token is required, not an unauthenticated tool endpoint. Tools still run inside an application session. Owner IDs, tokens and cancellation tokens are host-supplied, never model parameters.
- Direct availability never grants arbitrary host execution. `GenerateScript` packages code as a 24-hour owner-bound artifact; it never executes the script. There are no shell, filesystem or cross-session memory tools, and no MCP tools besides Microsoft Learn's two documentation tools.

Inputs below are strings unless `int`, `double`, or `bool` is shown. `=value` is a C# default; `?` denotes nullable, not necessarily optional in the emitted schema. Cancellation tokens are omitted because the host supplies them.

## Evidence, Chart And State Tools (13)

| Tool | Credential / scope | Inputs | Model-facing prompt contract |
| --- | --- | --- | --- |
| `RenderChart` | Public | `type`, `title`, `seriesName`, `data`, `xAxisName=null`, `yAxisName=null` | Render one bounded ECharts bar, horizontal bar, line, pie, scatter, funnel, or race chart. |
| `RenderAdvancedChart` | Public | `options` | Static ECharts JSON for maps and advanced charts, at most 100,000 characters; DOM, HTML, links, and remote-image sinks are rejected. |
| `GenerateScript` | Owner-bound artifact | `scriptContent`, `filename=null`, `language=null`, `description=null` | For an explicit Azure CLI or PowerShell code request, or a Bicep or ARM template request, submit the complete code directly in this call, written from knowledge without a documentation or web lookup of command syntax first; package it without executing or deploying it. The answer refers to the download card the UI shows, never to a link or path. `language` is `bash` (`.sh`, the default and the fallback for unknown values), `powershell` (`.ps1`), `bicep` (`.bicep`) or `arm` (`.json`, which must parse as one object with `$schema`, `contentVersion` and `resources`; comments and trailing commas are accepted). A requested template is the template itself, never a script that writes it. |
| `ReportJobOutcome` | Scheduled turn only | `status`, `summary`, `evidenceToolsJson`, `dataAsOfUtc=null`, `nextEligibleRunUtc=null` | One terminal outcome: completed, unchanged, goal_achieved, blocked, partial, action_required or failed. Successful outcomes require host-validated evidence; goal_achieved and action_required (a blocker waiting cannot clear, such as an unsupported subscription offer or a missing role) pause the schedule. |
| `GenerateDataReport` | Owner-bound artifact | `format`, `dataJson`, `filename=null` | Create CSV, XLSX, or filterable HTML from `{title,source,sheets:[{name,text?,columns,rows,sourceRowCount?,chart?}]}`; maximum 5,000 rows, 50 columns and 10 sheets. `sourceRowCount` is the row count a source query returned and a payload that does not match it is rejected whole; text the model wrote itself leaves it out. An inventory, complete list, or question asking which users/resources/VMs/recommendations match is full-report intent and cannot be reduced to a top-N preview while the full set fits the limits. A sheet's optional `text` (at most 4,000 characters) and `chart` (`{type: bar, horizontal_bar, line or pie, label, values, title}`, drawn from that sheet's own columns and rows; at most 100 rows, 12 for pie) appear above its table in HTML as escaped text and static inline SVG, and in XLSX as an Excel chart and a Notes sheet; CSV rejects them. A rejected payload names the sheet, row or limit to fix, never cell values. |
| `ReportMaturityScore` | Owner-bound state | `level`, `scores` (native JSON array) | Persist evidence-backed Crawl/Walk/Run/Playbook dimensions; each score carries `evidenceCoverage=complete|partial|none`. Only complete evidence can be `observed` with a numeric score; partial/none is `unknown` with a null score. Submitted once, by itself, after every evidence read it scores has returned. |
| `GetScoreHistory` | Owner-bound state | `level=null` | Return up to 100 persisted maturity assessments, optionally filtered by level. |
| `QueryAzure` | Host-routed delegated or public HTTP | `url=""`, `method=GET`, `body`, `query=""`, `combine=""` | The one model-authored HTTP evidence tool, with stateless LINQ cropping. A leading `/` is an ARM path; exact hosts select ARM, Graph, Log Analytics/Application Insights, Blob Storage, Retail Prices, GitHub billing or public credential-free GET. On `api.github.com` only GitHub's billing API (`/{enterprises|organizations|users}/{name}/settings/billing/...`) and `/user/installations` carry the user's own GitHub token, GET only; every other path there stays a credential-free public GET. Without a GitHub connection nothing is sent and the result offers the host's **Connect GitHub** button, or says that the deployment has no GitHub App or that a scheduled run cannot read GitHub; a 403 or 404 from GitHub gains a root `_access` note with what to check (the name, the GitHub App's installation and permission, the user's GitHub role, SAML single sign-on), and a 401 ends the connection and offers the button again. A billing url with `.` or `..` segments or percent-encoding in its path is refused before anything is sent. Empty `url` with `query` is a calculator over copied figures: it sends no request and is not source evidence. URLs must be HTTPS with no userinfo, fragment, custom port, backslash, control characters or `//` prefix, and errors do not echo the URL. CSV/XML success bodies become JSON, HTML becomes text lines. DELETE is blocked; PUT/PATCH return 405 and go through `ApplyAzureChange`; Microsoft Graph is read with GET only, POST only for the read-only `getByIds`, `getMemberGroups`, `getMemberObjects`, `checkMemberGroups` and `checkMemberObjects` lookups (never `$batch`), because Entra puts every Graph scope a user granted into every Graph token; ARM POST is allowlisted for read-only query/report/calculation/diagnostic endpoints including PolicyInsights policy-state summarize/queryResults and policy-event queryResults at subscription, resource-group or management-group scope (never `triggerEvaluation`) and validated Network Watcher `connectivityCheck` from an existing VM. Paginated ARM/Graph/Retail GETs follow same-origin links up to the fixed 10-page host limit. A GET or allowlisted POST without `api-version` is first sent with the placeholder `9999-12-31`: ARM rejects it by naming the versions the resource type supports, the host sends the newest stable one (newest preview when none is stable) and keeps that choice per resource type for a day (a later rejection replaces it), and a provider that checks no version answers the placeholder itself. When ARM rejects a read's api-version and supplies versions, the read is retried with the newest listed stable version (newest preview when none is stable), then with up to two additional listed versions while the provider still answers `UnsupportedApiVersion`; an unlisted `UnsupportedApiVersion` asks ARM for the type's versions with the placeholder and tries at most two older stable ones. A chosen or repaired version is noted in root `_apiVersion`. `body` is native JSON, but JSON strings with comments/trailing commas are read leniently. A subscription-prefixed Resource Graph path whose subscription is already listed in the body is sent to `/providers/Microsoft.ResourceGraph/resources`. Dropped connections are retried up to twice for GETs only. A Cost Management `/query` body's redundant `Dimension` grouping named `Currency` is removed and reported in root `_request`; a `TagKey` named Currency is kept. A Cost Management 401 `RBACAccessDenied` gains a root `_access` note naming the roles that read cost at that scope; a Microsoft Graph GET's 403 `Authorization_RequestDenied` gains one mapping each Graph consent button to its scopes and, when the token's `scp` claim can be read, the scopes held and not yet granted. Both stay failures and show no consent button. |
| `ApplyAzureChange` | Delegated ARM or Copilot cost management, user approval | `method`, `url`, `body`, `ifMatch=""` | The only write path: one ARM PUT or PATCH, or one of the nine documented Microsoft 365 Copilot cost management POST/PATCH operations (spending policies, their service settings, alert settings, assigned groups and alert recipients, and credit request decisions). An `ApprovalRequiredAIFunction`, so the UI shows the exact method, URL, body and `If-Match` and the call runs only after the user approves it; rejection sends nothing. An ARM URL carries an explicit api-version (the one its read used), so the approved URL is the URL sent; a versionless write is refused before dispatch, and `ifMatch` is refused for ARM. A Copilot cost change must match the allowlist, take no query string, carry a JSON object body and, except for creating a policy and `batchRecordDecisions`, the ETag its read returned, copied exactly (its `@odata.etag`, the `ETag:` line `QueryAzure` results now carry, or a service setting's `parentEtag`; the API reference shows a spending policy's as weak `W/` but live reads return strong ones, so a policy accepts either, while a credit request decision needs a strong one), never `*`; it is sent once with the `copilotchanges` token, or returns that consent's button. Deleting a policy or alert setting and removing a group or recipient are refused, and so is any url with `.` or `..` path segments (also percent-encoded), which .NET would normalize to another resource than the card shows. 201/202 from ARM is accepted, not complete: the model polls the returned `Azure-AsyncOperation` or `Location` URL with `QueryAzure`. |
| `RecordSavingsAction` | Owner-bound state | `title`, `category`, `estimatedMonthlyUsd`, `scope`, `status` | Record evidenced remediation. Script delivery/pending writes are proposed; executed requires confirmed application. |
| `UpdateSavingsAction` | Owner-bound state | `id`, `status`, `verifiedMonthlyUsd=""` | Advance an entry to proposed/executed/verified/dismissed; omitted or empty `verifiedMonthlyUsd` preserves the prior value. |
| `GetSavingsLedger` | Owner-bound state | `status=null`, `category=null`, `scopeContains=null`, `limit=50`, `offset=0` | Host-side filters and newest-first paging; default 50, max 200 details, or limit 0 for totals only. Totals cover all matches before paging. |
| `QueryUploadedFile` | Conversation-bound upload | `fileId`, `mode`, `paramsJson=null` | Registered upload only; query mode supports filters, groups, aggregates, sorting, output columns (1-50), offset and limit. Parameterless modes such as `workbook` need no argument bag. A PDF's text is extracted once per upload and reused by every `text_range` read. |

## Presentation And Publication Tools (3)

| Tool | Credential / scope | Inputs | Model-facing prompt contract |
| --- | --- | --- | --- |
| `GenerateHtmlPresentation` | Owner-bound artifact | `slidesJson`, `filename=null`, `customer=null` | Structured slides: title, section, kpi, chart, content, two_column, maturity, alerts, table, roadmap or closing. |
| `GenerateMaturityReport` | Owner-bound artifact | `reportJson`, `filename=null`, `customer=null` | Evidence-based scrolling HTML assessment, up to 19 capabilities across four FinOps domains. The verdict is required: `overall` (its stage is the stage most assessed capabilities reached, with the stage counts), `priorityActions` and an executive summary whose first bullet states the overall stage and the most urgent actions; the chat answer opens with the same verdict. The host supplies each canonical capability's domain, stage and Crawl/Walk/Run definitions from its name, keeping the model payload compact. A capability whose Crawl definition requires an operating/review practice needs nonempty direct `practiceEvidence`; a forecast or recommendation returned by an API is not evidence of review, so a process score without `practiceEvidence` is rejected. A capability, domain average or per-subscription score whose evidence was not checked is `null` and renders as "Not assessed", outside the score chart; 0 means the reads that test its practice found it absent. |
| `PublishFAQ` | Azure-connected user | `question`, `answer`, `title` | Publish or queue a public FinOps Q&A only; tenant-specific data is prohibited. |

## Evidence, Arithmetic And Publication

- `tool_done.success` records SDK execution. Use `coverage.state` for the returned evidence: `complete`, `absent`, `recovered`, `partial`, `cached`, `not_fresh`, `pending`, `access_required`, `throttled` or `failed`. A partial batch can include `unavailable` and `total` counts. `fresh` and `partial` remain independent. An answer's calls are not a verdict on its correctness.
- Cost Management query periods are inclusive and at most one year. A shared invalid period fails once before any URL is sent. For longer requests, the model divides the full span into disjoint UTC windows; a gap keeps the total partial.
- [Copilot usage reports](https://learn.microsoft.com/microsoft-365/copilot/extensibility/api/admin-settings/cost-management/usage-reports-overview) use processed UTC days. Rank recent users on the seven completed days, not on their month-to-date balances. A monthly ranking requires every processed day and page of that month with outstanding days identified. The direct `/sessions` list and expanded `sessions@odata.nextLink` use the same ten-page cap; unsafe, failed or repeated continuations are partial. Usage without an identifier can be missing. Do not infer service attribution from equal amounts.
- The [funding report](https://learn.microsoft.com/microsoft-365/copilot/extensibility/api/admin-settings/cost-management/resources/costmanagementfundingusagerecord) includes prepaid, pay-as-you-go, unbilled overage and non-billable credits. Use the [Azure billing view](https://learn.microsoft.com/copilot/implement/usage-based-billing-compare-dashboard-views) for charges. Never add a retail equivalent, service breakdown or separate Copilot projection to an inclusive bill or forecast. Do not combine estimates without proven disjoint coverage.
- `QueryAzure` is the single HTTP evidence tool. Several GET urls, one per line (at most 50, no body), are one call: the host runs at most 4 at a time, applies the same `query` to each response, returns results in url order, shows a schema shared by several large responses once and marks failed lines as a partial result. It returns raw API JSON as-is, converts successful CSV to row objects and XML to JSON, and routes by exact host: delegated ARM, Graph, Log Analytics/Application Insights and Storage tokens where appropriate, the user's own GitHub token for GitHub's billing API, Retail Prices without credentials, and other public HTTPS GETs without credentials.
- Public web reads use [PublicWebReader.cs](../src/backend/AI/Tools/PublicWebReader.cs#L1): literal private/loopback/link-local/metadata hosts are blocked before DNS, connect-time DNS allows only public IPs on every redirect, no proxy/cookies/auth are used, downloads are capped at 8 MB, HTML becomes text lines (one per table row with cells separated by `|`, paragraph, heading or list item) followed by one line per record its scripts embed (Next.js flight data and JSON script blocks: each object with a name and a number, as `name: …; field: value; …`), JSON is returned as-is, XML/CSV are converted to JSON, and unavailable pages are explicit failures. `learn.microsoft.com/api/search` is canonicalized with `locale=en-us`.
- Retail price requests are `QueryAzure` GETs to `https://prices.azure.com/api/retail/prices` with a model-authored OData `$filter` and optional `currencyCode`. The host drops `$top`/`$skip`, defaults `api-version` and USD, follows same-origin `NextPageLink` under the fixed page cap, retries 429/5xx, and returns raw `Items`. Zero items means no match, not a zero price. Prices compared with the tenant's own amounts (actual cost, a budget, Advisor savings) are requested in those amounts' currency when the API offers it, and the converted price is called an estimate.
- Microsoft Graph report CSV is converted to columnar JSON. A report function's HTTP 404 `UnknownTenantId` is returned as a determinate `reportServiceProvisioned=false` result, not a transport failure. Retrieval time is not the report refresh date. Every Graph request, including pagination, carries `ConsistencyLevel: eventual`, so directory advanced queries (`$count=true`, `$search`, `assignedLicenses/$count`, `ne`/`not`/`endsWith` filters) work; simple reads are unaffected.
- Forecasts retain their daily date/status/currency coverage. A whole-month forecast can include actual rows with top-level `includeActualCost=true`; that flag and `includeFreshPartialCost` belong beside `dataset`, never in `dataset.configuration`.
- Arithmetic is performed by `query`: `Sum`, `Count`, `Average`, `GroupBy`, `Math.Round` and running totals such as `root.rows.Where(r => r.date <= x.date).Sum(r => r.cost ?? 0)`. JSON numbers are `double?`, so round money explicitly with `Math.Round(x.cost ?? 0, 2)`. Figures from separate responses are combined by a url-less `query` over values copied exactly from earlier results. These calculations establish arithmetic only; they do not prove a price is valid, current, deployable, or paid.
- Maturity scoring has no host-built Crawl evidence bundle. For Crawl, Walk, Run and Playbook, gather scoped evidence with the general tools and call `ReportMaturityScore` once with the exact level's dimension IDs. Missing, duplicate or extra IDs are rejected. Only complete observations are numeric; unknown or inapplicable rows use null and give a reason. A required read left unattempted means the assessment is unfinished.
- `PublishFAQ` runs only for an explicit request to publish or submit public content, never as an automatic background action after an ordinary answer. Existing authentication and moderation remain in force; pending review is not publication.

## Stateless Query Cropping

Nothing is stored between tool calls and the application has no database; the Foundry Responses chain already holds every earlier tool result as model context. [JsonQuery.cs](../src/backend/Infrastructure/JsonQuery.cs#L1) crops each response in memory before it reaches the model:

- A response up to 32 KiB returns whole. A larger one returns its HTTP/timestamp preamble, a `Coverage:` line with the root coverage and provenance fields (`complete`, `pagesRead`, `nextLink`, `_finops`, `sourceEvidence`…) and the schema inferred from its JSON: property names, CLR types (`double?`, `string`, `Dictionary<string,T>` for tag-like maps), item counts, distinct samples and a starter expression. The model then repeats the request with `query`. The host follows same-host next-page links of a GET (up to 10 pages) and adds `pagesRead` and `complete` only when a next link existed. This rule does not cover POST responses.
- Resource Graph returns row objects under `data` by default (`data.rows` for explicit table format). Compute shares and totals in the initial KQL or `query`. Cropping and `combine` retain `count`, `totalRecords`, `resultTruncated` and a bounded `$skipToken`. A continuation, fewer returned rows than the total, or explicit truncation marks the read partial even on HTTP 200. Aggregate at source or continue with the same scope and KQL and `options.$skipToken`; never treat a page as the whole inventory. After `summarize`, `totalRecords` counts output rows, not resources.
- `query` is a Dynamic LINQ ([System.Linq.Dynamic.Core](https://dynamic-linq.net/)) C# expression over the response root `it`. Only its JSON result returns (up to 48 KiB, with a note when a list is truncated; an object result over the cap keeps its fields and trims its largest lists, with a note), after the `Coverage:` line, so a projection cannot change the source's own completeness. Column/row tables (Cost Management, Log Analytics, Resource Graph table format, CSV) become row objects read by column name; other text becomes `it.lines`. JSON names that are Dynamic LINQ keywords become `_name`, and `@odata.nextLink` becomes `_odata_nextLink`; the schema shows both spellings.
- Reads are as forgiving as JSON, because the model often writes `query` on the first call before seeing the shape, and a response omits null members and has no items to type in an empty list. A member this response lacks reads as null and the result says `Not in this response, so read as null: it.value[].properties.policyRule.`; reading through null (a null `displayName.ToLower()`, a missing `tags["env"]` or list index) gives null, `false` or 0, and a null list enumerates as empty, including the inner list a `SelectMany` selector reads (`responses.SelectMany(r => r.value)` over a failed response's null). An object read as a collection (`notifications.Select(n => n.Value.threshold)`, `notifications.Count(n => n.Value.enabled == true)`) or by string key (`parameters["effect"]`) becomes a dictionary of its merged values. JSON booleans are `bool?`, so a predicate compares them (`x.enabled == true`); a bare `bool?` predicate fails with that fix named. A member never seen with a value takes `double?` when the query uses it as a number (`r.placeholders ?? 0`), and is a list when the query iterates it through its own parent (`t.metadatavalues.FirstOrDefault(...)` in an empty Azure Monitor `timeseries`), never merely because a member of the same name is iterated elsewhere (a root `value.Select(...)` leaves `d.name.value` a string). `Math` accepts `double?` arguments and names the `?? 0` fix only when a null reaches it. A member that differs only by case from a real one stays an error, and so does a column that a column/row table (Cost Management, Log Analytics, Resource Graph table format, CSV) lacks: every row holds exactly the table's columns, so the error names them (`Each row of this table holds exactly its columns: PreTaxCost, TagKey, TagValue, Currency`) instead of reading a misnamed column as null. An unknown name is always a data member, never a type.
- Without `url`, `query` evaluates over an empty object: a calculator for a few figures copied from earlier results. It sends no request and `TurnExecution` never records it as source evidence.
- With several url lines (at most 50: all GET, or all POST with one body sent to each, every line validated exactly like a single request), `query` crops each response separately, or `combine` runs once over all of them: the root is `{ responses: [...] }`, one response root per url line in url order and null for a failed request. Each line's status and `Coverage:` line stay visible, failures are shown verbatim, and a combine over only part of the responses starts with `PARTIAL RESULT`. Totals, merges and comparisons across responses (per-subscription cost, per-component prices) therefore come from the fetching call instead of a later calculation round in which the model retypes their figures.
- A query error returns the error and the schema instead of data; the model corrects the query and repeats the request.

The sandbox parses with case-sensitive members, no dynamic type creation beyond anonymous projections, and an allowlist of LINQ, string, `Math`, `Convert`, `DateTime`, `TimeSpan`, `Guid` and primitive members. `GetType`, reflection, delegates, `PadLeft`/`PadRight`, `string.Format`/`Join`/`Concat` over sequences, non-constant `Replace`, large `ToString` formats and array allocation are rejected. A result value that is not a finite number (a division by zero, such as a change against a zero base) is written as `null` and the result carries a note saying so, because JSON has no infinity or NaN and the serializer's refusal used to fail the whole query. Lists have no `IndexOf`/`FindIndex` and lambdas take one parameter; those errors name the line-search idiom instead: `lines.TakeWhile(l => !l.Contains("…")).Count()` is the first match's index and `lines.SkipWhile(l => !l.Contains("…")).Take(60)` reads the section from it. Expressions are at most 16,000 characters (a calculation retypes figures copied from several earlier calls, since nothing is stored between them) and run under a 20-million-step, 10-second, cancellation-aware budget with 64K-character strings. A call inside a lambda that reads only the response root, such as the total in a per-item share `x.cost / root.value.Sum(y => y.cost ?? 0)`, is evaluated once when first reached rather than once per item, so share-of-total over 14,000 cost rows stays linear; reading a response member without `root.` inside a lambda (where a bare name belongs to the lambda's item) fails with a hint naming `root.`. No other model code runs in the host process.

## Cost Detail And Retry Behavior

Network and cost-service throttling remains source evidence. Cost Management `/query` and `/forecast` calls are serialized per tenant by `CostQueryCoordinator`, bounded to five attempts and five minutes of automatic throttle waits per query, and stop after a final 429 for the rest of the turn. Cooldown SSE includes `retryAtUtc` and `willRetry`: true means this request is waiting to continue, false means no automatic retry remains for it. Both direct timestamped responses and consolidated source evidence retain the deadline.

Service totals and resource/meter details must be reconciled using the same scope, dates, currency, cost type, filters and compatible source coverage. Matching dates alone do not prove matching billing snapshots. If raw source results still differ, disclose the unresolved amount rather than inventing its cause or silently dropping it.

Network Watcher `connectivityCheck` is an allowlisted `QueryAzure` ARM POST only when the body validates a probe from an existing VM resource ID to one destination address or resourceId and a TCP port from 1-65535. It is a diagnostic read of connectivity state, not an agent-host probe or broad scan.

Next actions never get a model round of their own: every response holding a tool call costs a full round before the user sees the answer (about 15 s at `medium` and 45 s at `xhigh` on the earlier default model `gpt-6.1-sol`; `gpt-6.1-terra`, the current default, is about twice as fast per turn). The answer ends with up to three `[label](prompt:instruction)` links; a last paragraph or list holding only such links renders as one row of buttons below the answer. There is no follow-up tool: `SuggestFollowUp` was removed after models called it in a round of its own (15-25 s each, and once a turn ended with no answer). Deliver the primary answer and visual before optional follow-up work.

See the [Cost Query API](https://learn.microsoft.com/rest/api/cost-management/query/usage) for its grouping and retry contracts. Successful synthetic tests do not guarantee future billing-service capacity or exact model cost attribution.

## Complete Metadata Sources

These links expose the full tool descriptions, parameter descriptions, nested JSON examples, defaults, and implementation validations, rather than a second hand-maintained copy of each long prompt.

| Source | Tools |
| --- | --- |
| [ChartTools.cs](../src/backend/AI/Tools/ChartTools.cs#L1) | RenderChart, RenderAdvancedChart |
| [MicrosoftLearnMcp.cs](../src/backend/AI/Tools/MicrosoftLearnMcp.cs#L1) | microsoft_docs_search, microsoft_docs_fetch (descriptions come from the Learn MCP server) |
| [ScriptTools.cs](../src/backend/AI/Tools/ScriptTools.cs#L1) | GenerateScript |
| [JobRunOutcome.cs](../src/backend/Jobs/JobRunOutcome.cs#L1) | ReportJobOutcome |
| [ReportTools.cs](../src/backend/AI/Tools/ReportTools.cs#L1) | GenerateDataReport |
| [ScoreTools.cs](../src/backend/AI/Tools/ScoreTools.cs#L1) | ReportMaturityScore, GetScoreHistory |
| [AzureQueryTools.cs](../src/backend/AI/Tools/AzureQueryTools.cs#L1), [PublicWebReader.cs](../src/backend/AI/Tools/PublicWebReader.cs#L1), [ResponseShaper.cs](../src/backend/Infrastructure/ResponseShaper.cs#L1), [JsonQuery.cs](../src/backend/Infrastructure/JsonQuery.cs#L1) | QueryAzure, ApplyAzureChange, public-web / CSV / XML shaping and LINQ query cropping |
| [SavingsLedgerTools.cs](../src/backend/AI/Tools/SavingsLedgerTools.cs#L1) | RecordSavingsAction, UpdateSavingsAction, GetSavingsLedger |
| [UploadedFileTools.cs](../src/backend/AI/Tools/UploadedFileTools.cs#L1) | QueryUploadedFile |
| [HtmlPresentationTools.cs](../src/backend/AI/Tools/HtmlPresentationTools.cs#L1) | GenerateHtmlPresentation |
| [MaturityReportTools.cs](../src/backend/AI/Tools/MaturityReportTools.cs#L1) | GenerateMaturityReport |
| [FaqTools.cs](../src/backend/AI/Tools/FaqTools.cs#L1) | PublishFAQ |

## Prompt Sources

| Layer | Source and responsibility |
| --- | --- |
| System prompt | [AgentSessionFactory.cs](../src/backend/AI/AgentSessionFactory.cs#L25): `SystemPrompt` is the agent's `ChatOptions.Instructions`, sent with every turn. Its sections are outlined below. `GitHubGuidance` (GitHub's billing API: paths, reports, filters, fields and how its amounts relate to Azure Cost Management's GitHub service) is added only where the deployment has a GitHub connection configured (`GitHub:ClientId` and `GitHub:ClientSecret`), and `WebSearchGuidance` only with hosted web search. |
| Tool prompts | The declaration sources above supply each of the 16 functions' description, parameter metadata and nested input examples; Microsoft Learn's server supplies its two tools' descriptions. |
| Connection and file context | [ChatEndpoints.cs](../src/backend/AI/ChatEndpoints.cs#L227): connected APIs are labelled as `QueryAzure` routes for ARM, Graph, Log Analytics/Application Insights and Blob Storage, plus discovered subscription/management-group scopes, upload IDs and schemas, and file-evidence guidance. A GitHub connection adds the connected GitHub account and the organizations and enterprises its GitHub App is installed on, with or without an Azure connection. Re-sent when the context changes or a fresh model context starts; scheduled runs receive the same block, discovered with the run's own token and without GitHub, whose connection lives only in a browser session. No bearer tokens. |
| Greeting directive | [ChatEndpoints.cs](../src/backend/AI/ChatEndpoints.cs#L78): one short sentence and no tools for recognized standalone greetings. Substantive follow-ups retain tools. |
| Scheduled-run prefix | [JobScheduler.cs](../src/backend/Jobs/JobScheduler.cs#L320): objective, run number, cadence, latest bounded result, fresh evidence for the entire scope, mandatory ReportJobOutcome, and action_required for a blocker waiting cannot clear. |
| Scheduled compaction | [JobScheduler.cs](../src/backend/Jobs/JobScheduler.cs#L263): every 20 runs the job starts a fresh model context; the run prefix carries the latest bounded result, and the visible transcript is kept. |
| Sidebar starters | [sidebarCategories.js](../src/frontend/src/data/sidebarCategories.js#L1): all public/connected pricing prompts, maturity questions and grouped starter prompts. These are user-turn templates, not system instructions. |
| Job templates and quick actions | [ChatView.vue](../src/frontend/src/components/ChatView.vue#L1): scheduled-job templates, run-now/edit/delete prompts, deck/report quick actions and prompt chips. |
| Dynamic next-action prompts | The system prompt defines `prompt:` links that end an answer; they become user turns only when selected. |

The nine scheduled templates are Check capacity of X (15 minutes), Reserve X when available (15 minutes), 1-min test (1 minute), Daily cost digest (daily), Anomaly watch (hourly), Budget guard (daily), Idle resource sweep (weekly), Advisor watch (daily), and Retry last question (hourly). Saved jobs may use a custom cadence; the user's saved prompt is appended to the scheduled-run prefix.

## System Prompt Sections

| Section | Main contract |
| --- | --- |
| How you work | Stay on purpose: a request completely unrelated to Azure, Microsoft 365, cloud spend or the user's tenant (a recipe, the weather, world news) is declined in one sentence with no tool call or web search, saying the purpose is Azure, spend and tenant questions. Investigate like a senior cloud engineer. The model authors every API call with `QueryAzure`, leaves ARM api-versions to the host, searches and reads Microsoft documentation with Microsoft Learn's MCP tools, looks up resource types and official specs instead of guessing, shapes work at the source, runs independent calls in parallel, computes in the query that fetched the rows, and reuses evidence already returned this turn. The user's stated goal and constraints come first: replicating a setup uses its exact values, a better practice is one note, valid alternatives are named instead of one path presented as required, and names and values come from the user or a read, never from an example. |
| API facts | Preserve service-specific rules for Cost Management, Resource Graph, reservations/savings plans, Compute capacity/Spot, Retail Prices, and Microsoft Graph reports and licensing, plus one product-agnostic rule that keeps availability, quota (at its own scope and compute mode), configuration and allocation as separate claims. |
| Evidence honesty | State scope, dates, ISO currency and cost type; cost, budget, inventory, tag and pricing answers give the retrieval time separately from source data-as-of time, and documentation answers give none. Failed, denied and unqueried evidence remains unknown, never zero, while a successful read is evidence: an optional property it omits is not set (its documented default), and a 404 whose code names the missing item (not a bare NotFound) shows it is absent. Access failures name the missing Azure role or the consent button to use; admin APIs with no access tier get a script the admin can run. |
| Answer shape | Use the latest user's language, a short evidence-backed headline, one visual at most, concrete entities and amounts, downloadable reports for large results, and explicit clarification when required inputs are missing. |
| Maturity scoring | Only score explicit maturity or FinOps assessment requests. Gather scoped evidence with general tools, call `ReportMaturityScore` once, and keep unknown or not-applicable dimensions null with reasons. |

## Query Payload Rules

| Surface | Required source shaping |
| --- | --- |
| ARM list APIs | Use `QueryAzure` with an ARM path (the host adds the newest stable `api-version` when it is left out), and `$filter`, `$select`, or a small `$top` only where the endpoint supports them. |
| Azure Resource Graph | POST through `QueryAzure` with one explicit nonempty `subscriptions` (GUID strings) or `managementGroups` (ID strings) array. Use `where`, `summarize` and narrow `project`, then `top N by field` or `order by field` then `take N`; never bare `top N` or implicit tenant-wide scope. |
| Cost Management | Dataset filters, aggregation and at most two grouping dimensions over bounded dates; totals need not have grouping. Start detail requests with the required grouping and never compute a full total from top-N detail. |
| Microsoft Graph | Use a `QueryAzure` Graph URL with only supported `$filter`, `$select`, `$top` or report/count operations; follow needed `@odata.nextLink` pages and disclose partial coverage. Report CSV becomes row objects. |
| Log Analytics / App Insights | Use a `QueryAzure` `/v1/.../query` URL. Filter by time/resource first, then `summarize`, narrow `project` and bounded `top`/`take`; retain finer bins when the question requires them. |
| Blob listings and reads | Exact account/container and the narrowest known name/date prefix; listing bodies can be up to 16 MB, single blob reads use the first 6 MiB range. CSV rows can be partial; request an upload for complete large-export analysis. |
| Retail pricing | One `QueryAzure` Retail Prices URL with model-authored OData `$filter` and currency. Do not send `$top` or `$skip`; inspect raw returned fields and use `query` to select rows before comparing or calculating. |
| GitHub billing | A `QueryAzure` GET of `https://api.github.com/{enterprises|organizations|users}/{name}/settings/billing/{report}` with `year` and `month` (and `day`), plus the report's own filters (organization, user, model, product, sku, repository, cost_center_id); several months, organizations or filter values are url lines of one call with `combine`. GitHub's amounts are US dollars and are never added to an Azure total that already holds the GitHub service. |
| Public web | Specific authoritative HTTPS URL through `QueryAzure`; pages become text lines, one per table row, paragraph or list item, then one per record the page's scripts embed (the data behind tables and charts that the HTML often shows only in part). Select the needed part of long text with `query` over `lines` in the same call (`Where` for matching lines, `SkipWhile(...).Take(n)` for the section from the first match), never refetching to bisect line ranges. Public Azure status feed is not tenant-specific. |
| Uploaded files | In `query` mode, apply predicates, grouping/aggregates and sort, then `columns` projection and paging. Select 1-50 distinct output names, including aggregate aliases. Retain counts, totals and coverage. |
| Savings ledger | Filter by status/category/literal scope substring on the host, aggregate all matching entries, then page details. Use limit 0 for totals only, otherwise 1-200. Not a source-side Azure query. |
| Changes | Use `ApplyAzureChange` for one ARM PUT/PATCH, or one Copilot cost management POST/PATCH with the ETag its read returned, that the user approves in the UI; poll an ARM `Azure-AsyncOperation` or `Location` URL with `QueryAzure` GET after `Retry-After`. |

The API guidance is model-facing, not an automatic query-rewriting engine or a universal payload guarantee. Uploaded-file projection and ledger filtering/paging are enforced host behavior. Some sources have no query controls: blob CSV reads cannot filter rows on the service, and the public health feed has no region parameter. Requested full scans must not silently become top-N samples.

## Filtering Coverage

Every registered tool is covered below. A scoped request can still need substantial upstream data; only explicit source API filters reduce service-side rows. Host projection, pagination and renderer input shaping reduce returned context instead.

Microsoft 365 usage and licensing now use `QueryAzure` Graph calls. The model must choose the supported report route and query options from Learn or Graph metadata, follow needed pages, count and page results with `query` when necessary, and keep the report's own refresh date distinct from retrieval time.

Pricing guidance clarifies missing material product configuration, including VM OS/license or service tier, before quotes or rankings unless the user supplied enough context or authorized assumptions. Fixed-region quotes need a region; if the user gives a region and size, quote on-demand list prices with stated defaults rather than blocking on every optional configuration. Complete source coverage within a model-authored filter is not proof that the filter matches the intended scenario.

Retail rows also retain `tierMinimumUnits` and currency. Volume bands are separate variants: a high-volume discount cannot become the default rate for a small dataset. Query arithmetic consumes only selected, verified quantities and rates; it cannot recover missing price or capacity evidence. Report month/year/scenario changes explicitly and recalculate rather than reusing an incompatible total.

`RenderChart` keeps `type` as the canonical schema field. A deliberate compatibility adapter accepts the observed legacy `chart` key, but documentation, prompts and tests should use `type`.

| Surface | Tools | Filtering or payload contract |
| --- | --- | --- |
| ARM, inventory, Advisor, budgets and policy | `QueryAzure` | Supported filters/projections only; scoped Resource Graph alternatives; aggregate before limits. Parallel reads keep their own scopes. |
| Directory and Microsoft 365 reports | `QueryAzure` | Supported Graph OData fields/filters/pages or reports/counts; no invented options on unsupported endpoints. |
| Telemetry | `QueryAzure` | KQL time/resource predicates, aggregate, narrow fields, then detail limits. |
| Retail | `QueryAzure` | One source-shaped OData filter and fixed bounded pages; raw rows require inspection and `query` for totals/rankings. |
| GitHub billing | `QueryAzure` | GET only, with the user's own GitHub connection: the report's period (`year`, `month`, `day`) and its own filters; no report lists users, and GitHub's US dollar amounts are never added to an Azure total that already holds the GitHub service. |
| Compute and capacity | `QueryAzure` | Exact requested SKUs/scopes/regions through each provider's own availability and usage operations, Spot placement score POST, Resource Graph SpotResources and related APIs. Availability, quota (at its own scope and compute mode), configuration and allocation stay separate claims. |
| Connectivity | `QueryAzure` | One validated Network Watcher `connectivityCheck` from an existing VM to a destination and TCP port. No agent-host or broad network scan. |
| Maturity scoring | `ReportMaturityScore`, `GetScoreHistory` | Model-gathered evidence for each dimension; persisted scores keep observed/unknown/not-applicable distinctions and concise evidence. |
| Uploads | `QueryUploadedFile` | Row predicates, aggregates, sort, validated column projection and paging while preserving complete totals. |
| Blob exports | `QueryAzure`, `QueryUploadedFile` | Prefix-filtered discovery, bounded blob reads, then uploaded-file analysis for complete large exports. CSV response truncation is not a filtered full-export total. |
| Contract rates | `QueryAzure`, `QueryUploadedFile` | One billing scope POST starts the pricesheet download, `QueryAzure` polls its returned `Location` URL, and selected uploaded rates are analyzed from the file. |
| Public sources | `QueryAzure` | Specific web URLs and `query` text selection. Public Azure status is a feed read, not a tenant-specific resource-health check. |
| Changes | `ApplyAzureChange` | One exact ARM PUT or PATCH, or one allowlisted Copilot cost management POST or PATCH, held for explicit user approval; never DELETE. Poll 201/202 results rather than retrying the write. |
| Ledger | `GetSavingsLedger`, `RecordSavingsAction`, `UpdateSavingsAction` | Filter and page reads; write one exact evidenced action or known entry ID. Totals are computed before pagination. |
| Charts | `RenderChart`, `RenderAdvancedChart` | Already filtered aggregates and only needed series/display fields; preserve top-N caveats and units. |
| Reports | `GenerateDataReport`, `GenerateHtmlPresentation`, `GenerateMaturityReport` | Only relevant fields and aggregates, but retain all explicitly requested rows, findings or capabilities. Inventory/which-match requests are complete-list intent; the maturity renderer supplies canonical static metadata and rejects process scores without direct practice evidence. Renderers cannot recover omitted data. |
| Code | `GenerateScript` | Complete code for the requested scope; generated queries use supported source filters. A requested cleanup or remediation script contains the dry-run-guarded change commands for the identified targets, not only an inventory; a confirmation prompt inside a loop that reads candidates from standard input reads from the terminal (`read -r answer < /dev/tty`), so the user can actually confirm. A script needs only the shell and the requested CLI (it reads output with `--query` and `-o tsv`/`json`, never `jq` or other tools the user did not mention). A cleanup or remediation script finds and rechecks its targets with the requests that found them this turn (the same Resource Graph KQL through `az graph query`, or the same ARM read through `az rest` with the reported api-version), reading fields at the paths their responses showed; a command-specific `--query` only reads a field the description names or a response this turn showed, because the script cannot be run before delivery. The dry-run default and confirmation apply to scripts that change or delete existing resources; a script that only creates what the user explicitly asked for, with the settings they named, runs that request directly, without a dry-run default, confirmation prompt, terminal check or extra flag, and reports an existing resource instead of changing it. A requested ARM or Bicep template is delivered as that template, parameterized and without secrets. Packaging never executes or deploys code. |
| Documentation | `microsoft_docs_search`, `microsoft_docs_fetch` | Product and feature terms only, never tenant, resource or user names; read a page only when the returned passages do not answer the question. |
| Scheduled outcomes | `ReportJobOutcome` | Concise scoped outcome and exact evidence tool names; never drop failed scopes to claim success. |
| Public publication | `PublishFAQ` | Only concise, verified public facts for one question; no tenant data or tool-result dumps. |
## New Input Examples

For `QueryAzure` retail pricing with immediate projection of the response:

```json
{
  "url": "https://prices.azure.com/api/retail/prices?currencyCode=USD&$filter=serviceName eq 'Virtual Machines' and armRegionName eq 'eastus' and armSkuName eq 'Standard_D2s_v5' and priceType eq 'Consumption'",
  "query": "Items.Select(i => new { i.productName, i.meterName, unitPrice = Math.Round(i.unitPrice ?? 0, 4), i.unitOfMeasure, i.currencyCode }).Take(20)"
}
```

For quota reads across candidate regions, send the regions as url lines of one call; the same `query` crops each response, and the host adds the api-version:

```json
{
  "url": "/subscriptions/{subscriptionId}/providers/Microsoft.Compute/locations/eastus/usages\n/subscriptions/{subscriptionId}/providers/Microsoft.Compute/locations/westus3/usages",
  "query": "value.Where(v => v.name.value == \"cores\" || v.name.value == \"lowPriorityCores\").Select(v => new { name = v.name.value, used = v.currentValue, v.limit })"
}
```

For cost across a few subscriptions without a covering billing scope, send one POST url line per subscription with the shared body, and let `combine` total them in the same call (`responses[i]` is url line i's response root, null when it failed), so no later calculation retypes the per-subscription figures:

```json
{
  "url": "/subscriptions/{subscriptionA}/providers/Microsoft.CostManagement/query\n/subscriptions/{subscriptionB}/providers/Microsoft.CostManagement/query",
  "method": "POST",
  "body": { "type": "ActualCost", "timeframe": "MonthToDate", "dataset": { "granularity": "None", "aggregation": { "totalCost": { "name": "PreTaxCost", "function": "Sum" } }, "grouping": [ { "type": "Dimension", "name": "ServiceName" } ] } },
  "combine": "responses.SelectMany(r => r.properties.rows).GroupBy(x => x.ServiceName).Select(g => new { service = g.Key, cost = Math.Round(g.Sum(x => x.PreTaxCost ?? 0), 2) }).OrderByDescending(x => x.cost).Take(10)"
}
```

For a calculation over a few figures copied from earlier results, omit `url`; no request is sent:

```json
{ "query": "new { monthly = Math.Round(0.096 * 730 * 4, 2) }" }
```

For an approved change, `ApplyAzureChange` receives the exact write the user reviews, with the api-version its read used:

```json
{
  "method": "PATCH",
  "url": "/subscriptions/{subscriptionId}/resourceGroups/{resourceGroup}/providers/Microsoft.Compute/virtualMachines/{vmName}?api-version={apiVersion}",
  "body": { "tags": { "costCenter": "1234" } }
}
```

A Copilot credit request decision carries the request's strong ETag from its read as `ifMatch`:

```json
{
  "method": "PATCH",
  "url": "https://graph.microsoft.com/beta/copilot/costManagement/creditRequests/{requestId}",
  "body": { "state": "approved" },
  "ifMatch": "\"{etag}\""
}
```

For `QueryUploadedFile` with `mode='query'`, pass this object serialized as `paramsJson` (using columns that exist in the selected file):

```json
{
  "filters": [{ "column": "category", "op": "eq", "value": "AI" }],
  "group_by": ["month"],
  "aggregates": [{ "column": "cost", "op": "sum", "as": "total" }],
  "columns": ["month", "total"],
  "limit": 20
}
```

`columns` is applied after filtering/aggregation/sorting. Unknown, duplicate, empty or excessive projection lists are rejected. Returned totals cover the complete filtered set even when the output is paged.

For a ledger summary without entry bodies:

```json
{ "category": "cleanup", "status": "proposed", "limit": "0" }
```

For bounded ledger detail, supply `limit` and then the returned `nextOffset` as `offset`. `scopeContains` is a case-insensitive literal substring of the stored action scope, never an authorization filter. `totalsComplete=true` describes all matching totals; `complete` describes whether the current response contains every matching detail entry. Empty filters return all categories/statuses within the owner boundary. Each call reads the current ledger; pages are not frozen snapshots across concurrent updates.

## Maintainer Skills

These 13 [Agent Skills](https://code.visualstudio.com/docs/agent-customization/agent-skills) (`.github/skills/<name>/SKILL.md`) are separate from the deployed agent's system prompt and tool declarations. They replaced the older `.github/prompts/*.prompt.md` runbooks, which VS Code's Agent Host no longer loads:

- Local work: [debug-local](../.github/skills/debug-local/SKILL.md), [debug-local-docker](../.github/skills/debug-local-docker/SKILL.md).
- Validation: [safety-check](../.github/skills/safety-check/SKILL.md), [security-audit](../.github/skills/security-audit/SKILL.md), [ui-test](../.github/skills/ui-test/SKILL.md).
- Release/deployment: [deploy](../.github/skills/deploy/SKILL.md), [migrate-tenant](../.github/skills/migrate-tenant/SKILL.md), [release](../.github/skills/release/SKILL.md).
- Maintenance: [repo-metadata-refresh](../.github/skills/repo-metadata-refresh/SKILL.md), [refresh-agent-knowledge](../.github/skills/refresh-agent-knowledge/SKILL.md), [update-apis](../.github/skills/update-apis/SKILL.md), [investigate-logs](../.github/skills/investigate-logs/SKILL.md), [evaluate-sessions](../.github/skills/evaluate-sessions/SKILL.md).

There is also one [custom agent](../.github/agents/api-integration.agent.md) (`api-integration`), a reference-only knowledge agent for Azure Cost/Billing/FinOps API surfaces.

Keep these skills aligned with this catalog whenever tool names, registration mode, route validation, result cropping behavior, or UI/SSE contracts change.



