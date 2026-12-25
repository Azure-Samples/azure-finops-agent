using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace AzureFinOps.Dashboard.AI.Tools;

/// <summary>
/// Parses a generated PowerShell script with PowerShell's own parser before it is delivered, because the agent cannot
/// run it and a user who meets a parser error has to come back for another version. Nothing is executed. The content
/// is model-authored, so the inputs on which the parser does more than read text are not checked at all.
/// </summary>
internal static partial class PowerShellSyntax
{
    private const int MaxCharacters = 60_000;
    private const int MaxNesting = 200;
    private const int MaxErrors = 3;
    private const int StackBytes = 16 * 1024 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>What stops the script from parsing, or null when it parses or was not checked.</summary>
    internal static string? Error(string script)
    {
        if (script.Length > MaxCharacters || LoadsWhileParsing(script) || Nesting(script) > MaxNesting) return null;
        ParseError[] errors = [];
        // The parser takes no cancellation token and recurses, so it gets its own bounded wait and a large stack.
        var parser = new Thread(() =>
        {
            try { Parser.ParseInput(script, out _, out errors); }
            catch (Exception) { errors = []; }
        }, StackBytes) { IsBackground = true, Name = "PowerShell syntax check" };
        parser.Start();
        if (!parser.Join(Timeout)) return null;

        // A class can use a type from a module that only the user's machine has.
        var found = errors.Where(error => error.ErrorId != "TypeNotFound").ToList();
        if (found.Count == 0) return null;
        var lines = found.Take(MaxErrors).Select(error => $"line {error.Extent.StartLineNumber}: {error.Message.Split('\n')[0].TrimEnd()}");
        var more = found.Count > MaxErrors ? $" ({found.Count - MaxErrors} more)" : "";
        var quotes = TypographicQuote().IsMatch(script)
            ? " PowerShell reads the typographic quotes \u2018 \u2019 as ' and \u201C \u201D as \", so inside a string of the same kind they end it: put text with an apostrophe in a double-quoted string or a here-string, or double the quote."
            : "";
        return $"The PowerShell script does not parse, so no file was created. {string.Join(" ", lines)}{more}{quotes} Correct the script and call GenerateScript again.";
    }

    // "using module" and "using assembly" open the named file, and a DSC configuration block loads its resources, while
    // the script is only being parsed.
    private static bool LoadsWhileParsing(string script) => LeadingUsing().IsMatch(script) || Configuration().IsMatch(script);

    // Unclosed or deeply nested brackets make the parser quadratic. Brackets inside strings count too; no real script comes near the limit.
    private static int Nesting(string script)
    {
        int depth = 0, deepest = 0;
        foreach (var character in script)
        {
            if (character is '(' or '[' or '{') deepest = Math.Max(deepest, ++depth);
            else if (character is ')' or ']' or '}') depth = Math.Max(0, depth - 1);
        }
        return deepest;
    }

    // A using statement can only follow comments, line breaks and other using statements; "using namespace" loads nothing.
    [GeneratedRegex(@"\A(?>(?:\s|\uFEFF|;|`\r?\n|\#[^\n]*|<\#(?s:.*?)\#>|using\s+namespace\s+[\w.]+(?=\s*(?:[;\r\n]|\z)))*)using(?![\w-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingUsing();

    [GeneratedRegex(@"(?:^|[;{}()|&>])[\s`]*configuration(?![\w-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Configuration();

    [GeneratedRegex("[\u2018-\u201E]")]
    private static partial Regex TypographicQuote();
}
