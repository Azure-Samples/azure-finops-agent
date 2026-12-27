using System.Text.Json;
using System.Text.Json.Nodes;
using AzureFinOps.Dashboard.AI.Tools;
using AzureFinOps.Dashboard.Infrastructure;

namespace Dashboard.Tests;

public sealed class JsonQueryTests
{
    private const string Vms = """
        {"value":[
          {"name":"vm-a","location":"eastus","tags":{"env":"prod"},"properties":{"hardwareProfile":{"vmSize":"Standard_D4s_v5"}},"cost":12.5},
          {"name":"vm-b","location":"westus","tags":{},"properties":{"hardwareProfile":{"vmSize":"Standard_D2s_v5"}},"cost":null},
          {"name":"vm-c","location":"eastus","properties":{"hardwareProfile":{"vmSize":"Standard_D4s_v5"}},"cost":7.25}
        ],"nextLink":"https://management.azure.com/next"}
        """;

    private static string Run(string body, string query, int maxCharacters = 48 * 1024) =>
        JsonQuery.Evaluate(JsonQuery.Parse(body), query, maxCharacters, CancellationToken.None).Json;

    [Fact]
    public void SchemaShowsTheInferredShapeWithAStarterExpression()
    {
        var schema = JsonQuery.Schema(JsonQuery.Parse(Vms));

        Assert.StartsWith("it: ", schema);
        Assert.Contains("value: ", schema);
        Assert.Contains("vmSize", schema);
        Assert.Contains("tags", schema);
        Assert.Contains("nextLink", schema);
        Assert.Contains("\nExample: ", schema);
    }

    [Fact]
    public void CSharpProjectionsFiltersAndAggregatesRun()
    {
        Assert.Equal("""[{"name":"vm-a","size":"Standard_D4s_v5"},{"name":"vm-c","size":"Standard_D4s_v5"}]""",
            Run(Vms, "value.Where(x => x.location == \"eastus\").Select(x => new { x.name, size = x.properties.hardwareProfile.vmSize }).OrderBy(x => x.name)"));
        Assert.Equal("19.75", Run(Vms, "value.Sum(x => x.cost ?? 0)"));
        Assert.Equal("""[{"size":"Standard_D4s_v5","count":2,"total":19.75},{"size":"Standard_D2s_v5","count":1,"total":0}]""",
            Run(Vms, "value.GroupBy(x => x.properties.hardwareProfile.vmSize).Select(g => new { size = g.Key, count = g.Count(), total = g.Sum(x => x.cost ?? 0) }).OrderByDescending(x => x.count)"));
        Assert.Equal("""["prod",null,null]""", Run(Vms, "value.Select(x => x.tags != null && x.tags.ContainsKey(\"env\") ? x.tags[\"env\"] : null)"));
        Assert.Equal("3", Run(Vms, "value.Select(x => root.value.Count()).First()"));
    }

    [Fact]
    public void ANegatedTestComparedWithFalseIsRejectedWithBothIntendedForms()
    {
        const string meters = """{"Items":[{"meterName":"gpt-4o-0806-Inp-glbl Tokens"},{"meterName":"gpt-4o-mini-0718-Inp-glbl Tokens"}]}""";
        var trap = "Items.Where(x => x.meterName.Contains(\"gpt-4o\") && !x.meterName.ToLower().Contains(\"mini\") == false).Select(x => x.meterName)";
        var error = Assert.Throws<ArgumentException>(() => Run(meters, trap));
        Assert.Contains("cancels the ! and keeps only the rows where x.meterName.ToLower().Contains(\"mini\") is true", error.Message);
        Assert.Contains("!x.meterName.ToLower().Contains(\"mini\") to drop them", error.Message);
        Assert.NotNull(JsonQuery.CancelledNegation("value.Where(x => !(x.name.StartsWith(\"a\")) == false)"));
        Assert.NotNull(JsonQuery.CancelledNegation("value.Where(x => !x.tags.ContainsKey(\"env\") != true)"));

        foreach (var allowed in new[]
        {
            "Items.Where(x => !x.meterName.Contains(\"mini\")).Select(x => x.meterName)",
            "Items.Where(x => !x.meterName.Contains(\"mini\") == true)",
            "value.Where(x => !x.enabled == true)",
            "value.Where(x => x.enabled == false && x.name != \"a\")",
            "value.Where(x => x.name.Contains(\"a\") != false)",
        })
            Assert.Null(JsonQuery.CancelledNegation(allowed));
        Assert.Equal("""["gpt-4o-0806-Inp-glbl Tokens"]""",
            Run(meters, "Items.Where(x => !x.meterName.Contains(\"mini\")).Select(x => x.meterName)"));
        Assert.Contains("a negated test compared with false cancels the ! and keeps exactly the rows it meant to drop, so the host rejects it before sending", AzureQueryTools.ToolDescription);
    }

    [Fact]
    public void ColumnRowTablesAndTextBecomeQueryableRows()
    {
        const string cost = """{"properties":{"columns":[{"name":"PreTaxCost","type":"Number"},{"name":"ResourceGroup","type":"String"}],"rows":[[1.5,"a"],[2.5,"b"]]}}""";
        Assert.Equal("""["b"]""", Run(cost, "properties.rows.Where(r => r.PreTaxCost > 2).Select(r => r.ResourceGroup)"));
        Assert.Equal("""["beta"]""", Run("alpha\nbeta\n", "lines.Where(x => x.StartsWith(\"b\"))"));
        Assert.Equal("2", Run("""[{"a":1},{"a":2}]""", "Max(x => x.a)"));
    }

    // The benchmark rule's crop: each model's own lines under its own name, an empty list where the page has none, and each
    // family's first lines, which keep the score and date of a newer version that has no price row.
    [Fact]
    public void ALeaderboardCropKeepsEachModelsOwnLines()
    {
        const string board = "1 | Model A 5.6 | 87.2 | 2026-12-21\n2 | Model C 4.1 1214 | 64.6 | 2026-12-23\n4 | Model B 6.3 | 80.9 | 2026-12-11\n9 | Model B 5.4 | 61.0 | 2026-04-01\n";
        Assert.Equal("""{"a":["1 | Model A 5.6 | 87.2 | 2026-12-21"],"b":["4 | Model B 6.3 | 80.9 | 2026-12-11"],"c":[],"newest_c":["2 | Model C 4.1 1214 | 64.6 | 2026-12-23"]}""",
            Run(board, """
                new { a = lines.Where(l => l.ToLower().Contains("model a 5.6")).Take(8),
                      b = lines.Where(l => l.ToLower().Contains("model b 6.3")).Take(8),
                      c = lines.Where(l => l.ToLower().Contains("model c 4.1 1017")).Take(8),
                      newest_c = lines.Where(l => l.ToLower().Contains("model c")).Take(8) }
                """));
    }

