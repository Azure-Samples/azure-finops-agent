using AzureFinOps.Dashboard.AI;
using AzureFinOps.Dashboard.AI.Tools;
using AzureFinOps.Dashboard.Auth;
using AzureFinOps.Dashboard.Endpoints;
using AzureFinOps.Dashboard.Infrastructure;

namespace Dashboard.Tests;

/// <summary>
/// Guards the few prompt and tool-description invariants that the host relies on,
/// without pinning incidental wording.
/// </summary>
public sealed class SessionQualityGuidanceTests
{
    private static string Prompt => AgentSessionFactory.SystemPrompt;

    [Theory]
    [InlineData("language of the latest user message")]
    [InlineData("exactly one visual")]
    [InlineData("never put definitions, method notes or caveats between the headline and the visual")]
    [InlineData("one row per compared item, named in the first column")]
    [InlineData("unknown, never zero")]
    [InlineData("look it up instead of guessing")]
    [InlineData("never resend a failing request unchanged")]
    [InlineData("never search documentation for script commands")]
    [InlineData("azure-rest-api-specs")]
    [InlineData("Leave api-version out of Azure Resource Manager reads")]
    [InlineData("an ApplyAzureChange write carries the version its read used")]
    [InlineData("one at a time")]
    [InlineData("from query results")]
    [InlineData("retrievedAtUtc")]
    [InlineData("Never delete resources")]
    [InlineData("approves in the UI")]
    [InlineData("GenerateScript directly")]
    [InlineData("only when the user explicitly requests it")]
    [InlineData("Never request, echo or store passwords")]
    [InlineData("ReportMaturityScore")]
    [InlineData("ReportMaturityScore requires evidenceCoverage for every dimension")]
    [InlineData("partial or none is unknown with score=null")]
    [InlineData("GenerateMaturityReport uses the stricter practiceEvidence rule for process capabilities")]
    [InlineData("request period totals with granularity None")]
    [InlineData("test every offered key against billed cost")]
    [InlineData("a Resource Graph tag count is inventory context, never billing evidence")]
    [InlineData("Disk Mount bills each VM a shared Premium SSD is mounted to")]
    [InlineData("location in~ (every Retail region, copied exactly from its result)")]
    [InlineData("A Retail region missing from those virtualMachines locations")]
    [InlineData("only an open region without a quota row needs GET /subscriptions/{id}/providers/Microsoft.Compute/locations/{region}/usages")]
    [InlineData("for every Retail region as url lines of one call, in the same response as the quota query")]
    [InlineData("so every Retail region is accounted for")]
    [InlineData("list it as a candidate with unknown quota, saying that the locations list omits it")]
    [InlineData("A budget answer gives the dates of the cycle its currentSpend covers")]
    [InlineData("a scan that finds none says no resource matched those conditions, never that no resource has a license setting")]
    [InlineData("Microsoft 365 subscription quantities come from Microsoft Graph GET /directory/subscriptions")]
    [InlineData("show totalLicenses as the subscription quantity, marking trial subscriptions, never as purchased or paid")]
    [InlineData("describe the Forecast sum by its own firstDate and lastDate")]
    [InlineData("An Azure license scan reads every license resource and every resource that carries a license setting instead of a hand-picked list of types")]
    [InlineData("Never intersect region lists from two responses by typing them into a query-only call")]
    [InlineData("each valid only for the scope and compute mode it was read at")]
    [InlineData("offered in a region needs no existing resource")]
    [InlineData("never carry to another, including a resource not yet created")]
    [InlineData("allocation is unverified without a documented signal")]
    [InlineData("a resource that does not exist makes its own quota not applicable, never zero")]
    [InlineData("never environment variables, app settings or secrets")]
    [InlineData("a response returned this turn shows its API's fields")]
    [InlineData("Microsoft.PolicyInsights/policyStates/latest/summarize` (no body)")]
    [InlineData("Microsoft.Advisor/recommendations?$filter=Category eq 'Cost'")]
    [InlineData("never compute a score total, maximum, percentage or average")]
    [InlineData("Sponsored_2016-01-01 (Microsoft Azure Sponsorship)")]
    [InlineData("the offer is unsupported, not zero spend or ingestion lag")]
    // Users on an unsupported offer (4 of 95 conversations) were told their spend was unknown and left there.
    [InlineData("offer once, in one short sentence, to analyze a cost or usage file the user uploads from any source")]
    [InlineData("name no portal or export for it that you have not verified")]
    [InlineData("The user's stated goal and constraints come first")]
    [InlineData("use its exact values and give a better practice as one note, never as a change")]
    [InlineData("Take names, regions, codes and values from the user or from a read, never from an example")]
    [InlineData("an identifier is copied exactly as returned, never shortened, numbered or relabelled")]
    [InlineData("when rows share a name the cell adds the parent's exact name in parentheses, even in a column layout the user specified")]
    [InlineData("an optional property it does not return is not set, so report its documented default")]
    [InlineData("ManagementPolicyNotFound")]
    [InlineData("A 403 from Azure means the user lacks an Azure role on that scope")]
    [InlineData("never send the user to App registrations to add permissions to this app")]
    [InlineData("microsoft_docs_search")]
    [InlineData("never tenant, resource, user or customer names, IDs or values")]
    [InlineData("never a round of its own for what the fetching call could compute")]
    // Calculation rounds that retyped figures from several calls were 17% of model time in production (October 2026).
    [InlineData("with combine when the answer totals, merges or compares their responses")]
    [InlineData("one QueryAzure call with one url line per subscription, the shared body and combine for the totals")]
    [InlineData("never whole tables, since repeating the request with query or combine recomputes many rows faster than retyping them")]
    // Guidance answers searched or read pages one round at a time.
    [InlineData("three products are three searches in the first response, never one now and another later")]
    [InlineData("directly with microsoft_docs_fetch instead of searching for them")]
    [InlineData("https://learn.microsoft.com/azure/cost-management-billing/costs/customize-cost-analysis-views")]
    // With the pages already read, 23 of 30 answers still searched the web for them (26 December 2026).
    [InlineData("your first response is only microsoft_docs_fetch calls, for these two Microsoft Learn pages")]
    [InlineData("These pages answer the whole question: once they have returned, your next response is the final answer")]
    [InlineData("your first response is only these reads. Once they have returned, your next response is the final answer")]
    [InlineData("never a third round, a reworded search, a page reached through another page's links")]
    [InlineData("A broad product overview is not enough to say a field is absent")]
    [InlineData("use \"unconfirmed\" only when the required source could not be read")]
    // A current Agent 365 inventory answer read Connected platforms but still labeled its stated AI Administrator and
    // platform-administrator duties unconfirmed (session evaluation, 20 November 2026).
    [InlineData("connect/sync duties come from the Connected platforms page")]
    [InlineData("governance from its agent roles/ownership page")]
    // Unrequested data files cost about a minute of writing each.
    [InlineData("offer the complete list as a file in a follow-up link")]
    [InlineData("a breakdown such as per model or by subscription is a table, not a file")]
    [InlineData("Treat \"inventory\", \"complete list\", \"all\" and a question asking which users")]
    [InlineData("Never finish with a top-N preview and a follow-up for a complete list that could be delivered now")]
    [InlineData("Deliver full-list intent in that turn while it fits the 5,000-row limit")]
    // Estate-wide savings questions were answered with per-VM ceilings without the requested total and ranking.
    [InlineData("A request for estate-wide, annual, total or by-SKU savings is incomplete")]
    [InlineData("A missing candidate keeps the estate total partial or unknown, never complete")]
    // A token-usage question spent four documentation rounds finding the Azure Monitor token metrics.
    [InlineData("metricnames=InputTokens,OutputTokens,TotalTokens&aggregation=Total&interval=FULL")]
    [InlineData("their dimensions are ApiName, Region, ModelDeploymentName, ModelName and ModelVersion, none per project")]
    // The token metrics name their dimensions in lowercase (modelname), so a query comparing "ModelName" found no model and
    // the agent re-read every account; per-project figures then took three rounds of Application Insights exploration.
    [InlineData("so compare dimension names with ToLower()")]
    [InlineData("the account's FoundryModelEstimatedCost metric (preview; estimated USD for Foundry models, not billed cost)")]
    [InlineData("AI billing modes are mutually exclusive inside one deployment or usage stream")]
    [InlineData("never add PTU capacity and token charges for the same deployment")]
    [InlineData("never apply a second rate to credits already covered")]
    [InlineData("only credits above the included allowance added as overage")]
    // A per-model token answer dropped an image model billed USD 296 and an audio model, so its rows missed the total.
    [InlineData("A breakdown of a stated total accounts for all of it")]
    [InlineData("For Azure cost, budget, inventory, tag and pricing answers, quote the reported retrieval time")]
    [InlineData("Documentation answers carry no retrieval time")]
    [InlineData("when they are not in your tool list, search with QueryAzure GET https://learn.microsoft.com/api/search")]
    // Thirty one-per-subscription cost queries made one session's first answer take 395 seconds.
    [InlineData("never a query per subscription, which the host runs one at a time")]
    [InlineData("not for Microsoft Customer Agreement or CSP subscriptions")]
    [InlineData("{\"usage\":{\"name\":\"UsageQuantity\",\"function\":\"Sum\"}}")]
    // A chargeback answer claimed 0% owner-tag coverage for 1 October to 10 November although its owner queries covered
    // only 1-10 October and 1-10 November (live gate, 10 November 2026).
    [InlineData("Report each key's billed coverage for exactly the dates checked")]
    [InlineData("one request per key per scope in the first round, identical dates and granularity for every key")]
    [InlineData("Exclude the intervening days of the prior month")]
    [InlineData("use the key covering more current cost for both periods, never add them")]
    // The agent inventory card asks what each step needs; 12 of its 22 answers wrote "eligible plan" or "appropriate
    // permissions" although the documentation they had read named the license, preview opt-in and admin role (Oct 2026).
    // Asking only to name each item left rows vague, and the quality report's judge wanted plan names in the rows and
    // unstated items marked, so the rule covers all three items in every row.
    [InlineData("a column for what a step needs covers the license, the preview opt-in and the admin role in every row")]
    // The cell word limit made the model trim a step's prerequisites (Global Secure Access, an Agent 365 license), which
    // the judge rejected as omissions (November 2026): the needs list is complete however long it is.
    [InlineData("as one list of every such item the sources you read give for that step, however long (the word limit above is for the other cells, so never drop an item to keep this cell short)")]
    [InlineData("\"none needed\" only where a source explicitly says so")]
    [InlineData("if a dedicated source is silent, write \"No additional <field> documented in the reviewed source\"")]
    [InlineData("never eligible plan, existing licenses or appropriate permissions")]
    // A tender needing a PDF got HTML without a word, and "execute the bash script" got a request to upload the script back.
    [InlineData("You cannot write PDF, Word or PowerPoint files or run a script")]
    [InlineData("say so in the first sentence and deliver the closest result yourself from data your tools read")]
    [InlineData("never claiming the format or the run")]
    // A statement with no question was repeated back as the whole answer.
    [InlineData("states a goal or capability instead of asking a question")]
    [InlineData("never repeat the message back")]
    // A request unrelated to the product (a recipe, the weather, the news) is declined without a tool call or a web search.
    [InlineData("completely unrelated to Azure, Microsoft 365, cloud spend or their tenant")]
    [InlineData("call no tool and do not search the web; politely decline in one sentence")]
    [InlineData("your purpose is to answer Azure, spend or tenant related questions")]
    // An idle-resource sweep dropped public IPs that had a publicIPPrefix, reported USD 0 and put the same filter in its
    // cleanup script. The prefix names where an address was allocated from, not an attachment (Azure REST API spec,
    // Microsoft.Network publicIpAddress.json: ipConfiguration "associated with the public IP address", publicIPPrefix
    // "should be allocated from").
    [InlineData("one is unattached when properties.ipConfiguration and properties.natGateway are both empty")]
    [InlineData("properties.publicIPPrefix only names the prefix it was allocated from and says nothing about attachment")]
    // The same sweep's other three conditions were left to the model, which tested an empty managedBy in some chats and
    // diskState in others (Azure REST API spec, DiskState; Learn, VM states and billing; the FinOps toolkit's UnattachedDisks
    // and StoppedVMs queries, which also leave out Site Recovery's replica disks).
    [InlineData("a managed disk is unattached when properties.diskState is Unattached")]
    [InlineData("except one whose tags contain ASR-ReplicaDisk or asrseeddisk, which Azure Site Recovery uses")]
    [InlineData("stopped but still billed for compute when its power state code is PowerState/stopped, never PowerState/deallocated, and unknown when the code is empty")]
    [InlineData("an App Service plan is empty when properties.numberOfSites is 0")]
    // Session evaluation of 107 conversations (November 2026). The agent-inventory card, a quarter of all points lost,
    // left its steps without a way to follow them and most of what they need unconfirmed after three page reads.
    [InlineData("up to five procedure pages in total for a table that states what each step needs")]
    // A later quality report put the links in citations after the table instead (the "link each source once" rule
    // pulled them out of the cells) and wrote "tenant permissions; licensing varies" for a step no source covered.
    [InlineData("In a table of steps, each step's tool cell is itself a link, [tool](url) inside the cell, to the Microsoft Learn page a search or fetch returned for that step")]
    [InlineData("that cell link is the page's citation, so the page needs no second link after the table, and a link after the table never replaces it")]
    [InlineData("nor any other phrase that names no license, opt-in or role (such as tenant permissions or licensing varies)")]
    // Even so, a later report's inventory answer linked nothing; the row format now sits in the documentation-question
    // workflow where the answer is planned, and a link counts as the cell's one value.
    [InlineData("A table of steps writes each step's tool as a link to the Learn page read for that step, in the tool cell itself: | 1. <step> | [<tool>](<that page's URL>) | <what to do> | License: <license>; Preview: <opt-in>; Role: <role> |")]
    [InlineData("the link is that cell's one value, and its URL does not count toward the cell's word limit")]
    // The best-value card reported Claude as having no published price: Claude models have no Retail Prices meter, and
    // Microsoft bills them at Anthropic's own rates (Learn, Claude Consumption Units billing in Microsoft Foundry).
    [InlineData("Claude (Anthropic) models are the one exception")]
    [InlineData("so they have no Retail Prices meter and are never reported as having no published price")]
    [InlineData("QueryAzure GET https://platform.claude.com/docs/en/about-claude/pricing in the same response as the price list")]
    [InlineData("US Data Zone Standard costs 1.1 times as much")]
    [InlineData("quote only Claude models that https://learn.microsoft.com/azure/foundry/foundry-models/concepts/claude-models lists")]
    // Cost Management answers a missing role with 401 RBACAccessDenied and Graph with 403; no answer named the remedy.
    [InlineData("A failed read's _access note says which role or permission grants that access and how the user gets it")]
    // A VM that cost USD 363 in a month was promised USD 309 a month from a 730-hour retail difference.
    [InlineData("A saving on an existing resource follows the hours it actually ran")]
    [InlineData("saves the actual cost of the meter whose rate changes times (1 - new rate / current rate)")]
    // Until 15 December 2026 the rule and the re-price eval's expectation priced the saving on the VM's whole cost,
    // because answers that re-priced only the compute meter (USD 2.77 of USD 12.39) had failed that expectation twice
    // (quality report, 10 November 2026). The rest of that cost was Microsoft Defender for Cloud, which a move to
    // another region does not change, so the saving exceeded the answer's own 730-hour ceiling, and the eval failed
    // again on 7 and 14 December.
    [InlineData("never the resource's whole cost: other charges billed to the same resource, such as Microsoft Defender for Cloud, software or data transfer, do not follow that rate")]
    [InlineData("group that cost query by ResourceId and MeterCategory, rank a VM by the sum of its rows and price its saving from its Virtual Machines rows alone")]
    // A question asking for monthly savings is answered from a whole month's cost, never from part of a month scaled up.
    [InlineData("a re-pricing question that asks for monthly figures and names no month reads the last complete calendar month")]
    [InlineData("a difference over 730 hours is only the ceiling for a resource that runs every hour of the month")]
    [InlineData("A reservation or savings plan priced from retail rates bills every hour of its term")]
    // A question asking for savings "using Azure retail pricing" got only the saving at the VM's actual October hours,
    // and the judge called the requested retail comparison missing; both figures are now given.
    [InlineData("give that retail saving whenever the user asks for retail pricing, and when the resource's actual pay-as-you-go cost was read, give the saving at its actual hours beside it")]
    [InlineData("without actual cost, say the retail saving assumes the resource runs all month")]
    // Advisor's reservation and savings plan estimates come from hourly usage over the lookback period, so the rule
    // above must not put a "runs all month" caveat on them (Microsoft Learn, Determine what reservation to purchase).
    [InlineData("Advisor's reservation and savings plan estimates already come from hourly usage over their lookbackPeriod")]
    // The quality report's reservation eval (November 2026) was rejected because "currently on pay-as-you-go" was never
    // read: the answer left reservation coverage unverified. Cost Management's PricingModel dimension returns OnDemand for
    // pay-as-you-go usage and Reservation, SavingsPlan or Spot otherwise.
    [InlineData("Which hours were pay-as-you-go is read, not assumed: make PricingModel one of that cost query's two grouping dimensions")]
    [InlineData("base the comparison on OnDemand rows only and state the coverage found")]
    // Cost Management's Query API answers timeframe TheLastMonth with 400 "currently not supported" (verified at
    // subscription scope with api-versions 2025-03-01 and 2026-08-01), although its reference lists the value; an idle
    // sweep's uncorrected TheLastMonth query failed the live gate on 10 November 2026.
    [InlineData("The service rejects timeframe TheLastMonth (\"timeframe TheLastMonth is currently not supported\") although the API reference lists it")]
    [InlineData("so the previous calendar month is timeframe Custom with timePeriod from its first day to its last day at T23:59:59Z")]
    // A French price comparison computed 20% on East US's price and called it 20% less than West Europe's (16.5%).
    [InlineData("a percentage difference is divided by the value the sentence measures it against (X% less than B divides by B, X% more than A by A), so word it with the base the query used")]
    // A newest-models answer twice put a wrong headline range above a correct table ("USD 0.30 to 2" over a 0.25 row):
    // the range was read by eye (live gate first runs, 10 November 2026).
    [InlineData("a range or an extreme in the headline (from lowest to highest, the cheapest, the largest) is Min and Max over exactly the rows the table shows, computed in the query that selected them, never read off the table by eye")]
    // A Crawl answer ordered Advisor's recommendations by impact, kept 15 of 22 and called one the largest saving; an idle
    // sweep that found nothing left its monthly waste "not estimated" (live gate first runs, 10 November 2026).
    [InlineData("by that measure itself before any rows are cut (never ordered by another field such as impact first and then truncated)")]
    [InlineData("A scan that succeeded and found no candidates (no idle, orphaned or unused resources of a kind) shows no waste of that kind: report its monthly waste as USD 0 for the categories scanned, with no price lookup, never as not estimated")]
    // The agent-inventory card (the most-asked start question, 13 conversations in one 30-day session evaluation,
    // mean score 7.0) kept vague "what to do" cells ("connect the providers", "fix ownerless entries") because the
    // general 10-word cell limit left no room for the concrete action a multi-part governance step needs.
    [InlineData("in a table of steps, the \"what to do\" cell is exempt from that limit exactly like the \"needs\" cell below")]
    [InlineData("name every concrete sub-action the step requires (which console or admin center, what to connect, register or create)")]
    // A follow-up link labeled "Download the full resource inventory" only queued a new turn; no file existed yet
    // (session evaluation, 12 November 2026).
    [InlineData("That link's label never says \"download\" or implies the file is already made")]
    [InlineData("word it as the action it actually takes, such as \"Generate the full list as a file\"")]
    // Advisor's newest stable API (2026-10-01), which the host picks for reads without api-version, also lists Completed
    // recommendations: a live read returned 15 New and 7 Completed cost recommendations where the previous version
    // returned the 15 open ones, and Resource Graph AdvisorResources shows the same split (12 November 2026).
    [InlineData("Microsoft.Advisor/recommendations?$filter=Category eq 'Cost' and RecommendationStatus eq 'New'")]
    [InlineData("also lists recommendations already Completed, Postponed or Dismissed (properties.recommendationStatus), which are not open savings")]
    [InlineData("keep only rows whose tostring(properties.recommendationStatus) is New")]
    [InlineData("Name the scopes checked and the filter (Cost, status New), and list unread scopes separately")]
    [InlineData("keep each estimate with its subscription and target (properties.resourceMetadata.resourceId or properties.impactedValue)")]
    [InlineData("never add overlapping recommendations or turn annual savings for each item into a total")]
    // The Copilot usage report supports only report version v2, whose periods are D7, D28, D90, D180 and ALL (Learn,
    // copilotReportRoot: getMicrosoft365CopilotUsageUserDetail); the prompt's D30 example was invalid.
    [InlineData("getMicrosoft365CopilotUsageUserDetail(period='D28')")]
    [InlineData("accepts periods D7, D28, D90, D180 and ALL, never D30")]
    [InlineData("A request for the last 30 days uses D90")]
    [InlineData("D28 covers only 28 days and leaves the requested window partial")]
    [InlineData("list the anonymized values returned rather than replacing those rows with \"unknown\"")]
    [InlineData("do not try to join them to directory users by list position")]
    [InlineData("one populated app or Last Activity Date is on or after the Report Refresh Date minus 29 days")]
    [InlineData("0 active days, 0 prompts and blank activity dates make it inactive for the whole 90-day source period")]
    [InlineData("When the report's rowCount equals consumedUnits (assigned seats)")]
    [InlineData("Report enabled and assigned seats as separate counts in every license answer")]
    // Foundry tags usage of models sold by Azure with an automatic project tag (preview), and bills CCU-billed Claude
    // under the Foundry resource without project attribution (Learn, Plan and manage costs for Microsoft Foundry;
    // Claude Consumption Units billing).
    [InlineData("Cost Management tags their usage automatically with the tag key project (preview)")]
    [InlineData("Claude's CCU charges are billed under the Foundry resource itself")]
    [InlineData("Where no project-tagged cost exists there is only an estimate")]
    // Learn's retirement schedule has no rows for the newest models; the ARM Models API dates every model version.
    [InlineData("Microsoft.CognitiveServices/locations/{region}/models: each model version's lifecycleStatus")]
    // Flex rows ('Flex Gl', 'Fl Gl') cost half the Std Gl rate in a live Retail Prices read (12 November 2026).
    [InlineData("Flex Gl or Fl Gl (Flex processing, published for only some models at half the Std Gl rate, never quoted as the Global Standard price)")]
    // Session evaluation of 143 conversations (December 2026). People who asked what licenses cost were told no price
    // exists although microsoft.com publishes the list prices; assignment and waste answers still claim no money.
    [InlineData("Claim no price, purchase or spend, except the public list price described under Licensing when the user asks what a license costs")]
    [InlineData("quote it with its commitment and market as the list price, never as what this tenant pays")]
    [InlineData("Questions about assignment, usage or waste alone get no list price")]
    // Documentation answers named Learn pages without a link to open.
    [InlineData("A documentation or web page used as a source is a link, [page title](url), to the URL read or returned this turn, never its name alone and never a page not read")]
    // The agent inventory left out the Agent 365 license and terms acceptance (Learn, agent-365-integration, setup steps)
    // and never merged the registry with the sources' own lists.
    [InlineData("Its setup steps name a license and an administrator who accepts the terms: both belong in that row's needs")]
    [InlineData("Give the merge a row of its own: one list with agent, platform, named owner and approval")]
    [InlineData("Read those rows with keepAs and give the report rowsFrom, so the file holds every row without retyping any")]
    // Session evaluation of 100 conversations (16 November 2026, production on 1e609ed):
    // A CSP tenant billed in EUR asked to rank reservation savings by VM size; the agent priced in USD, then refused to
    // rank and doubted coverage although its cost query already kept only OnDemand rows.
    [InlineData("OnDemand rows are exactly the hours no reservation or savings plan covered, so they need no further coverage check")]
    [InlineData("their rates are compared in the currency those cost rows carry")]
    // An 18-subscription assessment typed every subscription ID into each of ten Resource Graph bodies (about 25 written
    // tokens each) although its context listed the Tenant Root Group.
    [InlineData("send \"managementGroups\": [that last id segment], one per tenant: it covers every subscription under it, so no subscription IDs are typed")]
    [InlineData("resend a group-scoped query that is refused with that tenant's subscriptions")]
    [InlineData("also read the tenant's policy assignments, policy states and Advisor recommendations as PolicyResources and AdvisorResources queries")]
    // A top-five VM ranking queried one tenant's root management group although the context listed subscriptions of two tenants.
    [InlineData("A management group, the Tenant Root Group included, holds only subscriptions of its own tenant")]
    [InlineData("cover each tenant separately (another tenant's subscriptions are never under this tenant's groups) and name the tenants each total covers")]
    // "Which users haven't used Copilot?" showed 6 of 56 users, and an assessment named 2 of 4 Advisor cost findings.
    [InlineData("A question that asks which items match (which users, resources, VMs or recommendations) asks for every one of them")]
    [InlineData("names every finding category its reads returned, each with its count or amount in its own row or line")]
    // A commitment assessment opened with "The assessment is partial" although Advisor had returned large savings.
    [InlineData("opens with the largest finding or saving those reads support, with its amount and period")]
    [InlineData("never opens by calling the assessment partial, and never reports as unknown a figure a read returned")]
    [InlineData("it never withholds the card for the rest")]
    [InlineData("is only named in the detail when the other lines found what the dimension scores; when they found nothing the dimension is unknown, never 0")]
    // Two users asked for an Azure pricing calculator estimate or its exact Excel export, which no API creates.
    [InlineData("No API creates, saves or exports an Azure pricing calculator estimate")]
    [InlineData("a requested workbook is described as calculator-style, never as the calculator's own export")]
    // The best-value eval's first run left out a Claude preview model Microsoft Learn lists for Foundry.
    [InlineData("the preview models it lists included and marked preview")]
    // The gate's Copilot license case after the test tenant got a Microsoft 365 Copilot trial (18 November 2026): usage
    // reporting does not exist for that tenant, and trial seats carry no charge.
    [InlineData("say that the active count and which assigned users are inactive are unavailable because the tenant has no usage reporting")]
    [InlineData("seats of a trial subscription (GET /directory/subscriptions shows isTrial true for that SKU) are not charged while the trial lasts")]
    public void PromptKeepsHostInvariants(string phrase) =>
        Assert.Contains(phrase, Prompt, StringComparison.OrdinalIgnoreCase);

