using System.Text.Json.Nodes;
using TinyClips.Core.Automation;

namespace TinyClips.Core.Tests;

public sealed class AutomationLibraryQueryTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "query-fixture"));
    private static JsonObject Fixture => JsonNode.Parse(File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "AutomationFixtures", "library-query.json")))!.AsObject();
    private static AutomationLibraryQuery.Item[] Items => Fixture["items"]!.AsArray().Select(item =>
        new AutomationLibraryQuery.Item(Path.Combine(Root, (string)item!["name"]!), (string)item["name"]!,
            (string)item["kind"]!, DateTimeOffset.Parse((string)item["createdAt"]!, System.Globalization.CultureInfo.InvariantCulture), 123)).ToArray();

    [Fact]
    public void SharedQueryFixturesTraverseEachMatchingItemExactlyOnce()
    {
        foreach (var test in Fixture["cases"]!.AsArray())
        {
            var parameters = (JsonObject)test!["params"]!.DeepClone();
            var names = new List<string>();
            for (var pageNumber = 0; ; pageNumber++)
            {
                Assert.True(pageNumber < 10, "Cursor did not terminate.");
                var page = AutomationLibraryQuery.Apply(Items, parameters, [Root]);
                names.AddRange(page["items"]!.AsArray().Select(item => (string)item!["name"]!));
                if (page["nextCursor"] is not { } cursor) break;
                parameters["cursor"] = cursor.DeepClone();
            }
            Assert.Equal(test["names"]!.AsArray().Select(name => (string)name!), names);
        }
        foreach (var invalid in Fixture["invalid"]!.AsArray())
            Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() =>
                AutomationLibraryQuery.Apply(Items, invalid!.AsObject(), [Root])).Code);
    }

    [Fact]
    public void CursorSurvivesDeletionButRejectsChangedFiltersAndRoots()
    {
        var first = AutomationLibraryQuery.Apply(Items, new JsonObject { ["limit"] = 1 }, [Root]);
        var parameters = new JsonObject { ["limit"] = 500, ["cursor"] = first["nextCursor"]!.DeepClone() };
        var remaining = Items.Where(item => item.Kind != "video").ToArray();
        var next = AutomationLibraryQuery.Apply(remaining, parameters, [Root]);
        Assert.Equal(4, next["items"]!.AsArray().Count);
        Assert.Null(next["nextCursor"]);
        parameters["query"] = "changed";
        Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() => AutomationLibraryQuery.Apply(remaining, parameters, [Root])).Code);
        parameters.Remove("query");
        Assert.Equal("conflict", Assert.Throws<AutomationException>(() => AutomationLibraryQuery.Apply(remaining, parameters, [Root + "-other"])).Code);

        var fractional = AutomationLibraryQuery.Apply(Items, new JsonObject { ["limit"] = 1, ["before"] = "2026-01-02T12:00:00.0009Z" }, [Root]);
        var changed = new JsonObject { ["before"] = "2026-01-02T12:00:00.0008Z", ["cursor"] = fractional["nextCursor"]!.DeepClone() };
        Assert.Equal("invalid_params", Assert.Throws<AutomationException>(() => AutomationLibraryQuery.Apply(Items, changed, [Root])).Code);
    }
}
