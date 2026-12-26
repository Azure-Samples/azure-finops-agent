using System.Diagnostics;
using System.Management.Automation;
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
        var found = script.Length > MaxCharacters ? null : await CheckAsync(script, Timeout, cancellationToken);
        Activity.Current?.SetTag("script.syntax", found is null ? "unchecked" : found.Length == 0 ? "valid" : "invalid");
        if (found is null or { Length: 0 }) return null;
        var lines = found.Take(MaxErrors).Select(error => $"line {error.Line}: {error.Message}");
        var more = found.Length > MaxErrors ? $" ({found.Length - MaxErrors} more)" : "";
        var quotes = TypographicQuote().IsMatch(script)
            ? " PowerShell reads the typographic quotes \u2018 \u2019 as ' and \u201C \u201D as \", so inside a string of the same kind they end it: put text with an apostrophe in a double-quoted string or a here-string, or double the quote."
            : "";
        return $"The PowerShell script does not parse, so no file was created. {string.Join(" ", lines)}{more}{quotes} Correct the script and call GenerateScript again.";
    }

    /// <summary>The worker's findings, or null when it did not finish or the script cannot be judged here. Cancelling the turn throws.</summary>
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
        Finding[]? found = null;
        // The parser recurses, so it gets a large stack.
        var parser = new Thread(() => found = Parse(script), StackBytes);
        parser.Start();
        parser.Join();
        using var output = Console.OpenStandardOutput();
        JsonSerializer.Serialize(output, found);
    }

    private static Finding[]? Parse(string script)
    {
        if (Checkable(script) is not { } text) return null;
        var parsed = Parser.ParseInput(text, out _, out var errors);
        // Windows PowerShell and Azure Automation run workflows; this parser does not know their language.
        if (errors.Any(error => error.ErrorId == "WorkflowNotSupportedInPowerShellCore")) return null;
        return [.. errors.Where(IsOwnError(text, parsed, errors)).Select(error => new Finding(error.Extent.StartLineNumber,
            Restore(error.Message.Split('\n')[0].TrimEnd())))];
    }

    // A script can use types from modules that only the user's machine has. Not knowing one is no error in the script, and
    // neither is an error that would be gone if the type were known. Every other error is the script's own.
    private static Func<ParseError, bool> IsOwnError(string text, ScriptBlockAst parsed, ParseError[] errors)
    {
        var unknown = errors.Where(IsUnknownType).Select(error => error.Extent).ToArray();
        var definitions = parsed.FindAll(node => node is TypeDefinitionAst, true).Cast<TypeDefinitionAst>().ToArray();
        var remaining = new Lazy<HashSet<(string, int)>>(() =>
        {
            Parser.ParseInput(WithUnknownValues(), out _, out var found);
            return [.. found.Select(error => (error.ErrorId, error.Extent.StartOffset))];
        });
        return error => !IsUnknownType(error) && (error.ErrorId switch
        {
            "InvalidUnderlyingType" => !HoldsUnknown(error.Extent),
            // Reported for the whole property, whose attributes can name unknown types of their own.
            "DscResourceInvalidKeyProperty" => !definitions.SelectMany(definition => definition.Members).OfType<PropertyMemberAst>()
                .Any(property => property.Extent.StartOffset == error.Extent.StartOffset && property.PropertyType is { } type && HoldsUnknown(type.Extent)),
            // The method or key can be inherited from an unknown class.
            "DscResourceMissingGetMethod" or "DscResourceMissingSetMethod" or "DscResourceMissingTestMethod" => !CanInherit(error),
            // Only the value given to Key says whether a property is the key.
            "DscResourceMissingKeyProperty" => !CanInherit(error) && !Lineage(error).SelectMany(type => type.Members).OfType<PropertyMemberAst>()
                .SelectMany(property => property.Attributes).Where(attribute => attribute.TypeName.GetReflectionAttributeType() == typeof(DscPropertyAttribute))
                .SelectMany(attribute => attribute.NamedArguments)
                .Any(argument => argument.ArgumentName.Equals("Key", StringComparison.OrdinalIgnoreCase) && HoldsUnknown(argument.Argument.Extent)),
            _ => !IsNotConstant(error) || Remains(error),
        });

        bool Remains(ParseError error) => remaining.Value.Contains((error.ErrorId, error.Extent.StartOffset));

        bool CanInherit(ParseError error) => Lineage(error).Any(type => type.BaseTypes.Any(parent => HoldsUnknown(parent.Extent)));

        // The class whose attribute the error is about, and the script's own classes it inherits from.
        HashSet<TypeDefinitionAst> Lineage(ParseError error)
        {
            var found = new HashSet<TypeDefinitionAst>();
            var next = new Stack<TypeDefinitionAst>(definitions.Where(definition => definition.Attributes.Any(attribute => Contains(attribute.Extent, error.Extent))));
            while (next.TryPop(out var type))
                if (found.Add(type))
                    foreach (var parent in type.BaseTypes)
                        if (Definition(parent.TypeName) is { } known) next.Push(known);
            return found;
        }

        // The script as it reads where the types exist: each value read from an unknown type is a constant of the same length.
        string WithUnknownValues()
        {
            var characters = text.ToCharArray();
            foreach (var value in parsed.FindAll(node => node is MemberExpressionAst { Static: true, Expression: TypeExpressionAst type, Member: StringConstantExpressionAst }
                and not InvokeMemberExpressionAst && IsUnknown(type.TypeName), true))
            {
                for (var at = value.Extent.StartOffset; at < value.Extent.EndOffset; at++)
                    if (characters[at] is not ('\r' or '\n')) characters[at] = 'x';
                characters[value.Extent.StartOffset] = characters[value.Extent.EndOffset - 1] = '\'';
            }
            return new(characters);
        }

        bool IsUnknown(ITypeName type) => HoldsUnknown(type.Extent) || type.GetReflectionType() is null && Definition(type) is null;

        // The script's own classes and enums have no reflection type while it is only parsed, but they are known inside the
        // script block that defines them. Functions can each define one of the same name, and the innermost block's counts.
        TypeDefinitionAst? Definition(ITypeName type) =>
            definitions.Where(definition => definition.Name.Equals(type.FullName, StringComparison.OrdinalIgnoreCase) && Contains(Scope(definition).Extent, type.Extent))
                .MaxBy(definition => Depth(Scope(definition)));

        static Ast Scope(Ast node)
        {
            do node = node.Parent; while (node is not ScriptBlockAst);
            return node;
        }

        static int Depth(Ast node)
        {
            var depth = 0;
            for (var parent = node.Parent; parent is not null; parent = parent.Parent) depth++;
            return depth;
        }

        bool HoldsUnknown(IScriptExtent extent) => unknown.Any(type => Contains(extent, type));

        static bool IsUnknownType(ParseError error) =>
            error.ErrorId is "TypeNotFound" or "TypeNotFoundWithMessage" or "CustomAttributeTypeNotFound" or "AmbiguousTypeReference";

        static bool IsNotConstant(ParseError error) => error.ErrorId.StartsWith("ParameterAttributeArgumentNeedsToBeConstant", StringComparison.Ordinal);

        static bool Contains(IScriptExtent outer, IScriptExtent inner) => outer.StartOffset <= inner.StartOffset && inner.EndOffset <= outer.EndOffset;
    }

    // While it only parses, PowerShell opens the file or module a "using module" or "using assembly" statement names and
    // loads the resources of a configuration block. Both keywords are misspelled wherever they stand, so no placement,
    // comment or string form can hide one, and only in their last letter, so positions hold and a backtick before the
    // word still means what it did (`U is a letter, `u starts a Unicode escape). The comparison is the one PowerShell's
    // keyword table uses. A longer name that starts with one, such as ConfigurationDefinitionAst, is never the keyword and
    // stays as it is, or a type PowerShell knows would look unknown.
    private const string Using = "using", NeutralUsing = "usinq", Configuration = "configuration", NeutralConfiguration = "configuratioq";

    internal static string Neutralize(string script) =>
        Respell(Respell(script, Using, NeutralUsing), Configuration, NeutralConfiguration);

    private static string Restore(string message) =>
        Respell(Respell(message, NeutralUsing, Using), NeutralConfiguration, Configuration);

    private static string Respell(string text, string word, string replacement)
    {
        var result = new StringBuilder(text);
        for (var at = 0; (at = text.IndexOf(word, at, StringComparison.OrdinalIgnoreCase)) >= 0; at += word.Length)
            if (at + word.Length == text.Length || !(char.IsAsciiLetterOrDigit(text[at + word.Length]) || text[at + word.Length] == '_'))
                result[at + word.Length - 1] = replacement[^1];
        return result.ToString();
    }

    /// <summary>
    /// The script as it can be parsed without loading anything, or null when a statement needs its module or resources:
    /// without them what follows looks wrong, so such a script is delivered unchecked instead of being rejected for it.
    /// So is one that already uses a misspelling, which would turn two of its names into one.
    /// PowerShell's own tokens of the misspelled script tell statements from text, and give back the two uses that load
    /// nothing and that its other rules depend on: "using namespace" and the $using: scope.
    /// </summary>
    internal static string? Checkable(string script)
    {
        if (script.Contains(NeutralUsing, StringComparison.OrdinalIgnoreCase) || script.Contains(NeutralConfiguration, StringComparison.OrdinalIgnoreCase)) return null;
        var neutral = Neutralize(script);
        var parsed = Parser.ParseInput(neutral, out var tokens, out _);
        var text = new StringBuilder(neutral);
        foreach (var command in parsed.FindAll(node => node is CommandAst { InvocationOperator: TokenKind.Unknown }, true).Cast<CommandAst>())
        {
            if (IsWord(command.CommandElements[0], NeutralConfiguration)) return null;
            if (!IsWord(command.CommandElements[0], NeutralUsing)) continue;
            if (command.CommandElements is not [_, var kind, StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord }] || !IsWord(kind, "namespace")) return null;
            GiveBack(command.Extent.StartOffset);
        }
        GiveBackScopes(tokens);
        return text.ToString();

        static bool IsWord(CommandElementAst element, string word) =>
            element is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name && name.Value.Equals(word, StringComparison.OrdinalIgnoreCase);

        void GiveBack(int offset) => text[offset + Using.Length - 1] = script[offset + Using.Length - 1];

        void GiveBackScopes(IEnumerable<Token> found)
        {
            foreach (var token in found)
            {
                if (token is VariableToken && token.Text.IndexOf(NeutralUsing + ":", StringComparison.OrdinalIgnoreCase) is var at and (1 or 2)) GiveBack(token.Extent.StartOffset + at);
                else if (token is StringExpandableToken { NestedTokens: { } nested }) GiveBackScopes(nested);
            }
        }
    }

    [GeneratedRegex("[\u2018-\u201E]")]
    private static partial Regex TypographicQuote();
}
