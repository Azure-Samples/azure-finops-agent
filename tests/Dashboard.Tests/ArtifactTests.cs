using System.Diagnostics;
using System.Net;
using System.Text.Json;
using AzureFinOps.Dashboard.AI.Tools;
using AzureFinOps.Dashboard.Endpoints;
using AzureFinOps.Dashboard.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Dashboard.Tests;

public sealed class ArtifactTests
{
    [Theory]
    [InlineData("bash", ".sh", "application/x-shellscript", "printf '%s\\n' 'Synthetic script'\nexit 73\n")]
    [InlineData("powershell", ".ps1", "application/x-powershell", "Write-Output 'Synthetic script'\nthrow 'Do not execute generated code on the host'\n")]
    [InlineData("bicep", ".bicep", "text/plain", "param location string = resourceGroup().location\nresource ip 'Microsoft.Network/publicIPAddresses@2024-05-01' = {\n  name: 'synthetic-ip'\n  location: location\n}\n")]
    [InlineData("arm", ".json", "application/json", "{\n  // Synthetic template\n  \"$schema\": \"https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#\",\n  \"contentVersion\": \"1.0.0.0\",\n  \"resources\": [],\n}\n")]
    public async Task ScriptToolPackagesCompleteCodeWithoutExecutingIt(string language, string extension, string contentType, string scriptContent)
    {
        var tool = new ScriptTools(101).Create().Single();
        var result = await tool.InvokeAsync(new AIFunctionArguments
        {
            ["scriptContent"] = scriptContent,
            ["filename"] = "synthetic-script",
            ["language"] = language,
            ["description"] = "Synthetic script artifact"
        });
        var marker = Assert.IsType<JsonElement>(result).GetString()!;
        Assert.StartsWith("__SCRIPT_READY__:", marker);
        Assert.Equal(language, marker.Split(':', 6)[4]);
        var identifier = marker.Split(':')[1];
        try
        {
            var entry = ArtifactStore.Default.Find(identifier, 101);
            Assert.NotNull(entry);
            Assert.Equal("synthetic-script" + extension, entry.FileName);
            Assert.Equal(contentType, entry.ContentType);
            Assert.Equal(scriptContent, await File.ReadAllTextAsync(entry.Path));
            Assert.Null(ArtifactStore.Default.Find(identifier, 202));
        }
        finally { ArtifactStore.Default.Remove(identifier, 101); }
    }

    // An observed "ARM template file" request was answered with a bash script that writes the JSON.
    [Theory]
    [InlineData("{\"resources\":[]}", "$schema, contentVersion and resources")]
    [InlineData("[{\"type\":\"Microsoft.Network/publicIPAddresses\"}]", "$schema, contentVersion and resources")]
    [InlineData("{\"$schema\": \"x\", \"contentVersion\": ", "not valid JSON")]
    public async Task ArmTemplatesMustBeOneDeployableJsonObject(string content, string error)
    {
        var tool = new ScriptTools(101).Create().Single();
        var result = await tool.InvokeAsync(new AIFunctionArguments { ["scriptContent"] = content, ["language"] = "arm" });

        var text = Assert.IsType<JsonElement>(result).GetString()!;
        Assert.StartsWith("Error: ", text);
        Assert.Contains(error, text);
    }

    [Fact]
    public async Task UnknownScriptLanguagesFallBackToBash()
    {
        var tool = new ScriptTools(101).Create().Single();
        var result = await tool.InvokeAsync(new AIFunctionArguments { ["scriptContent"] = "az account show\n", ["language"] = "AzureCLI" });

        var marker = Assert.IsType<JsonElement>(result).GetString()!;
        var parts = marker.Split(':', 6);
        try
        {
            Assert.Equal("finops-remediation.sh", parts[2]);
            Assert.Equal("bash", parts[4]);
        }
        finally { ArtifactStore.Default.Remove(parts[1], 101); }
    }

