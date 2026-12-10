namespace JTeamsNotify.Companion;

public sealed record AccessibilityEventItem(
    DateTimeOffset ObservedAt,
    string EventName,
    string ProcessName,
    int ProcessId,
    string ControlType,
    string AutomationId,
    string? AccessibleName);