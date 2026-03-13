namespace EvaluatiesConnector.Common;

/// <summary>
/// Abstraction for system time to enable testable time-dependent code.
/// </summary>
public interface ISystemClock
{
    /// <summary>
    /// Gets the current UTC time.
    /// </summary>
    DateTimeOffset UtcNow { get; }
}

/// <summary>
/// Production implementation that returns actual system time.
/// </summary>
public class SystemClock : ISystemClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>
/// Test implementation that allows freezing time for deterministic tests.
/// </summary>
public class FakeSystemClock : ISystemClock
{
    public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    
    /// <summary>
    /// Freezes time at the specified moment.
    /// </summary>
    public void FreezeAt(DateTimeOffset time)
    {
        UtcNow = time;
    }
    
    /// <summary>
    /// Advances time by the specified duration.
    /// </summary>
    public void Advance(TimeSpan duration)
    {
        UtcNow = UtcNow.Add(duration);
    }
}
