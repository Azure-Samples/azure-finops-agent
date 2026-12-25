using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AzureFinOps.Dashboard.Infrastructure;

/// <summary>
/// The complete result rows of one QueryAzure call, held for the reports of the same turn so that a file's rows are the
/// query's own instead of a copy the model writes out. The name is a dictionary key of the turn, never a path.
/// </summary>
internal sealed record KeptRows(List<string> Properties, IReadOnlyList<JsonNode?[]> Rows, bool Partial)
{
    internal const int MaxRows = 5_000;

    /// <summary>Replaces every sheet's rowsFrom with the columns and rows kept under that name. Returns what to correct, or null.</summary>
    internal static string? Expand(JsonObject data)
    {
        if (data["sheets"] is not JsonArray sheets) return null;
        var incomplete = false;
        for (var index = 0; index < sheets.Count; index++)
        {
            if (sheets[index] is not JsonObject sheet || !sheet.ContainsKey("rowsFrom")) continue;
            var where = $"Sheet {index + 1}";
            if (sheet["rowsFrom"] is not JsonValue reference || !reference.TryGetValue<string>(out var name)) return $"{where}: rowsFrom must be the name given to keepAs.";
            if (sheet["rows"] is JsonArray { Count: > 0 }) return $"{where}: give rowsFrom or rows, not both.";
            var available = ToolExecutionContext.Current?.KeptRows;
            if (available is null || !available.TryGetValue(name.Trim(), out var kept))
                return $"{where}: no rows are kept under that name in this turn ({(available is null || available.IsEmpty ? "none are" : "kept: " + string.Join(", ", available.Keys.Order(StringComparer.Ordinal)))}). Repeat the QueryAzure read with keepAs, then create the report in the next response.";
            if (Columns(sheet["columns"], kept) is not { } columns)
                return $"{where}: with rowsFrom, columns is an object of result property to column header, or a list of result properties. The result's properties are: {string.Join(", ", kept.Properties)}.";
            sheet.Remove("rowsFrom");
            sheet["columns"] = new JsonArray([.. columns.Select(column => (JsonNode?)column.Header)]);
            sheet["rows"] = new JsonArray([.. kept.Rows.Select(row => (JsonNode?)new JsonArray([.. columns.Select(column => column.Index < 0 ? null : row[column.Index]?.DeepClone())]))]);
            sheet["sourceRowCount"] = kept.Rows.Count;
            incomplete |= kept.Partial;
        }
        if (incomplete)
            data["source"] = $"{(data["source"] is JsonValue source && source.TryGetValue<string>(out var text) ? text : "Source timestamp unknown")} (incomplete source read: rows may be missing)";
        return null;
    }

    private static List<(string Header, int Index)>? Columns(JsonNode? columns, KeptRows kept)
    {
        IEnumerable<(string Property, string Header)> wanted;
        if (columns is null or JsonArray { Count: 0 } or JsonObject { Count: 0 }) wanted = kept.Properties.Select(property => (property, property));
        else if (columns is JsonArray list && list.All(IsText)) wanted = list.Select(item => (item!.GetValue<string>(), item.GetValue<string>()));
        else if (columns is JsonObject renamed && renamed.All(item => IsText(item.Value))) wanted = renamed.Select(item => (item.Key, item.Value!.GetValue<string>()));
        else return null;
        var found = wanted.Select(column => (column.Header, Index: kept.Properties.IndexOf(column.Property))).ToList();
        // An empty result has no properties to check the columns against.
        return kept.Rows.Count > 0 && found.Any(column => column.Index < 0) ? null : found;

        static bool IsText(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out _);
    }
}

/// <summary>Collects the complete query results of one QueryAzure call and keeps their rows under the model's name.</summary>
internal sealed partial class RowKeeper(string name, int results)
{
    /// <summary>The report tool's own input limit; a larger result is not kept.</summary>
    internal const int MaxCharacters = 2 * 1024 * 1024;

    private readonly JsonNode?[] _results = new JsonNode?[results];
    private readonly bool[] _received = new bool[results];
    private volatile bool _partial;
    private volatile bool _tooLarge;
    private int _characters;

