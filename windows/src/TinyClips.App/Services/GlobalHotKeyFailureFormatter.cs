namespace TinyClips.App;

internal static class GlobalHotKeyFailureFormatter
{
    public static string FormatApply(
        IReadOnlyList<GlobalHotKeyRegistrationFailure> failures)
    {
        var messages = ServiceMessages(failures);
        var rejectedNames = BindingNames(failures);

        if (rejectedNames.Length > 0)
        {
            messages.Add(AppText.Format("WelcomeWindowsRegisterError", string.Join(", ", rejectedNames)));
        }

        return string.Join(" ", messages);
    }

    public static string FormatRollback(
        IReadOnlyList<GlobalHotKeyRegistrationFailure> failures)
    {
        var messages = ServiceMessages(failures);
        var rejectedNames = BindingNames(failures);

        if (rejectedNames.Length > 0)
        {
            messages.Add(AppText.Format("WelcomeWindowsRestoreError", string.Join(", ", rejectedNames)));
        }

        return " " + AppText.Format("WelcomeWindowsRollbackError", string.Join(" ", messages));
    }

    private static List<string> ServiceMessages(
        IReadOnlyList<GlobalHotKeyRegistrationFailure> failures)
        => failures
            .Where(failure => failure.Action is null)
            .Select(failure => failure.Message)
            .Distinct()
            .ToList();

    private static string[] BindingNames(
        IReadOnlyList<GlobalHotKeyRegistrationFailure> failures)
        => failures
            .Where(failure => failure.Action is not null)
            .Select(failure => failure.Name)
            .ToArray();
}