    // A leaderboard read asks for one list per model. Over the cap, whole lists used to be emptied while others stayed whole
    // ("newest_muse shows 0 of 12 items" on a live board, 27 December 2026), so which model lost its score was chance.
    [Fact]
    public void AnOversizedResultKeepsTheFirstRowsOfEveryList()
    {
        var board = string.Concat(Enumerable.Range(1, 6).Select(brand => $"Brand {brand} newest | {brand}0\n"
            + string.Concat(Enumerable.Range(1, 9).Select(row => $"name: Brand {brand} record {row}; {new string('x', brand * 100)}\n"))));
        var query = "new { " + string.Join(", ", Enumerable.Range(1, 6).Select(brand => $"b{brand} = lines.Where(l => l.Contains(\"Brand {brand}\")).Take(15)")) + " }";
        var (json, note) = JsonQuery.Evaluate(JsonQuery.Parse(board), query, 8 * 1024, CancellationToken.None);

        Assert.InRange(json.Length, 7 * 1024, 8 * 1024);
        var lists = JsonNode.Parse(json)!.AsObject();
        for (var brand = 1; brand <= 6; brand++)
            Assert.Equal($"Brand {brand} newest | {brand}0", lists[$"b{brand}"]![0]!.GetValue<string>());
        // The shortest list fits its share whole and is not mentioned; the longest is cut and named.
        Assert.Equal(10, lists["b1"]!.AsArray().Count);
        Assert.DoesNotContain("result.b1 ", note);
        Assert.Contains("result.b6 shows ", note);
    }

    // Lists of (count, length) strings at the 8 KB cap, and how many of each remain.
    [Theory]
    [InlineData(10, 1000, 1, 6000, 2, 1)] // One long row is kept beside two of ten shorter ones, not dropped for five of them.
    [InlineData(1, 8190, 1, 8175, 0, 1)] // The remaining row fills the cap exactly: an emptied list leaves no comma.
    [InlineData(1, 8190, 1, 8176, 0, 0)] // One character more and neither fits; the note says so instead of an error.
    [InlineData(1, 8174, 1, 8174, 1, 0)] // Only one of two equal rows fits, so it is kept rather than neither.
    public void AnOversizedResultKeepsWhatFits(int a, int aLength, int b, int bLength, int aKept, int bKept)
    {
        var body = JsonSerializer.Serialize(new { a = Enumerable.Repeat(new string('x', aLength), a), b = Enumerable.Repeat(new string('y', bLength), b) });
        var (json, note) = JsonQuery.Evaluate(JsonQuery.Parse(body), "new { a, b }", 8 * 1024, CancellationToken.None);

        Assert.InRange(json.Length, 1, 8 * 1024);
        var lists = JsonNode.Parse(json)!.AsObject();
        Assert.Equal((aKept, bKept), (lists["a"]!.AsArray().Count, lists["b"]!.AsArray().Count));
        Assert.Contains(" shows ", note);
    }

    // Two local best-value answers lost a ")" in their last calculation (26 December 2026). The error blamed the first name
    // ("No property or field 'a' exists ... read its members by key"), and one of them gave up on the figure.
    [Theory]
    [InlineData("new { a = Math.Round(1.0 / 4.0, 2), b = Math.Round(3.0 / 2.0, c = Math.Round(5.0 / 2.0, 2) }", "the ( at character 51 has no ) before the } at character 92: …(1.0 / 4.0, 2), b = Math.Round⟨here⟩(3.0 / 2.0, c = Math.Round(5.0…")]
    [InlineData("new { a = 1, b = 2", "the { at character 5 has no }")]
    [InlineData("new { a = (1.0 + 2.0)), b = 2 }", "the ) at character 22 closes nothing")]
    [InlineData("new { a = \"(\", b = \"open }", "the \" at character 20 is never closed")]
    public void AnUnbalancedQueryNamesItsBracket(string query, string expected)
    {
        var result = AzureQueryTools.Calculate(query, CancellationToken.None);
        Assert.Contains(expected, result);
        Assert.EndsWith("Correct the expression and send it again.", result);
        Assert.Contains(expected, Assert.Throws<ArgumentException>(() => Run("""{"value":[{"a":1}]}""", query)).Message);
    }

    // Brackets and quotes inside text are not the query's own, so another mistake keeps its own message.
    [Theory]
    [InlineData("""new { a = ")", b = "it's (", c = nothing(1) }""")]
    [InlineData("""new { a = "a \" (", c = nothing(1) }""")]
    public void ABracketInsideTextIsNotUnbalanced(string query) => Assert.Null(JsonQuery.Unbalanced(query));

    // Two local best-value answers said a maker's newer models had no Azure price although the query had kept only
    // products named after its older brand. Testing the brand on both names also finds it under another product.
    [Fact]
    public void APriceQueryFindsABrandInTheProductOrTheMeterName()
    {
        const string prices = """{"Items":[{"productName":"Azure Llama Models","meterName":"4 Maverick Inp glbl Tokens"},{"productName":"FT Models","meterName":"Muse Glimmer Sample Gl 1M Tokens"},{"productName":"Azure Phi Models","meterName":"Phi 5 Inp glbl Tokens"}]}""";
        Assert.Equal("""["4 Maverick Inp glbl Tokens","Muse Glimmer Sample Gl 1M Tokens"]""",
            Run(prices, """Items.Where(x => (x.productName + " " + x.meterName).ToLower().Contains("llama") || (x.productName + " " + x.meterName).ToLower().Contains("muse")).Select(x => x.meterName)"""));
    }

    // 18 November 2026: an assessment read a TagKey grouping's r.CostCenter, which no row has, as null and reported the
    // month's cost as untagged; the rows carry the tag in TagKey and TagValue. A table's rows hold exactly its columns.
    [Fact]
    public void AColumnATableLacksFailsNamingItsColumnsInsteadOfReadingAsNull()
    {
        const string byTag = """{"properties":{"columns":[{"name":"PreTaxCost","type":"Number"},{"name":"TagKey","type":"String"},{"name":"TagValue","type":"String"},{"name":"Currency","type":"String"}],"rows":[[1313.58,"costcenter","","USD"]]}}""";

        var error = Assert.Throws<ArgumentException>(() =>
            Run(byTag, "new { groups = properties.rows.Select(r => new { r.CostCenter, r.Currency, cost = Math.Round(r.PreTaxCost ?? 0, 2) }) }"));

        Assert.Contains("'CostCenter'", error.Message);
        Assert.Contains("Each row of this table holds exactly its columns: PreTaxCost, TagKey, TagValue, Currency", error.Message);
        Assert.Equal("""[{"TagKey":"costcenter","TagValue":"","cost":1313.58}]""",
            Run(byTag, "properties.rows.Select(r => new { r.TagKey, r.TagValue, cost = Math.Round(r.PreTaxCost ?? 0, 2) })"));
    }

    // An observed page search tried IndexOf and an indexed Select, then refetched the page to bisect Skip/Take ranges.
    [Theory]
    [InlineData("lines.IndexOf(\"WS2 plan\")")]
    [InlineData("lines.FindIndex(l => l.Contains(\"WS2\"))")]
    [InlineData("lines.Select((l, i) => new { l, i }).Where(x => x.l.Contains(\"WS2\"))")]
    public void LinePositionSearchesNameTheSingleCallIdiom(string query)
    {
        const string page = "intro\n \nWS2 plan\n2 vCPU\n7 GiB\nend\n";
        var error = Assert.ThrowsAny<ArgumentException>(() => Run(page, query));

        Assert.Contains("lines.TakeWhile(l => !l.Contains(\"WS2\")).Count()", error.Message);
        Assert.Contains("lines.SkipWhile(l => !l.Contains(\"WS2\")).Take(60)", error.Message);
        Assert.Equal("""{"at":2,"section":["WS2 plan","2 vCPU","7 GiB"]}""",
            Run(page, "new { at = lines.TakeWhile(l => !l.Contains(\"WS2\")).Count(), section = lines.SkipWhile(l => !l.Contains(\"WS2\")).Take(3) }"));
    }

