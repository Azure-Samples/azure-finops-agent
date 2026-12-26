using System.Diagnostics;
using System.Management.Automation.Language;
using System.Net;
using System.Text;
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

    // Users pasted back parser errors: a typographic apostrophe in French text ends a single-quoted PowerShell string.
    [Theory]
    [InlineData("Write-Host 'Pr\u00EAt'\nWrite-Host 'V\u00E9rifier l\u2019envoi'\n", "line 2: The string is missing the terminator: '.", "typographic quotes")]
    [InlineData("if ($true) {\n  Write-Host 'open'\n", "line 1: Missing closing '}'", null)]
    [InlineData("$name = 'a'\nInvoke-Command { $using:name.ToString() }\n", "line 2: Expression is not allowed in a Using expression.", null)]
    [InlineData("param(\n  [ValidateSet($regions)][string]$Region\n)\n", "line 2: Attribute argument must be a constant", null)]
    // Errors that can follow from an unknown type are still the script's when no type is unknown.
    [InlineData("param([ValidateSet([System.Enum]::GetNames([System.DayOfWeek]))][string]$Day)\n", "line 1: Attribute argument must be a constant", null)]
    [InlineData("param([ValidateRange([datetime]::Today, [datetime]::MaxValue)][datetime]$From)\n", "line 1: Attribute argument must be a constant", null)]
    [InlineData("param([ValidatePattern(\"^Microsoft.Compute::$kind$\")][string]$Name)\n", "line 1: Attribute argument must be a constant", null)]
    [InlineData("enum Tier { Basic; Standard }\nfunction New-Plan { param([ValidateSet([tier]::Basic)][string]$Tier) }\n", "line 2: Attribute argument must be a constant", null)]
    [InlineData("class Limits { static [int] $Max = 5 }\nfunction Get-Plan { param([ValidateRange(1, [Limits]::Max)][int]$Count) }\n", "line 2: Attribute argument must be a constant", null)]
    [InlineData("class Known { [Synthetic.Type] $Value }\nenum Environment : string { Dev; Prod }\n", "line 2: 'string' is not a valid underlying type for enums", null)]
    [InlineData("class Known { [Synthetic.Type] $Value }\n[DscResource()] class Setting { [DscProperty(Key)] [string] $Key; [Setting] Get() { return $this } [bool] Test() { return $true } }\n", "line 2: The DSC resource 'Setting' is missing a Set method", null)]
    // An unknown type excuses only the errors that knowing it would remove, not others beside it.
    [InlineData("param([ValidateRange([Synthetic.Limits]::Low + $n, 5)][int]$Rank)\n", "line 1: Attribute argument must be a constant", null)]
    [InlineData("param([ValidateRange([Synthetic.Limits]::Low, 5)][int]$Rank,\n[ValidateSet([Synthetic.Limits]::Names())][string]$Name)\n", "line 2: Attribute argument must be a constant", null)]
    [InlineData("[DscResource()] class Setting { [DscProperty(Key)] [string] $Key; [DscProperty()] [Synthetic.Type] $Value; [Setting] Get() { return $this } [bool] Test() { return $true } }\n", "line 1: The DSC resource 'Setting' is missing a Set method", null)]
    [InlineData("[DscResource()] class Setting { [DscProperty(Key)] [Synthetic.Attr()] [hashtable] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n", "line 1: Invalid key property", null)]
    [InlineData("function One { class Base : Synthetic.Root { } }\nclass Base { }\n[DscResource()] class Setting : Base { [DscProperty()] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n", "line 3: The DSC resource 'Setting' must have at least one key property", null)]
    [InlineData("class Item { }\n[DscResource()] class Setting { [DscProperty(Key = [Item[]])] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n", "line 2: The DSC resource 'Setting' must have at least one key property", null)]
    [InlineData("[DscResource()] class Setting { [DscProperty(NotConfigurable = [Synthetic.Flags]::Yes)] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n", "line 1: The DSC resource 'Setting' must have at least one key property", null)]
    [InlineData("[DscResource()] class Setting { [DscProperty()] [Synthetic.Other(Key = [Synthetic.Flags]::Yes)] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n", "line 1: The DSC resource 'Setting' must have at least one key property", null)]
    [InlineData("class Base : Synthetic.Root { }\nfunction One { class Base { }\n[DscResource()] class Setting : Base { [DscProperty()] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } } }\n", "line 3: The DSC resource 'Setting' must have at least one key property", null)]
    [InlineData("if ($true) { if ($true) { class Base : Synthetic.Root { } } }\nfunction One { class Base { }\n[DscResource()] class Setting : Base { [DscProperty()] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } } }\n", "line 3: The DSC resource 'Setting' must have at least one key property", null)]
    // PowerShell knows this type, whose name starts with a keyword the parser may not see.
    [InlineData("param([ValidateSet([System.Management.Automation.Language.ConfigurationDefinitionAst]::Name)] $Name)\n", "line 1: Attribute argument must be a constant or a script block.", null)]
    [InlineData("<#\nUsing the wrong quote broke this script.\n#>\nWrite-Host \"\nUsing it\n\"\nWrite-Host 'open\n", "line 7: The string is missing the terminator: '.", null)]
    public async Task PowerShellScriptsThatDoNotParseAreReturnedForCorrection(string content, string error, string? hint)
    {
        var tool = new ScriptTools(101).Create().Single();
        var result = await tool.InvokeAsync(new AIFunctionArguments { ["scriptContent"] = content, ["language"] = "powershell" });

        var text = Assert.IsType<JsonElement>(result).GetString()!;
        Assert.StartsWith("Error: The PowerShell script does not parse", text);
        Assert.Contains(error, text);
        if (hint is null) Assert.DoesNotContain("typographic", text);
        else Assert.Contains(hint, text);
    }

    [Theory]
    [InlineData("#Requires -Modules Az.Accounts\nusing namespace System.Net\nparam([string]$Folder = '.')\n$path = (Get-Item -LiteralPath $Folder).FullName\nGet-AzVM | ForEach-Object { Write-Host \"V\u00E9rifier l\u2019envoi de $($_.Name)\" }\n")]
    [InlineData("class Finding : Synthetic.Module.Type { [string]$Name }\n")]
    [InlineData("#Requires -Modules Az.Accounts\nusing namespace System.Collections.Generic   # for List[T]\nusing namespace System.Text <# for StringBuilder #>\n\n[CmdletBinding(SupportsShouldProcess)]\nparam([string]$Name)\n$list = [List[string]]::new()\n")]
    [InlineData("Invoke-Command -ComputerName $Name -ScriptBlock { $using:configuration; \"$using:name $(${using:name})\"; Get-Item @using:arguments }\nWrite-Host \"using module and configuration are words\"\n")]
    [InlineData("$note = \"| `Using reservations` | yes |\"\n")]
    // Types from a module only the user's machine has, with the follow-on errors PowerShell reports for them.
    [InlineData("[Synthetic.Module.Attr()] class Finding { [Synthetic.Attr()] [string] $Name; [Synthetic.Attr()] [void] Send() { } }\n[Synthetic.Attr()] enum Level { Low }\n")]
    [InlineData("param([Parameter(ParameterSetName = [Synthetic.Sets]::One)][string]$Name)\nclass Finding { [ValidateRange([Synthetic.Limits]::Low, 5)][int]$Rank }\nenum Level : Synthetic.Number { Low }\n[DscResource()] class Setting : Synthetic.Base { [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n")]
    [InlineData("param([ValidateRange((\n[Synthetic.Limits]::Low -bor [Synthetic.Limits]::High), 5)][int]$Rank)\n")]
    [InlineData("class Shared : Synthetic.Base { }\n[DscResource()] class Setting : Shared { [Setting] Get() { return $this } }\n[DscResource()] class Rule { [DscProperty(Key)] [Synthetic.Kind] $Key; [Rule] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n")]
    [InlineData("[DscResource()] class Setting { [DscProperty(Key = [Synthetic.Flags]::Yes)] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n")]
    [InlineData("[DscResource()] class Setting { [DscProperty(Key = [int][Synthetic.Mode]::Open)] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n")]
    [InlineData("[DscResource()] class Setting { [DscProperty(Key = (-1 * [Synthetic.Mode]::Open))] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n")]
    [InlineData("[DscResource()] class Setting { [DscProperty(Key = [Synthetic.Mode])] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n")]
    [InlineData("function One { class Base { } }\nfunction Two { class Base { [DscProperty(Key = [Synthetic.Mode]::Open)] [string] $Key }\n[DscResource()] class Setting : Base { [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } } }\n")]
    [InlineData("function One { enum Mode { Open } }\nfunction Two { param([ValidateRange([Mode]::Open, 5)][int]$Rank) }\n")]
    [InlineData("function One { enum Mode { Open } }\n[DscResource()] class Setting { [DscProperty(Key = [Mode]::Open)] [string] $Key; [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n")]
    [InlineData("class Base { [DscProperty(Key = [int][Synthetic.Mode]::Open)] [string] $Key }\n[DscResource()] class Setting : Base { [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } }\n")]
    [InlineData("class Base { }\nfunction One { class Base : Synthetic.Root { }\n[DscResource()] class Setting : Base { [Setting] Get() { return $this } } }\n")]
    [InlineData("if ($true) { if ($true) { class Base { } } }\nfunction One { class Base : Synthetic.Root { }\n[DscResource()] class Setting : Base { [Setting] Get() { return $this } [void] Set() { } [bool] Test() { return $true } } }\n")]
    [InlineData("class ConfigurationItem { [string] $Name; ConfigurationItem([string] $name) { $this.Name = $name } }\nfunction Get-Item1 { param([ConfigurationItem] $UsingItem) $configuration_1 = $UsingItem; $configuration_1 }\n")]
    public async Task PowerShellScriptsThatParsePass(string content) =>
        Assert.Empty(await PowerShellSyntax.CheckAsync(content, TimeSpan.FromSeconds(60), default) ?? throw new InvalidOperationException("The script was not checked."));

    // While it only parses, PowerShell opens a used module or assembly and loads a configuration's resources. No placement
    // may get either keyword to the parser, and a check for them at the start of a line missed all of these.
    [Theory]
    [InlineData("using module ./synthetic.psm1")]
    [InlineData("using namespace System.Net; using module ./synthetic.psm1")]
    [InlineData("<# a #> <# b #> USING `\n assembly ./synthetic.dll")]
    [InlineData("# note\rusing module ./synthetic.psm1")]
    [InlineData("using namespace System.Net <# note #>; using module @{ ModuleName = 'synthetic'; ModuleVersion = '1.0' }")]
    [InlineData("Write-Host ok; configuration Synthetic { Import-DscResource -ModuleName synthetic }")]
    [InlineData("[Synthetic()] Configuration Synthetic { Node localhost { } }")]
    [InlineData("if ($true) { & { configuration Synthetic { Import-DscResource -ModuleName synthetic } } }")]
    [InlineData("configuration namespace Synthetic\n{}")]
    [InlineData("using namespace System.Net\nWrite-Host $using:name\nusing `\n module ./synthetic.psm1")]
    [InlineData("Write-Host 'open; \"$(using module ./synthetic.psm1)\"")]
    [InlineData("$configurationA = 1; configuration`\n Synthetic { }; configuration\u00C4 { }; using1 module ./a.psm1; using<# note #> module ./synthetic.psm1")]
    public void PowerShellNeverLoadsAnythingWhileParsing(string content)
    {
        string?[] parsed = [PowerShellSyntax.Neutralize(content), PowerShellSyntax.Checkable(content)];
        foreach (var text in parsed.OfType<string>())
        {
            Assert.Empty(Parser.ParseInput(text, out _, out _)
                .FindAll(node => node is ConfigurationDefinitionAst or UsingStatementAst { UsingStatementKind: not UsingStatementKind.Namespace }, true));
            Assert.Equal(content.Length, text.Length);
        }
    }

    // PowerShell's rules for the $using: scope and "using namespace" only apply when it sees those words again.
    [Theory]
    [InlineData("using namespace System.Net; Using Namespace System.Text\n& { \"é $using:a $(${Using:b} + \"$using:c\")\"; Get-Item @using:d; $using:e[0] }\n")]
    [InlineData("Invoke-Command { @\"\n$using:a and $($using:b)\n\"@ }\n")]
    public void PowerShellSeesTheUsesThatLoadNothing(string content) => Assert.Equal(content, PowerShellSyntax.Checkable(content));

    // Without its module or resources such a script cannot be judged: these are invalid and would otherwise be reported.
    [Theory]
    [InlineData("using module ./synthetic.psm1\nWrite-Host 'open\n")]
    [InlineData("configuration Synthetic { Import-DscResource -ModuleName ./synthetic }\nWrite-Host 'open\n")]
    [InlineData("using namespace 'System.Text'\n[CmdletBinding()]\nparam([string]$Name)\n")]
    [InlineData("<# note #> using module ./synthetic.psm1\n[CmdletBinding()]\nparam([string]$Name)\n")]
    [InlineData("[DscLocalConfigurationManager()] configuration Synthetic { Node localhost { } }\n")]
    [InlineData("# note\rusing module ./synthetic.psm1\r[CmdletBinding()]\rparam([string]$Name)\r")]
    // Valid as written, but the check's own spelling would give two names one form.
    [InlineData("param($using, $usinq)\n")]
    [InlineData("@{ Configuration = 1; ConfiguratioQ = 2 }\n")]
    // Windows PowerShell and Azure Automation run workflows; PowerShell 7's parser refuses them.
    [InlineData("workflow Stop-Vms { foreach -parallel ($vm in $vms) { inlineScript { Stop-AzVM -Name $using:vm } } }\n")]
    public async Task PowerShellScriptsThatCannotBeJudgedHereAreDeliveredUnchecked(string content) =>
        Assert.Null(await PowerShellSyntax.ErrorAsync(content, default));

    // The parser's time grows with the square of the nesting. The check used to stop waiting while the parser ran on.
    // This depth takes it several seconds; from about 6,500 it can reach its memory limit and end by itself instead.
    [Fact]
    public async Task AScriptThatStallsTheParserIsStoppedWithItsProcess()
    {
        var stalling = string.Concat(Enumerable.Repeat("\"$(", 5_000));
        var watch = Stopwatch.StartNew();
        Assert.Null(await PowerShellSyntax.CheckAsync(stalling, TimeSpan.FromSeconds(1), default));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.9, 20);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PowerShellSyntax.CheckAsync(stalling, TimeSpan.FromSeconds(60), stop.Token));
        // Both slots are free again, so a normal script is still checked.
        Assert.Empty(await PowerShellSyntax.CheckAsync("Write-Host 'ready'\n", TimeSpan.FromSeconds(60), default) ?? throw new InvalidOperationException("The script was not checked."));
    }

    [Theory]
    [InlineData("Write-Host \"Pr\u00EAt\"\n", true)]
    [InlineData("Write-Host 'ready'\n", false)]
    [InlineData("#!/usr/bin/env pwsh\nWrite-Host \"Pr\u00EAt\"\n", false)]
    public async Task PowerShellFilesWithAccentsCarryAByteOrderMarkForWindowsPowerShell(string content, bool marked)
    {
        var tool = new ScriptTools(101).Create().Single();
        var result = await tool.InvokeAsync(new AIFunctionArguments { ["scriptContent"] = content, ["language"] = "powershell" });
        var identifier = Assert.IsType<JsonElement>(result).GetString()!.Split(':')[1];
        try
        {
            var path = ArtifactStore.Default.Find(identifier, 101)!.Path;
            Assert.Equal(marked, (await File.ReadAllBytesAsync(path)).AsSpan().StartsWith(Encoding.UTF8.Preamble));
            Assert.Equal(content, await File.ReadAllTextAsync(path));
        }
        finally { ArtifactStore.Default.Remove(identifier, 101); }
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