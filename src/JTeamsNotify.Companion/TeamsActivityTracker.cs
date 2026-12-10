namespace JTeamsNotify.Companion;

public sealed class TeamsActivityTracker : IDisposable
{
    private static readonly TimeSpan ActivityWindow = TimeSpan.FromMinutes(30);
    private readonly AccessibilityMonitor _monitor;
    private readonly Dictionary<string, ActivityRecord> _activity = [];
    private readonly object _sync = new();
    private readonly System.Threading.Timer _expiryTimer;

    public TeamsActivityTracker(AccessibilityMonitor monitor)
    {
        _monitor = monitor;
        _monitor.EventObserved += Monitor_EventObserved;
        _expiryTimer = new System.Threading.Timer(
            _ => ExpireActivity(),
            null,
            TimeSpan.FromSeconds(15),
            TimeSpan.FromSeconds(15));
    }

    public event EventHandler? ActivityChanged;

    public TeamsActivitySnapshot GetSnapshot()
    {
        lock (_sync)
        {
            RemoveExpired(DateTimeOffset.Now);
            var items = _activity
                .Select(pair => new TeamsActivityItem(
                    pair.Key,
                    pair.Value.Label,
                    pair.Value.ObservedAt))
                .OrderByDescending(item => item.ObservedAt)
                .ToArray();
            return new TeamsActivitySnapshot(
                items.Length,
                items.FirstOrDefault()?.ObservedAt ?? default,
                items);
        }
    }

    public void Dismiss(string id)
    {
        lock (_sync)
        {
            _activity.Remove(id);
        }

        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_sync)
        {
            _activity.Clear();
        }

        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _monitor.EventObserved -= Monitor_EventObserved;
        _expiryTimer.Dispose();
    }

    private void Monitor_EventObserved(object? sender, AccessibilityEventItem item)
    {
        if (!item.EventName.Equals("Live region changed", StringComparison.Ordinal)
            || !item.ControlType.Equals("Text", StringComparison.Ordinal)
            || !item.AutomationId.StartsWith("card-title-", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (_sync)
        {
            RemoveExpired(item.ObservedAt);
            _activity[item.AutomationId] = new ActivityRecord(
                item.ObservedAt,
                item.AccessibleName ?? "Teams activity");
        }

        ActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ExpireActivity()
    {
        bool changed;
        lock (_sync)
        {
            changed = RemoveExpired(DateTimeOffset.Now);
        }

        if (changed)
        {
            ActivityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool RemoveExpired(DateTimeOffset now)
    {
        var changed = false;
        foreach (var key in _activity
            .Where(pair => now - pair.Value.ObservedAt >= ActivityWindow)
            .Select(pair => pair.Key)
            .ToArray())
        {
            _activity.Remove(key);
            changed = true;
        }
        return changed;
    }

    private sealed record ActivityRecord(DateTimeOffset ObservedAt, string Label);
}

public sealed record TeamsActivitySnapshot(
    int Count,
    DateTimeOffset LastObservedAt,
    IReadOnlyList<TeamsActivityItem> Items);

public sealed record TeamsActivityItem(string Id, string Label, DateTimeOffset ObservedAt);