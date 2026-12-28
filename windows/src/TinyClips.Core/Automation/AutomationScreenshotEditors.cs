using System.Text.Json.Nodes;
using TinyClips.Core.Editing;

namespace TinyClips.Core.Automation;

/// <summary>
/// The <c>editor.list</c> and <c>editor.closeAll</c> result shapes, matching the macOS router.
/// Frames grabbed from a video are never listed.
/// </summary>
public static class AutomationScreenshotEditors
{
    public static JsonObject List(IEnumerable<IScreenshotEditorSession> sessions) =>
        new() { ["editors"] = Describe(sessions) };

    public static JsonObject CloseAllResult(IEnumerable<string> closed, IEnumerable<IScreenshotEditorSession> sessions) =>
        new()
        {
            ["closed"] = new JsonArray(closed.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["remaining"] = Describe(sessions),
        };

    private static JsonArray Describe(IEnumerable<IScreenshotEditorSession> sessions) =>
        new(sessions.Where(session => session.IsOpen && !session.IsVideoFrame)
            .Select(session => (JsonNode?)Describe(session)).ToArray());

    private static JsonObject Describe(IScreenshotEditorSession session)
    {
        var reason = session.CloseReason;
        var result = new JsonObject
        {
            ["id"] = session.SessionId,
            ["path"] = session.SessionPath,
            ["canCloseSafely"] = reason is null,
        };
        if (reason is { } value)
        {
            result["reason"] = ScreenshotEditorCloseSafety.ContractName(value);
        }

        return result;
    }
}