    [Theory]
    [InlineData("new { a = 1, b = \"x = y\" }", "new ((1) as a, (\"x = y\") as b)")]
    [InlineData("value.Select(x => new { x.name })", "value.Select(x => new (x.name))")]
    [InlineData("new { outer = new { inner = 1 } }", "new ((new ((1) as inner)) as outer)")]
    public void CSharpAnonymousObjectsAreRewrittenToDynamicLinq(string csharp, string dynamic) =>
        Assert.Equal(dynamic, JsonQuery.Projections(csharp));

    // A Crawl maturity run failed twice on "(double?)null" in a ternary: Dynamic LINQ spells casts double?(null).
    [Theory]
    [InlineData("x.a > 0 ? 1.0 : (double?)null", "x.a > 0 ? 1.0 : double?(null)")]
    [InlineData("(int) (x.a ?? 0) * 10", "int((x.a ?? 0)) * 10")]
    [InlineData("(double)x.properties.rows.Sum(r => r.c) / 2", "double(x.properties.rows.Sum(r => r.c)) / 2")]
    [InlineData("(decimal?)x?.a ?? 0", "decimal?(x?.a) ?? 0")]
    [InlineData("(long)-x.a", "long(-x.a)")]
    [InlineData("new { s = \"(double)x\", v = (double?)null }", "new ((\"(double)x\") as s, (double?(null)) as v)")]
    [InlineData("(x.a) * (double)2.5", "(x.a) * double(2.5)")]
    [InlineData("(name) == \"a\"", "(name) == \"a\"")]
    public void CSharpNumericCastsAreRewrittenToDynamicLinq(string csharp, string dynamic) =>
        Assert.Equal(dynamic, JsonQuery.Projections(csharp));

    [Fact]
    public void CSharpNumericCastsRun()
    {
        const string body = """{"value":[{"a":1.234},{"a":0}]}""";
        Assert.Equal("[1.23,null]", Run(body, "value.Select(x => x.a > 0 ? Math.Round(x.a ?? 0, 2) : (double?)null)"));
        Assert.Equal("[10,0]", Run(body, "value.Select(x => (int)(x.a ?? 0) * 10)"));
        Assert.Equal("[100,0]", Run(body, "value.Select(x => x.a > 0 ? Math.Round((double)(x.a ?? 0) * 100 / root.value.Sum(y => y.a ?? 0), 2) : (double?)null ?? 0)"));
    }

    [Fact]
    public void KeywordAliasesAndInvariantNumbersWork()
    {
        Assert.Contains("_lt (JSON \"lt\"): ", JsonQuery.Schema(JsonQuery.Parse("""{"value":[{"lt":1}]}""")));
        Assert.Equal("""[{"v":1}]""", Run("""{"value":[{"lt":1}]}""", "value.Select(x => new { v = x._lt })"));
        Assert.Equal("""["1.5"]""", Run("""{"value":[{"n":1.5}]}""", "value.Select(x => x.n.ToString())"));
    }

    // Keeps the documented examples in docs/tool-catalog.md runnable.
    [Fact]
    public void ToolCatalogExamplesRun()
    {
        const string retail = """{"Items":[{"productName":"Virtual Machines Dsv5 Series","meterName":"D2s v5","unitPrice":0.096,"unitOfMeasure":"1 Hour","currencyCode":"USD","armSkuName":"Standard_D2s_v5"}],"sourceUrl":"https://prices.azure.com/api/retail/prices","retrievedAtUtc":"2026-01-01T00:00:00Z","citation":"Azure Retail Prices API, 1 Jan 2026, 00:00 UTC","pages":1,"complete":true}""";
        Assert.Equal("""[{"productName":"Virtual Machines Dsv5 Series","meterName":"D2s v5","unitPrice":0.096,"unitOfMeasure":"1 Hour","currencyCode":"USD"}]""",
            Run(retail, "Items.Select(i => new { i.productName, i.meterName, unitPrice = Math.Round(i.unitPrice ?? 0, 4), i.unitOfMeasure, i.currencyCode }).Take(20)"));
        var quote = AzureQueryTools.Crop("HTTP 200 OK\n" + retail, "Items.Select(i => Math.Round((i.unitPrice ?? 0) * 730, 2))", null, CancellationToken.None);
        Assert.Contains("https://prices.azure.com/api/retail/prices", quote);
        Assert.Contains("2026-01-01T00:00:00Z", quote);
        Assert.Contains("Azure Retail Prices API, 1 Jan 2026, 00:00 UTC", quote);
        Assert.EndsWith("Query result:\n[70.08]", quote);

        const string usages = """{"value":[{"name":{"value":"cores","localizedValue":"Total Regional vCPUs"},"currentValue":8,"limit":100,"unit":"Count"},{"name":{"value":"standardDSv5Family","localizedValue":"Standard DSv5 Family vCPUs"},"currentValue":4,"limit":50,"unit":"Count"}]}""";
        Assert.Equal("""[{"name":"cores","used":8,"limit":100}]""",
            Run(usages, "value.Where(v => v.name.value == \"cores\" || v.name.value == \"lowPriorityCores\").Select(v => new { name = v.name.value, used = v.currentValue, v.limit })"));

        Assert.Equal("Calculation result (no request was sent):\n{\"monthly\":280.32}", AzureQueryTools.Calculate("new { monthly = Math.Round(0.096 * 730 * 4, 2) }", CancellationToken.None));
    }

    // The system prompt's per-1M conversion must work over Foundry token meters that mix 1K and 1M units.
    [Fact]
    public void FoundryTokenRatesNormalizePerMillionAcrossUnits()
    {
        const string foundry = """{"Items":[{"productName":"Azure OpenAI","meterName":"gpt 4.1 Inp glbl Tokens","retailPrice":0.002,"unitOfMeasure":"1K","effectiveStartDate":"2025-04-01T00:00:00Z"},{"productName":"Azure OpenAI GPT6","meterName":"6-sol ShortCo Inp Std Gl 1M Tokens","retailPrice":4,"unitOfMeasure":"1M","effectiveStartDate":"2026-09-01T00:00:00Z"}],"retrievedAtUtc":"2026-01-01T00:00:00Z","pages":1,"complete":true}""";
        Assert.Equal("""[{"meterName":"6-sol ShortCo Inp Std Gl 1M Tokens","per1M":4},{"meterName":"gpt 4.1 Inp glbl Tokens","per1M":2}]""",
            Run(foundry, "Items.OrderByDescending(x => x.effectiveStartDate).Select(x => new { x.meterName, per1M = Math.Round(x.retailPrice * (x.unitOfMeasure == \"1K\" ? 1000 : 1), 4) })"));
    }

    // Deployment-type spellings differ in case between releases of one family; the prompt teaches a ToLower match.
    [Fact]
    public void MeterSpellingsMatchCaseInsensitively()
    {
        const string grok = """{"Items":[{"meterName":"Grok 4.2 Inp glbl Tokens","effectiveStartDate":"2026-05-01T00:00:00Z"},{"meterName":"4.6 Inp Glbl Tokens","effectiveStartDate":"2026-09-01T00:00:00Z"},{"meterName":"4.6 Inp DZ Tokens","effectiveStartDate":"2026-09-01T00:00:00Z"}]}""";
        Assert.Equal("""["4.6 Inp Glbl Tokens","Grok 4.2 Inp glbl Tokens"]""",
            Run(grok, "Items.Where(x => x.meterName.ToLower().Contains(\"glbl\")).OrderByDescending(x => x.effectiveStartDate).Select(x => x.meterName)"));
    }

