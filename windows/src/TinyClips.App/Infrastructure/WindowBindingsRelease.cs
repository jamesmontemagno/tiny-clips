using Microsoft.UI.Xaml;
using ActivatedHandler = Windows.Foundation.TypedEventHandler<object, Microsoft.UI.Xaml.WindowActivatedEventArgs>;

namespace TinyClips.App;

/// <summary>
/// Takes a window's compiled bindings off its Activated event, so that the window can leave
/// memory once it is closed.
/// </summary>
/// <remarks>
/// The code the XAML compiler writes for a window that uses x:Bind adds a handler to the
/// window's Activated event and has nothing that takes it off again. The native window holds
/// the handler and the handler holds the window, and the garbage collector cannot undo that:
/// every closed window stayed in memory with everything it showed, and made each later full
/// garbage collection longer, long enough to drop microphone audio while recording. The
/// handler is a method of a class the compiler writes in its second pass, which a window's code
/// cannot name, because it is compiled in the first pass as well. So the method is found by its
/// name. If the compiler ever calls it something else, nothing is taken off and nothing fails.
/// </remarks>
internal static class WindowBindingsRelease
{
    public static void LetGo(Window window, object? bindings)
    {
        if (bindings is not null
            && Delegate.CreateDelegate(typeof(ActivatedHandler), bindings, "Activated", ignoreCase: false, throwOnBindFailure: false) is ActivatedHandler listening)
        {
            window.Activated -= listening;
        }
    }
}
