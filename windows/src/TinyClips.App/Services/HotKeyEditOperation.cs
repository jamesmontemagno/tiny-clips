using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.App;

internal sealed class HotKeyEditOperation(
    IHotKeyService hotKeys,
    Func<GlobalHotKeyRegistrationResult> register,
    Action<HotKeyAction, HotKeyDefinition> setBinding)
{
    public bool TryApply(HotKeyAction action, HotKeyDefinition candidate, out string error)
    {
        var validation = hotKeys.ValidateBinding(action, candidate);
        if (!validation.IsValid)
        {
            error = ValidationMessage(validation);
            return false;
        }

        var previous = hotKeys.GetBinding(action);
        setBinding(action, candidate);
        var failures = register().BlockingFailuresFor(action);
        if (failures.Count == 0)
        {
            error = string.Empty;
            return true;
        }

        setBinding(action, previous);
        var rollbackFailures = register().BlockingFailuresFor(action);
        error = GlobalHotKeyFailureFormatter.FormatApply(failures);
        if (rollbackFailures.Count > 0)
        {
            error += GlobalHotKeyFailureFormatter.FormatRollback(rollbackFailures);
        }

        return false;
    }

    public static string ValidationMessage(HotKeyValidationResult result) => result.Error switch
    {
        HotKeyValidationError.ModifierRequired => AppText.Get("WelcomeWindowsModifier"),
        HotKeyValidationError.KeyRequired or HotKeyValidationError.ModifierKeyNotAllowed =>
            AppText.Get("WelcomeNonModifier"),
        HotKeyValidationError.DuplicateBinding =>
            AppText.Format("WelcomeWindowsDuplicate", ActionName(result.ConflictingAction!.Value)),
        _ => string.Empty,
    };

    public static string ActionName(HotKeyAction action) => action switch
    {
        HotKeyAction.Screenshot => AppText.Get("WelcomeScreenshot.Text"),
        HotKeyAction.RecordVideo => AppText.Get("WelcomeVideo.Text"),
        HotKeyAction.StudioRecording => AppText.Get("WelcomeStudio.Text"),
        HotKeyAction.RecordGif => AppText.Get("WelcomeGif.Text"),
        HotKeyAction.RecognizeText => AppText.Get("WelcomeRecognizeText"),
        HotKeyAction.PickScreenColor => AppText.Get("WelcomeWindowsColor"),
        HotKeyAction.ScreenshotRegion => AppText.Get("WelcomeWindowsRegion"),
        HotKeyAction.ScreenshotWindow => AppText.Get("WelcomeWindowsWindow"),
        HotKeyAction.ScreenshotScreen => AppText.Get("WelcomeWindowsDisplay"),
        HotKeyAction.StopRecording => AppText.Get("WelcomeWindowsStop"),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };
}
