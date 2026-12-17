namespace ReportManager.Api.Tests;

// Microsoft.Extensions.TimeProvider.Testing の FakeTimeProvider を使わないのは、
// 「今」を決まった時刻にするだけならこれで足り、ライブラリを足すほどではないため
public sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = utcNow;

    public override DateTimeOffset GetUtcNow() => UtcNow;
}