    internal static RowKeeper? For(string? keepAs, int results) => string.IsNullOrWhiteSpace(keepAs) ? null : new(keepAs.Trim(), results);

    /// <summary>Takes the whole result of one response, or null when it is over the limit. A response that failed is never added.</summary>
    internal void Add(int index, string? json, bool partial)
    {
        if (partial) _partial = true;
        if (json is null || Interlocked.Add(ref _characters, json.Length) > MaxCharacters) _tooLarge = true;
        else _results[index] = JsonNode.Parse(json);
        _received[index] = true;
    }

    /// <summary>Keeps the rows for this turn and appends to the tool result what was kept, or why nothing was.</summary>
    internal string Store(string text)
    {
        if (!_received.Any(received => received)) return text;
        if (ToolExecutionContext.Current is not { } turn) return NotKept(text, "this call runs outside a conversation turn");
        if (!Name().IsMatch(name)) return NotKept(text, "keepAs must be 1 to 40 letters, digits, - or _");
        if (_tooLarge || !turn.ReserveKeptCharacters(_characters)) return NotKept(text, "the result is too large for one report; select fewer fields or aggregate");

        var lists = new Dictionary<string, List<JsonNode?>>(StringComparer.Ordinal);
        foreach (var result in _results.Where((_, index) => _received[index]))
        {
            if (result is JsonArray rows) Rows(name).AddRange(rows);
            else if (result is JsonObject views && views.Any(view => view.Value is JsonArray))
                foreach (var (view, value) in views)
                {
                    if (value is JsonArray list) Rows($"{name}.{view}").AddRange(list);
                }
            else Rows(name).Add(result);
        }
        if (lists.Values.Any(rows => rows.Count > KeptRows.MaxRows))
            return NotKept(text, $"the result has {lists.Values.Max(rows => rows.Count):N0} rows and a report holds {KeptRows.MaxRows:N0}; filter or aggregate");

        var partial = _partial || _received.Any(received => !received);
        var kept = new List<string>();
        foreach (var (key, rows) in lists)
        {
            var table = Tabulate(rows, partial);
            turn.KeptRows[key] = table;
            kept.Add($"{rows.Count} rows as {key}{(table.Properties.Count == 0 ? "" : $" ({string.Join(", ", table.Properties)})")}");
        }
        // What the model sees is cropped, but every row is kept, so the read itself is not partial evidence.
        return text.Replace("\nResult truncated: ", "\nShown in part: ", StringComparison.Ordinal).Replace("\nResult truncated to the ", "\nShown in part, cut to the ", StringComparison.Ordinal)
            + $"\nKept whole for GenerateDataReport in this turn: {string.Join("; ", kept)}. Give the name as the sheet's rowsFrom."
            + (partial ? " The source read is incomplete: say in the answer that rows may be missing from the file." : "");

        List<JsonNode?> Rows(string key) => lists.TryGetValue(key, out var rows) ? rows : lists[key] = [];
    }

    private static string NotKept(string text, string reason) => $"{text}\nRows not kept for a report: {reason}.";

    private static KeptRows Tabulate(List<JsonNode?> rows, bool partial)
    {
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row is not JsonObject item) positions.TryAdd("value", positions.Count);
            else
                foreach (var (property, _) in item) positions.TryAdd(property, positions.Count);
        }
        return new([.. positions.OrderBy(position => position.Value).Select(position => position.Key)], [.. rows.Select(row =>
        {
            var cells = new JsonNode?[positions.Count];
            if (row is not JsonObject item) cells[positions["value"]] = Cell(row);
            else
                foreach (var (property, value) in item) cells[positions[property]] = Cell(value);
            return cells;
        })], partial);
    }

    // A report cell holds one value, so a nested object or list becomes its JSON text.
    private static JsonNode? Cell(JsonNode? value) => value is JsonObject or JsonArray ? JsonValue.Create(value.ToJsonString()) : value;

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,40}\z")]
    private static partial Regex Name();
}
