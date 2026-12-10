using JTeamsNotify.Companion;

using var monitor = new AccessibilityMonitor();
using var tracker = new TeamsActivityTracker(monitor);
var expired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var changes = 0;
tracker.ActivityChanged += (_, _) =>
{
    if (Interlocked.Increment(ref changes) == 2)
    {
        expired.TrySetResult();
    }
};
monitor.Emit(new AccessibilityEventItem(
    DateTimeOffset.Now.AddMinutes(-30),
    "Live region changed", "Teams", 1, "Text", "card-title-expired", "Old message"));

// Do not request a snapshot: idle expiry must raise an event on its own.
await expired.Task.WaitAsync(TimeSpan.FromSeconds(20));
if (tracker.GetSnapshot().Count != 0)
{
    throw new Exception("Idle expiry did not remove the old notification.");
}

monitor.Emit(new AccessibilityEventItem(
    DateTimeOffset.Now,
    "Live region changed", "Teams", 1, "Text", "card-title-recent", "Recent message"));
if (tracker.GetSnapshot().Count != 1)
{
    throw new Exception("Expiry removed a recent notification.");
}
tracker.Dismiss("card-title-recent");
if (tracker.GetSnapshot().Count != 0)
{
    throw new Exception("Dismiss no longer removes notifications.");
}
Console.WriteLine("PASS: idle expiry broadcasts without reads; recent records and dismiss work.");
await WidgetApiChecks.RunAsync();

namespace JTeamsNotify.Companion
{
    public sealed class AccessibilityMonitor : IDisposable
    {
        public event EventHandler<AccessibilityEventItem>? EventObserved;
        public void Emit(AccessibilityEventItem item) => EventObserved?.Invoke(this, item);
        public void Dispose() { }
    }
}