    [Fact]
    public void LargeResultsAreTruncatedWithANote()
    {
        var body = JsonSerializer.Serialize(new { value = Enumerable.Range(0, 2000).Select(index => new { name = "resource-" + index }) });
        var (json, note) = JsonQuery.Evaluate(JsonQuery.Parse(body), "value.Select(x => x.name)", 4096, CancellationToken.None);

        Assert.True(json.Length <= 4096);
        using var document = JsonDocument.Parse(json);
        Assert.InRange(document.RootElement.GetArrayLength(), 10, 1999);
        Assert.NotNull(note);
        Assert.True(EvidenceInspector.Inspect($"Query result:\n{json}\n{note}").Partial);
    }

    [Theory]
    [InlineData("value.Select(x => x.GetType())")]
    [InlineData("value.Select(x => x.name.GetType().Assembly)")]
    [InlineData("value.Select(x => x.name.PadLeft(100000000))")]
    [InlineData("value.Select(x => string.Join(\",\", root.value.Select(y => y.name)))")]
    [InlineData("value.Select(x => x.name.Replace(\"a\", x.name))")]
    [InlineData("value.Select(x => x.cost.Value.ToString(\"F999999999\"))")]
    [InlineData("value.Select(x => new string('x', 100000000))")]
    [InlineData("Environment.GetEnvironmentVariable(\"PATH\")")]
    [InlineData("System.IO.File.ReadAllText(\"/etc/passwd\")")]
    [InlineData("Activator.CreateInstance(\"System.Net.WebClient\")")]
    [InlineData("typeof(string)")]
    [InlineData("string.Format(\"{0}\", 1)")]
    public void OnlyDataMembersAreCallable(string query) =>
        Assert.ThrowsAny<Exception>(() => Run(Vms, query));

    // JSON has no infinity or NaN, and the serializer's refusal failed the whole query with its own message. A change
    // against a zero base (a team without cost last month) is such a value: it is null, and the result says why.
    [Fact]
    public void ADivisionByZeroIsNullWithANoteInsteadOfAFailedQuery()
    {
        // The daily response spans both months, but November 20 belongs to neither month-to-date interval.
        const string cost = """{"properties":{"columns":[{"name":"PreTaxCost","type":"Number"},{"name":"UsageDate","type":"Number"},{"name":"TagValue","type":"String"}],"rows":[[23.75,20261201,"team-a"],[12.5,20261101,"team-a"],[99,20261120,"team-a"],[4,20261203,"team-b"]]}}""";
        const string current = "g.Where(r => r.UsageDate >= 20261201 && r.UsageDate <= 20261203).Sum(r => r.PreTaxCost ?? 0)";
        const string prior = "g.Where(r => r.UsageDate >= 20261101 && r.UsageDate <= 20261103).Sum(r => r.PreTaxCost ?? 0)";

        var (json, note) = JsonQuery.Evaluate(JsonQuery.Parse(cost),
            $"properties.rows.GroupBy(r => r.TagValue).Select(g => new {{ team = g.Key, changePct = Math.Round(100 * ({current} - {prior}) / {prior}, 1) }})",
            48 * 1024, CancellationToken.None);

        Assert.Equal("""[{"team":"team-a","changePct":90},{"team":"team-b","changePct":null}]""", json);
        Assert.StartsWith("Not a number, so shown as null:", note);
        Assert.EndsWith("never as zero.", note);
        // A single value (0 / 0 is NaN) and a result without such a value: the first is null with the note, the second has none.
        Assert.Equal(("null", note), JsonQuery.Evaluate(JsonQuery.Parse(Vms), "0.0 / 0", 48 * 1024, CancellationToken.None));
        Assert.Null(JsonQuery.Evaluate(JsonQuery.Parse(Vms), "1.0 / 4", 48 * 1024, CancellationToken.None).Note);
    }

    [Fact]
    public void RunawayQueriesStopAtTheBudget()
    {
        var body = JsonSerializer.Serialize(new { value = Enumerable.Range(0, 5000).Select(index => new { n = index }) });
        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.ThrowsAny<Exception>(() => Run(body, "value.SelectMany(a => root.value.SelectMany(b => root.value.Select(c => a.n + b.n + c.n))).Sum()"));
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void RootAggregatesInsideLambdasAreEvaluatedOnce()
    {
        var body = JsonSerializer.Serialize(new { value = Enumerable.Range(0, 14_000).Select(index => new { name = $"r{index}", cost = index % 100 }) });
        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("""[{"name":"r99","share":0.000143}]""",
            Run(body, "value.Select(x => new { x.name, share = Math.Round((x.cost ?? 0) / root.value.Sum(y => y.cost ?? 0), 6) }).OrderByDescending(x => x.share).Take(1)"));
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));

