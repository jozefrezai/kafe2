internal sealed class SandboxActionClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
internal sealed class SandboxElapsedClock : TimeProvider
{
    internal static SandboxElapsedClock Instance { get; } = new();
    private readonly long started = Environment.TickCount64;
    private readonly DateTimeOffset anchor = new(2026, 12, 14, 10, 30, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => anchor.AddMilliseconds(Math.Max(0,Environment.TickCount64-started));
}