    [Theory]
    [InlineData("csv", "text/csv")]
    [InlineData("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("html", "text/html")]
    public async Task ReportToolCreatesRealOwnerBoundFiles(string format, string contentType)
    {
        var tool = new ReportTools(101).Create().Single();
        var result = await tool.InvokeAsync(new AIFunctionArguments
        {
            ["format"] = format,
            ["dataJson"] = "{\"title\":\"Synthetic\",\"source\":\"Synthetic data; timestamp unknown\",\"sheets\":[{\"columns\":[\"Month\",\"Cost\"],\"rows\":[[\"Jan\",30],[\"Feb\",30]],\"sourceRowCount\":2}]}"
        });
        var marker = Assert.IsType<JsonElement>(result).GetString()!;
        Assert.StartsWith("__HTML_READY__:", marker);
        var identifier = marker.Split(':')[1];
        try
        {
            var entry = ArtifactStore.Default.Find(identifier, 101);
            Assert.NotNull(entry);
            Assert.Equal(contentType, entry.ContentType);
            Assert.True(new FileInfo(entry.Path).Length > 20);
            Assert.Null(ArtifactStore.Default.Find(identifier, 202));
        }
        finally { ArtifactStore.Default.Remove(identifier, 101); }
    }

    [Fact]
    public async Task ReportBindsWholeSourceRowsAndOnlyReplacesAnExplicitSameTurnFile()
    {
        using var context = new ToolExecutionContext("files", 101, default);
        var data = AzureQueryTools.Crop("HTTP 200 OK\n{\"value\":[{\"name\":\"pair-a\",\"id\":\"one\"},{\"name\":\"pair-b\",\"id\":\"two\"}]}",
            "value.Select(x => new { x.name, x.id })", null, default);
        var key = data.Split('\n').Single(line => line.StartsWith("rowsRef: ")).Split(' ')[1];
        async Task<string> Generate(long owner, object sheet, string? replaces = null)
        {
            var args = new AIFunctionArguments
            {
                ["format"] = "csv", ["filename"] = "test",
                ["dataJson"] = JsonSerializer.Serialize(new { title = "Synthetic", sheets = new[] { sheet } })
            };
            if (replaces is not null) args["replacesFileId"] = replaces;
            return (await new ReportTools(owner).Create().Single().InvokeAsync(args))!.ToString()!;
        }
        var sheet = new { rowsRef = key, columns = new[] { "id", "name" } };
        Assert.StartsWith("Error:", await Generate(202, sheet));
        Assert.StartsWith("Error:", await Generate(101, new { columns = sheet.columns, sourceRowCount = 2,
            rows = new[] { new[] { "two", "pair-a" }, new[] { "on", "pair-b" } } }));
        Assert.StartsWith("Error:", await Generate(101, new { rowsRef = key, rows = new[] { new[] { "tw", "pair" } } }));
        Assert.StartsWith("Error:", await Generate(101, new { rowsRef = key, columns = new[] { "unknown" } }));
        var originals = new List<string>();
        async Task<string> Make(string? previous = null)
        {
            var marker = await Generate(101, sheet, previous);
            Assert.StartsWith("__HTML_READY__:", marker);
            originals.Add(marker.Split(':')[1]);
            return marker;
        }
        try
        {
            await Make();
            await Make();
            var correction = await Make(originals[0]);
            var entry = ArtifactStore.Default.Find(originals[2], 101)!;
            Assert.Equal(["id,name", "one,pair-a", "two,pair-b"], await File.ReadAllLinesAsync(entry.Path));
            Assert.Null(ArtifactStore.Default.Find(originals[1], 101)!.ReplacesFileId);
            var restored = JsonSerializer.SerializeToElement(ArtifactStore.Default.ReadyFile(correction, 101)!.Value.Payload);
            Assert.Equal(originals[0], restored.GetProperty("replacesFileId").GetString());
            Assert.StartsWith("Error:", await Generate(101, sheet, originals[0]));
            using var later = new ToolExecutionContext("files", 101, default);
            Assert.StartsWith("Error:", await Generate(101, sheet));
            Assert.StartsWith("Error:", await Generate(101, new { columns = new[] { "name" }, rows = new[] { new[] { "x" } } }, originals[1]));
        }
        finally { foreach (var id in originals) ArtifactStore.Default.Remove(id, 101); }
    }

    [Fact]
    public async Task AvailableRowsRemainPartialWhenExportedFromACombinedRead()
    {
        using var context = new ToolExecutionContext("partial", 101, default);
        var result = await AzureQueryTools.FanOutAsync(["/a", "/b"], "GET", null, null,
            (url, _) => Task.FromResult(url == "/a" ? "HTTP 200 OK\n{\"value\":[{\"cost\":9}]}" : "HTTP 403 Forbidden\n{}"),
            default, "responses.SelectMany(r => r.value).Select(r => new { r.cost })");
        var reference = result.Split('\n').Single(line => line.StartsWith("rowsRef: ")).Split(' ')[1];
        var report = await new ReportTools(101).Create().Single().InvokeAsync(new AIFunctionArguments
        {
            ["format"] = "html",
            ["dataJson"] = JsonSerializer.Serialize(new { title = "Test", sheets = new[] { new { name = "Costs", rowsRef = reference } } })
        });
        var marker = report!.ToString()!;
        Assert.StartsWith("__HTML_READY__:", marker);
        var id = marker.Split(':')[1];
        try
        {
            Assert.Contains("Partial coverage", marker);
            var file = ArtifactStore.Default.Find(id, 101)!;
            Assert.Contains("Unavailable scopes are unknown", await File.ReadAllTextAsync(file.Path));
        }
        finally { ArtifactStore.Default.Remove(id, 101); }
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(101L, -1)]
    public void PersistedOwnerlessOrExpiredArtifactsAreNeverServed(long? owner, int lifetimeHours)
    {
        var root = Path.Combine(Path.GetTempPath(), "finops-artifact-restart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var identifier = Guid.NewGuid().ToString("N");
        try
        {
            var payload = Path.Combine(root, identifier + ".data");
            File.WriteAllText(payload, "synthetic");
            File.WriteAllText(Path.Combine(root, identifier + ".json"), JsonSerializer.Serialize(
                new ArtifactStore.Entry(identifier, owner, "synthetic.html", "text/html", DateTime.UtcNow.AddHours(lifetimeHours), payload)));
            var store = new ArtifactStore(root);
            Assert.Null(store.Find(identifier, 101));
            Assert.False(File.Exists(payload));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("script", null, 202L, HttpStatusCode.NotFound)]
    [InlineData("html", null, 202L, HttpStatusCode.NotFound)]
    [InlineData("script", 101L, 202L, HttpStatusCode.NotFound)]
    [InlineData("html", 101L, 202L, HttpStatusCode.NotFound)]
    [InlineData("script", 101L, 101L, HttpStatusCode.OK)]
    [InlineData("html", 101L, 101L, HttpStatusCode.OK)]
    [InlineData("script", 101L, null, HttpStatusCode.Unauthorized)]
    [InlineData("html", 101L, null, HttpStatusCode.Unauthorized)]
    public async Task DownloadsRequireMatchingOwner(string kind, long? owner, long? caller, HttpStatusCode expected)
    {
        var artifact = owner is null ? null : ArtifactStore.Default.Register(owner.Value, "test.html", "text/html", "synthetic report"u8.ToArray());
        var identifier = artifact?.Id ?? Guid.NewGuid().ToString("N");
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddDistributedMemoryCache();
            builder.Services.AddSession();
            await using var app = builder.Build();
            app.UseSession();
            app.Use(async (context, next) =>
            {
                if (caller is not null)
                    context.Session.SetString("user", JsonSerializer.Serialize(new { id = caller.Value }));
                await next(context);
            });
            app.MapDownloadEndpoints();
            await app.StartAsync();
            using var client = app.GetTestClient();
            using var response = await client.GetAsync($"/api/download/{kind}/{identifier}");
            Assert.Equal(expected, response.StatusCode);
        }
        finally
        {
            if (owner is not null) ArtifactStore.Default.Remove(identifier, owner.Value);
        }
    }

    [Theory]
    [InlineData("script")]
    [InlineData("deck")]
    [InlineData("assessment")]
    public async Task GenerationBindsOwnerWithoutTracingContext(string kind)
    {
        const long owner = 101;
        var previousActivity = Activity.Current;
        Activity.Current = null;
        try
        {
            var tool = kind switch
            {
                "script" => new ScriptTools(owner).Create().Single(),
                "deck" => new HtmlPresentationTools(owner).Create().Single(),
                _ => new MaturityReportTools(owner).Create().Single()
            };
            var arguments = new AIFunctionArguments
            {
                ["filename"] = "regression-report",
                ["customer"] = null,
                ["scriptContent"] = "Write-Output 'synthetic report'",
                ["language"] = "powershell",
                ["description"] = "Synthetic regression report",
                ["slidesJson"] = "[{\"layout\":\"title\",\"title\":\"Synthetic\"}]",
                ["reportJson"] = "{\"capabilities\":[]}"
            };
            var marker = (await tool.InvokeAsync(arguments))!.ToString()!;
            var identifier = marker.Split(':')[1];
            var entry = ArtifactStore.Default.Find(identifier, owner);
            try { Assert.NotNull(entry); Assert.Equal(owner, entry.Owner); }
            finally { ArtifactStore.Default.Remove(identifier, owner); }
        }
        finally { Activity.Current = previousActivity; }
    }
}