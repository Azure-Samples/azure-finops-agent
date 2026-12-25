using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AzureFinOps.Dashboard.Infrastructure;

/// <summary>
/// The complete result rows of one QueryAzure call, held for the reports of the same turn so that a file's rows are the
/// query's own instead of a copy the model writes out. A row is an object, or a single value under the property "value".
/// </summary>
internal sealed record KeptRows(List<string> Properties, IReadOnlyList<JsonNode?> Rows, bool Partial)
{
    // The report's own limits (report_export.py), checked before any row is copied.
    internal const int MaxRows = 5_000;
    private const int MaxColumns = 50;
    private const int MaxSheets = 10;

    // What a filled sheet's "columns", "rows" and "sourceRowCount" add around their values, and a row's brackets.
    private const int SheetCharacters = 50, RowCharacters = 2;

    /// <summary>
    /// How a report's data is written, here and to the exporter: with the source's own characters, because the default
    /// encoder's six-character \u escapes would make a payload several times the size that was checked.
    /// </summary>
    internal static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Replaces every sheet's rowsFrom with the columns and rows kept under that name. Returns what to correct, or null,
    /// and the numbers of the sheets whose source read was incomplete. The size limit holds for the filled report, with
    /// everything the model wrote.
    /// </summary>
    internal static (string? Problem, List<int> Incomplete) Expand(JsonObject data)
    {
        List<int> incomplete = [];
        if (data["sheets"] is not JsonArray sheets) return (null, incomplete);
        if (sheets.Count > MaxSheets) return ($"a report holds at most {MaxSheets} sheets.", incomplete);
        var planned = new List<(JsonObject Sheet, KeptRows Kept, List<(string Property, string Header)> Columns)>();
        long rows = sheets.Sum(sheet => sheet is JsonObject item && item["rows"] is JsonArray own ? own.Count : 0), characters = data.ToJsonString(Plain).Length;
        for (var index = 0; index < sheets.Count; index++)
        {
            if (sheets[index] is not JsonObject sheet || !sheet.ContainsKey("rowsFrom")) continue;
            var where = $"Sheet {index + 1}";
            if (sheet["rowsFrom"] is not JsonValue reference || !reference.TryGetValue<string>(out var name)) return ($"{where}: rowsFrom must be the name given to keepAs.", incomplete);
            if (sheet["rows"] is JsonArray { Count: > 0 }) return ($"{where}: give rowsFrom or rows, not both.", incomplete);
            var available = ToolExecutionContext.Current?.KeptRows ?? [];
            if (!available.TryGetValue(name.Trim(), out var kept))
                return ($"{where}: no rows are kept under that name in this turn ({(available.Count == 0 ? "none are" : "kept: " + string.Join(", ", available.Keys.Order(StringComparer.Ordinal)))}). Repeat the QueryAzure read with keepAs, then create the report in the next response.", incomplete);
            if (Select(sheet["columns"], kept) is not { } columns)
                return ($"{where}: with rowsFrom, columns is an object of result property to column header, or a list of result properties. The result's properties are: {string.Join(", ", kept.Properties)}.", incomplete);
            if (columns.Count > MaxColumns) return ($"{where}: a sheet holds at most {MaxColumns} columns; name the ones to show in columns.", incomplete);
            rows += kept.Rows.Count;
            if (rows > MaxRows) return ($"{where} brings the report to {rows:N0} rows and it holds {MaxRows:N0}; filter or aggregate.", incomplete);
            characters += SheetCharacters - (sheet["columns"]?.ToJsonString(Plain).Length ?? 0) + kept.Rows.Count * RowCharacters + columns.Sum(column => JsonSerializer.Serialize(column.Header, Plain).Length + 1L)
                + columns.GroupBy(column => column.Property).Sum(column => column.Count() * kept.Size(column.Key));
            if (characters > RowKeeper.MaxCharacters) return ($"{where} brings the report over {RowKeeper.MaxCharacters / 1024 / 1024} MB; choose fewer columns or rows.", incomplete);
            planned.Add((sheet, kept, columns));
            if (kept.Partial) incomplete.Add(index + 1);
        }
        foreach (var (sheet, kept, columns) in planned)
        {
            sheet.Remove("rowsFrom");
            sheet["columns"] = new JsonArray([.. columns.Select(column => (JsonNode?)column.Header)]);
            sheet["rows"] = new JsonArray([.. kept.Rows.Select(row => (JsonNode?)new JsonArray([.. columns.Select(column => Cell(row, column.Property))]))]);
            sheet["sourceRowCount"] = kept.Rows.Count;
        }
        return (null, incomplete);
    }