        // Hoisted calls stay lazy: an unreached branch never runs, and calls that read the item are not hoisted.
        Assert.Equal("""["none","none","none"]""", Run(Vms, "value.Select(x => x.cost > 1000 ? root.value.First(y => y.cost > 1000).name : \"none\")"));
        Assert.Equal("""[1,0,1]""", Run(Vms, "value.Select(x => root.value.Count(y => y.location == x.location && y.name != x.name))"));
    }

    [Fact]
    public void DroppingAnOversizeContinuationDoesNotImplyCompleteCoverage()
    {
        var token = new string('a', 1200);
        var response = "HTTP 200 OK\n" + $$"""{"data":[1],"$skipToken":"{{token}}","resultTruncated":"false"}""";
        var projected = AzureQueryTools.Crop(response, "data.Count()", null, CancellationToken.None);
        Assert.DoesNotContain(token, projected);
        Assert.Equal("partial", EvidenceInspector.Classify("QueryAzure", true, projected).State);
    }

    [Fact]
    public void CoverageFieldsTravelBesideTheModelsProjection()
    {
        var metadata = JsonQuery.Metadata(JsonQuery.Parse("""{"complete":false,"pagesRead":10,"value":[{"a":1}],"_finops":{"cacheStatus":"queried"}}"""));

        Assert.NotNull(metadata);
        Assert.False(metadata["complete"]!.GetValue<bool>());
        Assert.Equal(10, metadata["pagesRead"]!.GetValue<int>());
        Assert.NotNull(metadata["_finops"]);
        Assert.Null(metadata["value"]);
        Assert.Null(JsonQuery.Metadata(JsonQuery.Parse("""{"value":[]}""")));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(10, true)]
    [InlineData(1000, true)]
    public void ACostPageCannotBecomeACompleteTotalByCropping(int linkLength, bool partial)
    {
        var next = linkLength == 0 ? null : "https://management.azure.com/next?" + new string('a', linkLength);
        var response = "HTTP 200 OK\n" +
            $$$"""{"properties":{"nextLink":{{{JsonSerializer.Serialize(next)}}},"columns":[{"name":"PreTaxCost"}],"rows":[[12],[3]]}}""";
        var projected = AzureQueryTools.Crop(response, "properties.rows.Sum(r => r.PreTaxCost ?? 0)", null, CancellationToken.None);

        Assert.EndsWith("Query result:\n15", projected);
        Assert.Equal(partial, EvidenceInspector.Inspect(response).Partial);
        Assert.Equal(partial, EvidenceInspector.Inspect(projected).Partial);
        if (next is not null) Assert.Equal(linkLength == 10, projected.Contains(next, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(2, "\"false\"", true)]
    [InlineData(1, "\"true\"", true)]
    [InlineData(1, "true", true)]
    [InlineData(1, "\"false\"", false)]
    public void ResourceGraphCoverageSurvivesComputingATotalInTheFirstCall(int total, string truncated, bool partial)
    {
        var response = "HTTP 200 OK\n" +
            $$"""{"totalRecords":{{total}},"count":1,"resultTruncated":{{truncated}},"data":[{"tagged":3,"total":4}]}""";
        var result = AzureQueryTools.Crop(response,
            "100.0 * data.Sum(r => r.tagged ?? 0) / data.Sum(r => r.total ?? 0)", null, CancellationToken.None);

        Assert.EndsWith("Query result:\n75", result);
        Assert.Equal(partial, EvidenceInspector.Inspect(response).Partial);
        Assert.Equal(partial, EvidenceInspector.Inspect(result).Partial);
    }

    [Fact]
    public void SmallResponsesReturnWholeAndLargeOnesReturnTheirSchema()
    {
        var small = "HTTP 200 OK\nCurrent UTC time: 2026-09-25 20:20:56\n" + Vms;
        Assert.Same(small, AzureQueryTools.Crop(small, null, null, CancellationToken.None));

        var large = "HTTP 200 OK\n" + JsonSerializer.Serialize(new
        {
            complete = false,
            value = Enumerable.Range(0, 1000).Select(index => new { name = "resource-" + index, location = index % 2 == 0 ? "eastus" : "westus" }),
        });
        var schema = AzureQueryTools.Crop(large, "", null, CancellationToken.None);
        Assert.StartsWith("HTTP 200 OK\nThe ", schema);
        Assert.Contains("too large to return. Repeat the request with query", schema);
        Assert.Contains("Coverage: {\"complete\":false}", schema);
        Assert.Contains("\nSchema:\nit: ", schema);
        Assert.True(schema.Length < AzureQueryTools.InlineCharacters);
        Assert.True(EvidenceInspector.Inspect(schema) is { Success: true, Partial: true });
    }

    [Fact]
    public void QueryReturnsOnlyItsResultBesideCoverage()
    {
        var response = "HTTP 200 OK\n" + JsonSerializer.Serialize(new
        {
            complete = true,
            value = new[] { new { name = "a", status = "failed" }, new { name = "b", status = "Succeeded" } },
        });

        var cropped = AzureQueryTools.Crop(response, "value.Where(x => x.status == \"failed\")", null, CancellationToken.None);

        Assert.Equal("HTTP 200 OK\nCoverage: {\"complete\":true}\nQuery result:\n[{\"name\":\"a\",\"status\":\"failed\"}]", cropped);
        Assert.True(EvidenceInspector.Inspect(cropped) is { Success: true, Partial: false });
    }

    [Fact]
    public void AQueryErrorReturnsTheSchemaToCorrectAgainst()
    {
        var cropped = AzureQueryTools.Crop("HTTP 200 OK\n" + Vms, "value.Select(x => x.Name)", null, CancellationToken.None);

        Assert.StartsWith("Error: the query failed: ", cropped);
        Assert.Contains("'Name'", cropped);
        Assert.Contains("Correct the query against this schema and repeat the request.", cropped);
        Assert.Contains("\nSchema:\nit: ", cropped);
        Assert.DoesNotContain("AnonymousType", cropped);
        Assert.False(EvidenceInspector.Inspect(cropped).Success);
    }

    [Fact]
    public void ARenamedFieldIsNamedAsAbsentRatherThanReadAsNotOffered()
    {
        // A provider renaming gpus must not turn every GPU profile into a silent "not offered".
        const string profiles = """{"value":[{"name":"Consumption","properties":{"category":"Consumption","gpuCount":0}},{"name":"NC24-A100","properties":{"category":"GPU-NC-A100","gpuCount":1}}]}""";
        var (json, note) = JsonQuery.Evaluate(JsonQuery.Parse(profiles), "value.Where(p => p.properties.gpus > 0).Select(p => p.name)", 48 * 1024, CancellationToken.None);

        Assert.Equal("[]", json);
        Assert.Equal("Not in this response, so read as null: it.value[].properties.gpus.", note);
    }

    // A Graph usage report became {format, rows, ...}; it.Count() returned 5, the number of those fields, as if it were rows.
    [Fact]
    public void TheResponseRootIsNeverCountedAsAListOfItsFields()
    {
        const string report = """{"format":"csv","rowCount":3,"columns":["User","Active"],"truncated":false,"rows":[{"User":"a","Active":"Yes"},{"User":"b","Active":"No"},{"User":"c","Active":"Yes"}]}""";

        var error = Assert.Throws<ArgumentException>(() => Run(report, "it.Count()"));

        Assert.Contains("The response root it is one object, not a list", error.Message);
        Assert.Contains("rows.Count()", error.Message);
        Assert.Equal("3", Run(report, "rows.Count()"));
        // A root whose keys are data and that holds no list is still read as a map.
        Assert.Equal("""["eastus","westus"]""", Run("""{"eastus":{"price":1},"westus":{"price":2}}""", "it.Select(p => p.Key)"));
    }

    // A combine over responses where one request failed (null) used SelectMany(r => r.value) and threw a
    // NullReferenceException: a selector's inner list was the one LINQ source not read as empty when missing.
    [Fact]
    public void AMissingInnerListEnumeratesAsEmptyInSelectMany()
    {
        const string body = """{"responses":[{"value":[{"cost":3},{"cost":2}]},null,{"other":1},{"value":null}]}""";

        Assert.Equal("5", Run(body, "responses.SelectMany(r => r.value).Sum(x => x.cost ?? 0)"));
        Assert.Equal("2", Run(body, "responses.SelectMany(r => r.value).Count()"));
        Assert.Equal("[\"eastus\",\"eastus\"]", Run(Vms, "value.Where(x => x.location == \"eastus\").SelectMany(x => new[] { x.location }).ToList()"));
    }

    // An Azure Monitor account with no traffic returns empty timeseries. The root value.Select(...) made the never-seen
    // d.name.value a list, so the query that worked for the busy accounts failed on the idle ones ("Operator '=='
    // incompatible with operand types 'List`1' and 'String'"). A never-seen member is a list only where it is iterated.
    [Fact]
    public void AnEmptyMetricsResponseRunsTheQueryOfABusyOne()
    {
        const string query = "value.Select(m => new { metric = m.name.value, models = m.timeseries.GroupBy(t => t.metadatavalues.FirstOrDefault(d => d.name.value.ToLower() == \"modelname\").value).Select(g => new { model = g.Key, tokens = g.Sum(t => t.data.Sum(p => p.total ?? 0)) }), tokens = m.timeseries.Sum(t => t.data.Sum(p => p.total ?? 0)) })";
        const string idle = """{"cost":129597,"value":[{"name":{"value":"InputTokens"},"unit":"Count","timeseries":[]},{"name":{"value":"OutputTokens"},"unit":"Count","timeseries":[]}]}""";
        const string busy = """{"value":[{"name":{"value":"InputTokens"},"timeseries":[{"metadatavalues":[{"name":{"value":"modelname"},"value":"model-a"}],"data":[{"total":5},{"total":7}]},{"metadatavalues":[{"name":{"value":"modelname"},"value":"model-b"}],"data":[{"total":1}]}]}]}""";

        Assert.Equal("""[{"metric":"InputTokens","models":[],"tokens":0},{"metric":"OutputTokens","models":[],"tokens":0}]""", Run(idle, query));
        // The query exactly as the agent wrote it, comparing the documented name.
        Assert.Equal("""[{"metric":"InputTokens","models":[],"tokens":0},{"metric":"OutputTokens","models":[],"tokens":0}]""",
            Run(idle, query.Replace("d.name.value.ToLower() == \"modelname\"", "d.name.value == \"ModelName\"")));
        Assert.Equal("""[{"metric":"InputTokens","models":[{"model":"model-a","tokens":12},{"model":"model-b","tokens":1}],"tokens":13}]""", Run(busy, query));
        // A never-seen member iterated through its own parent is still a list of unknown items.
        Assert.Equal("[0,0]", Run(idle, "value.Select(m => m.timeseries.Sum(t => t.data.Count()))"));
    }

    [Fact]
    public void AParseErrorShowsWhereInTheQueryItFailed()
    {
        var error = Assert.Throws<ArgumentException>(() => Run(Vms, "value.Where(x => x.location == ).Select(x => x.name)"));

        Assert.Contains("(at character ", error.Message);
        Assert.Contains("⟨here⟩", error.Message);
    }

    // A per-service share divided by properties.rows.Sum(...) inside GroupBy(...).Select(g => ...) failed on both
    // subscriptions of one session with "No property or field 'properties' exists in type 'IGrouping`2'" and no hint.
    [Fact]
    public void AResponseMemberReadInsideALambdaPointsToRoot()
    {
        const string costs = """{"properties":{"rows":[{"ServiceName":"Storage","PreTaxCost":30},{"ServiceName":"Compute","PreTaxCost":60},{"ServiceName":"Compute","PreTaxCost":10}]}}""";
        const string share = "properties.rows.GroupBy(r => r.ServiceName).Select(g => new { service = g.Key, percent = Math.Round(100 * g.Sum(r => r.PreTaxCost ?? 0) / {0}.rows.Sum(r => r.PreTaxCost ?? 0), 1) })";

        var error = Assert.ThrowsAny<ArgumentException>(() => Run(costs, share.Replace("{0}", "properties")));

        Assert.Contains("read the response's properties as root.properties", error.Message);
        Assert.Equal("""[{"service":"Storage","percent":30},{"service":"Compute","percent":70}]""", Run(costs, share.Replace("{0}", "root.properties")));
        // A case-only mismatch with a response member stays the plain error, without the root hint.
        Assert.DoesNotContain("as root.", Assert.ThrowsAny<Exception>(() => Run(costs, "properties.rows.GroupBy(r => r.ServiceName).Select(g => Properties.rows.Count())")).Message);
    }

    // A Resource Graph summarize grouped by a boolean column returned it as 0 or 1 (schema: double? 0..1), and the first
    // query compared it with true: "Operator '==' incompatible with operand types 'Double?' and 'Boolean'" cost a round.
    [Fact]
    public void AFlagReadAsANumberIsComparedWithANumber()
    {
        const string rows = """{"data":[{"legacy":1,"vms":3},{"legacy":0,"vms":5},{"legacy":1,"vms":4}]}""";

        var error = Assert.ThrowsAny<ArgumentException>(() => Run(rows, "data.Where(x => x.legacy == true).Sum(x => x.vms)"));

        Assert.Contains("incompatible with operand types", error.Message);
        Assert.Contains("compare it with a number (x.legacy == 1)", error.Message);
        Assert.Equal("7", Run(rows, "data.Where(x => x.legacy == 1).Sum(x => x.vms)"));
        // A string compared with a boolean is a different mistake and gets no number advice.
        Assert.DoesNotContain("compare it with a number", Assert.ThrowsAny<Exception>(() => Run(Vms, "value.Where(x => x.name == true).Count()")).Message);
    }

    // A calculation retypes figures from several earlier calls, since nothing is stored between calls; the live sessions
    // that failed at 4,000 characters combined 4,581 to 7,099 characters of figures.
    [Fact]
    public void ALongCombinedCalculationIsAcceptedAndALimitRemains()
    {
        var figures = string.Join(", ", Enumerable.Range(1, 400).Select(i => $"new {{ m = {i % 12 + 1}, c = {i}.12345 }}"));
        var calculation = $"new[] {{ {figures} }}.GroupBy(x => x.m).Select(g => new {{ month = g.Key, cost = Math.Round(g.Sum(x => x.c), 2) }}).OrderBy(x => x.month).Take(2)";
        Assert.InRange(calculation.Length, 7_000, JsonQuery.MaxExpressionLength);

        Assert.StartsWith("""[{"month":1,""", JsonQuery.Evaluate(new System.Text.Json.Nodes.JsonObject(), calculation, 48 * 1024, CancellationToken.None).Json);
        var tooLong = Assert.Throws<ArgumentException>(() => JsonQuery.Evaluate(new System.Text.Json.Nodes.JsonObject(), new string(' ', JsonQuery.MaxExpressionLength + 1), 48 * 1024, CancellationToken.None));
        Assert.Contains($"longer than {JsonQuery.MaxExpressionLength} characters", tooLong.Message);
    }

    // Each case is a first-call query that failed in the live evaluations against a response of this shape.
    [Fact]
    public void ReadsAreAsForgivingAsJson()
    {
        // An empty list has no items to type, so any member read of an item parses.
        Assert.Equal("""{"total":0,"exports":[]}""",
            Run("""{"value":[]}""", "new { total = value.Count(), exports = value.Select(e => new { e.name, e.properties.schedule.status }).ToList() }"));
        Assert.Equal("[]", Run("""{"totalRecords":0,"count":0,"data":[],"facets":[],"resultTruncated":"false"}""",
            "data.Select(r => new { r.keyName, r.taggedResources }).OrderByDescending(r => r.taggedResources)"));

        // Reading through a null or absent member is null, not an exception; the result names what was absent.
        const string definitions = """{"value":[{"id":"a","properties":{"displayName":"Require a tag"}},{"id":"b","properties":{"policyType":"Custom"}}]}""";
        Assert.Equal("1", Run(definitions, "value.Where(d => d.properties.displayName.ToLower().Contains(\"tag\") || d.id.ToLower().Contains(\"sku\")).Count()"));
        var (json, note) = JsonQuery.Evaluate(JsonQuery.Parse(definitions), "value.Select(d => new { d.id, d.properties.policyRule.then.effect })", 48 * 1024, CancellationToken.None);
        Assert.Equal("""[{"id":"a","effect":null},{"id":"b","effect":null}]""", json);
        Assert.Equal("Not in this response, so read as null: it.value[].properties.policyRule.", note);
        Assert.Equal("""["prod",null,null]""", Run(Vms, "value.Select(x => x.tags[\"env\"])"));

        // An unknown name is an absent data member, never a type: nothing outside the response is reachable.
        (json, note) = JsonQuery.Evaluate(JsonQuery.Parse(Vms), "AppDomain.CurrentDomain", 48 * 1024, CancellationToken.None);
        Assert.Equal("null", json);
        Assert.Equal("Not in this response, so read as null: it.AppDomain.", note);

        // A keyed object read as a collection is a dictionary of its values.
        const string budgets = """{"value":[{"name":"b","properties":{"notifications":{"Actual_GreaterThan_80_Percent":{"enabled":true,"operator":"GreaterThan","threshold":80},"Forecasted_GreaterThan_100_Percent":{"enabled":false,"threshold":100}}}}]}""";
        Assert.Equal("""[{"name":"b","count":2,"notifications":[{"Key":"Actual_GreaterThan_80_Percent","enabled":true,"operator":"GreaterThan","threshold":80},{"Key":"Forecasted_GreaterThan_100_Percent","enabled":false,"operator":null,"threshold":100}]}]""",
            Run(budgets, "value.Select(b => new { b.name, count = b.properties.notifications.Count(), notifications = b.properties.notifications.Select(n => new { n.Key, n.Value.enabled, n.Value.operator, n.Value.threshold }).ToList() })"));

        // An object over the cap keeps its fields and trims its largest list.
        var large = JsonSerializer.Serialize(new { count = 500, value = Enumerable.Range(0, 500).Select(index => new { name = "policy-" + index, rule = new string('x', 200) }) });
        (json, note) = JsonQuery.Evaluate(JsonQuery.Parse(large), "new { count, value }", 8 * 1024, CancellationToken.None);
        Assert.True(json.Length <= 8 * 1024);
        Assert.StartsWith("{\"count\":500,\"value\":[{\"name\":\"policy-0\"", json);
        Assert.Matches(@"^Result truncated to the 8 KB cap: result\.value shows \d+ of 500 items\.", note);

        // A case mistake is still an error; Math accepts a double? and names the fix only when a null reaches it.
        Assert.Contains("'Name'", Assert.ThrowsAny<Exception>(() => Run(Vms, "value.Select(x => x.Name)")).Message);
        Assert.Equal("[12.5,7.25]", Run(Vms, "value.Where(x => x.cost != null).Select(x => Math.Max(0, x.cost))"));
        Assert.Contains("?? (Math.Max(0, x.a ?? 0))", Assert.ThrowsAny<Exception>(() => Run(Vms, "value.Select(x => Math.Max(0, x.cost))")).Message);
    }

    // The exact first-call queries that failed in live evaluation run 36541681695, against bodies of the logged shapes.
    [Theory]
    [InlineData("""{"totalRecords":0,"count":0,"data":[],"facets":[],"resultTruncated":"false"}""",
        "new { keys = data.Select(r => new { r.keyName, r.taggedResources, r.placeholders }).ToList(), variants = data.Count(), placeholderTotal = data.Sum(r => r.placeholders ?? 0) }",
        """{"keys":[],"variants":0,"placeholderTotal":0}""")]
    [InlineData("""{"value":[{"id":"/b","name":"FDPOAzureBudget","properties":{"amount":100,"timeGrain":"Monthly","timePeriod":{"startDate":"2026-01-01"},"currentSpend":{"amount":12},"notifications":{"Actual_GreaterThan_80_Percent":{"enabled":true,"operator":"GreaterThan","threshold":80,"thresholdType":"Actual"}}}}]}""",
        "new { n = value.Count(), budgets = value.Select(b => new { b.name, b.id, b.properties.amount, b.properties.timeGrain, b.properties.timePeriod, b.properties.currentSpend, b.properties.forecastSpend, notificationCount = b.properties.notifications.Count(), notifications = b.properties.notifications.Select(n => new { n.Key, n.Value.enabled, n.Value.operator, n.Value.threshold, n.Value.thresholdType }).ToList() }).ToList() }",
        """{"n":1,"budgets":[{"name":"FDPOAzureBudget","id":"/b","amount":100,"timeGrain":"Monthly","timePeriod":{"startDate":"2026-01-01"},"currentSpend":{"amount":12},"forecastSpend":null,"notificationCount":1,"notifications":[{"Key":"Actual_GreaterThan_80_Percent","enabled":true,"operator":"GreaterThan","threshold":80,"thresholdType":"Actual"}]}]}""")]
    [InlineData("""{"value":[]}""",
        "new { total = value.Count(), exports = value.Select(e => new { e.name, e.properties.schedule.status, e.properties.schedule.recurrence }).ToList() }",
        """{"total":0,"exports":[]}""")]
    [InlineData("""{"value":[],"nextLink":null}""",
        "new { total = value.Count(), byKind = value.GroupBy(a => a.kind).Select(g => new { kind = g.Key, n = g.Count() }).ToList(), actions = value.Select(a => new { a.name, a.kind, a.properties.status }).ToList() }",
        """{"total":0,"byKind":[],"actions":[]}""")]
    [InlineData("""{"value":[{"id":"/s","properties":{"displayName":"Set","policyType":"Custom","policyDefinitions":[{"policyDefinitionId":"/d"}]}}]}""",
        "new { total = value.Count(), definitions = value.Select(d => new { d.id, d.properties.displayName, d.properties.policyType, d.properties.policyRule, d.properties.policyDefinitions }).ToList() }",
        """{"total":1,"definitions":[{"id":"/s","displayName":"Set","policyType":"Custom","policyRule":null,"policyDefinitions":[{"policyDefinitionId":"/d"}]}]}""")]
    [InlineData("""{"value":[{"id":"/d1","properties":{"displayName":"Require a cost tag","policyRule":{"then":{"effect":"deny"}}}},{"id":"/d2","properties":{"policyType":"Custom"}}]}""",
        "new { total = value.Count(), finops = value.Where(d => d.properties.displayName.ToLower().Contains(\"tag\") || d.properties.displayName.ToLower().Contains(\"cost\") || d.properties.displayName.ToLower().Contains(\"budget\") || d.properties.displayName.ToLower().Contains(\"sku\")).Select(d => new { d.id, d.properties.displayName, d.properties.policyRule.then.effect }).ToList() }",
        """{"total":2,"finops":[{"id":"/d1","displayName":"Require a cost tag","effect":"deny"}]}""")]
    [InlineData("""{"value":[{"skuId":"s1","skuPartNumber":"E5","consumedUnits":2,"capabilityStatus":"Enabled","appliesTo":"User","prepaidUnits":{"enabled":50,"suspended":0,"warning":0}}]}""",
        "new { totalSkus = it.value.Count(), skus = it.value.Select(x => new { x.skuId, x.skuPartNumber, x.capabilityStatus, x.appliesTo, enabled = x.prepaidUnits.enabled, suspended = x.prepaidUnits.suspended, warning = x.prepaidUnits.warning, assigned = x.consumedUnits, unassigned = Math.Max(0, x.prepaidUnits.enabled - x.consumedUnits) }).OrderBy(x => x.skuPartNumber).ToList(), enabledTotal = it.value.Sum(x => x.prepaidUnits.enabled), assignedTotal = it.value.Sum(x => x.consumedUnits), unassignedTotal = it.value.Sum(x => Math.Max(0, x.prepaidUnits.enabled - x.consumedUnits)) }",
        """{"totalSkus":1,"skus":[{"skuId":"s1","skuPartNumber":"E5","capabilityStatus":"Enabled","appliesTo":"User","enabled":50,"suspended":0,"warning":0,"assigned":2,"unassigned":48}],"enabledTotal":50,"assignedTotal":2,"unassignedTotal":48}""")]
    [InlineData("""{"value":[]}""",
        "new { visibleAccounts = it.value.Count(), accounts = it.value.Select(x => new { x.id, x.name, x.properties.displayName, x.properties.agreementType }).ToList() }",
        """{"visibleAccounts":0,"accounts":[]}""")]
    [InlineData("""{"totalRecords":0,"count":0,"data":[],"facets":[],"resultTruncated":"false"}""",
        "new { groups = it.data.Select(x => new { x.type, x.licenseChoice, x.resources }).ToList(), groupCount = it.data.Count(), resourcesTotal = it.data.Sum(x => x.resources ?? 0) }",
        """{"groups":[],"groupCount":0,"resourcesTotal":0}""")]
    // Run 36629196068: the budgets query that had just succeeded on a subscription failed on resource groups without budgets,
    // and a scheduled-actions query failed because reading x.properties.kind turned the sibling x.kind into an object.
    [InlineData("""{"value":[]}""",
        "new { count = value.Count(), budgets = value.Select(b => new { b.id, b.name, b.properties.amount, b.properties.timeGrain, b.properties.timePeriod, b.properties.currentSpend, b.properties.forecastSpend, notifications = b.properties.notifications.Select(p => new { p.Key, p.Value.enabled, p.Value.threshold, p.Value.thresholdType, p.Value.operator }) }) }",
        """{"count":0,"budgets":[]}""")]
    [InlineData("""{"value":[],"nextLink":null}""",
        "new { count = value.Count(), insightAlerts = value.Count(x => x.kind == \"InsightAlert\" || x.properties.kind == \"InsightAlert\"), actions = value.Select(x => new { x.id, x.name, x.kind, alertKind = x.properties.kind, x.properties.status, x.properties.notification }) }",
        """{"count":0,"insightAlerts":0,"actions":[]}""")]
    [InlineData("""{"value":[],"nextLink":null}""",
        "value.Where(x => x.kind == \"InsightAlert\" || x.properties.kind == \"InsightAlert\").Select(x => new { x.name, alertKind = x.properties.kind, total = x.properties.items.Sum(i => i.cost), x.properties.tags.Count })",
        """[]""")]
    // Same run: one query over the custom policy definition and set definition lists failed on the definition list, whose
    // items never carry the set-only policyDefinitions member, and a built-in definition read failed counting that member.
    [InlineData("""{"value":[{"id":"/d1","properties":{"displayName":"Block VM SKU Sizes","policyType":"Custom","policyRule":{"then":{"effect":"deny"}}}}]}""",
        "new { count = value.Count(), definitions = value.Select(x => new { x.id, x.properties.displayName, x.properties.policyType, effect = x.properties.policyRule.then.effect, definitions = x.properties.policyDefinitions.Select(d => new { d.policyDefinitionId, d.parameters }) }) }",
        """{"count":1,"definitions":[{"id":"/d1","displayName":"Block VM SKU Sizes","policyType":"Custom","effect":"deny","definitions":[]}]}""")]
    [InlineData("""{"properties":{"displayName":"Resources should not be created in West Europe","policyType":"BuiltIn","policyRule":{"then":{"effect":"deny"}}},"id":"/providers/Microsoft.Authorization/policyDefinitions/p"}""",
        "new { id, properties.displayName, properties.policyType, effect = properties.policyRule.then.effect, definitionCount = properties.policyDefinitions.Count() }",
        """{"id":"/providers/Microsoft.Authorization/policyDefinitions/p","displayName":"Resources should not be created in West Europe","policyType":"BuiltIn","effect":"deny","definitionCount":0}""")]
    public void LiveEvaluationFirstCallQueriesRun(string body, string query, string expected) =>
        Assert.Equal(expected, Run(body, query));

    [Fact]
    public void ADuplicateProjectedNameIsReportedAsSuch()
    {
        var error = Assert.ThrowsAny<Exception>(() => Run("""{"value":[],"nextLink":null}""",
            "value.Select(x => new { x.id, x.kind, x.properties.kind })"));
        Assert.StartsWith("The identifier 'kind' was defined more than once; name each projected member once", error.Message);
    }

    [Fact]
    public void FailuresAreReturnedVerbatim()
    {
        const string failure = "HTTP 403 Forbidden\n{\"error\":{\"code\":\"AuthorizationFailed\"}}";
        Assert.Same(failure, AzureQueryTools.Crop(failure, "value.Count()", null, CancellationToken.None));
    }

    // Queries that failed in a gpt-6.1-sol live evaluation of Crawl maturity, against bodies of the logged shapes.
    [Theory]
    [InlineData("""{"value":[{"name":"b","properties":{"amount":3750,"notifications":{"actual_budgetAlert_Level1":{"enabled":true,"operator":"GreaterThan","threshold":80,"contactEmails":[],"contactRoles":[],"contactGroups":["/g"],"thresholdType":"Actual"},"forecast_budgetAlert_Level1":{"enabled":false,"operator":"GreaterThan","threshold":100,"contactEmails":[],"contactRoles":[],"contactGroups":[],"thresholdType":"Forecasted"}}}}]}""",
        "new { total = value.Count(), placeholders = value.Count(x => (x.properties.amount ?? 0) >= 1000000), budgets = value.Select(x => new { x.name, enabledNotifications = x.properties.notifications.Count(n => n.Value.enabled == true), notifications = x.properties.notifications.Select(n => new { name = n.Key, n.Value.enabled, n.Value.operator, n.Value.threshold, n.Value.thresholdType, n.Value.contactGroups }) }) }",
        """{"total":1,"placeholders":0,"budgets":[{"name":"b","enabledNotifications":1,"notifications":[{"name":"actual_budgetAlert_Level1","enabled":true,"operator":"GreaterThan","threshold":80,"thresholdType":"Actual","contactGroups":["/g"]},{"name":"forecast_budgetAlert_Level1","enabled":false,"operator":"GreaterThan","threshold":100,"thresholdType":"Forecasted","contactGroups":[]}]}]}""")]
    [InlineData("""{"value":[{"id":"a","properties":{"policyType":"Custom","policyRule":{"then":{"effect":"[parameters('effect')]"}},"parameters":{"effect":{"type":"String","defaultValue":"Audit"}}}},{"id":"b","properties":{"policyType":"Custom","policyRule":{"then":{"effect":"deny"}},"parameters":{"location":{"type":"String"}}}}]}""",
        "value.Select(x => new { x.id, effect = x.properties.policyRule.then.effect, defaultEffect = x.properties.parameters[\"effect\"].defaultValue })",
        """[{"id":"a","effect":"[parameters(\u0027effect\u0027)]","defaultEffect":"Audit"},{"id":"b","effect":"deny","defaultEffect":null}]""")]
    public void KeyedReadsOfObjectsRun(string body, string query, string expected) =>
        Assert.Equal(expected, Run(body, query));

    [Theory]
    [InlineData("value.Count(x => x.enabled == true)", "1")]
    [InlineData("value.Where(x => x.enabled == true).Select(x => x.name)", """["a"]""")]
    [InlineData("value.Count(x => x.enabled != true)", "2")]
    public void NullableBooleansFilterWhenCompared(string query, string expected) =>
        Assert.Equal(expected, Run(Flags, query));

    [Theory]
    [InlineData("value.Count(x => x.enabled)")]
    [InlineData("value.Where(x => x.enabled).Select(x => x.name)")]
    public void BareNullableBooleanPredicatesExplainTheComparison(string query)
    {
        var error = Assert.Throws<ArgumentException>(() => Run(Flags, query));
        Assert.EndsWith("compare them (value.Count(x => x.enabled == true)).", error.Message);
    }

    private const string Flags = """{"value":[{"name":"a","enabled":true},{"name":"b","enabled":false},{"name":"c"}]}""";
}
