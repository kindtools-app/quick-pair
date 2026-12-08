namespace DeviceTray.Platform.Interop;

/// <summary>
/// Runs Core Audio COM calls on MTA threads. Objects created on the WPF (STA) thread would otherwise be bound to it and
/// every call from the notification threads would have to be marshalled back through the UI message loop.
/// </summary>
internal static class Mta
{
    public static T Run<T>(Func<T> func)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
        {
            return func();
        }

        // Blocking is fine: the calls are short and never call back into the UI thread.
        return Task.Run(func).GetAwaiter().GetResult();
    }

    public static void Run(Action action) => Run(() =>
    {
        action();
        return true;
    });
}