    private static List<(string Property, string Header)>? Select(JsonNode? columns, KeptRows kept)
    {
        List<(string Property, string Header)> wanted;
        if (columns is null or JsonArray { Count: 0 } or JsonObject { Count: 0 }) wanted = [.. kept.Properties.Select(property => (property, property))];
        else if (columns is JsonArray list && list.All(IsText)) wanted = [.. list.Select(item => (item!.GetValue<string>(), item.GetValue<string>()))];
        else if (columns is JsonObject renamed && renamed.All(item => IsText(item.Value))) wanted = [.. renamed.Select(item => (item.Key, item.Value!.GetValue<string>()))];
        else return null;
        // An empty result has no properties to check the columns against.
        return kept.Rows.Count > 0 && wanted.Any(column => !kept.Properties.Contains(column.Property)) ? null : wanted;

        static bool IsText(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out _);
    }

    // What the property's cells take in the payload, where a nested value is a JSON string inside JSON.
    private long Size(string property) => Rows.Sum(row => (long)(Value(row, property) switch
    {
        null => 4,
        JsonValue value => value.ToJsonString(Plain).Length,
        var nested => JsonSerializer.Serialize(nested.ToJsonString(Plain), Plain).Length,
    }) + 1);

    private static JsonNode? Value(JsonNode? row, string property) => row is JsonObject item ? item[property] : property == "value" ? row : null;

    // A report cell holds one value, so a nested object or list becomes its JSON text.
    private static JsonNode? Cell(JsonNode? row, string property) =>
        Value(row, property) is not { } value ? null : value is JsonValue ? value.DeepClone() : JsonValue.Create(value.ToJsonString(Plain));
}

/// <summary>
/// What one QueryAzure call kept: its rows by report name (the call's name, or name.list for each list of an object, whose
/// other fields are one row under the call's name), and the model response (<paramref name="Round"/>) that made the call.
/// </summary>
internal sealed record KeptResult(IReadOnlyDictionary<string, KeptRows> Lists, int Characters, int? Round);

/// <summary>Collects the complete query results of one QueryAzure call and keeps their rows under the model's name.</summary>
internal sealed partial class RowKeeper
{
    /// <summary>The report tool's own input limit; a larger result is not kept.</summary>
    internal const int MaxCharacters = 2 * 1024 * 1024;

    // The properties are listed to the model, so a result with a different property in every row is not kept.
    private const int MaxPropertyCharacters = 8_000;

    private readonly string _name;
    private readonly int? _round = FunctionInvokingChatClient.CurrentContext?.Iteration;
    private readonly bool _scheduled = ToolExecutionContext.Current?.Turn?.IsScheduled == true;
    private readonly JsonNode?[] _results;
    private readonly bool[] _received;
    private volatile bool _partial;
    private volatile bool _tooLarge;
    private int _characters;
    private string? _note;
    private bool _kept;

    private RowKeeper(string name, int results)
    {
        _name = name;
        ToolExecutionContext.Current?.ReleaseKept(name, _round);
        _results = new JsonNode?[results];
        _received = new bool[results];
    }

    /// <summary>
    /// Null without a name. A call makes this before anything can refuse or fail it, because its name stops standing for
    /// the rows an earlier call kept.
    /// </summary>
    internal static RowKeeper? For(string? keepAs, int results) => string.IsNullOrWhiteSpace(keepAs) ? null : new(keepAs.Trim(), results);

    /// <summary>Why a read cannot keep rows under this name, or null. Checked before any request is sent.</summary>
    internal static string? Problem(string? keepAs, bool selects) =>
        string.IsNullOrWhiteSpace(keepAs) ? null
        : !Name().IsMatch(keepAs.Trim()) ? "keepAs must be 1 to 40 letters, digits, - or _."
        : !selects ? "keepAs keeps the rows that query or combine returns, so give one that selects the file's columns."
        : null;

