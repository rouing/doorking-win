using System.Collections.ObjectModel;

namespace Doorking.Core.ViewModels;

public enum AppScreen
{
    Loading,
    SignIn,
    ForcedPasswordChange,
    GatePicker,
    ResidentPortal,
    StaffConsole,
}

internal static class ViewModelSyncHelper
{
    public static void SafeReplace<T>(object syncLock, ObservableCollection<T> target, IEnumerable<T>? items)
    {
        var copy = items is null ? [] : items.ToList();
        lock (syncLock)
        {
            target.Clear();
            foreach (var item in copy)
            {
                target.Add(item);
            }
        }
    }

    public static void SafeAddRange<T>(object syncLock, ObservableCollection<T> target, IEnumerable<T>? items)
    {
        if (items is null)
        {
            return;
        }

        var copy = items.ToList();
        lock (syncLock)
        {
            foreach (var item in copy)
            {
                target.Add(item);
            }
        }
    }

    public static bool SafeRemoveFirst<T>(object syncLock, ObservableCollection<T> target, Func<T, bool> predicate)
    {
        lock (syncLock)
        {
            var existing = target.FirstOrDefault(predicate);
            return existing is not null && target.Remove(existing);
        }
    }

    public static IReadOnlyList<T> Snapshot<T>(object syncLock, ObservableCollection<T> source)
    {
        lock (syncLock)
        {
            return [.. source];
        }
    }

    public static void PostToContext(SynchronizationContext? context, Action action)
    {
        if (context is null || ReferenceEquals(SynchronizationContext.Current, context))
        {
            action();
            return;
        }

        context.Post(static state => ((Action)state!)(), action);
    }
}
