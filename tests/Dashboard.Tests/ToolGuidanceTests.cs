using System.Text.Json;
using AzureFinOps.Dashboard.AI;
using AzureFinOps.Dashboard.AI.Tools;
using AzureFinOps.Dashboard.Auth;
using Microsoft.Extensions.AI;

namespace Dashboard.Tests;

public sealed class ToolGuidanceTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task CostQueriesRejectExcessGroupingBeforeDispatch(int dimensions)
    {
        const string path = "/subscriptions/11111111-1111-1111-1111-111111111111/providers/Microsoft.CostManagement/query?api-version=2026-08-01";
        var body = JsonSerializer.Serialize(new
        {
            dataset = new
            {
                grouping = new[] { "SubscriptionName", "ResourceGroupName", "ResourceId", "ServiceName" }
                    .Take(dimensions).Select(name => new { type = "Dimension", name })
            }
        });
        var tool = new AzureQueryTools(new UserTokens { UserId = 101, AzureToken = "synthetic-test-only" }).Create().First();
        var result = (await tool.InvokeAsync(new AIFunctionArguments { ["method"] = "POST", ["url"] = path, ["body"] = body }))!.ToString()!;
        Assert.Contains("at most two grouping dimensions", result);
        Assert.Contains("No request was sent", result);
    }

    [Fact]
    public void TwoGroupingDimensionsAreAccepted()
    {
        Assert.Null(AzureQueryTools.ValidateCostQueryBody("/providers/Microsoft.CostManagement/query", "{\"dataset\":{\"grouping\":[{\"type\":\"Dimension\",\"name\":\"ResourceId\"},{\"type\":\"Dimension\",\"name\":\"Meter\"}]}}"));
    }

    [Fact]
    public void LenientPostBodiesAreForwardedAsStrictJson()
    {
        var canonical = AzureQueryTools.CanonicalJsonBody("{\"type\":\"ActualCost\", // cost type\n\"dataset\":{\"granularity\":\"None\",},}");
        using var document = JsonDocument.Parse(canonical!);
        Assert.Equal("ActualCost", document.RootElement.GetProperty("type").GetString());
        Assert.Null(AzureQueryTools.ValidateCostQueryBody("/providers/Microsoft.CostManagement/query", canonical));
        Assert.Equal("{not json", AzureQueryTools.CanonicalJsonBody("{not json"));
    }

    [Theory]
    [InlineData("QueryAzure", null, "$filter")]
    [InlineData("QueryAzure", null, "look it up instead of guessing")]
    [InlineData("QueryAzure", null, "one at a time")]
    [InlineData("QueryAzure", null, "learn.microsoft.com/graph")]
    [InlineData("QueryAzure", null, "summarize")]
    [InlineData("QueryAzure", null, "prefix")]
    [InlineData("QueryAzure", null, "connectivityCheck from an existing VM")]
    [InlineData("QueryAzure", null, "OData")]
    [InlineData("QueryAzure", null, "pricesheet download")]
    [InlineData("QueryAzure", null, "read properties.nextLink before saying a meter has no negotiated rate")]
    [InlineData("QueryAzure", null, "not tenant-specific")]
    [InlineData("QueryAzure", null, "license-included pricing adds the tier's '- SQL License' product")]
    // The host now waits out a throttled cost query's cooldowns for up to five minutes instead of one retry.
    [InlineData("QueryAzure", null, "when the service throttles one it waits out each cooldown the service names and retries, for up to five minutes, while the user sees the countdown")]
    // A database comparison filtered rows on "flexible", dropped the 'Flex Server Storage' product and priced PostgreSQL
    // storage from a managed disk's P20 row instead, which the judge rejected (live gate, 10 November 2026).
    [InlineData("QueryAzure", null, "storage under 'Azure Database for PostgreSQL Flex Server Storage', meter 'Storage Data Stored' per GB-month")]
    [InlineData("QueryAzure", null, "never another service's (a managed disk's P-tier price is not a database's storage price)")]
    [InlineData("QueryAzure", null, "no documentation lookup or web search first")]
    [InlineData("QueryAzure", null, "Convert units in the same query that selects the rows")]
    [InlineData("QueryAzure", null, "returned rows carry priceType as type, so a query selects x.type, never x.priceType")]
    // A tenant billed in EUR got USD list prices beside its EUR actual cost, and the agent refused the requested savings
    // ranking (session evaluation, 16 November 2026); the API converts to the currency requested (Learn, Microsoft
    // Customer Agreement FAQ: How is Azure priced).
    [InlineData("QueryAzure", null, "then request the currency those rows carry (their Currency column)")]
    [InlineData("QueryAzure", null, "never compare, add or rank amounts in two currencies")]
    // A license answer filtered Resource Graph on a type that does not exist (microsoft.sql/virtualmachines), got zero rows
    // and reported that no SQL licensing resources existed (live gate, 27 October 2026).
    [InlineData("QueryAzure", null, "zero rows show absence only for a type name copied from returned data or a provider listing")]
    [InlineData("QueryAzure", "query", "LINQ")]
    [InlineData("QueryAzure", "url", "one per line")]
    [InlineData("QueryAzure", null, "Leave api-version out of reads")]
    [InlineData("QueryAzure", "url", "out of reads")]
    // A Crawl scorecard reported "Cost data exports" and "Cost alerts" as 0/Not Started from a single narrow check
    // (subscription-scope exports only; scheduledActions only, ignoring an enabled budget notification already read
    // for the budgets dimension), although the tenant had working ingestion/alerting through those other paths
    // (session evaluation, 12 November 2026). Management-group exports exist only for Enterprise Agreement (Learn,
    // Tutorial: Create and manage Cost Management exports), so that scope is read only for EA subscriptions.
    [InlineData("ReportMaturityScore", null, "its management groups only when the subscriptions are Enterprise Agreement (quotaId EnterpriseAgreement_2014-09-01; management-group exports exist for no other agreement, and hold usage only)")]
    [InlineData("ReportMaturityScore", null, "Score 0 only when every one of these lists was read and is empty")]
    [InlineData("ReportMaturityScore", null, "/providers/Microsoft.CostManagement/scheduledActions;")]
    [InlineData("ReportMaturityScore", null, "An enabled budget notification (read for the budgets dimension) is also a cost alert")]
    [InlineData("ReportMaturityScore", null, "without api-version (the host adds it)")]
    [InlineData("ReportMaturityScore", null, "with no provider, documentation or spec lookup first")]
    // A gate run's Crawl score left the guardrails dimension unknown although every policy read succeeded, because the
    // member definitions of a built-in security initiative were not read; the judge called the assessment incomplete.
    [InlineData("ReportMaturityScore", null, "Unknown is only for evidence that could not be read (a denied, failed or throttled read)")]
    [InlineData("ReportMaturityScore", null, "never unknown because more could have been read")]
    [InlineData("ReportMaturityScore", null, "evidenceCoverage=complete|partial|none")]
    [InlineData("ReportMaturityScore", null, "Only evidenceCoverage=complete may have status=observed")]
    [InlineData("ReportMaturityScore", "scores", "gpuCost")]
    [InlineData("ReportMaturityScore", null, "only when the complete meter check found no GPU rows")]
    // Users with hundreds of resource groups got no Crawl card at all: the tool forbade submitting while any resource
    // group's budgets were unread, and one QueryAzure call takes 50 url lines (session evaluation, December 2026).
    [InlineData("ReportMaturityScore", null, "one dimension left open never withholds the card for the rest")]
    [InlineData("ReportMaturityScore", null, "never a shortcut past a read you can still make, such as a custom policy set's members")]
    [InlineData("ReportMaturityScore", null, "when they all fit one call of 50 url lines, each resource group")]
    [InlineData("ReportMaturityScore", null, "or when a resource group is unread and no budget was found anywhere")]
    // One denied line in a multi-url read made whole Crawl dimensions unknown: a managed resource group's 401 hid the
    // subscription's own budget and enabled alerts, a billing account the user cannot see hid the exports, and one
    // deleted policy definition hid the others (session evaluation, December 2026).
    [InlineData("ReportMaturityScore", null, "the dimension is observed with evidenceCoverage=complete if the lines that succeeded found what it scores, and its detail names that scope")]
    // The other way round, a denied read must not become a score: another subscription's budget says nothing about the
    // one that was denied, and a central export can exist at a billing account that was.
    [InlineData("ReportMaturityScore", null, "one that stays unread makes it unknown (partial), whatever the others returned")]
    [InlineData("ReportMaturityScore", null, "if they found nothing it is unknown, never 0")]
    [InlineData("ReportMaturityScore", null, "with no export found at another scope the dimension is unknown (partial)")]
    [InlineData("ReportMaturityScore", null, "matters here only when no alert and no enabled notification was found")]
    [InlineData("ReportMaturityScore", null, "returns 404 PolicyDefinitionNotFound or PolicySetDefinitionNotFound is resolved")]
    [InlineData("ReportMaturityScore", null, "A built-in initiative (policy set) is classified by its own displayName")]
    [InlineData("ReportMaturityScore", null, "A custom initiative cannot be classified by a generic set name")]
    [InlineData("ReportMaturityScore", null, "read that assigned set definition's properties.policyDefinitions member policyDefinitionIds")]
    [InlineData("ReportMaturityScore", null, "Do not call the dimension complete, and do not score 0, until every member")]
    [InlineData("ApplyAzureChange", null, "only after they approve")]
    [InlineData("ApplyAzureChange", null, "with the api-version that read used (its _apiVersion.used when the host chose it)")]
    [InlineData("ApplyAzureChange", null, "GenerateScript")]
    [InlineData("QueryUploadedFile", "paramsJson", "filters")]
    [InlineData("GetSavingsLedger", "status", "filter")]
    [InlineData("GetSavingsLedger", "limit", "limit")]
    public void QueryGuidanceIsPresentInToolAndParameterSchemas(string toolName, string? parameterName, string guidance)
    {
        var tokens = new UserTokens { UserId = 101 };
        var tools = toolName switch
        {
            "QueryAzure" or "ApplyAzureChange" => new AzureQueryTools(tokens).Create(),
            "ReportMaturityScore" => new ScoreTools(tokens).Create(),
            "QueryUploadedFile" => new UploadedFileTools(tokens).Create(),
            "GetSavingsLedger" => new SavingsLedgerTools(tokens).Create(),
            _ => throw new InvalidOperationException("Unexpected query tool.")
        };
        var tool = tools.Single(candidate => candidate.Name == toolName);
        Assert.Contains(guidance, tool.Description, StringComparison.OrdinalIgnoreCase);
        if (parameterName is not null)
        {
            var parameter = tool.JsonSchema.GetProperty("properties").GetProperty(parameterName);
            Assert.Contains(guidance, parameter.GetProperty("description").GetString()!, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ScriptGuidanceRequiresCompleteCodeWithoutHostExecution()
    {
        var tool = new ScriptTools(101).Create().First();
        Assert.Contains("complete code", tool.Description);
        Assert.Contains("never executes", tool.Description);
        Assert.DoesNotContain("ONLY AFTER", tool.Description);
        var content = tool.JsonSchema.GetProperty("properties").GetProperty("scriptContent");
        Assert.Contains("complete executable", content.GetProperty("description").GetString()!);
        Assert.Contains("GenerateScript directly", AgentSessionFactory.SystemPrompt);
        // A script request cost a documentation and web lookup round before the script, and one answer linked an invented
        // sandbox path; the code is written from knowledge and the file is the card the UI shows.
        Assert.Contains("from knowledge, without searching documentation or the web for their syntax first", tool.Description);
        // A cleanup script read the REST API's totalRecords from az graph query, whose output is snake_case, and exited.
        Assert.Contains("{count, data, skip_token, total_records} in snake_case", tool.Description);
        // A script read two fields from a list query's TSV, which prints one value per line, so the second stayed empty.
        Assert.Contains("a JMESPath list ([a, b]) prints one value per line while an object ({a:a, b:b}) prints its values on one tab-separated line", tool.Description);
        // A storage account script asked for with six stated settings required jq and refused to run without it, a requirement
        // the user never stated (live gate, 27 October 2026).
        Assert.Contains("never jq, Python or another tool the user did not mention", tool.Description);
        // The gate failed a create-this-storage-account script that defaulted to a dry run and demanded a terminal and a confirmation.
        Assert.Contains("A script that only creates what the user explicitly asked for, with the settings they named, runs that request directly", tool.Description);
        Assert.Contains("never stop the script because such a tool is missing", tool.Description);
        // The live gate failed an idle-resource cleanup script whose stopped-VM recheck read statuses from
        // az vm get-instance-view, which prints the whole VM with them under instanceView; three other rechecks guessed
        // right, so each such slip had been patched with one more command fact (16 November 2026).
        Assert.Contains("A cleanup or remediation script finds and rechecks its targets with the requests that found them this turn, reading fields at the paths their responses showed", tool.Description);
        Assert.Contains("use a command-specific selector only for a field this description names or a response this turn showed: a guessed path fails when the script runs", tool.Description);
        Assert.Contains("only the requested CLI and the user's sign-in; no jq or other extra tools", content.GetProperty("description").GetString()!);
        Assert.Contains("appears to the user as a download card below the answer: refer to it in words and never write a link or file path to it",
            AgentSessionFactory.SystemPrompt);
    }

    [Fact]
    public void ScriptDeliveryIsOnlyAProposedSavingsAction()
    {
        var tool = new SavingsLedgerTools(new UserTokens { UserId = 101 }).Create()
            .Single(candidate => candidate.Name == "RecordSavingsAction");
        Assert.Contains("proposed, not executed", tool.Description);
        var status = tool.JsonSchema.GetProperty("properties").GetProperty("status");
        Assert.Contains("generation alone is never execution", status.GetProperty("description").GetString()!);
        Assert.Contains("A generated script is not an executed change", AgentSessionFactory.SystemPrompt);
    }

    [Theory]
    [InlineData("RenderChart", "data", "scoped")]
    [InlineData("RenderAdvancedChart", "options", "scoped")]
    [InlineData("GenerateDataReport", "dataJson", "sourceRowCount")]
    [InlineData("GenerateHtmlPresentation", "slidesJson", "scope")]
    [InlineData("GenerateMaturityReport", "reportJson", "source aggregates")]
    [InlineData("ReportJobOutcome", "summary", "scope")]
    public void OutputToolsDescribeBoundedEvidenceInputs(string toolName, string parameterName, string guidance)
    {
        var tools = toolName switch
        {
            "RenderChart" or "RenderAdvancedChart" => ChartTools.Create(),
            "GenerateDataReport" => new ReportTools(101).Create(),
            "GenerateHtmlPresentation" => new HtmlPresentationTools(101).Create(),
            "GenerateMaturityReport" => new MaturityReportTools(101).Create(),
            "ReportJobOutcome" => new AzureFinOps.Dashboard.Jobs.JobOutcomeTools(101).Create(),
            _ => throw new InvalidOperationException("Unexpected output tool.")
        };
        var tool = tools.Single(candidate => candidate.Name == toolName);
        Assert.Contains(guidance, tool.Description, StringComparison.OrdinalIgnoreCase);
        var parameter = tool.JsonSchema.GetProperty("properties").GetProperty(parameterName);
        Assert.Contains(guidance, parameter.GetProperty("description").GetString()!, StringComparison.OrdinalIgnoreCase);
    }

    // The assessment report eval delivered a grounded report whose summary and answer named no overall stage or urgent
    // actions, because only the capabilities were required (quality report, 16 November 2026).
    [Fact]
    public void MaturityReportRequiresItsVerdict()
    {
        var tool = new MaturityReportTools(101).Create().Single();
        Assert.Contains("THE VERDICT is the assessment's main result, so it is REQUIRED", tool.Description);
        Assert.Contains("Your answer in the chat opens with the same verdict, the overall stage and the most urgent actions", tool.Description);
        var report = tool.JsonSchema.GetProperty("properties").GetProperty("reportJson").GetProperty("description").GetString()!;
        Assert.Contains("'capabilities', 'overall' (at least its stage and counts), 'executiveSummary' and 'priorityActions' are required", report);
    }

    [Fact]
    public void MaturityReportRequiresDirectEvidenceForProcessScoresAndStaysCompact()
    {
        var tool = new MaturityReportTools(101).Create().Single();

        Assert.Contains("a non-null score requires a nonempty practiceEvidence array", tool.Description);
        Assert.Contains("host fills a capability's canonical domain, stage and Crawl/Walk/Run definitions", tool.Description);
        var report = tool.JsonSchema.GetProperty("properties").GetProperty("reportJson").GetProperty("description").GetString()!;
        Assert.Contains("Omit a capability's domain, stage and definitions", report);
        Assert.Contains("scored process capability requires practiceEvidence with direct evidence", report);
    }

    [Fact]
    public void ReportToolTreatsInventoryAsFullReportIntent()
    {
        var tool = new ReportTools(101).Create().Single(candidate => candidate.Name == "GenerateDataReport");

        Assert.Contains("an inventory, complete list, or question asking which users/resources/VMs/recommendations match is full-report intent", tool.Description);
        Assert.Contains("must not end as a top-N preview", tool.Description);
    }

    [Fact]
    public void ReportToolNeedsNoSourceRowCountForTextTheModelWrote()
    {
        // A proposal written as report rows was rejected whole because the model miscounted its own paragraphs, and the
        // 16,000-token document had to be written again (142 s).
        var tool = new ReportTools(101).Create().Single(candidate => candidate.Name == "GenerateDataReport");
        Assert.Contains("leave sourceRowCount out", tool.Description);
        Assert.Contains("must be written again", tool.Description);
        var data = tool.JsonSchema.GetProperty("properties").GetProperty("dataJson").GetProperty("description").GetString()!;
        Assert.Contains("sourceRowCount:number (optional)", data);
        Assert.Contains("left out for authored text", data);
    }

    [Fact]
    public void ReportToolDrawsRequestedGraphsFromTheSheetRows()
    {
        // A report asked for sections with explanations and graphs came back as tables only, with the one chart outside the
        // document (session evaluation, 16 November 2026).
        var tool = new ReportTools(101).Create().Single(candidate => candidate.Name == "GenerateDataReport");
        Assert.Contains("a chart drawn from that sheet's own rows", tool.Description);
        Assert.Contains("the document needs no RenderChart", tool.Description);
        var data = tool.JsonSchema.GetProperty("properties").GetProperty("dataJson").GetProperty("description").GetString()!;
        Assert.Contains("text (optional)", data);
        Assert.Contains("chart (optional): {type, label, values:[string], title}", data);
    }
}