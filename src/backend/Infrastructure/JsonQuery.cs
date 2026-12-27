using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Linq.Dynamic.Core;
using System.Linq.Dynamic.Core.Exceptions;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AzureFinOps.Dashboard.Infrastructure;

/// <summary>
/// Stateless cropping of one JSON response. Its CLR shape is inferred on the fly, so the model reads a compact
/// schema and sends a Dynamic LINQ expression (C# lambda syntax) that returns only the data it needs. Nothing is
/// stored. Only LINQ, string, math and date members are callable, every enumeration is metered, and the output is capped.
/// </summary>
internal static partial class JsonQuery
{
    // A combined calculation retypes figures from earlier calls (nothing is stored between calls), so it can be long;
    // the step budget, deadline and output cap bound what it costs.
    internal const int MaxExpressionLength = 16_000;
    private const long MaxSteps = 20_000_000;
    private const int MaxDepth = 16;
    private const int MaxMapKeys = 64;
    private const int MaxRepairs = 16;
    private const int MaxText = 65_536;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly ParsingConfig Config = Settings();
    private static readonly ParsingConfig MathConfig = Settings(nullableMath: true);

    private static ParsingConfig Settings(bool nullableMath = false)
    {
        var config = new ParsingConfig
        {
            AllowNewToEvaluateAnyType = false,
            AllowEqualsAndToStringMethodsOnObject = true,
            IsCaseSensitive = true,
            DisableMemberAccessToIndexAccessorFallback = true,
            NumberParseCulture = CultureInfo.InvariantCulture,
            PrioritizePropertyOrFieldOverTheType = true,
        };
        if (nullableMath) config.ExpressionPromoter = new NullableArguments(config);
        return config;
    }

    // Lets a double? argument fill a double parameter. Used only after a Math call rejected one, because it would also turn
    // lifted double? arithmetic elsewhere in the query into plain double arithmetic.
    private sealed class NullableArguments(ParsingConfig config) : System.Linq.Dynamic.Core.Parser.ExpressionPromoter(config)
    {
        public override Expression? Promote(Expression source, Type type, bool exact, bool convertExpression) =>
            base.Promote(source, type, exact, convertExpression)
            ?? (exact || !type.IsValueType || Nullable.GetUnderlyingType(type) is not null || Nullable.GetUnderlyingType(source.Type) is not { } underlying ? null
                : base.Promote(Expression.Convert(source, underlying), type, exact, convertExpression));
    }

    /// <summary>A response body as a JSON tree: JSON as is, with column/row tables as objects; any other text as its lines.</summary>
    internal static JsonNode Parse(string body)
    {
        JsonNode? root = null;
        try { root = JsonNode.Parse(body); } catch (JsonException) { }
        return root is null ? new JsonObject { ["lines"] = new JsonArray([.. body.Split('\n').Select(line => (JsonNode?)line.TrimEnd('\r'))]) } : Tabulate(root);
    }

    /// <summary>The inferred shape as short indented lines, with a starter expression.</summary>
    internal static string Schema(JsonNode root, int maxLines = 120)
    {
        var shape = Infer(root);
        var lines = new List<string>();
        Render(shape, "it", 0, lines, maxLines);
        var example = Example(shape);
        return string.Join('\n', lines) + (example is null ? "" : $"\nExample: {example}");
    }

    /// <summary>The CLR type inferred for a response; responses of the same shape share one type.</summary>
    internal static Type Shape(JsonNode root) => Infer(root).Clr!;