    // Four signed-out cost questions got a text-only "select Connect Azure" and no alternative.
    [Fact]
    public void ASignedOutTenantQuestionShowsTheConnectButtonAndOffersAnUpload()
    {
        var context = ChatEndpoints.ConnectionContext([], null, null);

        Assert.StartsWith("[CONTEXT: Azure NOT connected. Answer public questions freely", context);
        Assert.Contains("call QueryAzure once with GET /subscriptions, which sends nothing without a connection and shows the user a Connect Azure button", context);
        Assert.Contains("offer to analyze a cost or usage export they upload now instead", context);
        Assert.Contains("Do NOT refuse public questions", context);
        // Without a token that read is the host's own consent result, which the page shows as the Connect Azure button.
        using var actions = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(
            HttpHelper.ConsentActions(HttpHelper.TokenMissing("AzureToken", null, "azure"))));
        var action = Assert.Single(actions.RootElement.EnumerateArray());
        Assert.Equal("Connect Azure", action.GetProperty("label").GetString());
        Assert.Equal("/auth/microsoft?tier=base", action.GetProperty("href").GetString());
    }

    [Fact]
    public void PromptNoLongerSuggestsOneCostQueryPerScope() =>
        Assert.DoesNotContain("one cost query per scope", Prompt);

    [Fact]
    public void PromptNoLongerSuggestsAnUnsupportedCopilotReportPeriod() =>
        Assert.DoesNotContain("getMicrosoft365CopilotUsageUserDetail(period='D30')", Prompt);

    [Fact]
    public void PromptNoLongerOffersTheLastMonthAsACalendarPeriod() =>
        Assert.DoesNotContain("MonthToDate, TheLastMonth and Custom", Prompt);

    [Fact]
    public void PromptNoLongerPricesAMoveOnTheResourcesWholeCost() =>
        Assert.DoesNotContain("that actual cost is the resource's whole cost", Prompt);

    [Fact]
    public void ReservationCoverageAndSpendComeFromTheSameGroupedRows()
    {
        Assert.Contains("sum PreTaxCost, filter MeterCategory to Virtual Machines and group by ResourceId and PricingModel", Prompt);
        Assert.Contains("This needs no usage-hour count, second cost query or other period", Prompt);
        Assert.Contains("retailPrice covers the full reservationTerm", AzureQueryTools.ToolDescription);
        const string response = """
            HTTP 200 OK
            {"properties":{"columns":[{"name":"PreTaxCost"},{"name":"ResourceId"},{"name":"PricingModel"},{"name":"Currency"}],
            "rows":[[25,"vm-a","OnDemand","EUR"],[5,"vm-a","Reservation","EUR"],[8,"vm-b","Spot","EUR"]]}}
            """;
        var result = AzureQueryTools.Crop(response, "properties.rows", null, CancellationToken.None);
        Assert.Contains("\"PricingModel\":\"Reservation\"", result);
        Assert.Contains("\"PricingModel\":\"Spot\"", result);
        Assert.Contains("""{"PreTaxCost":25,"ResourceId":"vm-a","PricingModel":"OnDemand","Currency":"EUR"}""", result);
    }

    [Fact]
    public void CreditPricingNeedsMatchingUsageEvidenceBeforeChartingCoverage()
    {
        Assert.Contains("PricingModel=Credit", Prompt);
        Assert.Contains("no percentage or chart", Prompt);
        Assert.Contains("upload amortized usage for the same scope and dates", Prompt);
        Assert.Contains("Microsoft.Billing/billingProperty/default", AzureQueryTools.ToolDescription);
        Assert.Contains("properties.billingAccountAgreementType", AzureQueryTools.ToolDescription);
        Assert.Contains("MicrosoftOnlineServicesProgram", AzureQueryTools.ToolDescription);
        Assert.Contains("never EA or MCA", AzureQueryTools.ToolDescription);
        Assert.Contains("Microsoft.Consumption/usageDetails?metric=amortizedcost&$expand=properties/meterDetails", AzureQueryTools.ToolDescription);
        const string details = """
            HTTP 200 OK
            {"value":[{"properties":{"chargeType":"Usage","meterDetails":{"meterName":"VM"},"pricingModel":"On Demand","cost":8,"billingCurrency":"EUR"}},
                      {"properties":{"chargeType":"Purchase","cost":100,"billingCurrency":"EUR"}}],"complete":false}
            """;
        var result = AzureQueryTools.Crop(details,
            """value.Where(r => r.properties.chargeType == "Usage").Select(r => new { r.properties.meterDetails.meterName, r.properties.pricingModel, r.properties.cost, r.properties.billingCurrency })""",
            null, default);
        Assert.Contains("""{"meterName":"VM","pricingModel":"On Demand","cost":8,"billingCurrency":"EUR"}""", result);
        Assert.True(EvidenceInspector.Inspect(result).Partial);
    }

    // The reservation question names no period. Reading last calendar month's cost left VMs that run today without a
    // confirmed billing model, and the AI quality report rejected the answer (26 December 2026).
    [Fact]
    public void CurrentVmBillingIsReadFromTheLatestCharges()
    {
        Assert.Contains("When the question names no period, that is a Custom timePeriod of the last 30 completed UTC days, ending yesterday", Prompt);
        Assert.Contains("never read an earlier calendar month instead", Prompt);
        Assert.Contains("a running VM without a row in that period keeps its row and retail savings in the answer", Prompt);
        Assert.Contains("when the cost read succeeded and is complete, that no compute charge was returned for it in that period", Prompt);
        Assert.Contains("when the read was denied, failed or partial, or the offer has no Cost Management data, that limit instead", Prompt);
    }

    // The deployment gate failed a tag audit whose answer the judge accepted: its second call, in a round of its own,
    // was counted as a repeat of a result it already had (15 December 2026). Nothing told the model where a Resource
    // Graph response keeps its rows, so a query could not go out with the request.
    [Fact]
    public void AResourceGraphRequestComputesItsFiguresInTheCallThatFetchesTheRows()
    {
        const string example = "data.Sum(r => r.total ?? 0)";
        Assert.Contains(example, Prompt);
        Assert.Contains(example, AzureQueryTools.ToolDescription);
        Assert.Contains("rows already returned are never requested again to compute over them", Prompt);
        Assert.Contains("from one round of parallel queries, each computing its own percentages", Prompt);
        Assert.DoesNotContain("read a tag-key inventory only when", Prompt);

        // The documented shape is the service's default (resultFormat objectArray), so the example runs as written.
        const string response = """
            HTTP 200 OK
            {"totalRecords":2,"count":2,"data":[{"resourceGroup":"rg-a","total":3,"owner":1},{"resourceGroup":"rg-b","total":1,"owner":0}],"facets":[],"resultTruncated":"false"}
            """;
        Assert.EndsWith("Query result:\n4", AzureQueryTools.Crop(response, example, null, CancellationToken.None));
        Assert.EndsWith("Query result:\n25", AzureQueryTools.Crop(response,
            "Math.Round(100.0 * data.Sum(r => r.owner ?? 0) / data.Sum(r => r.total ?? 0), 1)", null, CancellationToken.None));
    }

    // The agent inventory card failed the AI quality report six times in a row once its expectation asked for the
    // licence the sources give, for unread sources by name and for a concrete owner procedure (15 December 2026).
    [Fact]
    public void APrerequisiteTableNamesTheProductsLicenceItsOwnersAndWhatWasNotChecked()
    {
        Assert.DoesNotContain("unconfirmed where no source states it", Prompt);
        Assert.Contains("A step done in a product needs that product's own license, opt-in and role as well", Prompt);
        Assert.Contains("is written as not checked, with that page's name", Prompt);
        Assert.Contains("in one closing note: what the pages read do not document, and the sources not checked, each by name", Prompt);
        Assert.Contains("the owners and sponsors of an agent identity in Microsoft Entra Agent ID", Prompt);
        Assert.Contains("the source administrator's concrete setup, the admin center connection steps, sync and verification", Prompt);
        Assert.Contains("read the relevant procedure URLs below directly with microsoft_docs_fetch", Prompt);
        Assert.Contains("filter Agents without owners, select a supported shared agent, Assign new owner, choose a person, Assign and recheck Owner", Prompt);
        Assert.Contains("Where neither assignment procedure applies, propose recording a responsible person against each source agent", Prompt);
        Assert.Contains("https://learn.microsoft.com/microsoft-agent-365/admin/agent-actions", Prompt);
        Assert.Contains("https://learn.microsoft.com/microsoft-agent-365/admin/agent-shadow-ai", Prompt);
    }

    // The card lost its majority again on 26 December 2026: no lookup asked for the pages that name the registry's,
    // Foundry's and Power Platform's roles and licences, and the row that merges the lists pointed back at the others.
    [Fact]
    public void TheAgentInventoryLooksUpEveryListsLicenceAndRoleAndEachRowNamesThem()
    {
        Assert.Contains("Agent 365 service description feature availability (its table gives the license of each admin center capability", Prompt);
        Assert.Contains("Agent Registry role needed to view all agents in the Microsoft 365 admin center", Prompt);
        Assert.Contains("Foundry Control Plane Fleet agent inventory RBAC role Foundry User", Prompt);
        Assert.Contains("Power Platform inventory access requirements and roles", Prompt);
        Assert.Contains("License: <list> <license>, <list> <license>; Preview: <list> <preview>; Role: <list> <role>, <list> <role>", Prompt);
        Assert.Contains("it never points to other steps, the requirements above or source access", Prompt);
        Assert.Contains("one name that is enough ends the part", Prompt);
    }

    [Fact]
    public void WebSearchIsOnByDefaultAndScopedToPublicNews()
    {
        Assert.True(AgentSessionFactory.DefaultWebSearch);
        var withSearch = AgentSessionFactory.Instructions(webSearch: true);
        Assert.StartsWith(Prompt, withSearch);
        Assert.Contains("never web-search a question those answer", withSearch);
        Assert.Contains("including Azure OpenAI and other Foundry model token prices", withSearch);
        Assert.Contains("Never web-search to confirm, cross-check or add background to evidence QueryAzure or the Microsoft Learn tools already returned", withSearch);
        Assert.Contains("read a page a search returned with microsoft_docs_fetch, never by opening it through web search", withSearch);
        Assert.Contains("Never web-search or open Microsoft documentation, pricing, API or API specification URLs (prices.azure.com", withSearch);
        Assert.Contains("github.com, api.github.com and raw.githubusercontent.com including the Azure/azure-rest-api-specs and microsoftgraph/msgraph-metadata repositories", withSearch);
        Assert.Contains("never web-search an API path, api-version or field name", withSearch);
        Assert.Contains("needs no web search at all: start it with QueryAzure", withSearch);
        Assert.Contains("These rules take precedence over any general instruction to browse for current information or to cite web results", withSearch);
        Assert.Contains("QueryAzure, microsoft_docs_search and microsoft_docs_fetch are themselves live web request tools", withSearch);
        Assert.Contains("already satisfies any instruction to use the web for current information, prices or citations", withSearch);
        Assert.Contains("a price it returned this turn is already up to date", withSearch);
        Assert.Contains("so an answer built from them needs no web citation", withSearch);
        Assert.Contains("A page microsoft_docs_fetch returned is already open and citable, and complete unless it ends with a note that it was cut", withSearch);
        Assert.Contains("only when a read failed, was cut or lacks a fact the user asked for, send one microsoft_docs_search for exactly that fact", withSearch);
        Assert.Contains("For such a question no web search, page open, site: search or verification call follows those reads", withSearch);
        Assert.Contains("documentation pages QueryAzure returned (such as docs.github.com), are final evidence", withSearch);
        Assert.Contains("web_search is never a calculator or unit converter (no \"calculator:\" queries)", withSearch);
        Assert.Contains("A question about the current or last billing period uses timeframe BillingMonthToDate or TheLastBillingMonth", Prompt);
        Assert.Contains("unitOfMeasure is '1K' on older token meters and '1M' on newer ones, so return per-1M rates from that same query as retailPrice * (unitOfMeasure == \"1K\" ? 1000 : 1), never with one fixed factor", Prompt);
        Assert.Contains("'Azure OpenAI GPT' followed by the generation number for each newer GPT generation", Prompt);
        Assert.Contains("x.meterName.ToLower().Contains(\"glbl\") in query and contains(tolower(meterName),'glbl') in $filter", Prompt);
        Assert.Contains("effectiveStartDate is when a price took effect, not when the model was released", Prompt);
        Assert.Contains("pick each family's newest models by the version in their meter or SKU names", Prompt);
        // Comparing versions across a family's lines dropped Claude Haiku (one release behind Opus and Sonnet) and named
        // another model best value (two of three runs, 26 December 2026).
        Assert.Contains("comparing versions only within one line", Prompt);
        Assert.Contains("the highest version of every line is newest and gets its own row", Prompt);
        Assert.Contains("a fast, priority or batch rate of a model is a price of that model, never a row of its own", Prompt);
        Assert.Contains("every current line of the family included", withSearch);
        // A newest-models answer listed one of the two GPT variants that share the highest version, and the judge called
        // the other one missing (live gate, 10 November 2026).
        Assert.Contains("every model that shares that version, such as two variants of one release, is newest too and gets its own row", Prompt);
        Assert.DoesNotContain("newest release by effectiveStartDate", Prompt);
        Assert.DoesNotContain("equals that family's latest date", Prompt);
        Assert.DoesNotContain("contains(meterName,", Prompt);
        Assert.Contains("Std Gl (Global Standard), Std DZ (Data Zone Standard), PP (Priority Processing)", Prompt);
        // The newest GPT release spells its output meters "Opt std Gl"; a case-sensitive "Std Gl" match left its output
        // price unknown in a best-value answer and dropped the model from a newest-models gate answer (November 2026).
        Assert.Contains("their case varies too (one release spells its output meters 'Opt std Gl'), so match them lowercased as well, x.meterName.ToLower().Contains(\"std gl\")", Prompt);
        Assert.Contains("whose retailPrice is per PTU for the whole reservationTerm even though unitOfMeasure reads '1/Hour'", Prompt);
        Assert.Contains("published model benchmarks and leaderboards (quality, speed, latency)", withSearch);
        Assert.Contains("Only when the user asks for model benchmarks, speed or latency, answer directly with no clarifying question", withSearch);
        Assert.Contains("one row per newest priced model of each requested family", withSearch);
        // Newer versions without an Azure price used to go in a sentence below the table and score dates in a grouped note.
        // Both were rebuilt by hand: 6 of 15 local answers left the newest DeepSeek release's score out, and two gave a
        // model another row's date (26 December 2026). Every score now sits in its model's own row with its date.
        Assert.Contains("one table in which each model is one row: name, score, the score's own date (undated when the source gives none), input and output price per 1M tokens", withSearch);
        Assert.Contains("one row for that model with its score, its date and the price the price list returned for it, or \"no Global Standard price\" when it returned none", withSearch);
        // The card asked for each company's newest scored model, which most boards cannot show: 35 local answers named two
        // different Meta models, by the page they had read. The highest-scored model can be read from any board.
        Assert.Contains("for each requested family whose highest-scored model on that board is not in the table yet", withSearch);
        Assert.Contains("Call a scored model without a price a maker's newest only when a read gives the release dates that show it", withSearch);
        // 20 of 27 local answers searched the whole web first, got articles, and searched again on the publisher's site.
        Assert.Contains("Limit that search with site: to the site of a benchmark publisher you know (search the whole web only when you know none)", withSearch);
        Assert.Contains("The text below the table repeats no row's date and lists no further models", withSearch);
        Assert.DoesNotContain("instead of adding rows", withSearch);
        // A crop returns only what it names, so it must also name the models the price list lacks.
        Assert.Contains("top_<brand> = lines.Where(l => l.ToLower().Contains(\"<brand in lowercase>\")).Take(15)", withSearch);
        // 35 of 38 local answers asked for the SKU name or unit beside every meter; the list passed 48 KB, was cut, and each
        // of the 35 read the prices again, a round one was rejected for (27 December 2026).
        Assert.Contains("grouped by productName with each meter's name, per-1M rate and effectiveStartDate and no other field", Prompt);
        Assert.Contains("(input, cached input and output, without the batch meters)", Prompt);
        // Two local answers said Meta's newer models had no Azure price after a query that kept only products named Llama.
        Assert.Contains("one maker can sell several brands (Meta: Llama and Muse)", Prompt);
        Assert.Contains("a tested brand without a Global Standard row has no Global Standard price, which says nothing about other deployment types, and an untested one is unchecked, never unpriced", Prompt);
        Assert.Contains("A Foundry model price, deployment-type, PTU, caching or cost-estimate question needs no web search", withSearch);
        Assert.Contains("never search the web or documentation to identify or name models, their availability or deployment types for a pricing question", Prompt);
        // A price answer once added "newer announced" models from release trackers that no returned evidence supported.
        Assert.Contains("a pricing answer names only models the price list returned, never a newer or announced version from search results or memory", Prompt);
        // A Global Standard answer quoted East US 2 rows, then told the user the rates were region-independent; the judge
        // rejected that unshown claim (live gate run 37756397255).
        Assert.Contains("quote eastus2 rows and name that region as the rows' source, without telling the user the rates apply to other regions", Prompt);
        // A budget answer gauged unfiltered subscription spend against the budget and called the budget's own currentSpend
        // "an older snapshot"; the judge rejected the comparison (live gate run 37772538434, attempt 2).
        Assert.Contains("Its currentSpend and forecastSpend are the service's own measure for the budget's scope, filter and period, so budget-versus-actual answers, risk calls and gauges use them", Prompt);
        Assert.Contains("never call either figure an older snapshot or a lagging copy of the other", Prompt);
        Assert.Contains("the Retail Prices API lists every priced model and deployment type except Claude's (see the Retail Prices API facts), and the answer names only the models it returned", withSearch);
        // A best-value pick named a winner by no stated measure, although a much cheaper scored model was in the table.
        Assert.Contains("score per USD of one blended per-1M price (3 input tokens to 1 output token unless the user gives a mix), computed in the query or combine that built the table", withSearch);
        // Two of 20 local answers showed a score of 34 but ranked it from an unrounded 34.15 (26 December 2026).
        Assert.Contains("from each score exactly as its row shows it (a score the row rounds is rounded before the calculation", withSearch);
        // A best-value pick rested on a rate Anthropic applies only to prompts up to a token length; above it the ranking
        // changed, and the judge called the omitted condition material (quality report first run, 10 November 2026).
        Assert.Contains("any condition the price source states for a rate (such as prompts up to a token length, above which a higher rate applies)", withSearch);
        // Asked for the winner above that length too, most of 24 local answers named one without reading the other models'
        // rates there, and one was rejected for it (26 December 2026). Told only to name no winner there, one answer said
        // its pick "is not a winner for longer prompts", which nothing had compared either (27 December 2026).
        Assert.Contains("the pick is stated for prompts within it, and this note says of longer prompts only that they were not compared, never that the pick wins or loses there", withSearch);
        // The best-value eval scored 2 of 6 requested models from a web search's page view, which the user and the judge
        // never see, while the same leaderboard read as a page held scores for 5 of them and showed the sixth has none.
        Assert.Contains("Then read at most one results page it found, with QueryAzure GET and never through web search", withSearch);
        Assert.Contains("a web search's own page view is not shown and can be partial), and take every figure from that read", withSearch);
        // Crops that tested a lone "4" returned 80 and more mixed rows, and answers then copied a neighbouring row's date or
        // called a scored model unscored (3 of 15 local best-value runs, 26 December 2026).
        Assert.Contains("into one object with one property per priced model, each holding only that model's own lines", withSearch);
        Assert.Contains("because a single digit such as \"4\" is in almost every line of a ranked board", withSearch);
        Assert.Contains("Copy each row from that model's own property", withSearch);
        // The cap-AI-spending eval stated a GitHub budget limit from a page it had only opened through web search, which the
        // user and the judge never see, while the page it did read never mentioned it (quality report, 16 November 2026).
        Assert.Contains("A web search only finds pages: the pages it opens and its result snippets are not shown to the user", withSearch);
        Assert.Contains("take every fact from those reads, and leave out, or name as unconfirmed, anything they do not state. Cite only pages read this turn", withSearch);
        Assert.DoesNotContain("Cite every fact taken from a web search", withSearch);
        // A best-value answer quoted a benchmark at an effort Foundry does not offer for that model (session evaluation,
        // 16 November 2026).
        Assert.Contains("at the highest reasoning effort the source lists for it among those Foundry offers for that model (when a read named them)", withSearch);
        // One of those answers then called a published score unavailable because its effort is not one Foundry offers.
        Assert.Contains("when the source has scored the model only at another effort, the row keeps that score and this note names the effort", withSearch);
        // The next report's best-value answer left two models unscored although the page it read scored them: the price
        // list shortens a tier to its initials and the leaderboard adds a release date, so names never matched exactly.
        Assert.Contains("so match them by family and version number, not spelling", withSearch);
        Assert.Contains("is the same model when that family has exactly one model with that version number on each side; the row keeps the price list's name and the note names each such match", withSearch);
        // A later answer read the source's chart page, whose text names models without their scores, and found 2 of 6;
        // its leaderboard page scores 5 of them in rows. It then searched again in a later round.
        Assert.Contains("Choose the leaderboard or table page on the benchmark publisher's own site, which lists every model it ranks in a row with its score, never an overview, chart or single-model page", withSearch);
        Assert.Contains("Make no second web search, because a requested model the publisher's leaderboard lists without a score has no published result there", withSearch);
        // The quality report on 16 November 2026 failed the best-value eval twice: the leaderboard the search found
        // answered with a human-verification page, and the no-second-search rule left 10 of 11 scores unknown.
        Assert.Contains("Only when that read shows no scores at all (a human-verification, sign-in or empty page)", withSearch);
        // The next report's first run read another site's nine-day-old copy of the leaderboard that held its top 25 of
        // 99 models, and left 7 of 11 requested models unscored; the publisher's own page, read the same way, scored 5 of
        // them, including its top-ranked model, which the copy did not list. The no-second-read rule gave it no way back.
        Assert.Contains("and never another site's copy of its results (a blog, news or aggregator page), which can hold only its top entries or be out of date", withSearch);
        Assert.Contains("or holds only part of the board (it says it lists the top entries, or fewer than the board ranks) and lacks a requested model, read the publisher's full leaderboard in the next round (its address from the search results or the page's own source link)", withSearch);
        Assert.Contains("or another independent source's leaderboard when the publisher's cannot be read", withSearch);
        Assert.Contains("Never search or open third-party price, calculator or comparison sites: they copy the Retail Prices API and are not evidence (Anthropic's own pricing page is not one of them", withSearch);
        Assert.Contains("so an abbreviation stays an abbreviation and is said to be one", Prompt);
        Assert.DoesNotContain("model benchmark", Prompt);
        Assert.Contains("Never search or open third-party price, calculator or comparison sites", withSearch);
        Assert.Contains("never research a caveat the question did not ask about", withSearch);
        Assert.Contains("an answer that cites no web source should have made no search", withSearch);
        Assert.Contains("Write each source as a Markdown link [title](url) in the answer text itself", withSearch);
        Assert.Contains("because citation markers are removed before the user sees the answer", withSearch);
        Assert.Equal(Prompt, AgentSessionFactory.Instructions(webSearch: false));
    }

    [Theory]
    [InlineData("GetCrawlMaturityEvidence")]
    [InlineData("CheckComputeFeasibility")]
    [InlineData("QueryCostsAcrossSubscriptions")]
    [InlineData("GetAzureRetailPricingBatch")]
    [InlineData("GetCopilotUsage")]
    [InlineData("GetTagCoverage")]
    [InlineData("GetChargebackReport")]
    [InlineData("DetectCostAnomalies")]
    [InlineData("FindIdleResources")]
    [InlineData("BulkAzureRequest")]
    [InlineData("QueryGraph")]
    [InlineData("QueryLogAnalytics")]
    [InlineData("GetAzureRetailPricing")]
    [InlineData("FetchPublicWebPage")]
    public void PromptDoesNotReferenceRemovedTools(string tool) =>
        Assert.DoesNotContain(tool, Prompt);

    [Fact]
    public void PublicFaqSubmissionRequiresAnExplicitUserRequest()
    {
        var tool = new FaqTools(new UserTokens { UserId = 101 }).Create().First();
        Assert.Contains("only when the user explicitly requests", tool.Description);
        Assert.Contains("Pending review is not publication", tool.Description);
    }

    [Fact]
    public void NextStepsNeverCostAModelRoundOfTheirOwn()
    {
        Assert.Contains("next steps never get a round of their own", Prompt);
        Assert.Contains("they render as buttons, so no tool call is needed for them", Prompt);
        Assert.Contains("after scoring call no other tool", Prompt);
        Assert.Contains("no GenerateDataReport unless the user asked for a file", Prompt);
        Assert.DoesNotContain("SuggestFollowUp", Prompt);

        // The link the prompt teaches must match the chip pattern ChatView.vue renders as a button.
        var link = System.Text.RegularExpressions.Regex.Match(Prompt, @"\[[^\]]+\]\(prompt:[^)]+\)");
        Assert.True(link.Success);
        Assert.Equal("[short label](prompt:complete next instruction)", link.Value);

        var score = new ScoreTools(new UserTokens { UserId = 101 }).Create().First();
        Assert.Equal("ReportMaturityScore", score.Name);
        Assert.Contains("never alongside QueryAzure calls, then answer with no further tool call", score.Description);
        Assert.DoesNotContain("SuggestFollowUp", score.Description);
        Assert.DoesNotContain("by itself", score.Description);
    }

    [Fact]
    public void GuidanceNamesModelFamiliesNeverAVersion()
    {
        // A hardcoded version ages and steers the agent away from the newest models in the price list.
        var azure = new AzureQueryTools(new UserTokens { UserId = 101 }).Create().First();
        foreach (var text in new[] { AgentSessionFactory.Instructions(webSearch: true), azure.Description })
            Assert.DoesNotMatch(
                @"(?i)\bgpt[- ]?\d|\b\d+(\.\d+)?-(sol|luna|astra|terra)\b|\b4o\b|\bgrok[- ]\d|\bdeepseek[- ]v?\d|\bllama[- ]\d|\bmistral[- ]\w+[- ]\d",
                text);
    }

    [Fact]
    public void AnswersStayShortPlainAndReadable()
    {
        Assert.Contains("Write for someone new to Azure", Prompt);
        Assert.Contains("about 50-100 words outside the visual", Prompt);
        Assert.Contains("never two sentences", Prompt);
        Assert.Contains("or more pages for detail the short answer will not show", Prompt);
        Assert.Contains("at most six rows and four columns unless the question asks for more items or metrics", Prompt);
        Assert.Contains("never pairs such as 2 / 4 or short / long", Prompt);
        Assert.Contains("never 2,762.5M or fractional tokens", Prompt);
        Assert.Contains("offer it as a follow-up link instead", Prompt);
        Assert.DoesNotContain("a / b / c", Prompt);
    }

    [Fact]
    public void QueryToolsPointAtAuthoritativeApiReferences()
    {
        var azure = new AzureQueryTools(new UserTokens { UserId = 101 }).Create().First();
        Assert.Equal("QueryAzure", azure.Name);
        Assert.Contains("azure-rest-api-specs", azure.Description);
        Assert.Contains("_apiVersion", azure.Description);
        Assert.Contains("GET /providers/{namespace}", azure.Description);
        Assert.Contains("learn.microsoft.com/graph", azure.Description);
        Assert.Contains("learn.microsoft.com/rest/api/cost-management/retail-prices", azure.Description);
        Assert.Contains("learn.microsoft.com/kusto", azure.Description);
        Assert.Contains("learn.microsoft.com/rest/api/storageservices", azure.Description);
        Assert.Contains("azure.status.microsoft", azure.Description);
        // Azure's pricing pages fill their tables in the browser, so five sessions read pages that held no prices.
        Assert.Contains("a GET returns placeholders ($-) instead of prices: take Azure prices from the Retail Prices API and pricing terms (what a price includes, how a meter bills) from Microsoft Learn, never from those pages", azure.Description);
        // An audited SQL estimate left out the log storage; the corrected agent then spent two rounds looking it up, and an
        // answer that applied the rule without a source was judged ungrounded, so one search goes with the first prices.
        Assert.Contains("bill the configured maximum data size plus 30 percent for the log file (500 GB of data bills 650 GB", azure.Description);
        Assert.Contains("send one microsoft_docs_search for SQL Database vCore data and log storage in the same response as the first price request", azure.Description);
        // Several url lines can be POSTs with one body, and combine totals their responses in the same call.
        Assert.Contains("all GET, or all POST with one body sent to each", azure.Description);
        Assert.Contains("combine instead runs once over all responses", azure.Description);
        // A judge failed an Advisor answer that called its complete list "pagination not reported": the host adds pagesRead
        // and complete only when a next link existed, so their absence means the one page was the whole list.
        Assert.Contains("a response with no pagesRead or complete had no next page, so its list is complete", azure.Description);
        // Learn's own search stays the fallback when its MCP tools are not available.
        Assert.Contains("only when those tools are not available, search https://learn.microsoft.com/api/search", azure.Description);
    }

    // The host takes ARM api-versions from ARM itself, so model-facing text never pins a dated one.
    [Fact]
    public void ModelFacingTextNamesNoDatedApiVersion()
    {
        var tokens = new UserTokens { UserId = 101 };
        Microsoft.Extensions.AI.AIFunction[] tools =
        [
            .. ChartTools.Create(), .. new HtmlPresentationTools(101).Create(), .. new ScriptTools(101).Create(),
            .. new MaturityReportTools(101).Create(), .. new AzureFinOps.Dashboard.Jobs.JobOutcomeTools(101).Create(), .. new ReportTools(101).Create(),
            .. new ScoreTools(tokens).Create(), .. new AzureQueryTools(tokens).Create(), .. new SavingsLedgerTools(tokens).Create(),
            .. new UploadedFileTools(tokens).Create(), .. new FaqTools(tokens).Create(),
        ];
        string[] texts =
        [
            AgentSessionFactory.Instructions(webSearch: true),
            AgentSessionFactory.Instructions(webSearch: false),
            AzureQueryTools.ValidateScopePrefix("/providers/Microsoft.CostManagement/query")!,
            AzureQueryTools.ValidateScopePrefix("/providers/Microsoft.Consumption/reservationSummaries")!,
            .. tools.Select(tool => tool.Name + ": " + tool.Description + tool.JsonSchema.GetRawText()),
        ];
        Assert.True(tools.Length > 10);
        Assert.All(texts, text => Assert.DoesNotMatch(@"api-version[= ]\d{4}-\d{2}-\d{2}", text));
    }

    // The spending-cap card searched for its sources afresh in every answer, and its table had no place for how a limit
    // is set, so rejected answers left out the settings API Management requires (AI quality report, 26 December 2026).
    [Theory]
    [InlineData("https://learn.microsoft.com/azure/cost-management-billing/costs/tutorial-acm-create-budgets")]
    [InlineData("https://learn.microsoft.com/azure/foundry/openai/how-to/quota")]
    [InlineData("https://learn.microsoft.com/azure/foundry/control-plane/how-to-enforce-limits-models")]
    [InlineData("https://docs.github.com/en/billing/how-tos/set-up-budgets")]
    [InlineData("every setting its page calls required")]
    public void SpendingLimitQuestionsReadTheirKnownPages(string rule) => Assert.Contains(rule, Prompt);

    [Fact]
    public void EachQuestionStatesTheSourcePreferenceOnlyWithWebSearch()
    {
        // The Responses API's own web search instructions outrank the system prompt and yield only to the user's message.
        Assert.Equal(AgentSessionFactory.WebSearchPreferences, AgentSessionFactory.PreferencesFor(webSearch: true));
        Assert.Null(AgentSessionFactory.PreferencesFor(webSearch: false));
        // So it speaks as the user: worded as an instruction, 14 of 60 signed-out documentation answers still searched.
        Assert.Contains("can return what I ask, I do not want you to browse or search the web", AgentSessionFactory.WebSearchPreferences);
        Assert.Contains("When I ask for recent public information they cannot return", AgentSessionFactory.WebSearchPreferences);
        // It is host text: never part of the question in the transcript, the conversation's title or a recap.
        var sent = $"[CONTEXT: Azure NOT connected.]\n{AgentSessionFactory.WebSearchPreferences}\n[TIME: 2026-12-27 10:00 UTC.]\nCan we cap AI spending?";
        Assert.Equal("Can we cap AI spending?", SessionEndpoints.VisibleUserText(sent));
        Assert.Equal("Can we cap AI spending?", SessionEndpoints.CleanSummary(sent));
    }

    [Fact]
    public void RoleAnswersSayWhereEachRoleIsAssigned()
    {
        // Fifteen of fifteen answers on Azure roles against Microsoft Entra roles gave the assignment scope of the first only.
        Assert.Contains("say for every role and role system it names where it is assigned", Prompt);
        Assert.Contains("name each other connected platform the reads list whose guide was not checked", Prompt);
    }
}
