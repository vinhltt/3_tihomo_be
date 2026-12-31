namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) The clock of the balance lock tests: whole seconds that stand still until a test advances them. Only the current
///     time is controlled: timers stay real.<br />
///     (VI) Đồng hồ của các test khóa số dư: tính tròn giây và đứng yên tới khi test tiến nó. Chỉ thời gian hiện tại được
///     điều khiển: timer vẫn chạy thật.
/// </summary>
internal sealed class TestClock : TimeProvider
{
    private long _utcTicks = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
}