    /// <summary>Evaluates the model's expression over the response root <c>it</c> and returns the result as JSON.
    /// <paramref name="whole"/> also receives the result before it is cropped to <paramref name="maxCharacters"/>, or null
    /// when it is over <see cref="RowKeeper.MaxCharacters"/>.</summary>
    internal static (string Json, string? Note) Evaluate(JsonNode root, string expression, int maxCharacters, CancellationToken cancellationToken, Action<string?>? whole = null)
    {
        if (expression.Length > MaxExpressionLength) throw new ArgumentException($"query is longer than {MaxExpressionLength} characters.");
        if (CancelledNegation(expression) is { } cancelled) throw new ArgumentException(cancelled);
        var text = Projections(expression);
        var numeric = NumericMembers().Matches(text).Select(match => match.Groups["m"].Value).ToHashSet(StringComparer.Ordinal);
        var shape = Infer(root, numeric);
        if (MapIndexed(shape, text)) Resolve(shape, "it", numeric);
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            LambdaExpression lambda;
            ParameterExpression parameter;
            List<string> absent;
            try { (lambda, parameter, absent) = ParseRepaired(shape, text, numeric); }
            catch (Exception error) when (Unbalanced(expression) is { } unbalanced) { throw new ArgumentException(unbalanced, error); }
            var instance = Materialize(root, shape);
            var budget = new Budget(cancellationToken);
            var body = new Hoist(parameter).Visit(new NullSafe().Visit(new Guard(budget).Visit(lambda.Body)))!;
            var compiled = Expression.Lambda(Expression.Convert(body, typeof(object)), parameter).Compile();
            var (json, note) = Serialize(compiled.DynamicInvoke(instance), maxCharacters, budget, whole);
            return absent.Count == 0 ? (json, note) : (json, (note is null ? "" : note + "\n") + Absent(absent));
        }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            if (NullMath(error.InnerException)) throw NullMathError(error.InnerException);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error.InnerException);
            throw;
        }
        catch (InvalidOperationException error) when (NullMath(error))
        {
            throw NullMathError(error);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    // A double? unwrapped for Math (MathConfig) was null in the data. The runtime words that error itself and reworded
    // it in .NET 11 ("Nullable object must have a value." before), so the text to recognize is taken from the runtime.
    private static bool NullMath(Exception error) =>
        error is InvalidOperationException && string.Equals(error.Message, EmptyNullableMessage(), StringComparison.Ordinal);

    private static string EmptyNullableMessage()
    {
        double? none = null;
        try
        {
            return none!.Value.ToString(CultureInfo.InvariantCulture);
        }
        catch (InvalidOperationException error)
        {
            return error.Message;
        }
    }

    private static InvalidOperationException NullMathError(Exception error) =>
        new("A null number was passed to Math; unwrap it with ?? (Math.Max(0, x.a ?? 0)).", error);

    // The shape is inferred from this one response, which omits null members and has no items in an empty list. When the
    // query reads a member this response lacks, or reads a keyed object as a collection, the shape widens to match (the
    // member reads as null) and the query parses again; the result names the absent members so a typo is not silent.
    private static (LambdaExpression Lambda, ParameterExpression Parameter, List<string> Absent) ParseRepaired(Node shape, string text, IReadOnlySet<string> numeric)
    {
        var absent = new List<string>();
        var config = Config;
        for (var attempt = 0; ; attempt++)
        {
            var parameter = Expression.Parameter(shape.Clr!, "it");
            try
            {
                return (DynamicExpressionParser.ParseLambda(config, [parameter], null, text), parameter, absent);
            }
            catch (ParseException error)
            {
                var message = error.Message;
                // A missing member followed by '.' is reported as an unknown type name; parsing only up to that member names its host type.
                if (NestedType().Match(message) is { Success: true } nested && Probe(config, text, nested.Groups["chain"].Value, error.Position, parameter) is { } probed)
                    message = probed;
                if (attempt < MaxRepairs && Widen(shape, message, text, absent)) { Resolve(shape, "it", numeric); continue; }
                // Math has no double? overloads; only then are double? arguments passed as double (a null one fails with a clear message).
                if (attempt < MaxRepairs && config == Config && MathOverload().IsMatch(message)) { config = MathConfig; continue; }
                if (MathOverload().IsMatch(message)) message += ". Numbers are double?; unwrap them for Math with ?? (Math.Max(0, (x.a ?? 0) - (x.b ?? 0)))";
                if (DuplicateName().IsMatch(message)) message += "; name each projected member once (new { x.kind, propertiesKind = x.properties.kind })";
                // A flag a query grouped by (Resource Graph summarize ... by isLegacy) arrives as 0 or 1, which the schema shows as double?.
                if (NumberBooleanComparison().IsMatch(message)) message += ". A member the schema shows as double? holds numbers, even a 0 or 1 flag: compare it with a number (x.legacy == 1); only a bool? member compares with true or false";
                if (IndexedLambda().IsMatch(text)) message += ". " + LinePositions;
                if (NotCollection().Match(message) is { Success: true } notList && RootLists(shape) is { Count: > 0 } lists
                    && (shape.Clr!.Name == notList.Groups["type"].Value || shape.Clr.FullName == notList.Groups["type"].Value))
                    message += $". The response root it is one object, not a list: count or iterate one of its lists ({string.Join(", ", lists.Select(list => list + ".Count()"))})";
                if (MissingMember().Match(message) is { Success: true } mapped && mapped.Groups["type"].Value.StartsWith("Dictionary", StringComparison.Ordinal))
                    message += $". This object is read as a map because the query also reads it by key or iterates it, so read its members by key too (x.properties[\"{mapped.Groups["member"].Value}\"])";
                // Inside a lambda a bare name is read from the lambda's item (an IGrouping in GroupBy(...).Select(g => ...)), not the response.
                else if (MissingMember().Match(message) is { Success: true } scoped && shape.Properties.ContainsKey(scoped.Groups["member"].Value)
                    && scoped.Groups["type"].Value != shape.Clr!.Name && scoped.Groups["type"].Value != shape.Clr.FullName)
                    message += $". Inside a lambda a name is read from the lambda's item; read the response's {scoped.Groups["member"].Value} as root.{scoped.Groups["member"].Value}";
                if (MissingMember().Match(message) is { Success: true } column && TableColumns(shape, column.Groups["type"].Value) is { } columns)
                    message += $". Each row of this table holds exactly its columns: {string.Join(", ", columns)}";
                if (error.Position >= 0) message += $" (at character {error.Position + 1}: {Excerpt(text, error.Position)})";
                throw new ArgumentException(absent.Count == 0 ? message : $"{message}. {Absent(absent)}", error);
            }
            // A predicate aggregate over a keyed object (notifications.Count(n => n.Value.enabled == true)) fails while its
            // lambda is bound instead of as a parse error; the object is then a map like any keyed object read as a collection.
            catch (InvalidOperationException) when (attempt < MaxRepairs && MapIterated(shape, text))
            {
                Resolve(shape, "it", numeric);
            }
            // A bare JSON boolean (value.Count(x => x.enabled)) is bool?, which a predicate cannot take.
            catch (InvalidOperationException error) when (Predicate().IsMatch(error.Message))
            {
                throw new ArgumentException($"{error.Message} Predicates need bool, and JSON booleans are bool? (null when absent): compare them (value.Count(x => x.enabled == true)).", error);
            }
            catch (InvalidOperationException error) when (PositionMethod().IsMatch(error.Message))
            {
                throw new ArgumentException($"{error.Message} {LinePositions}", error);
            }
        }
    }

    // Searching a long page by position otherwise turns into refetching it to bisect line ranges.
    private const string LinePositions = "Lists have no IndexOf/FindIndex and lambdas take one parameter (no (x, i) =>): lines.TakeWhile(l => !l.Contains(\"WS2\")).Count() is the first matching line's index, and lines.SkipWhile(l => !l.Contains(\"WS2\")).Take(60) reads the lines from it.";

    // The text around a parse error, so the model can see which part of a long query failed.
    internal static string Excerpt(string text, int position)
    {
        var at = Math.Clamp(position, 0, text.Length);
        var start = Math.Max(0, at - 30);
        var end = Math.Min(text.Length, at + 30);
        return (start > 0 ? "…" : "") + text[start..at] + "⟨here⟩" + text[at..end] + (end < text.Length ? "…" : "");
    }

    // A response root holding lists (value, rows, lines) is one object; reading it as a collection would count its fields.
    private static List<string> RootLists(Node root) =>
        root.Members is null ? [] : root.Members.Where(member => root.Properties[member.Key] is { } child && (child.Arrays > 0 || child.ForceList))
            .Select(member => member.Value.Identifier).ToList();

    private static bool IsRootWithLists(Node node, string path) => path == "it" && RootLists(node).Count > 0;

    // A string key read (parameters["effect"]) of an object is a map read; member access cannot take a key.
    private static bool MapIndexed(Node shape, string text) =>
        Force(shape, StringIndexed().Matches(text).Select(match => match.Groups["m"].Value).ToHashSet(StringComparer.Ordinal));

    private static bool MapIterated(Node shape, string text) =>
        Force(shape, Iterated().Matches(text).Select(match => match.Groups["m"].Value).ToHashSet(StringComparer.Ordinal));

    private static bool Force(Node shape, HashSet<string> names)
    {
        var changed = false;
        foreach (var (node, path) in Walk(shape, "it").ToList())
            if (node.Members is not null && !node.ForceMap && !IsRootWithLists(node, path) && Segment(path) is { } name && names.Contains(name))
            {
                node.ForceMap = true;
                changed = true;
            }
        return changed;
    }

    private static string? Probe(ParsingConfig config, string text, string chain, int position, ParameterExpression parameter)
    {
        var start = text[..Math.Clamp(position, 0, text.Length)].LastIndexOf(chain, StringComparison.Ordinal);
        if (start < 0) return null;
        try
        {
            DynamicExpressionParser.ParseLambda(config, [parameter], null, text[..(start + chain.Split('.')[0].Length)]);
            return null;
        }
        catch (ParseException error) when (MissingMember().IsMatch(error.Message))
        {
            return error.Message;
        }
        catch (ParseException)
        {
            return null;
        }
    }

    private static string Absent(List<string> members) => $"Not in this response, so read as null: {string.Join(", ", members)}.";

    private static bool Widen(Node shape, string message, string text, List<string> absent)
    {
        var changed = false;
        var missing = MissingMember().Match(message);
        if (missing.Success && missing.Groups["type"].Value == "Char")
        {
            // A never-seen member the query iterates (b.properties.notifications.Select(p => p.Key)) is a list of unknown
            // items, not a string of characters, but only where the query iterates it through that member's own parent: a
            // root value.Select(...) must not make the never-seen d.name.value of an empty Azure Monitor timeseries a list.
            var iterated = IteratedReads().Matches(text).Select(match => (Host: match.Groups["host"].Value, Member: match.Groups["m"].Value)).ToList();
            foreach (var (node, path) in Walk(shape, "it").ToList())
                if (node.Unknown && !node.ForceList && node.Properties.Count == 0 && Segment(path) is { } name
                    && iterated.Any(read => read.Member == name && IteratedThrough(shape, path, read.Host)))
                {
                    node.ForceList = true;
                    changed = true;
                }
        }
        else if (missing.Success)
        {
            var member = missing.Groups["member"].Value;
            var type = missing.Groups["type"].Value;
            // A never-seen node gains the member only where the query reads it through that node (x.properties.kind widens
            // properties, never a sibling x.kind the query compares as a string). List items and map values are read through
            // lambda parameters, so they always qualify.
            var reads = MemberReads().Matches(text).Select(match => match.Groups["host"].Value + "." + match.Groups["member"].Value).ToHashSet(StringComparer.Ordinal);
            foreach (var (node, path) in Walk(shape, "it").ToList())
            {
                var observed = node.Members is not null && (node.Clr!.Name == type || node.Clr.FullName == type);
                var unknown = type == "String" && node.Clr == typeof(string) && node.Unknown && (Segment(path) is not { } name || reads.Contains(name + "." + member));
                // A table row holds exactly its columns, so a column it lacks is misnamed and fails instead of reading as null
                // (an assessment read a TagKey grouping's r.CostCenter as null and reported its cost as untagged, 18 November 2026).
                if (!observed && !unknown || node.Closed || node.Properties.ContainsKey(member)
                    || node.Members?.Values.Any(known => known.Identifier.Equals(member, StringComparison.OrdinalIgnoreCase)) == true)
                    continue;
                node.Properties[member] = new Node();
                if (!node.Unknown) absent.Add($"{path}.{member}");
                changed = true;
            }
        }
        else if (NotCollection().Match(message) is { Success: true } method && CollectionMethods.Contains(method.Groups["method"].Value))
        {
            foreach (var (node, path) in Walk(shape, "it"))
                if (node.Members is not null && (node.Clr!.Name == method.Groups["type"].Value || node.Clr.FullName == method.Groups["type"].Value)
                    && !node.ForceMap && !IsRootWithLists(node, path))
                {
                    node.ForceMap = true;
                    changed = true;
                }
        }
        return changed;
    }

    private static IEnumerable<(Node Node, string Path)> Walk(Node node, string path)
    {
        yield return (node, path);
        List<(Node Node, string Path)> children = node.IsMap ? node.Value is null ? [] : [(node.Value, path + "[key]")]
            : (node.Arrays > 0 || node.ForceList) && node.Element is not null ? [(node.Element, path + "[]")]
            : node.Members?.Select(member => (node.Properties[member.Key], path + "." + member.Value.Identifier)).ToList() ?? [];
        foreach (var (child, childPath) in children)
            foreach (var item in Walk(child, childPath)) yield return item;
    }

    // The member name a path ends with; null for a list item or map value.
    private static string? Segment(string path) => path.EndsWith(']') ? null : path[(path.LastIndexOf('.') + 1)..];

    // Whether an iterating read host.member (host empty for a bare name, ")" or "]" for an expression's result) can reach
    // the member at path: a named parent is the host itself; a root member is read bare or through it or root; a list item
    // or map value through a lambda parameter or an expression, or bare when the root has no member of that name.
    private static bool IteratedThrough(Node root, string path, string host)
    {
        var parent = path[..path.LastIndexOf('.')];
        if (parent == "it") return host is "" or "it" or "root";
        if (parent.EndsWith(']'))
            return host is not ("it" or "root") && (host.Length > 0 || root.Members?.Values.Any(member => member.Identifier == Segment(path)) != true);
        return Segment(parent) == host;
    }

    private static readonly HashSet<string> CollectionMethods = [.. typeof(Enumerable).GetMethods().Select(method => method.Name)];

    /// <summary>
    /// A negated bool test compared with false (or != true), such as !x.name.Contains("mini") == false, cancels its own
    /// negation and keeps exactly the rows the ! meant to drop. It is never what a query means, so it is rejected
    /// before any request with the two intended forms.
    /// </summary>
    internal static string? CancelledNegation(string expression)
    {
        var match = CancelledNegationPattern().Match(expression);
        if (!match.Success) return null;
        var test = match.Groups["test"].Value.Trim();
        if (test.StartsWith('(') && test.EndsWith(')')) test = test[1..^1].Trim();
        return $"query compares a negated test with {match.Groups["literal"].Value} ({match.Value.Trim()}), which cancels the ! and keeps only the rows where {test} is true. " +
            $"Write {test} to keep those rows or !{test} to drop them, or remove the clause if it should not filter.";
    }

    /// <summary>
    /// The bracket or quote that keeps a query from parsing. <see cref="Projections"/> cannot rewrite an unclosed
    /// <c>new { a = ... }</c>, so the parser otherwise blames its first name: "No property or field 'a' exists".
    /// </summary>
    internal static string? Unbalanced(string expression)
    {
        var open = new Stack<int>();
        for (var at = 0; at < expression.Length; at++)
        {
            var character = expression[at];
            if (character is '"' or '\'')
            {
                var end = ClosingQuote(expression, at);
                if (end < 0) return $"the {character} at character {at + 1} is never closed: {Excerpt(expression, at)}";
                at = end;
            }
            else if (character is '(' or '{' or '[') open.Push(at);
            else if (character is ')' or '}' or ']')
            {
                if (!open.Any(each => Closer(expression[each]) == character)) return $"the {character} at character {at + 1} closes nothing: {Excerpt(expression, at)}";
                var start = open.Pop();
                var opener = expression[start];
                if (character != Closer(opener))
                    return $"the {opener} at character {start + 1} has no {Closer(opener)} before the {character} at character {at + 1}: {Excerpt(expression, start)}";
            }
        }
        return open.TryPop(out var last) ? $"the {expression[last]} at character {last + 1} has no {Closer(expression[last])}: {Excerpt(expression, last)}" : null;

        static char Closer(char opener) => opener switch { '(' => ')', '{' => '}', _ => ']' };
    }

    // ! followed by a call chain ending in a method call (or a parenthesized test), then == false or != true.
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\w.)\]!=<>])!\s*(?<test>\((?:[^()]|\([^()]*\))*\)|[A-Za-z_]\w*(?:\s*\??\.\s*\w+)*\s*\((?:[^()]|\([^()]*\))*\)(?:\s*\??\.\s*\w+\s*\((?:[^()]|\([^()]*\))*\))*)\s*(?:==\s*(?<literal>false)|!=\s*(?<literal>true))\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex CancelledNegationPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"No property or field '(?<member>\w+)' exists in type '(?<type>[^']+)'", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex MissingMember();

    // host.member pairs the query reads (x.properties.kind yields x.properties and properties.kind).
    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?<host>\w+)(?=\s*\??\.\s*(?<member>\w+))", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex MemberReads();

    [System.Text.RegularExpressions.GeneratedRegex(@"^The identifier '\w+' was defined more than once", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex DuplicateName();

    // A number compared with a boolean literal, in either order (x.flag == true where flag is double?).
    [System.Text.RegularExpressions.GeneratedRegex(@"incompatible with operand types '(?:Double|Single|Decimal|Int32|Int64)\??' and 'Boolean\??'|incompatible with operand types 'Boolean\??' and '(?:Double|Single|Decimal|Int32|Int64)\??'", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex NumberBooleanComparison();

    // Members the query enumerates with a lambda or a LINQ operator.
    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?<m>\w+)\s*\??\.\s*(?:Select|SelectMany|Where|Any|All|Count|Sum|Average|Min|Max|OrderBy|OrderByDescending|GroupBy|First|FirstOrDefault|Last|LastOrDefault|Take|Skip|Distinct|ToList|ToArray)\s*\(", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Iterated();

    // The same enumerations with the name or expression each member is read through (t.metadatavalues.FirstOrDefault(...)
    // yields t and metadatavalues; a bare value.Select(...) has an empty host).
    [System.Text.RegularExpressions.GeneratedRegex(@"(?:(?<host>\b\w+|[)\]])\s*\??\.\s*)?\b(?<m>\w+)\s*\??\.\s*(?:Select|SelectMany|Where|Any|All|Count|Sum|Average|Min|Max|OrderBy|OrderByDescending|GroupBy|First|FirstOrDefault|Last|LastOrDefault|Take|Skip|Distinct|ToList|ToArray)\s*\(", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex IteratedReads();

    // Members the query reads with a string key: parameters["effect"].
    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?<m>\w+)\s*\??\[\s*""", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex StringIndexed();

    [System.Text.RegularExpressions.GeneratedRegex(@"^No generic method '(?:Where|Count|LongCount|Any|All|First|FirstOrDefault|Last|LastOrDefault|Single|SingleOrDefault|SkipWhile|TakeWhile)' on type 'System\.Linq\.Enumerable'", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Predicate();

    [System.Text.RegularExpressions.GeneratedRegex(@"^No generic method '(?:IndexOf|LastIndexOf|FindIndex|FindLastIndex)' on type 'System\.Linq\.Enumerable'", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex PositionMethod();

    // A two-parameter (item, index) lambda, which Dynamic LINQ reads as a member of the item.
    [System.Text.RegularExpressions.GeneratedRegex(@"\(\s*\w+\s*,\s*\w+\s*\)\s*=>", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex IndexedLambda();

    [System.Text.RegularExpressions.GeneratedRegex(@"No applicable (aggregate )?method '(?<method>\w+)' exists in type '(?<type>[^']+)'", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex NotCollection();

    [System.Text.RegularExpressions.GeneratedRegex(@"No applicable method '\w+' exists in type 'Math'", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex MathOverload();

    [System.Text.RegularExpressions.GeneratedRegex(@"^Type '(?<chain>\w+(\.\w+)*)' not found", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex NestedType();

    // Member names the query uses as numbers: x.m ?? 0, x.m * 2, x.m > 5, 1 - x.m, Sum(r => r.m), Math.Round(x.m, ...).
    // A member never seen with a value (in an empty list, or null or absent throughout) takes double? when used this way.
    [System.Text.RegularExpressions.GeneratedRegex(@"\.(?<m>\w+)\s*(?:\?\?\s*[-+]?\d|[*/%-]|<=?|>=?|[!=]=\s*[-+]?\d)|(?:[*/%-]|<=?|(?<![=-])>=?)\s*\w+(?:\.\w+)*\.(?<m>\w+)\b(?!\s*\()|(?:Sum|Average|Min|Max)\(\s*\w+\s*=>\s*\w+(?:\.\w+)*\.(?<m>\w+)\s*\)|Math\.\w+\(\s*\(?\s*\w+(?:\.\w+)*\.(?<m>\w+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex NumericMembers();

    // Index just after a string or char literal starting at index, or index when there is none.
    private static int Literal(string text, int index)
    {
        if (text[index] is not ('"' or '\'')) return index;
        var end = ClosingQuote(text, index);
        return end < 0 ? text.Length : end + 1;
    }

    // Where the quote opened at index is closed; -1 when it never is.
    private static int ClosingQuote(string text, int index)
    {
        for (var at = index + 1; at < text.Length; at++)
        {
            if (text[at] == '\\') at++;
            else if (text[at] == text[index]) return at;
        }
        return -1;
    }

    /// <summary>
    /// Dynamic LINQ spells projections <c>new (expr as name)</c>; C#'s <c>new { name = expr }</c> is accepted too. A C# cast
    /// to a numeric type, <c>(double?)null</c> or <c>(int)(x.a ?? 0)</c>, becomes Dynamic LINQ's <c>double?(null)</c> form.
    /// </summary>
    internal static string Projections(string expression)
    {
        var output = new StringBuilder(expression.Length + 16);
        for (var index = 0; index < expression.Length;)
        {
            if (Literal(expression, index) is var end && end > index) { output.Append(expression, index, end - index); index = end; continue; }
            if (expression[index] == '(' && CastPattern().Match(expression, index) is { Success: true } cast
                && Operand(expression, index + cast.Length) is var (from, to) && to > from)
            {
                output.Append(cast.Groups["type"].Value).Append(cast.Groups["nullable"].Success ? "?" : "")
                    .Append('(').Append(Projections(expression[from..to])).Append(')');
                index = to;
                continue;
            }
            if (string.CompareOrdinal(expression, index, "new", 0, 3) == 0 && (index == 0 || !IsWord(expression[index - 1])))
            {
                var open = index + 3;
                while (open < expression.Length && char.IsWhiteSpace(expression[open])) open++;
                if (open < expression.Length && expression[open] is '{' or '(' && Close(expression, open) is var close && close > open)
                {
                    var members = Split(expression[(open + 1)..close]).Select(member =>
                    {
                        var text = Projections(member.Trim());
                        var equals = Assignment(text);
                        return equals > 0 ? $"({text[(equals + 1)..].Trim()}) as {text[..equals].Trim()}" : text;
                    });
                    output.Append("new (").AppendJoin(", ", members).Append(')');
                    index = close + 1;
                    continue;
                }
            }
            output.Append(expression[index++]);
        }
        return output.ToString();

        static bool IsWord(char character) => char.IsAsciiLetterOrDigit(character) || character == '_';

        static int Close(string text, int open)
        {
            var depth = 0;
            for (var at = open; at < text.Length;)
            {
                if (Literal(text, at) is var end && end > at) { at = end; continue; }
                if (text[at] is '(' or '{' or '[') depth++;
                else if (text[at] is ')' or '}' or ']' && --depth == 0) return at;
                at++;
            }
            return -1;
        }

        static List<string> Split(string text)
        {
            var parts = new List<string>();
            var depth = 0;
            var start = 0;
            for (var at = 0; at < text.Length;)
            {
                if (Literal(text, at) is var end && end > at) { at = end; continue; }
                if (text[at] is '(' or '{' or '[') depth++;
                else if (text[at] is ')' or '}' or ']') depth--;
                else if (text[at] == ',' && depth == 0) { parts.Add(text[start..at]); start = at + 1; }
                at++;
            }
            if (text[start..].Trim().Length > 0) parts.Add(text[start..]);
            return parts;
        }

        // "name = expr" (not ==, =>, <=, >= or !=) at the start of a member.
        static int Assignment(string member)
        {
            var at = 0;
            while (at < member.Length && IsWord(member[at])) at++;
            if (at == 0 || char.IsAsciiDigit(member[0])) return -1;
            while (at < member.Length && char.IsWhiteSpace(member[at])) at++;
            return at < member.Length - 1 && member[at] == '=' && member[at + 1] is not ('=' or '>') ? at : -1;
        }

        // The extent of a cast's operand starting at index (leading spaces skipped): an optional sign or !, then a
        // parenthesized group, literal, number or name, followed by member reads, calls and indexers.
        static (int From, int To) Operand(string text, int index)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
            var from = index;
            while (index < text.Length && text[index] is '-' or '+' or '!') index++;
            if (index >= text.Length) return (from, from);
            if (text[index] == '(') { var close = Close(text, index); if (close < 0) return (from, from); index = close + 1; }
            else if (Literal(text, index) is var end && end > index) index = end;
            else if (IsWord(text[index])) while (index < text.Length && (IsWord(text[index]) || text[index] == '.' && index + 1 < text.Length && char.IsAsciiDigit(text[index + 1]))) index++;
            else return (from, from);
            while (index < text.Length)
            {
                var next = index;
                while (next < text.Length && char.IsWhiteSpace(text[next])) next++;
                if (next < text.Length && text[next] is '(' or '[')
                {
                    var close = Close(text, next);
                    if (close < 0) break;
                    index = close + 1;
                    continue;
                }
                var dot = next < text.Length - 1 && text[next] == '?' && text[next + 1] == '.' ? next + 2 : next < text.Length && text[next] == '.' ? next + 1 : -1;
                if (dot < 0) break;
                while (dot < text.Length && char.IsWhiteSpace(text[dot])) dot++;
                if (dot >= text.Length || !IsWord(text[dot])) break;
                while (dot < text.Length && IsWord(text[dot])) dot++;
                index = dot;
            }
            return (from, index);
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\G\(\s*(?<type>sbyte|byte|short|ushort|int|uint|long|ulong|float|double|decimal)\s*(?<nullable>\?)?\s*\)(?=\s*[\w(""'!+-])", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex CastPattern();

    // ---- shape inference -------------------------------------------------------------------------------------------

    private sealed class Node
    {
        public int Strings, Numbers, Bools, Objects, Arrays, Nulls;
        public long Items;
        public int MaxItems;
        public readonly Dictionary<string, Node> Properties = new(StringComparer.Ordinal);
        public Node? Element;
        public readonly HashSet<string> Distinct = new(StringComparer.Ordinal);
        public double Min = double.MaxValue, Max = double.MinValue;
        public Type? Clr;
        public Dictionary<string, (string Identifier, PropertyInfo Property)>? Members;
        public bool IsMap;
        public bool ForceMap;
        public bool ForceList;
        public Node? Value;
        // Row objects built from a column/row table (Tabulate). Each holds exactly the table's columns.
        public int TableRows;

        // Nothing but null was seen here (an empty list's items, a null or absent member), so a query may read it as anything.
        public bool Unknown => Strings + Numbers + Bools + Objects + Arrays == 0;

        // Every object seen here is a table row, so a member it lacks is a misnamed column, never an optional one.
        public bool Closed => TableRows > 0 && TableRows == Objects;
    }

    private static Node Infer(JsonNode root, IReadOnlySet<string>? numeric = null)
    {
        var shape = new Node();
        Observe(root, shape, 0);
        Resolve(shape, "it", numeric ?? new HashSet<string>());
        return shape;
    }

    private static void Observe(JsonNode? value, Node node, int depth)
    {
        switch (value)
        {
            case null: node.Nulls++; break;
            case JsonObject item when depth < MaxDepth:
                node.Objects++;
                foreach (var (name, child) in item)
                {
                    if (!node.Properties.TryGetValue(name, out var property)) node.Properties[name] = property = new Node();
                    Observe(child, property, depth + 1);
                }
                if (TabulatedRows(item) is { } rows && node.Properties["rows"].Element is { } row) row.TableRows += rows;
                break;
            case JsonArray list when depth < MaxDepth:
                node.Arrays++;
                node.Items += list.Count;
                node.MaxItems = Math.Max(node.MaxItems, list.Count);
                node.Element ??= new Node();
                foreach (var child in list) Observe(child, node.Element, depth + 1);
                break;
            case JsonValue scalar when scalar.GetValueKind() == JsonValueKind.Number:
                node.Numbers++;
                var number = scalar.GetValue<double>();
                node.Min = Math.Min(node.Min, number);
                node.Max = Math.Max(node.Max, number);
                break;
            case JsonValue scalar when scalar.GetValueKind() is JsonValueKind.True or JsonValueKind.False: node.Bools++; break;
            default:
                node.Strings++;
                var text = value is JsonValue { } s && s.GetValueKind() == JsonValueKind.String ? s.GetValue<string>() : value.ToJsonString();
                if (node.Distinct.Count <= 12) node.Distinct.Add(text.Length > 60 ? text[..60] + "…" : text);
                break;
        }
    }

    private static void Resolve(Node node, string name, IReadOnlySet<string> numeric)
    {
        node.IsMap = false;
        node.Members = null;
        node.Value = null;
        var kinds = (node.Strings > 0 ? 1 : 0) + (node.Numbers > 0 ? 1 : 0) + (node.Bools > 0 ? 1 : 0) + (node.Objects > 0 ? 1 : 0) + (node.Arrays > 0 ? 1 : 0);
        // A list's items are resolved under their own name, not the list's: a query that uses a member named like the list
        // as a number (x.consumedQuantity.value ?? 0) must not turn the never-seen items of an empty Graph value list into
        // numbers, which would make x.serviceId an error instead of a member read as null.
        if (node.Unknown && node.ForceList)
        {
            node.Element ??= new Node();
            Resolve(node.Element, name + "[]", numeric);
            node.Clr = typeof(List<>).MakeGenericType(node.Element.Clr!);
            return;
        }
        if (node.Unknown && node.Properties.Count == 0) { node.Clr = numeric.Contains(name) ? typeof(double?) : typeof(string); return; }
        if (kinds > 1 || node.Strings > 0) { node.Clr = typeof(string); return; }
        if (node.Numbers > 0) { node.Clr = typeof(double?); return; }
        if (node.Bools > 0) { node.Clr = typeof(bool?); return; }
        if (node.Arrays > 0)
        {
            node.Element ??= new Node();
            Resolve(node.Element, name + "[]", numeric);
            node.Clr = typeof(List<>).MakeGenericType(node.Element.Clr!);
            return;
        }
        // Objects with open-ended keys (tags, more keys than a real type has, or read as a collection) are maps of their merged values.
        if (node.ForceMap || name is "tags" || node.Properties.Count is 0 or > MaxMapKeys)
        {
            var value = new Node();
            foreach (var child in node.Properties.Values) Merge(value, child);
            Resolve(value, name, numeric);
            node.IsMap = true;
            node.Value = value;
            node.Clr = typeof(Dictionary<,>).MakeGenericType(typeof(string), value.Clr!);
            return;
        }
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var properties = new List<(string Json, string Identifier, Node Node)>();
        foreach (var (json, child) in node.Properties)
        {
            Resolve(child, json, numeric);
            var identifier = Identifier(json);
            while (!used.Add(identifier)) identifier += "_";
            properties.Add((json, identifier, child));
        }
        node.Clr = properties.Count == 0 ? typeof(DynamicClass)
            : DynamicClassFactory.CreateType([.. properties.Select(property => new DynamicProperty(property.Identifier, property.Node.Clr!))], createParameterCtor: false);
        node.Members = properties.ToDictionary(property => property.Json, property => (property.Identifier, node.Clr.GetProperty(property.Identifier)!), StringComparer.Ordinal);
    }

    private static void Merge(Node into, Node from)
    {
        into.Strings += from.Strings;
        into.Numbers += from.Numbers;
        into.Bools += from.Bools;
        into.Objects += from.Objects;
        into.Arrays += from.Arrays;
        into.Nulls += from.Nulls;
        into.TableRows += from.TableRows;
        into.Items += from.Items;
        into.MaxItems = Math.Max(into.MaxItems, from.MaxItems);
        into.Min = Math.Min(into.Min, from.Min);
        into.Max = Math.Max(into.Max, from.Max);
        foreach (var text in from.Distinct) { if (into.Distinct.Count <= 12) into.Distinct.Add(text); }
        foreach (var (name, child) in from.Properties)
        {
            if (!into.Properties.TryGetValue(name, out var property)) into.Properties[name] = property = new Node();
            Merge(property, child);
        }
        if (from.Element is not null) Merge(into.Element ??= new Node(), from.Element);
    }

    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase) { "it", "parent", "root", "new", "iif", "np", "true", "false", "null", "and", "or", "not", "as", "is", "in", "mod", "eq", "ne", "lt", "le", "gt", "ge" };

    internal static string Identifier(string json)
    {
        var text = new StringBuilder(json.Length);
        foreach (var character in json) text.Append(char.IsAsciiLetterOrDigit(character) || character == '_' ? character : '_');
        if (text.Length == 0 || char.IsAsciiDigit(text[0]) || Keywords.Contains(text.ToString())) text.Insert(0, '_');
        return text.ToString();
    }

    private static object? Materialize(JsonNode? value, Node node)
    {
        if (value is null) return null;
        if (node.Clr == typeof(string))
            return value is JsonValue scalar && scalar.GetValueKind() == JsonValueKind.String ? scalar.GetValue<string>() : value.ToJsonString();
        if (node.Clr == typeof(double?)) return value is JsonValue number && number.GetValueKind() == JsonValueKind.Number ? number.GetValue<double>() : null;
        if (node.Clr == typeof(bool?)) return value is JsonValue flag && flag.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? flag.GetValue<bool>() : null;
        if (value is JsonArray list && node.Element is not null)
        {
            var items = (IList)Activator.CreateInstance(node.Clr!)!;
            foreach (var child in list) items.Add(Materialize(child, node.Element));
            return items;
        }
        if (value is not JsonObject item) return null;
        if (node.IsMap)
        {
            var map = (IDictionary)Activator.CreateInstance(node.Clr!)!;
            foreach (var (name, child) in item) map[name] = Materialize(child, node.Value!);
            return map;
        }
        var instance = Activator.CreateInstance(node.Clr!)!;
        foreach (var (name, child) in item)
            if (node.Members!.TryGetValue(name, out var member)) member.Property.SetValue(instance, Materialize(child, node.Properties[name]));
        return instance;
    }

    // Column/row tables (Cost Management, Log Analytics, Resource Graph table format) become arrays of named objects.
    private static JsonNode Tabulate(JsonNode node)
    {
        if (node is JsonArray array)
            foreach (var child in array) { if (child is not null) Tabulate(child); }
        if (node is not JsonObject item) return node;
        if (item["columns"] is JsonArray columns && item["rows"] is JsonArray rows && columns.Count > 0
            && columns.All(column => column is JsonObject named && named["name"] is JsonValue) && rows.All(row => row is JsonArray))
        {
            var names = new List<string>();
            foreach (var column in columns)
            {
                var name = column!["name"]!.ToString();
                while (names.Contains(name, StringComparer.OrdinalIgnoreCase)) name += "_";
                names.Add(name);
            }
            item["rows"] = new JsonArray([.. rows.Select(row => (JsonNode?)new JsonObject(
                names.Select((name, index) => KeyValuePair.Create(name, ((JsonArray)row!).ElementAtOrDefault(index)?.DeepClone()))))]);
        }
        foreach (var (_, child) in item) { if (child is not null) Tabulate(child); }
        return node;
    }

    // The row count of a table Tabulate built: named columns, and rows that are objects holding exactly those columns.
    private static int? TabulatedRows(JsonObject item) =>
        item["columns"] is JsonArray { Count: > 0 } columns && item["rows"] is JsonArray rows
        && columns.All(column => column is JsonObject named && named["name"] is JsonValue)
        && rows.All(row => row is JsonObject cells && cells.Count == columns.Count) ? rows.Count : null;

    // The columns of the table whose rows have this type, for an error that names a column the table lacks.
    private static List<string>? TableColumns(Node shape, string type) =>
        Walk(shape, "it").Select(entry => entry.Node)
            .FirstOrDefault(node => node.Closed && node.Members is not null && (node.Clr!.Name == type || node.Clr.FullName == type))
            ?.Members!.Values.Select(member => member.Identifier).ToList();

    // ---- schema text -----------------------------------------------------------------------------------------------

    private static void Render(Node node, string name, int indent, List<string> lines, int maxLines)
    {
        if (lines.Count >= maxLines) return;
        var pad = new string(' ', indent * 2);
        var line = $"{pad}{name}: {TypeName(node)}{Detail(node)}";
        lines.Add(line);
        if (lines.Count >= maxLines) { lines.Add($"{pad}… schema truncated"); return; }
        var target = node.Element is not null && node.Arrays > 0 ? Unwrap(node) : node;
        if (target.IsMap && target.Value?.Members is not null) target = target.Value;
        if (target.Members is null) return;
        foreach (var (json, member) in target.Members)
        {
            var label = member.Identifier == json ? member.Identifier : $"{member.Identifier} (JSON \"{json}\")";
            Render(target.Properties[json], label, indent + 1, lines, maxLines);
        }
    }

    private static Node Unwrap(Node node)
    {
        while (node.Arrays > 0 && node.Element is not null) node = node.Element;
        return node;
    }

    private static string TypeName(Node node) =>
        node.Clr == typeof(string) ? "string" : node.Clr == typeof(double?) ? "double?" : node.Clr == typeof(bool?) ? "bool?"
        : node.IsMap ? $"Dictionary<string,{TypeName(node.Value!)}> (m[\"key\"] is null when absent; m.Select(p => p.Value))"
        : node.Arrays > 0 && node.Element is not null ? $"List<{(node.Element.Unknown ? "object" : TypeName(node.Element))}>" : "object";

    private static string Detail(Node node)
    {
        if (node.Arrays > 0) return node.Arrays == 1 ? $"  [{node.Items} items]" : $"  [up to {node.MaxItems} items]";
        if (node.Clr == typeof(double?) && node.Numbers > 0)
            return node.Min == node.Max ? $"  = {node.Min.ToString(CultureInfo.InvariantCulture)}" : $"  {node.Min.ToString(CultureInfo.InvariantCulture)}..{node.Max.ToString(CultureInfo.InvariantCulture)}";
        if (node.Clr != typeof(string) || node.Distinct.Count == 0) return node.Nulls > 0 && node.Strings == 0 ? "  (always null)" : "";
        var values = string.Join(", ", node.Distinct.Take(12).Select(value => JsonSerializer.Serialize(value)));
        return node.Distinct.Count <= 12 && node.Strings > node.Distinct.Count ? $"  one of {values}" : $"  e.g. {string.Join(", ", node.Distinct.Take(3).Select(value => JsonSerializer.Serialize(value)))}";
    }

    private static string? Example(Node root)
    {
        // The largest collection is where cropping pays; filter on its first text field and project two fields.
        (string Path, Node Node)? best = null;
        void Find(Node node, string path)
        {
            if (node.Arrays > 0 && node.Element?.Members is { Count: > 0 } && (best is null || node.Items > best.Value.Node.Items)) best = (path, node);
            if (node.Members is not null)
                foreach (var (json, member) in node.Members) Find(node.Properties[json], path + "." + member.Identifier);
        }
        Find(root, "it");
        if (best is not { } found) return null;
        var element = found.Node.Element!;
        var fields = element.Members!.Where(member => element.Properties[member.Key].Clr == typeof(string) || element.Properties[member.Key].Clr == typeof(double?))
            .Select(member => member.Value.Identifier).Take(2).ToArray();
        if (fields.Length == 0) return $"{found.Path}.Take(20)";
        return $"{found.Path}.Where(x => x.{fields[0]} != null).Select(x => new {{ {string.Join(", ", fields.Select(field => "x." + field))} }}).Take(20)";
    }

    // ---- evaluation -----------------------------------------------------------------------------------------------

    private static (string Json, string? Note) Serialize(object? result, int maxCharacters, Budget budget, Action<string?>? whole)
    {
        _notNumbers = false;
        string? complete = null;
        if (whole is not null)
        {
            var (all, cut) = Write(result, RowKeeper.MaxCharacters, budget, WholeJson);
            // The result can be a lazy query, so the cropped view is taken from the rows already computed.
            if (cut is null) (complete, result) = (all, JsonNode.Parse(all));
        }
        var (json, note) = Write(result, maxCharacters, budget, ResultJson);
        whole?.Invoke(complete);
        return _notNumbers ? (json, note is null ? NotNumbers : note + "\n" + NotNumbers) : (json, note);
    }

    // JSON has no infinity or NaN and the serializer refuses them, which failed the whole query with its own message:
    // a change against a zero base is a division by zero. Such a value is written as null and the result says so.
    private const string NotNumbers = "Not a number, so shown as null: a value that is infinite or undefined (a division by zero, such as a change against a zero base). Report it as not applicable, never as zero.";

    [ThreadStatic] private static bool _notNumbers;

    private static readonly JsonSerializerOptions ResultJson = new() { Converters = { new FiniteDouble(), new FiniteSingle() } };

    // The complete copy is written as a report's data is, so its size is the one the report's limit is checked against.
    private static readonly JsonSerializerOptions WholeJson = new(ResultJson) { Encoder = KeptRows.Plain.Encoder };

    private sealed class FiniteDouble : System.Text.Json.Serialization.JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
        {
            if (double.IsFinite(value)) writer.WriteNumberValue(value);
            else
            {
                _notNumbers = true;
                writer.WriteNullValue();
            }
        }
    }

    private sealed class FiniteSingle : System.Text.Json.Serialization.JsonConverter<float>
    {
        public override float Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetSingle();

        public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options)
        {
            if (float.IsFinite(value)) writer.WriteNumberValue(value);
            else
            {
                _notNumbers = true;
                writer.WriteNullValue();
            }
        }
    }

    private static (string Json, string? Note) Write(object? result, int maxCharacters, Budget budget, JsonSerializerOptions options)
    {
        if (result is null or string or JsonObject || result is not IEnumerable sequence)
        {
            var value = Plain(result);
            var node = JsonSerializer.SerializeToNode(value, value?.GetType() ?? typeof(object), options);
            var single = node?.ToJsonString(options) ?? "null";
            if (single.Length <= maxCharacters) return (single, null);
            return Shrink(node!, maxCharacters) is { } cut
                ? (node!.ToJsonString(), $"Result truncated to the {maxCharacters / 1024} KB cap: {cut}. Narrow with Where, select fewer fields, or aggregate.")
                : throw new InvalidOperationException($"The result is {single.Length:N0} characters, over the {maxCharacters / 1024} KB cap; return a list, fewer fields or an aggregate.");
        }
        var text = new StringBuilder("[");
        var written = 0;
        var total = 0;
        foreach (var item in sequence)
        {
            budget.Step();
            total++;
            if (text.Length >= maxCharacters) continue;
            var before = _notNumbers;
            var value = Plain(item);
            var json = JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object), options);
            if (text.Length + json.Length > maxCharacters)
            {
                _notNumbers = before;
                continue;
            }
            if (written++ > 0) text.Append(',');
            text.Append(json);
        }
        text.Append(']');
        return (text.ToString(), written == total ? null
            : $"Result truncated: {written} of {total} items shown ({maxCharacters / 1024} KB cap). Narrow with Where, select fewer fields, or page with Skip/Take.");

        // A group serializes as its key and items rather than as a bare list.
        static object? Plain(object? value) =>
            value?.GetType().GetInterfaces().FirstOrDefault(face => face.IsGenericType && face.GetGenericTypeDefinition() == typeof(IGrouping<,>)) is { } grouping
                ? new Dictionary<string, object?> { ["Key"] = grouping.GetProperty("Key")!.GetValue(value), ["Items"] = ((IEnumerable)value).Cast<object?>().ToList() }
                : value;
    }

    // An object result over the cap keeps its fields and shortens its outermost lists from the end. Every list keeps its
    // first item when those fit together. The rest of the room is shared: a short list stays whole and every longer one
    // keeps the first items that fit an equal share, so no list is emptied while another keeps everything. What the
    // shares leave over goes to the next items that still fit.
    private static string? Shrink(JsonNode node, int maxCharacters)
    {
        var lists = new List<(string Path, JsonArray List, int Count)>();
        Outermost(node, "result");
        var sizes = lists.Select(entry => entry.List.Select((item, index) => (item?.ToJsonString().Length ?? 4) + (index > 0 ? 1 : 0)).ToArray()).ToList();
        var room = maxCharacters - (node.ToJsonString().Length - sizes.Sum(items => items.Sum()));
        var firstFits = sizes.Sum(items => items.FirstOrDefault()) <= room;
        var (share, over) = (0, maxCharacters + 1);
        while (over - share > 1)
        {
            var middle = (share + over) / 2;
            if (sizes.Sum(items => Fitting(items, middle).Size) <= room) share = middle;
            else over = middle;
        }
        var left = room - sizes.Sum(items => Fitting(items, share).Size);
        for (var index = 0; index < lists.Count; index++)
        {
            var (_, list, count) = lists[index];
            var keep = Fitting(sizes[index], share).Count;
            while (keep < count && sizes[index][keep] <= left) left -= sizes[index][keep++];
            if (keep < count) list.RemoveRange(keep, count - keep);
        }
        return node.ToJsonString().Length > maxCharacters ? null
            : string.Join(", ", lists.Where(entry => entry.List.Count < entry.Count).Select(entry => $"{entry.Path} shows {entry.List.Count} of {entry.Count} items"));

        (int Count, int Size) Fitting(int[] items, int share)
        {
            var (count, size) = (0, 0);
            while (count < items.Length && (size + items[count] <= share || (count == 0 && firstFits))) size += items[count++];
            return (count, size);
        }

        void Outermost(JsonNode? value, string path)
        {
            if (value is JsonArray list) lists.Add((path, list, list.Count));
            else if (value is JsonObject item)
                foreach (var (name, child) in item) Outermost(child, path + "." + name);
        }
    }

    /// <summary>The response's own coverage and provenance fields (completeness, paging, cache state, source), kept beside a cropped result.</summary>
    internal static JsonObject? Metadata(JsonNode root)
    {
        if (root is not JsonObject item) return null;
        const int scalarLimit = 600;
        var metadata = new JsonObject();
        foreach (var (name, value) in item)
            if (MetadataFields.Contains(name) && value is not null && (value is not JsonValue || value.ToJsonString().Length <= scalarLimit))
                metadata[name] = value.DeepClone();
        if (item["$skipToken"] is JsonValue token && !metadata.ContainsKey("$skipToken")
            && token.TryGetValue<string>(out var continuation) && !string.IsNullOrWhiteSpace(continuation))
            metadata["partial"] = true;
        // The Cost Management query POST and the price sheet put their continuation beside the rows, not at the root.
        if (item["properties"] is JsonObject table && (table["rows"] ?? table["pricesheets"]) is JsonArray
            && table["nextLink"] is JsonValue next && next.TryGetValue<string>(out var link) && !string.IsNullOrWhiteSpace(link))
        {
            metadata["partial"] = true;
            if (next.ToJsonString().Length <= scalarLimit)
                metadata["properties"] = new JsonObject { ["nextLink"] = link };
        }
        return metadata.Count == 0 ? null : metadata;
    }

    private static readonly HashSet<string> MetadataFields = new(StringComparer.Ordinal)
    {
        "complete", "partial", "pagesRead", "pages", "pageFailure", "count", "totalRecords", "resultTruncated", "$skipToken",
        "retrievedAtUtc", "source", "sourceUrl", "citation", "filter", "currencyCode",
        "nextLink", "@odata.nextLink", "sessions@odata.nextLink", "NextMarker", "_finops", "_request", "_apiVersion", "sourceEvidence",
    };

    private sealed class Budget(CancellationToken cancellationToken)
    {
        private readonly long _start = Stopwatch.GetTimestamp();
        private long _steps;

        internal void Step()
        {
            if (++_steps > MaxSteps || (_steps & 1023) == 0 && (Stopwatch.GetElapsedTime(_start) > Deadline || cancellationToken.IsCancellationRequested))
                throw new TimeoutException("The query exceeded its evaluation budget. Avoid nested loops over the same list; filter first, then project.");
        }

        public string? Text(string? value)
        {
            if (value is { Length: > MaxText }) throw new InvalidOperationException($"A string in the query grew beyond {MaxText} characters.");
            _steps += (value?.Length ?? 0) / 64;
            Step();
            return value;
        }

        public IEnumerable<T> Watch<T>(IEnumerable<T>? source)
        {
            if (source is null) yield break;
            foreach (var item in source)
            {
                Step();
                yield return item;
            }
        }
    }

    // Only data access, LINQ operators and plain value helpers are callable; every LINQ source is metered.
    private sealed class Guard(Budget budget) : ExpressionVisitor
    {
        private static readonly HashSet<Type> ValueTypes =
        [
            typeof(string), typeof(Math), typeof(Convert), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(Guid),
            typeof(bool), typeof(char), typeof(byte), typeof(short), typeof(int), typeof(long), typeof(float), typeof(double), typeof(decimal),
            typeof(object), typeof(Enumerable), typeof(Queryable),
        ];

        private static readonly HashSet<string> Unbounded = ["PadLeft", "PadRight", "Format"];
        private static readonly System.Text.RegularExpressions.Regex LongDigits = new(@"\d{3}", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static bool Allowed(Type? type) =>
            type is not null && (ValueTypes.Contains(type) || typeof(DynamicClass).IsAssignableFrom(type)
                || type.IsGenericType && type.GetGenericTypeDefinition() is var definition
                    && (definition == typeof(Nullable<>) || definition == typeof(List<>) || definition == typeof(Dictionary<,>)
                        || definition == typeof(KeyValuePair<,>) || definition == typeof(IGrouping<,>) || definition == typeof(IEnumerable<>)
                        || definition == typeof(ICollection<>) || definition == typeof(IList<>) || definition == typeof(IReadOnlyCollection<>))
                    && type.GetGenericArguments().All(Allowed));

        public override Expression? Visit(Expression? node)
        {
            if (node is not null && (typeof(MemberInfo).IsAssignableFrom(node.Type) || typeof(Delegate).IsAssignableFrom(node.Type) && node.NodeType != ExpressionType.Lambda
                || typeof(Assembly).IsAssignableFrom(node.Type)))
                throw new InvalidOperationException("Reflection is not available in a query.");
            return base.Visit(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var method = node.Method;
            if (!Allowed(method.DeclaringType) || Unbounded.Contains(method.Name) || method.Name == nameof(GetType)
                || method.DeclaringType == typeof(string) && method.IsStatic && method.GetParameters().Any(parameter => parameter.ParameterType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(parameter.ParameterType))
                || method.Name == nameof(string.Replace) && method.DeclaringType == typeof(string) && !(node.Arguments.Count == 2 && node.Arguments[1] is ConstantExpression { Value: string or char } replacement && $"{replacement.Value}".Length <= 64)
                || method.Name == nameof(ToString) && !method.IsStatic && node.Arguments.Any(argument => argument is not ConstantExpression { Value: string format } || LongDigits.IsMatch(format)))
                throw new InvalidOperationException($"{method.DeclaringType?.Name}.{method.Name} is not available in this form in a query.");
            var visited = (MethodCallExpression)base.VisitMethodCall(node);
            var parameters = method.GetParameters();
            var arguments = visited.Arguments.Select((argument, index) => argument is LambdaExpression lambda ? WatchResult(lambda, parameters[index].ParameterType) : Watch(argument, parameters[index].ParameterType)).ToArray();
            var call = arguments.SequenceEqual(visited.Arguments) ? visited : visited.Update(visited.Object, arguments);
            return call.Type == typeof(string) ? Expression.Call(Expression.Constant(budget), nameof(Budget.Text), null, call) : call;
        }

        // A selector the method reads as a sequence (SelectMany's Func<T, IEnumerable<U>>) is a LINQ source too: a missing
        // inner list, such as the list read through a failed response or an item without it, enumerates as empty instead
        // of failing. Dynamic LINQ types the lambda by its body (Func<T, List<U>>), so it takes the method's delegate type.
        private LambdaExpression WatchResult(LambdaExpression lambda, Type parameterType)
        {
            if (!typeof(Delegate).IsAssignableFrom(parameterType) || parameterType.GetMethod("Invoke") is not { } invoke
                || !invoke.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(lambda.Parameters.Select(parameter => parameter.Type)))
                return lambda;
            var body = Watch(lambda.Body, invoke.ReturnType);
            return ReferenceEquals(body, lambda.Body) ? lambda : Expression.Lambda(parameterType, body, lambda.Parameters);
        }

        // Every sequence handed to a method is enumerated through the step budget. A string is a sequence only as a LINQ
        // source; there a never-seen member (typed string, null at run time) enumerates as empty like a missing list.
        private Expression Watch(Expression argument, Type parameterType)
        {
            if (argument.Type == typeof(string) && parameterType != typeof(IEnumerable<char>) || !typeof(IEnumerable).IsAssignableFrom(argument.Type)) return argument;
            var element = argument.Type.IsGenericType && argument.Type.GetGenericTypeDefinition() == typeof(IEnumerable<>) ? argument.Type.GetGenericArguments()[0]
                : argument.Type.GetInterfaces().FirstOrDefault(face => face.IsGenericType && face.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
            if (element is null) return argument;
            var watch = Expression.Call(Expression.Constant(budget), nameof(Budget.Watch), [element], argument);
            return parameterType.IsAssignableFrom(watch.Type) ? watch : argument;
        }

        protected override Expression VisitNewArray(NewArrayExpression node) =>
            node.NodeType == ExpressionType.NewArrayBounds ? throw new InvalidOperationException("Sized arrays are not available in a query.") : base.VisitNewArray(node);

        protected override Expression VisitMember(MemberExpression node)
        {
            if (!Allowed(node.Member.DeclaringType)) throw new InvalidOperationException($"{node.Member.DeclaringType?.Name}.{node.Member.Name} is not available in a query.");
            return base.VisitMember(node);
        }

        protected override Expression VisitNew(NewExpression node)
        {
            if (!typeof(DynamicClass).IsAssignableFrom(node.Type) && !(node.Type.IsValueType && Allowed(node.Type)))
                throw new InvalidOperationException($"new {node.Type.Name} is not available in a query.");
            return base.VisitNew(node);
        }
    }

    // A call inside a lambda that reads only the response root (a share of root.value.Sum(...) per item) is evaluated
    // once, when first reached, instead of once per item, so the natural share-of-total query stays linear.
    private sealed class Hoist(ParameterExpression root) : ExpressionVisitor
    {
        private int _lambdas;

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            _lambdas++;
            try { return base.VisitLambda(node); }
            finally { _lambdas--; }
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (_lambdas == 0 || node.Type == typeof(void) || !Free.ReadsOnly(node, root)) return base.VisitMethodCall(node);
            var memo = Expression.Constant(new Memo());
            return Expression.Condition(Expression.Field(memo, nameof(Memo.Has)),
                Expression.Convert(Expression.Field(memo, nameof(Memo.Value)), node.Type),
                Expression.Call(memo, nameof(Memo.Set), [node.Type], node));
        }

        private sealed class Free(ParameterExpression root) : ExpressionVisitor
        {
            private readonly HashSet<ParameterExpression> _bound = [];
            private bool _root;
            private bool _other;

            internal static bool ReadsOnly(Expression node, ParameterExpression root)
            {
                var free = new Free(root);
                free.Visit(node);
                return free._root && !free._other;
            }

            protected override Expression VisitLambda<T>(Expression<T> node)
            {
                _bound.UnionWith(node.Parameters);
                return base.VisitLambda(node);
            }

            protected override Expression VisitBlock(BlockExpression node)
            {
                _bound.UnionWith(node.Variables);
                return base.VisitBlock(node);
            }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                if (node == root) _root = true;
                else if (!_bound.Contains(node)) _other = true;
                return node;
            }
        }
    }

    private sealed class Memo
    {
        public bool Has;
        public object? Value;

        public T Set<T>(T value)
        {
            Value = value;
            Has = true;
            return value;
        }
    }

    // Reads are as forgiving as JSON: a member, method or key read through a missing value is null (false or 0 for a
    // plain value), a missing key or index reads as null, and a missing list enumerates as empty (Budget.Watch).
    private sealed class NullSafe : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            var target = Visit(node.Expression);
            return Nullable(target) ? Guarded(target!, value => node.Update(value)) : node.Update(target);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var target = Visit(node.Object);
            var arguments = Visit(node.Arguments);
            if (target is not null && node.Method.Name == "get_Item" && arguments.Count == 1 && Lookup(target.Type, arguments[0].Type) is { } lookup)
                return Guarded(target, value => Expression.Call(lookup, value, arguments[0]));
            return Nullable(target) ? Guarded(target!, value => node.Update(value, arguments)) : node.Update(target, arguments);
        }

        protected override Expression VisitIndex(IndexExpression node)
        {
            var target = Visit(node.Object)!;
            var arguments = Visit(node.Arguments);
            if (arguments.Count == 1 && Lookup(target.Type, arguments[0].Type) is { } lookup)
                return Guarded(target, value => Expression.Call(lookup, value, arguments[0]));
            return Nullable(target) ? Guarded(target, value => node.Update(value, arguments)) : node.Update(target, arguments);
        }

        // Host constants (the budget, memos) are never null; value types cannot be.
        private static bool Nullable(Expression? target) => target is not null and not ConstantExpression && !target.Type.IsValueType;

        private static MethodInfo? Lookup(Type type, Type key)
        {
            if (!type.IsGenericType) return null;
            var definition = type.GetGenericTypeDefinition();
            var arguments = type.GetGenericArguments();
            return definition == typeof(Dictionary<,>) && key == arguments[0] ? typeof(Reads).GetMethod(nameof(Reads.Key))!.MakeGenericMethod(arguments)
                : definition == typeof(List<>) && key == typeof(int) ? typeof(Reads).GetMethod(nameof(Reads.At))!.MakeGenericMethod(arguments)
                : null;
        }

        private static Expression Guarded(Expression target, Func<Expression, Expression> read)
        {
            var value = Expression.Variable(target.Type);
            var result = read(value);
            return Expression.Block(result.Type, [value], Expression.Assign(value, target),
                Expression.Condition(Expression.ReferenceEqual(value, Expression.Constant(null, target.Type)), Expression.Default(result.Type), result));
        }
    }

    private static class Reads
    {
        public static TValue? Key<TKey, TValue>(Dictionary<TKey, TValue> map, TKey key) where TKey : notnull =>
            key is not null && map.TryGetValue(key, out var value) ? value : default;

        public static T? At<T>(List<T> list, int index) => index >= 0 && index < list.Count ? list[index] : default;
    }
}
