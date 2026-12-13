using System.Globalization;
using SqlBound.UnitTests.Fakes;

namespace SqlBound.UnitTests;

public class SqlSessionScalarConversionTests
{
    public enum Status
    {
        Pending = 1,
        Shipped = 2,
    }

    public enum SmallStatus : byte
    {
        Open = 1,
    }

    private static readonly Guid SampleGuid = Guid.Parse("0e984725-c51c-4bf4-9960-e1c80e27aba0");

    public static TheoryData<object, Type, object> Convertible => new()
    {
        { 42L, typeof(int), 42 },
        { 42, typeof(long), 42L },
        { (byte)7, typeof(int), 7 },
        { 300, typeof(short), (short)300 },
        { 2.0, typeof(int), 2 },
        { 3m, typeof(long), 3L },
        { 7, typeof(decimal), 7m },
        { 1.5, typeof(decimal), 1.5m },
        { 9_007_199_254_740_992L, typeof(double), 9_007_199_254_740_992d },
        { 1.5f, typeof(double), 1.5d },
        { 0.5, typeof(float), 0.5f },
        { 1L, typeof(bool), true },
        { 0L, typeof(bool), false },
        { 2L, typeof(Status), Status.Shipped },
        { 1, typeof(SmallStatus), SmallStatus.Open },
        { 42L, typeof(int?), 42 },
        { "1.5", typeof(decimal), 1.5m },
        { "-12.25", typeof(decimal), -12.25m },
        { "0e984725-c51c-4bf4-9960-e1c80e27aba0", typeof(Guid), SampleGuid },
        { SampleGuid.ToByteArray(), typeof(Guid), SampleGuid },
        { "2026-12-11 13:45:00", typeof(DateTime), new DateTime(2026, 12, 11, 13, 45, 0) },
        { "2026-12-11", typeof(DateOnly), new DateOnly(2026, 12, 11) },
        { new DateTime(2026, 12, 11), typeof(DateOnly), new DateOnly(2026, 12, 11) },
        { new TimeSpan(13, 45, 0), typeof(TimeOnly), new TimeOnly(13, 45) },
        { "13:45:00", typeof(TimeOnly), new TimeOnly(13, 45) },
        { "2026-12-11 13:45:00+02:00", typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 11, 13, 45, 0, TimeSpan.FromHours(2)) },
        { new DateTime(2026, 12, 11, 13, 45, 0, DateTimeKind.Utc), typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 11, 13, 45, 0, TimeSpan.Zero) },
        { "01:02:03", typeof(TimeSpan), new TimeSpan(1, 2, 3) },
        { "1.02:03:04.5", typeof(TimeSpan), new TimeSpan(1, 2, 3, 4, 500) },
        { 5.0 / 3, typeof(decimal), 1.6666666666666667m },
        { 0.1 + 0.2, typeof(decimal), 0.30000000000000004m },
        { 1234567890123456d, typeof(decimal), 1234567890123456m },
        { 0.1f, typeof(decimal), 0.1m },
        { 19.99f, typeof(decimal), 19.99m },
        { 19.99m, typeof(float), 19.99f },
        { 1.6666666666666667m, typeof(double), 5.0 / 3 },
        { 1m, typeof(bool), true },
        { 0.0, typeof(bool), false },
        { 2m, typeof(Status), Status.Shipped },
        { "1.5e2", typeof(decimal), 150m },
        { "0.1000", typeof(decimal), 0.1m },
        { (sbyte)-5, typeof(long), -5L },
        { (short)-300, typeof(int), -300 },
        { (ushort)65535, typeof(int), 65535 },
        { 4_000_000_000u, typeof(long), 4_000_000_000L },
        { ulong.MaxValue, typeof(decimal), 18_446_744_073_709_551_615m },
        { -5, typeof(sbyte), (sbyte)-5 },
        { 65535, typeof(ushort), (ushort)65535 },
        { 4_000_000_000L, typeof(uint), 4_000_000_000u },
        { 18_446_744_073_709_551_615m, typeof(ulong), ulong.MaxValue },
        { "0001-01-01 00:00:00", typeof(DateTime), DateTime.MinValue },
        { "0001-01-01 00:00:00+00:00", typeof(DateTimeOffset), DateTimeOffset.MinValue },
        { "9999-12-31 23:59:59.9999999+00:00", typeof(DateTimeOffset), DateTimeOffset.MaxValue },
        { "0001-01-02 03:00:00+00:00", typeof(DateTimeOffset), new DateTimeOffset(1, 1, 2, 3, 0, 0, TimeSpan.Zero) },
        { "2026-12-11T13:45", typeof(DateTime), new DateTime(2026, 12, 11, 13, 45, 0) },
        { "2026-12-11 13:45:00.1234567", typeof(DateTime), new DateTime(2026, 12, 11, 13, 45, 0).AddTicks(1_234_567) },
        { "2026-12-11 13:45:00.5+02:00", typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 11, 13, 45, 0, 500, TimeSpan.FromHours(2)) },
        { "01:02", typeof(TimeSpan), new TimeSpan(1, 2, 0) },
        { "2026-12-11 13:45:00+02", typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 11, 13, 45, 0, TimeSpan.FromHours(2)) },
        { "2026-12-11 13:45:00.1234567 +02:00", typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 11, 13, 45, 0, TimeSpan.FromHours(2)).AddTicks(1_234_567) },
        { "2026-12-11 13:45:00-08", typeof(DateTime), new DateTime(2026, 12, 11, 21, 45, 0) },
        { "2026-12-11 13:45:00+0200", typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 11, 13, 45, 0, TimeSpan.FromHours(2)) },
        { "2026-12-11 13:45:00+2:00", typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 11, 13, 45, 0, TimeSpan.FromHours(2)) },
        { "2026-12-11 13:45:00 +02:00", typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 11, 13, 45, 0, TimeSpan.FromHours(2)) },
        { "2026-12-11 13:45:00 +0200", typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 11, 13, 45, 0, TimeSpan.FromHours(2)) },
    };

    public static TheoryData<object, Type> NotConvertible => new()
    {
        { 2.5, typeof(int) },
        { 1.5m, typeof(long) },
        { 9_007_199_254_740_993L, typeof(double) },
        { 0.1, typeof(float) },
        { double.NaN, typeof(decimal) },
        { 2L, typeof(bool) },
        { 300L, typeof(SmallStatus) },
        { "42", typeof(int) },
        { "1.5", typeof(double) },
        { "1,5", typeof(decimal) },
        { 42, typeof(string) },
        { SampleGuid, typeof(string) },
        { new byte[8], typeof(Guid) },
        { new DateTime(2026, 12, 11, 13, 45, 0), typeof(DateOnly) },
        { TimeSpan.FromHours(25), typeof(TimeOnly) },
        { TimeSpan.FromHours(-1), typeof(TimeOnly) },
        { new DateTime(2026, 12, 11, 13, 45, 0, DateTimeKind.Unspecified), typeof(DateTimeOffset) },
        { new DateTime(2026, 12, 11, 13, 45, 0, DateTimeKind.Local), typeof(DateTimeOffset) },
        { "2026-12-11 13:45:00", typeof(DateTimeOffset) },
        { 42L, typeof(DateTime) },
        { "Shipped", typeof(Status) },
        { 1e-30, typeof(decimal) },
        { 1.6666666666666667m, typeof(float) },
        { 2.5m, typeof(bool) },
        { "1e-30", typeof(decimal) },
        { "0.12345678901234567890123456789012345", typeof(decimal) },
        { "1.00000000000000000000000000001", typeof(decimal) },
        { "24:00:00", typeof(TimeSpan) },
        { "5", typeof(TimeSpan) },
        { "13:45:00", typeof(DateTime) },
        { "13:45:00+02:00", typeof(DateTimeOffset) },
        { "13:45:00+02:00", typeof(DateTime) },
        { "23:00:00-02:00", typeof(DateTime) },
        { "23:00:00-02:00", typeof(DateTimeOffset) },
        { "0001-01-01 00:00:00+05:00", typeof(DateTime) },
        { "0001-01-01 00:00:00+05:00", typeof(DateTimeOffset) },
        { -1, typeof(ulong) },
        { -1L, typeof(uint) },
        { 128, typeof(sbyte) },
        { 65536, typeof(ushort) },
        { ulong.MaxValue, typeof(long) },
        { "", typeof(decimal) },
        { "", typeof(Guid) },
        { "", typeof(DateTime) },
        { "", typeof(DateTimeOffset) },
        { "", typeof(TimeSpan) },
        { "Dec 11", typeof(DateTime) },
        { "12-11", typeof(DateTime) },
        { "12/11/2026", typeof(DateTime) },
        { "12-11", typeof(DateOnly) },
        { "11 December 2026", typeof(DateOnly) },
        { "Dec 11 2026 13:45 +02:00", typeof(DateTimeOffset) },
        { true, typeof(int) },
        { "Dec 11 2026  1:45PM", typeof(DateTime) },
        { " 2026-12-11", typeof(DateTime) },
        { "2026-12-11 ", typeof(DateTime) },
        { "2026-12-11t13:45", typeof(DateTime) },
        { "2026-12-11 13:45z", typeof(DateTime) },
        { "2026-1-11", typeof(DateTime) },
        { "2026-12-1", typeof(DateTime) },
        { "2026-12-11 1:45", typeof(DateTime) },
        { "2026-12-11 13:45:00.12345678", typeof(DateTime) },
        { "2026-12-11T13:45", typeof(DateOnly) },
        { "2026-12-11 13:45:00 ", typeof(DateTime) },
        { "2026-12-11 13:45 ", typeof(DateTime) },
        { "2026-12-11T13:45:00.5 ", typeof(DateTime) },
        { "2026-12-11 13:45:00 +02", typeof(DateTimeOffset) },
        { "2026-12-11 13:45:00 Z", typeof(DateTimeOffset) },
        { "2026-12-11Z", typeof(DateTime) },
        { "2026-12-11+02:00", typeof(DateTimeOffset) },
    };

    [Theory]
    [MemberData(nameof(Convertible))]
    public async Task Should_ConvertTheScalar_When_TheTargetHoldsTheValueExactly(object source, Type target, object expected)
    {
        var result = await FetchAsync(source, target);

        Assert.Equal(expected, result);
    }

    [Theory]
    [MemberData(nameof(NotConvertible))]
    public async Task Should_ThrowInvalidOperationException_When_TheConversionIsNotExact(object source, Type target)
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => FetchAsync(source, target));

        Assert.Contains(source.GetType().ToString(), exception.Message);
        Assert.Contains(target.ToString(), exception.Message);
    }

    [Fact]
    public async Task Should_ParseDecimalTextWithTheInvariantCulture_When_TheCurrentCultureUsesADecimalComma()
    {
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var result = await FetchAsync("1.5", typeof(decimal));

            Assert.Equal(1.5m, result);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    // Assert.Equal on a DateTime ignores its Kind, so these check the Kind too. Text with an offset
    // names an instant, which reads as UTC rather than in the machine's time zone.
    [Theory]
    [InlineData("2026-12-11T13:45:00Z", 13, DateTimeKind.Utc)]
    [InlineData("2026-12-11T13:45:00+05:00", 8, DateTimeKind.Utc)]
    [InlineData("2026-12-11 13:45:00", 13, DateTimeKind.Unspecified)]
    public async Task Should_ReadDateTimeTextTheSameInEveryTimeZone_When_TheTextNamesItsOffsetOrNone(
        string text, int expectedHour, DateTimeKind expectedKind)
    {
        var result = Assert.IsType<DateTime>(await FetchAsync(text, typeof(DateTime)));

        Assert.Equal(new DateTime(2026, 12, 11, expectedHour, 45, 0), result);
        Assert.Equal(expectedKind, result.Kind);
    }

    [Fact]
    public async Task Should_KeepTheOverflowAsTheCause_When_AnIntegerDoesNotFit()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => FetchAsync(3_000_000_000L, typeof(int)));

        Assert.IsType<OverflowException>(exception.InnerException);
    }

    [Fact]
    public async Task Should_KeepTheFormatErrorAsTheCause_When_TextDoesNotParse()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => FetchAsync("not-a-guid", typeof(Guid)));

        Assert.IsType<FormatException>(exception.InnerException);
    }

    [Fact]
    public async Task Should_ExplainTheMismatch_When_NoConversionExists()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => FetchAsync(42, typeof(string)));

        Assert.IsType<InvalidCastException>(exception.InnerException);
    }

    // Calls FetchScalarAsync<T> for a runtime type, so one theory can cover every target.
    private static async Task<object?> FetchAsync(object? result, Type target)
    {
        var session = new SqlSession(new FakeDbConnection { ExecuteScalarResult = result });
        // FetchScalarAsync exists, returns a Task, and every Task<T> has a Result: none of these is null.
        var method = typeof(SqlSession).GetMethod(nameof(SqlSession.FetchScalarAsync))!.MakeGenericMethod(target);
        var task = (Task)method.Invoke(session, ["SELECT x", null, TestContext.Current.CancellationToken])!;
        await task;
        return task.GetType().GetProperty(nameof(Task<object>.Result))!.GetValue(task);
    }
}
