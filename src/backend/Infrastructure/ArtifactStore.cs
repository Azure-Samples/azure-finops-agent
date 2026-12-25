using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AzureFinOps.Dashboard.Infrastructure;

internal sealed class ArtifactStore
{
    internal sealed record Entry(string Id, long? Owner, string FileName, string ContentType, DateTime ExpiresUtc,
        [property: JsonIgnore] string Path, string? ReplacesFileId = null);
    private readonly string _root;
    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private static readonly HashSet<string> AllowedTypes = new(StringComparer.Ordinal)
    {
        "text/html", "text/csv", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/x-powershell", "application/x-shellscript", "application/json", "text/plain"
    };
    internal static ArtifactStore Default { get; } = new(Path.Combine(
        Environment.GetEnvironmentVariable("AGENT_HOME") ?? Environment.GetEnvironmentVariable("COPILOT_HOME") ?? Path.Combine(Path.GetTempPath(), "azure-finops-agent"), "artifacts"));

    internal ArtifactStore(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
        foreach (var file in Directory.EnumerateFiles(_root, "*.json"))
        {
            try
            {
                var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(file));
                if (entry is null || !Regex.IsMatch(entry.Id, "^[a-f0-9]{32}$") || !AllowedTypes.Contains(entry.ContentType)) continue;
                var path = Path.Combine(_root, entry.Id + ".data");
                if (entry.Owner is not null && entry.ExpiresUtc > DateTime.UtcNow && File.Exists(path) && new FileInfo(path).LinkTarget is null)
                    _entries[entry.Id] = entry with { Path = path };
            }
            catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) { }
        }
        Cleanup();
    }

    internal Entry Register(long owner, string fileName, string contentType, byte[] content, string? replacesFileId = null)
    {
        if (!AllowedTypes.Contains(contentType) || content.Length == 0 || content.Length > 20 * 1024 * 1024)
            throw new InvalidOperationException("Unsupported artifact type or size.");
        var id = Guid.NewGuid().ToString("N");
        var entry = new Entry(id, owner, TempFileHelper.SanitizeFilename(fileName, "report"), contentType,
            DateTime.UtcNow.AddHours(24), Path.Combine(_root, id + ".data"), replacesFileId);
        lock (_sync)
        {
            Cleanup();
            File.WriteAllBytes(entry.Path, content);
            var metadata = Path.Combine(_root, id + ".json");
            File.WriteAllText(metadata + ".tmp", JsonSerializer.Serialize(entry));
            File.Move(metadata + ".tmp", metadata, true);
            _entries[id] = entry;
        }
        return entry;
    }

    internal Entry? Find(string id, long owner)
    {
        lock (_sync) return _entries.TryGetValue(id, out var entry) && entry.Owner == owner && entry.ExpiresUtc > DateTime.UtcNow
            && File.Exists(entry.Path) && new FileInfo(entry.Path).LinkTarget is null ? entry : null;
    }

    // The same owner-checked projection feeds the live ready event and each file on a restored answer.
    internal (string Id, bool Script, object Payload)? ReadyFile(string? result, long owner)
    {
        if (result is null) return null;
        var script = result.StartsWith("__SCRIPT_READY__:", StringComparison.Ordinal);
        if (!script && !result.StartsWith("__HTML_READY__:", StringComparison.Ordinal)) return null;
        var parts = result.Split('\n', 2)[0].TrimEnd().Split(':', script ? 6 : 4);
        if (parts.Length < (script ? 5 : 3) || !Guid.TryParseExact(parts[1], "N", out _)) return null;
        var fileId = parts[1];
        var entry = Find(fileId, owner);
        var fileName = entry?.FileName ?? parts[2];
        var expiresUtc = entry?.ExpiresUtc;
        var expired = entry is null;
        if (!script)
            return (fileId, false, new { type = "html_ready", fileId, fileName, expired, expiresUtc,
                replacesFileId = entry?.ReplacesFileId, slideCount = parts.ElementAtOrDefault(3) ?? "" });
        return (fileId, true, new
        {
            type = "script_ready", fileId, fileName, expired, expiresUtc,
            lineCount = parts[3],
            language = parts[4],
            description = parts.ElementAtOrDefault(5) ?? "",
            content = entry is null ? "" : File.ReadAllText(entry.Path),
        });
    }

    internal bool Remove(string id, long owner)
    {
        lock (_sync)
        {
            if (Find(id, owner) is not { } entry) return false;
            File.Delete(entry.Path);
            File.Delete(Path.Combine(_root, id + ".json"));
            return _entries.Remove(id);
        }
    }

    internal void Cleanup()
    {
        lock (_sync)
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*.json"))
            {
                try
                {
                    var id = Path.GetFileNameWithoutExtension(file);
                    if (!Regex.IsMatch(id, "^[a-f0-9]{32}$")) continue;
                    var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(file));
                    if (entry is not null && entry.Owner is not null && entry.ExpiresUtc > DateTime.UtcNow) continue;
                    File.Delete(Path.Combine(_root, id + ".data"));
                    File.Delete(file);
                    _entries.Remove(id);
                }
                catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) { }
            }
        }
    }
}