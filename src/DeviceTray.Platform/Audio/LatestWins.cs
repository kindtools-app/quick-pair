namespace DeviceTray.Platform.Audio;

/// <summary>
/// Applies values per key on a background thread, newest value wins: a slider drag sends dozens of values a second,
/// the UI thread never waits for the device, and values that arrive while one is being applied replace each other,
/// so only the last one is applied after it. One worker per key at a time, so the order is kept.
/// </summary>
internal sealed class LatestWins<T>(Action<string, T> apply, Action<string, Exception> failed)
    where T : struct
{
    // key present = a worker runs for it; value = the value still to apply (null: nothing new)
    private readonly Dictionary<string, T?> _pending = new(StringComparer.OrdinalIgnoreCase);

    public void Post(string key, T value)
    {
        lock (_pending)
        {
            bool running = _pending.ContainsKey(key);
            _pending[key] = value;
            if (running)
            {
                return;
            }
        }

        Task.Run(() => Drain(key));
    }

    private void Drain(string key)
    {
        while (true)
        {
            T value;
            lock (_pending)
            {
                if (_pending[key] is not { } next)
                {
                    _pending.Remove(key);
                    return;
                }

                value = next;
                _pending[key] = null;
            }

            try
            {
                apply(key, value);
            }
#pragma warning disable CA1031 // a failed step must not stop the worker (the key would stay "running" for good)
            catch (Exception ex)
#pragma warning restore CA1031
            {
                failed(key, ex);
            }
        }
    }
}