    /// <summary>Takes the whole result of one response, or null when it is over the limit. A response that failed is never added.</summary>
    internal void Add(int index, string? json, bool partial)
    {
        if (partial) _partial = true;
        if (json is null || Interlocked.Add(ref _characters, json.Length) > MaxCharacters) _tooLarge = true;
        else _results[index] = JsonNode.Parse(json);
        _received[index] = true;
    }

    /// <summary>
    /// Once every response is in, keeps the rows for this turn. What the model sees of kept rows can be cut without the
    /// read being partial, so a batch calls this before it judges its results; rows that are not kept stay marked.
    /// </summary>
    internal void Keep()
    {
        if (_note is not null || !_received.Any(received => received)) return;
        var partial = _partial || _received.Any(received => !received);
        var (lists, reason) = Lists(partial);
        reason ??= ToolExecutionContext.Current is { } turn ? turn.Keep(_name, new(lists, _characters, _round)) : "this call runs outside a conversation turn";
        _kept = reason is null;
        _note = _kept
            ? $"\nKept whole for GenerateDataReport in this turn: {string.Join("; ", lists.Select(list => $"{list.Value.Rows.Count} rows as {list.Key}{(list.Value.Properties.Count == 0 ? "" : $" ({string.Join(", ", list.Value.Properties)})")}"))}. Give the name as the sheet's rowsFrom."
                + (partial ? " The source read is incomplete: say in the answer that rows may be missing from the file." : "")
            : $"\nRows not kept for a report: {reason}.";
    }

    // A scheduled run answers for what its model saw: a condition checked against a cut view must not count as complete
    // evidence, which would let the run report success and pause its job, so its results keep the marks of a partial read.
    private bool ViewIsEnough => _kept && !_scheduled;

    /// <summary>Whether this response's rows are all kept, so a cut view of them needs no other read.</summary>
    internal bool Holds(int index) => ViewIsEnough && _received[index];

    /// <summary>What the model sees of a response: in a chat, a cut view of kept rows is not a truncated read.</summary>
    internal string Shown(string text) => !ViewIsEnough ? text
        : text.Replace("\nResult truncated: ", "\nShown in part: ", StringComparison.Ordinal).Replace("\nResult truncated to the ", "\nShown in part, cut to the ", StringComparison.Ordinal);

    /// <summary>The tool result with what was kept, or why nothing was.</summary>
    internal string Finish(string text)
    {
        Keep();
        return Shown(text) + _note;
    }

    private (Dictionary<string, KeptRows> Lists, string? Reason) Lists(bool partial)
    {
        var rows = new Dictionary<string, List<JsonNode?>>(StringComparer.Ordinal);
        var lists = new Dictionary<string, KeptRows>(StringComparer.Ordinal);
        if (_tooLarge) return (lists, ToolExecutionContext.TooLargeToKeep);
        foreach (var result in _results.Where((_, index) => _received[index]))
        {
            if (result is JsonArray items) Rows(_name).AddRange(items);
            else if (result is JsonObject views && views.Any(view => view.Value is JsonArray))
            {
                foreach (var (view, value) in views)
                    if (value is JsonArray list) Rows($"{_name}.{view}").AddRange(list);
                var fields = views.Where(view => view.Value is not JsonArray).Select(view => KeyValuePair.Create(view.Key, view.Value?.DeepClone())).ToArray();
                if (fields.Length > 0) Rows(_name).Add(new JsonObject(fields));
            }
            else Rows(_name).Add(result);
        }
        if (rows.Values.Max(list => list.Count) is > KeptRows.MaxRows and var most)
            return (lists, $"the result has {most:N0} rows and a report holds {KeptRows.MaxRows:N0}; filter or aggregate");
        foreach (var (key, list) in rows)
            lists[key] = new([.. list.SelectMany(row => row is JsonObject item ? item.Select(property => property.Key) : ["value"]).Distinct(StringComparer.Ordinal)], list, partial);
        return (lists, lists.Sum(list => list.Key.Length + list.Value.Properties.Sum(property => property.Length + 2L)) > MaxPropertyCharacters
            ? "the rows have too many different properties; select the file's columns in the query" : null);

        List<JsonNode?> Rows(string key) => rows.TryGetValue(key, out var list) ? list : rows[key] = [];
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,40}\z")]
    private static partial Regex Name();
}
