using System.Diagnostics;
using System.Windows.Automation;

namespace JTeamsNotify.Companion;

public sealed class AccessibilityMonitor : IDisposable
{
    private static readonly AutomationEvent[] ObservedEvents =
        [AutomationElementIdentifiers.LiveRegionChangedEvent];

    private readonly AutomationEventHandler _eventHandler;
    private readonly Dictionary<string, DateTimeOffset> _recentEvents = [];
    private readonly Dictionary<int, ProcessMatch> _processMatches = [];
    private bool _isRunning;

    public AccessibilityMonitor()
    {
        _eventHandler = HandleAutomationEvent;
    }

    public event EventHandler<AccessibilityEventItem>? EventObserved;

    public bool IsRunning => _isRunning;

    public void Start()
    {
        if (_isRunning)
        {
            return;
        }

        foreach (var eventId in ObservedEvents)
        {
            Automation.AddAutomationEventHandler(
                eventId,
                AutomationElement.RootElement,
                TreeScope.Subtree,
                _eventHandler);
        }

        _isRunning = true;
    }

    public void Stop()
    {
        if (!_isRunning)
        {
            return;
        }

        foreach (var eventId in ObservedEvents)
        {
            Automation.RemoveAutomationEventHandler(
                eventId,
                AutomationElement.RootElement,
                _eventHandler);
        }

        _isRunning = false;
    }

    public void Dispose()
    {
        Stop();
    }

    private void HandleAutomationEvent(object sender, AutomationEventArgs args)
    {
        if (sender is not AutomationElement element)
        {
            return;
        }

        try
        {
            var processId = element.Current.ProcessId;
            var processName = Process.GetProcessById(processId).ProcessName;
            if (!IsTeamsProcess(processId, processName))
            {
                return;
            }

            var controlType = element.Current.ControlType.ProgrammaticName
                .Replace("ControlType.", string.Empty, StringComparison.Ordinal);
            var automationId = element.Current.AutomationId?.Trim() ?? string.Empty;
            var accessibleName = element.Current.Name?.ReplaceLineEndings(" ").Trim();
            var eventName = GetEventName(args.EventId);
            var observedAt = DateTimeOffset.Now;
            var key = $"{eventName}|{processId}|{controlType}|{automationId}";

            lock (_recentEvents)
            {
                if (_recentEvents.TryGetValue(key, out var lastSeen)
                    && observedAt - lastSeen < TimeSpan.FromSeconds(2))
                {
                    return;
                }

                _recentEvents[key] = observedAt;
                foreach (var expiredKey in _recentEvents
                    .Where(pair => observedAt - pair.Value > TimeSpan.FromMinutes(1))
                    .Select(pair => pair.Key)
                    .ToArray())
                {
                    _recentEvents.Remove(expiredKey);
                }
            }

            var item = new AccessibilityEventItem(
                observedAt,
                eventName,
                processName,
                processId,
                controlType,
                string.IsNullOrWhiteSpace(automationId) ? "(none)" : automationId,
                string.IsNullOrWhiteSpace(accessibleName) ? null : accessibleName);

            Console.WriteLine(
                $"[{item.ObservedAt:O}] {item.EventName} | {item.ProcessName} "
                + $"({item.ProcessId}) | {item.ControlType} | {item.AutomationId}"
                + (item.AccessibleName is null ? string.Empty : $" | {item.AccessibleName}"));
            EventObserved?.Invoke(this, item);
        }
        catch (ElementNotAvailableException)
        {
        }
        catch (ArgumentException)
        {
        }
    }

    private bool IsTeamsProcess(int processId, string processName)
    {
        if (processName.Equals("ms-teams", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("msteamsvdi", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("teams", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!processName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var now = DateTimeOffset.Now;
        lock (_processMatches)
        {
            if (_processMatches.TryGetValue(processId, out var cached)
                && cached.ExpiresAt > now)
            {
                return cached.IsTeams;
            }

            var isTeams = ProcessTree.HasAncestor(
                processId,
                "ms-teams",
                "msteamsvdi",
                "teams");
            _processMatches[processId] = new ProcessMatch(
                isTeams,
                now.AddMinutes(1));
            return isTeams;
        }
    }

    private static string GetEventName(AutomationEvent eventId)
    {
        if (eventId == WindowPattern.WindowOpenedEvent)
        {
            return "Window opened";
        }

        if (eventId == AutomationElementIdentifiers.NotificationEvent)
        {
            return "Notification";
        }

        if (eventId == AutomationElementIdentifiers.LiveRegionChangedEvent)
        {
            return "Live region changed";
        }

        return eventId.ProgrammaticName;
    }

    private sealed record ProcessMatch(bool IsTeams, DateTimeOffset ExpiresAt);

}