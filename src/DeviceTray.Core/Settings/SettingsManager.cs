namespace DeviceTray.Core.Settings;

/// <summary>
/// Owns the live <see cref="AppSettings"/>, applies changes, raises <see cref="Changed"/> and saves
/// (debounced, so typing/toggling does not hammer the disk). Mutate from the UI thread; saving happens
/// on a timer thread from a cloned snapshot.
/// </summary>
public sealed class SettingsManager : IDisposable
{
    private readonly ISettingsStore _store;
    private readonly TimeProvider _time;
    private readonly TimeSpan _saveDelay;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly object _saveGate = new(); // one save at a time: a slow older one must not land after a newer one
    private ITimer? _saveTimer;
    private bool _dirty;

    public SettingsManager(ISettingsStore store, TimeProvider? timeProvider = null, TimeSpan? saveDelay = null)
    {
        _store = store;
        _time = timeProvider ?? TimeProvider.System;
        _saveDelay = saveDelay ?? TimeSpan.FromMilliseconds(500);
        Current = store.Load();
    }

    public event EventHandler? Changed;

    /// <summary>Raised (possibly on a timer thread) when saving fails. Argument is the message.</summary>
    public event EventHandler<string>? SaveFailed;

    public AppSettings Current { get; }

    public void Update(Action<AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            change(Current);
            Current.Normalize();
            _dirty = true;
            if (_saveTimer is null)
            {
                _saveTimer = _time.CreateTimer(_ => Save(), null, _saveDelay, Timeout.InfiniteTimeSpan);
            }
            else
            {
                _saveTimer.Change(_saveDelay, Timeout.InfiniteTimeSpan);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool IsFavorite(string id) => Current.Favorites.Contains(id);

    public bool IsHidden(string id) => Current.Hidden.Contains(id);

    public bool IsAutoSwitch(string id) => Current.AutoSwitchOutputs.Contains(id);

    public string? DisplayNameFor(string id) => Current.DisplayNames.TryGetValue(id, out var name) ? name : null;

    public void SetFavorite(string id, bool favorite) => Update(s => Toggle(s.Favorites, id, favorite));

    public void SetHidden(string id, bool hidden) => Update(s => Toggle(s.Hidden, id, hidden));

    public void SetAutoSwitch(string id, bool enabled) => Update(s => Toggle(s.AutoSwitchOutputs, id, enabled));

    /// <summary>Sets a custom name; null/blank or the original name removes the override.</summary>
    public void Rename(string id, string? name, string originalName)
    {
        Update(s =>
        {
            var trimmed = name?.Trim();
            if (string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, originalName, StringComparison.Ordinal))
            {
                s.DisplayNames.Remove(id);
            }
            else
            {
                s.DisplayNames[id] = trimmed.Length > 64 ? trimmed[..64] : trimmed;
            }
        });
    }

    /// <summary>Writes pending changes immediately (call on exit).</summary>
    public void Flush()
    {
        lock (_gate)
        {
            _saveTimer?.Dispose();
            _saveTimer = null;
        }

        Save();
    }

    public void Dispose() => Flush();

    private void Save()
    {
        string? failure;
        lock (_saveGate)
        {
            failure = SaveCore();
        }

        if (failure is not null)
        {
            SaveFailed?.Invoke(this, failure);
        }
    }

    /// <returns>The error message, or null when there was nothing to save or it worked.</returns>
    private string? SaveCore()
    {
        AppSettings snapshot;
        lock (_gate)
        {
            if (!_dirty)
            {
                return null;
            }

            snapshot = Current.Clone();
            _dirty = false;
        }

        try
        {
            _store.Save(snapshot);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                _dirty = true;
                _saveTimer?.Change(RetryDelay, Timeout.InfiniteTimeSpan); // null after Flush: the app is closing
            }

            return ex.Message;
        }
    }

    private static void Toggle(HashSet<string> set, string id, bool on)
    {
        if (on)
        {
            set.Add(id);
        }
        else
        {
            set.Remove(id);
        }
    }
}
