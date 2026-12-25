using System.Diagnostics;
using System.Management.Automation.Language;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AzureFinOps.Dashboard.AI.Tools;

/// <summary>
/// Parses a generated PowerShell script with PowerShell's own parser before it is delivered, because the agent cannot
/// run it and a user who meets a parser error has to come back for another version. Nothing is executed. The content
/// is model-authored, so the parser never sees a keyword that makes it load files, and it runs in a short-lived child
/// process of this app that is killed when it takes too long or the turn is stopped.
/// </summary>
internal static partial class PowerShellSyntax
{
    /// <summary>Starts the app as the syntax worker instead of the web host.</summary>
    internal const string WorkerArgument = "--check-powershell-syntax";

    private const int MaxCharacters = 60_000;
    private const int MaxErrors = 3;
    private const int StackBytes = 16 * 1024 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly SemaphoreSlim Workers = new(2);

    internal sealed record Finding(int Line, string Message);

    /// <summary>What stops the script from parsing, or null when it parses or could not be checked.</summary>
    internal static async Task<string?> ErrorAsync(string script, CancellationToken cancellationToken)
    {
        var found = script.Length > MaxCharacters || NeedsLoading(script) ? null : await CheckAsync(script, Timeout, cancellationToken);
        Activity.Current?.SetTag("script.syntax", found is null ? "unchecked" : found.Length == 0 ? "valid" : "invalid");
        if (found is null or { Length: 0 }) return null;
        var lines = found.Take(MaxErrors).Select(error => $"line {error.Line}: {error.Message}");
        var more = found.Length > MaxErrors ? $" ({found.Length - MaxErrors} more)" : "";
        var quotes = TypographicQuote().IsMatch(script)
            ? " PowerShell reads the typographic quotes \u2018 \u2019 as ' and \u201C \u201D as \", so inside a string of the same kind they end it: put text with an apostrophe in a double-quoted string or a here-string, or double the quote."
            : "";
        return $"The PowerShell script does not parse, so no file was created. {string.Join(" ", lines)}{more}{quotes} Correct the script and call GenerateScript again.";
    }

    /// <summary>The worker's findings, or null when it did not finish. Cancelling the turn throws.</summary>
    internal static async Task<Finding[]?> CheckAsync(string script, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(timeout);
        try
        {
            await Workers.WaitAsync(stop.Token);
            try { return await RunWorkerAsync(script, stop.Token); }
            finally { Workers.Release(); }
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        // The worker could not start, or ended before it had read the script or written its findings.
        catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception or JsonException) { return null; }
    }

    private static async Task<Finding[]?> RunWorkerAsync(string script, CancellationToken cancellationToken)
    {
        // The shared framework's folder is <dotnet root>/shared/<framework>/<version>/.
        var root = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false, CreateNoWindow = true
        };
        start.ArgumentList.Add(typeof(PowerShellSyntax).Assembly.Location);
        start.ArgumentList.Add(WorkerArgument);
        // The app's environment holds credentials; the worker gets none of it.
        var system = Environment.GetEnvironmentVariable("SystemRoot");
        start.Environment.Clear();
        if (system is not null) start.Environment["SystemRoot"] = system;
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        start.Environment["DOTNET_gcServer"] = "0";
        start.Environment["DOTNET_GCHeapHardLimit"] = "0x10000000";

        using var worker = Process.Start(start)!;
        var output = worker.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errors = worker.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await worker.StandardInput.WriteAsync(script.AsMemory(), cancellationToken);
            worker.StandardInput.Close();
            await worker.WaitForExitAsync(cancellationToken);
        }
        finally
        {
            if (!worker.HasExited)
            {
                try { worker.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await worker.WaitForExitAsync(CancellationToken.None);
            }
            await Task.WhenAll(output, errors);
        }
        return worker.ExitCode == 0 ? JsonSerializer.Deserialize<Finding[]>(await output) : null;
    }

    /// <summary>The worker process: reads the script from standard input and writes its findings as JSON.</summary>
    internal static void RunWorker()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var script = input.ReadToEnd();
        Finding[] found = [];
        // The parser recurses, so it gets a large stack.
        var parser = new Thread(() => found = Parse(script), StackBytes);
        parser.Start();
        parser.Join();
        using var output = Console.OpenStandardOutput();
        JsonSerializer.Serialize(output, found);
    }

    private static Finding[] Parse(string script)
    {
        Parser.ParseInput(Neutralize(script), out _, out var errors);
        // A class can use a type from a module that only the user's machine has.
        return [.. errors.Where(error => error.ErrorId != "TypeNotFound").Select(error => new Finding(error.Extent.StartLineNumber,
            Restore(error.Message.Split('\n')[0].TrimEnd())))];
    }

    // While it only parses, PowerShell opens the file or module a "using module" or "using assembly" statement names and
    // loads the resources of a configuration block. Both keywords are misspelled wherever they stand, so no placement,
    // comment or string form can hide one, and with the same length, so line numbers hold. "using namespace" loads
    // nothing and stays. The comparison is the one PowerShell's keyword table uses.
    private static readonly (string Keyword, string Neutral)[] Loading = [("using", "usinq"), ("configuration", "configuratioq")];

    internal static string Neutralize(string script)
    {
        var text = new StringBuilder(script);
        foreach (var (keyword, neutral) in Loading)
            for (var at = script.IndexOf(keyword, StringComparison.OrdinalIgnoreCase); at >= 0; at = script.IndexOf(keyword, at + 1, StringComparison.OrdinalIgnoreCase))
                if (!NamespaceName().IsMatch(script, at + keyword.Length)) text[at + keyword.Length - 1] = neutral[^1];
        return text.ToString();
    }

    private static string Restore(string message) =>
        Loading.Aggregate(message, (text, word) => text.Replace(word.Neutral, word.Keyword, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"\G[ \t]+namespace[ \t]+[A-Za-z0-9_.]+[ \t]*(?=[;\r\n#]|<#|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamespaceName();

    // A misspelled statement makes what follows it look wrong, so a script that starts one with those keywords is
    // delivered unchecked instead of being rejected for it.
    private static bool NeedsLoading(string script) =>
        LoadingStatement().Matches(script).Any(match => match.Groups["using"] is not { Success: true } word || !NamespaceName().IsMatch(script, word.Index + word.Length));

    [GeneratedRegex(@"(?:^|[;}\]]|#>)[ \t]*(?:(?<using>using)(?=[ \t`<])|configuration[ \t]+['""]?[\w.$-]+['""]?\s*\{)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex LoadingStatement();

    [GeneratedRegex("[\u2018-\u201E]")]
    private static partial Regex TypographicQuote();
}
