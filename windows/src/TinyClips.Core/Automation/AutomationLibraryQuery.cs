using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TinyClips.Core.Automation;

public static class AutomationLibraryQuery
{
    public const string Feature = "library.query.v1";
    private const int MaximumCursorLength = 16384;

    public sealed record Item(string Path, string Name, string Kind, DateTimeOffset CreatedAt, long SizeBytes);

    public static JsonObject Apply(IEnumerable<Item> source, JsonObject parameters, IEnumerable<string> roots)
    {
        string? Text(string key)
        {
            if (!parameters.TryGetPropertyValue(key, out var value)) return null;
            if (value is JsonValue json && json.TryGetValue<string>(out var text)) return text;
            throw Invalid($"{key} must be a string.");
        }

        var limit = 20;
        if (parameters.TryGetPropertyValue("limit", out var rawLimit) &&
            (rawLimit is not JsonValue number || !number.TryGetValue<int>(out limit)))
            throw Invalid("limit must be an integer.");
        if (limit is < 1 or > 500) throw Invalid("limit must be between 1 and 500.");
        var kind = Text("kind") ?? "all";
        if (kind is not ("all" or "screenshot" or "video" or "gif")) throw Invalid("Invalid kind.");
        var query = (Text("query") ?? "").Normalize().ToLowerInvariant();
        var since = ParseDate(Text("since"), "since");
        var before = ParseDate(Text("before"), "before");
        if (since is not null && before is not null && since >= before) throw Invalid("since must be earlier than before.");
        var filters = new JsonArray(kind, query, since, before).ToJsonString();
        var rootKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('\n', roots.Select(Path.GetFullPath).Select(Path.TrimEndingDirectorySeparator)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)))));

        long? boundary = null;
        string? boundaryPath = null;
        if (Text("cursor") is { } cursor)
        {
            try
            {
                if (cursor.Length is 0 or > MaximumCursorLength) throw Invalid("Invalid cursor.");
                var decoded = JsonNode.Parse(Convert.FromBase64String(cursor))?.AsObject() ?? throw Invalid("Invalid cursor.");
                if (decoded.Count != 5 || decoded["v"]?.GetValue<int>() != 1 ||
                    decoded["filters"]?.GetValue<string>() != filters) throw Invalid("Cursor version or filters changed; start a fresh query.");
                var cursorRoots = decoded["roots"]?.GetValue<string>() ?? throw Invalid("Invalid cursor.");
                boundary = decoded["time"]?.GetValue<long>() ?? throw Invalid("Invalid cursor.");
                boundaryPath = decoded["path"]?.GetValue<string>() ?? throw Invalid("Invalid cursor.");
                if (cursorRoots != rootKey)
                    throw new AutomationException(AutomationErrorCodes.Conflict, "Library folders changed; start a fresh query.");
            }
            catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
            {
                throw Invalid("Invalid cursor; start a fresh query.");
            }
        }

        var ordered = source.Where(item => (kind == "all" || kind == item.Kind)
            && item.Name.Normalize().ToLowerInvariant().Contains(query, StringComparison.Ordinal)
            && (since is null || Ticks(item.CreatedAt) >= since)
            && (before is null || Ticks(item.CreatedAt) < before))
            .OrderByDescending(item => item.CreatedAt.ToUnixTimeMilliseconds())
            .ThenBy(item => item.Path, StringComparer.Ordinal);
        var page = ordered.Where(item => boundary is null || item.CreatedAt.ToUnixTimeMilliseconds() < boundary
            || (item.CreatedAt.ToUnixTimeMilliseconds() == boundary && string.CompareOrdinal(item.Path, boundaryPath) > 0))
            .Take(limit + 1).ToArray();
        var result = new JsonObject
        {
            ["items"] = new JsonArray(page.Take(limit).Select(item => (JsonNode)new JsonObject
            {
                ["path"] = item.Path, ["name"] = item.Name, ["kind"] = item.Kind,
                ["createdAt"] = item.CreatedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                ["sizeBytes"] = item.SizeBytes,
            }).ToArray()),
        };
        if (page.Length > limit)
        {
            var last = page[limit - 1];
            var token = new JsonObject
            {
                ["v"] = 1, ["filters"] = filters, ["roots"] = rootKey,
                ["time"] = last.CreatedAt.ToUnixTimeMilliseconds(), ["path"] = last.Path,
            };
            var nextCursor = Convert.ToBase64String(Encoding.UTF8.GetBytes(token.ToJsonString()));
            if (nextCursor.Length > MaximumCursorLength)
                throw Invalid("This filename is too long for a Library cursor.");
            result["nextCursor"] = nextCursor;
        }
        return result;
    }

    private static long? ParseDate(string? value, string key)
    {
        if (value is null) return null;
        if (value.Length > 40 ||
            !Regex.IsMatch(value, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant) ||
            !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
            time.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) != value[..19])
            throw Invalid($"{key} must be an ISO-8601 timestamp with timezone.");
        return Ticks(time);
    }

    // 100 ns units since the Unix epoch keep every accepted fractional digit; cursors still page by milliseconds.
    private static long Ticks(DateTimeOffset time) => time.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;

    private static AutomationException Invalid(string message) => new(AutomationErrorCodes.InvalidParams, message);
}
