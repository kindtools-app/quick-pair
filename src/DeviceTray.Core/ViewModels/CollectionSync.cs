using System.Collections.ObjectModel;

namespace DeviceTray.Core.ViewModels;

/// <summary>
/// Makes an <see cref="ObservableCollection{T}"/> match a desired ordered list with the fewest Move/Insert/Remove
/// notifications, so the UI keeps item containers (hover, focus, slider drag) instead of rebuilding the list.
/// </summary>
public static class CollectionSync
{
    public static void SyncTo<T>(this ObservableCollection<T> target, IReadOnlyList<T> desired)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);

        var wanted = new HashSet<T>(desired, ReferenceEqualityComparer.Instance);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (int i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            if (i < target.Count && ReferenceEquals(target[i], item))
            {
                continue;
            }

            int existing = IndexOf(target, item, i + 1);
            if (existing >= 0)
            {
                target.Move(existing, i);
            }
            else
            {
                target.Insert(i, item);
            }
        }

        while (target.Count > desired.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private static int IndexOf<T>(ObservableCollection<T> list, T item, int start)
        where T : class
    {
        for (int i = start; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], item))
            {
                return i;
            }
        }

        return -1;
    }
}
