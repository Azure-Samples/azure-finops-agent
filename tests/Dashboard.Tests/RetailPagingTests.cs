using System.Text.Json.Nodes;
using AzureFinOps.Dashboard.AI.Tools;
using AzureFinOps.Dashboard.Infrastructure;

namespace Dashboard.Tests;

/// <summary>
/// The Retail Prices API returns 1,000 items per page and writes its next-page link with an explicit default port.
/// A text comparison against the pinned origin stopped after the first page and still reported complete coverage,
/// so a Foundry Models lookup (about 1,800 rows) silently lost every meter on page two.
/// </summary>
public sealed class RetailPagingTests
{
    private const string ServiceLink =
        "https://prices.azure.com:443/api/retail/prices?api-version=2023-01-01-preview&currencyCode=USD&$filter=serviceName%20eq%20%27Foundry%20Models%27%20and%20armRegionName%20eq%20%27eastus2%27&$skip=1000";

    private static JsonNode Page(string? link) => new JsonObject { ["Items"] = new JsonArray(), ["NextPageLink"] = link };

    [Fact]
    public async Task ASecondPriceProjectionReusesOnlyTheSameLookupInTheSameTurn()
    {
        var requests = 0;
        var page = new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string> Read(string currency) => AzureQueryTools.RetailAsync(
            new Uri($"https://prices.azure.com/api/retail/prices?currencyCode={currency}&$filter=example"),
            HttpMethod.Get, 10, true, null, default, (_, _, _) =>
            {
                requests++;
                return page.Task;
            });

        using (var context = new ToolExecutionContext("chat", 101, default))
        {
            var first = Read("USD");
            var parallel = Read("USD");
            page.SetResult((200, "OK", """{"Items":[{"type":"Consumption","retailPrice":1},{"type":"Reservation","retailPrice":8}]}"""));
            var source = await first;
            Assert.False(EvidenceInspector.Inspect(await parallel).Fresh);
            var retrieved = JsonNode.Parse(ResponseShaper.SplitPreamble(source).Body)!["retrievedAtUtc"]!.ToJsonString();
            var hourly = AzureQueryTools.Crop(source, """Items.Where(x => x.type == "Consumption").Sum(x => x.retailPrice)""", null, default);
            var term = AzureQueryTools.Crop(await Read("USD"), """Items.Where(x => x.type == "Reservation").Sum(x => x.retailPrice)""", null, default);
            Assert.EndsWith("Query result:\n1", hourly);
            Assert.EndsWith("Query result:\n8", term);
            Assert.Contains("\"retrievedAtUtc\":" + retrieved, term);
            Assert.Equal("cached", EvidenceInspector.Classify("QueryAzure", true, term).State);
            Assert.Equal(1, requests);
            await Read("EUR");
            Assert.Equal(2, requests);
        }
        using var next = new ToolExecutionContext("chat", 101, default);
        await Read("USD");
        Assert.Equal(3, requests);
    }

    [Fact]
    public async Task InvalidAndPartialPagesCannotBecomeCachedEmptyPrices()
    {
        using var context = new ToolExecutionContext("chat", 101, default);
        var requests = 0;
        Task<string> Read() => AzureQueryTools.RetailAsync(new Uri(ServiceLink), HttpMethod.Get, 1, true, null, default,
            (_, _, _) => Task.FromResult(++requests switch
            {
                1 => (200, "OK", "{}"),
                2 => (206, "Partial Content", Page(null).ToJsonString()),
                3 => (200, "OK", """{"Items":[],"NextPageLink":false}"""),
                4 => (200, "OK", Page(ServiceLink).ToJsonString()),
                _ => (200, "OK", Page(null).ToJsonString())
            }));

        Assert.StartsWith("Error:", await Read());
        Assert.StartsWith("Error:", await Read());
        Assert.True(EvidenceInspector.Inspect(await Read()).Partial);
        Assert.True(EvidenceInspector.Inspect(await Read()).Partial);
        Assert.Equal((true, true, false), EvidenceInspector.Inspect(await Read()));
        Assert.Equal(5, requests);
    }

    [Fact]
    public async Task ARepeatedContinuationDoesNotReadAndCountTheSamePricesTwice()
    {
        var calls = 0;
        var response = await AzureQueryTools.RetailAsync(new Uri(ServiceLink), HttpMethod.Get, 10, true, null, default,
            (_, _, _) =>
            {
                calls++;
                return Task.FromResult((200, "OK", new JsonObject
                {
                    ["Items"] = new JsonArray(new JsonObject { ["retailPrice"] = calls }),
                    ["NextPageLink"] = ServiceLink
                }.ToJsonString()));
            });
        Assert.Equal(2, calls);
        Assert.True(EvidenceInspector.Inspect(response).Partial);
        Assert.EndsWith("Query result:\n2", AzureQueryTools.Crop(response, "Items.Count()", null, default));
    }

    [Fact]
    public void FollowsTheServiceLinkWithItsExplicitDefaultPort()
    {
        var (next, unfollowed) = AzureQueryTools.RetailNextPage(Page(ServiceLink));
        Assert.False(unfollowed);
        Assert.Equal(
            "https://prices.azure.com/api/retail/prices?api-version=2023-01-01-preview&currencyCode=USD&$filter=serviceName%20eq%20%27Foundry%20Models%27%20and%20armRegionName%20eq%20%27eastus2%27&$skip=1000",
            next);
    }

    [Theory]
    [InlineData("https://prices.azure.com/api/retail/prices?$skip=1000")]
    [InlineData("https://PRICES.azure.com/api/retail/prices/?$skip=2000")]
    public void FollowsSameOriginLinks(string link)
    {
        var (next, unfollowed) = AzureQueryTools.RetailNextPage(Page(link));
        Assert.False(unfollowed);
        Assert.NotNull(next);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AMissingLinkMeansTheLastPage(string? link)
    {
        Assert.Equal((null, false), AzureQueryTools.RetailNextPage(Page(link)));
        Assert.Equal((null, false), AzureQueryTools.RetailNextPage(new JsonObject { ["Items"] = new JsonArray() }));
    }

    [Theory]
    [InlineData("http://prices.azure.com/api/retail/prices?$skip=1000")]
    [InlineData("https://prices.azure.com:8443/api/retail/prices?$skip=1000")]
    [InlineData("https://example.com/api/retail/prices?$skip=1000")]
    [InlineData("https://user@prices.azure.com/api/retail/prices?$skip=1000")]
    [InlineData("https://prices.azure.com/api/other?$skip=1000")]
    [InlineData("/api/retail/prices?$skip=1000")]
    public void AForeignLinkIsNotFollowedAndNeverReadsAsComplete(string link)
    {
        Assert.Equal((null, true), AzureQueryTools.RetailNextPage(Page(link)));
    }
}
