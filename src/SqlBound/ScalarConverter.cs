using System.Globalization;

namespace SqlBound;

/// <summary>
/// Converts a provider's scalar value to a requested type by fixed rules that are the same on
/// every provider, in every culture and in every time zone. A number converts only to a type that
/// holds it exactly; text is parsed only into the types providers store as text, with the
/// invariant culture; every other combination fails.
/// </summary>
/// <remarks>
/// Between <see cref="decimal"/> and a binary floating-point type, a <see cref="double"/> or
/// <see cref="float"/> stands for the shortest digits that print it, its round-trip text: 0.1 is
/// 0.1, not the nearest binary fraction. Between the binary types themselves, and from an integer,
/// exact means the same binary value.
/// </remarks>
internal static class ScalarConverter
{
    // Decimal text as SQLite stores it: a sign, digits, a point and an exponent, but no thousands
    // separator, so "1,5" fails instead of reading as 15.
    private const NumberStyles DecimalText =
        NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign
        | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    // Date text in the ISO 8601 forms providers write: a full date, then optionally a time after a
    // space or "T", a fraction, and "Z" or an offset. Each names its year, so none takes one from
    // the clock, as "Dec 11" would under DateTime.Parse. An offset may be hour-only, as Postgres
    // writes timestamptz text ("+01"), and "+01:00" or "+0100" may follow a space, as SQL Server
    // writes datetimeoffset text.
    private const string IsoDate = "yyyy-MM-dd";

    private static readonly string[] IsoDateTimes = BuildIsoDateTimes();

    /// <summary>
    /// Converts <paramref name="value"/>, which is never null or <see cref="DBNull"/>, to
    /// <paramref name="target"/>, a non-nullable type.
    /// </summary>
    /// <exception cref="InvalidCastException">No rule converts this source type to the target.</exception>
    /// <exception cref="OverflowException">The target cannot hold the value exactly.</exception>
    /// <exception cref="FormatException">Text does not parse as the target.</exception>
    public static object Convert(object value, Type target)
    {
        if (target.IsEnum)
        {
            return Enum.ToObject(target, ToNumber(value, Enum.GetUnderlyingType(target), target));
        }

        if (IsNumber(target))
        {
            return value is string text && target == typeof(decimal)
                ? ParseDecimal(text)
                : ToNumber(value, target, target);
        }

        return (target, value) switch
        {
            _ when target == typeof(bool) && IsNumber(value.GetType()) => ToBoolean(IntegerValue(value, target)),
            _ when target == typeof(Guid) && value is string text => Guid.Parse(text),
            _ when target == typeof(Guid) && value is byte[] bytes => bytes.Length == 16
                ? new Guid(bytes)
                : throw new FormatException($"A '{typeof(Guid)}' takes 16 bytes, not {bytes.Length}."),
            _ when target == typeof(DateTime) && value is string text => ParseDateTime(text),
            _ when target == typeof(DateOnly) && value is DateTime dateTime => dateTime.TimeOfDay == TimeSpan.Zero
                ? DateOnly.FromDateTime(dateTime)
                : throw new OverflowException($"'{dateTime:O}' has a time of day, which a '{typeof(DateOnly)}' would lose."),
            _ when target == typeof(DateOnly) && value is string text => DateOnly.ParseExact(text, IsoDate, CultureInfo.InvariantCulture),
            _ when target == typeof(TimeOnly) && value is TimeSpan timeSpan => timeSpan >= TimeSpan.Zero && timeSpan < TimeSpan.FromDays(1)
                ? TimeOnly.FromTimeSpan(timeSpan)
                : throw new OverflowException($"'{timeSpan}' is not a time of day."),
            _ when target == typeof(TimeOnly) && value is string text => TimeOnly.Parse(text, CultureInfo.InvariantCulture),
            _ when target == typeof(DateTimeOffset) && value is DateTime dateTime => dateTime.Kind == DateTimeKind.Utc
                ? new DateTimeOffset(dateTime)
                : throw new InvalidCastException(
                    $"A '{typeof(DateTime)}' of kind {dateTime.Kind} names no offset, so it has no single '{typeof(DateTimeOffset)}'."),
            _ when target == typeof(DateTimeOffset) && value is string text => ParseDateTimeOffset(text),
            _ when target == typeof(TimeSpan) && value is string text => ParseTimeSpan(text),
            _ => throw new InvalidCastException($"No conversion from '{value.GetType()}' to '{target}'."),
        };
    }

    private static bool ToBoolean(Int128 number)
    {
        if (number == 0)
        {
            return false;
        }

        return number == 1 ? true : throw new OverflowException($"Only 0 and 1 convert to '{typeof(bool)}'.");
    }

    // The constant ("c") format SQLite writes, [-][d.]hh:mm[:ss[.fffffff]]. Plain Parse reads
    // "24:00:00" as 24 days, and "c" alone still takes a bare "5" as five days.
    private static TimeSpan ParseTimeSpan(string text) =>
        text.Contains(':', StringComparison.Ordinal)
            ? TimeSpan.ParseExact(text, "c", CultureInfo.InvariantCulture)
            : throw new FormatException($"'{text}' has no hours and minutes.");

    // Text with an offset names an instant, which reads as UTC; text without one reads as the wall
    // time it names. The instant comes from DateTimeOffset, which rejects one outside DateTime's
    // range that AdjustToUniversal would misplace.
    private static DateTime ParseDateTime(string text) =>
        ParseIsoDateTime(text) is { Kind: DateTimeKind.Unspecified } wallTime
            ? wallTime
            : DateTimeOffset.ParseExact(text, IsoDateTimes, CultureInfo.InvariantCulture, DateTimeStyles.None).UtcDateTime;

    // Text with no offset would otherwise take the machine's local one; it names no single instant.
    private static DateTimeOffset ParseDateTimeOffset(string text) =>
        ParseIsoDateTime(text).Kind == DateTimeKind.Unspecified
            ? throw new FormatException($"'{text}' names no offset, so it has no single '{typeof(DateTimeOffset)}'.")
            : DateTimeOffset.ParseExact(text, IsoDateTimes, CultureInfo.InvariantCulture, DateTimeStyles.None);

    // AdjustToUniversal turns text with an offset into UTC by that offset alone, and leaves text
    // without one as the wall time it names, of Kind Unspecified: the machine's zone plays no part.
    private static DateTime ParseIsoDateTime(string text) =>
        DateTime.ParseExact(text, IsoDateTimes, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

    private static string[] BuildIsoDateTimes()
    {
        var formats = new List<string> { IsoDate };
        foreach (var separator in new[] { " ", "'T'" })
        {
            foreach (var time in new[] { "HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF" })
            {
                // K takes Z, +01:00 and +0100; zz takes the hour-only +01. After a space, only zzz,
                // which takes +01:00 and +0100: K there would also match no offset, and so accept a
                // lone trailing space.
                foreach (var offset in new[] { string.Empty, "K", "zz", " zzz" })
                {
                    formats.Add($"{IsoDate}{separator}{time}{offset}");
                }
            }
        }

        return [.. formats];
    }

    // decimal.Parse rounds text past 28 digits, or below 1e-28, without a word; this compares the
    // digits it kept with the digits the text names.
    private static decimal ParseDecimal(string text)
    {
        var number = decimal.Parse(text, DecimalText, CultureInfo.InvariantCulture);
        return Significand(text) == Significand(number.ToString(CultureInfo.InvariantCulture))
            ? number
            : throw new OverflowException($"'{typeof(decimal)}' cannot hold {text.Trim()} exactly.");
    }

    // The digits and power of ten that number text names, with no leading or trailing zeros:
    // "-012.50e1" is ("-125", 0) and "0.0" is ("0", 0).
    private static (string Digits, long Exponent) Significand(string text)
    {
        text = text.Trim();
        long exponent = 0;
        var e = text.IndexOfAny(['e', 'E']);
        if (e >= 0)
        {
            exponent = long.Parse(text[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            text = text[..e];
        }

        var sign = text.StartsWith('-') ? "-" : string.Empty;
        text = text.TrimStart('+', '-');
        var point = text.IndexOf('.');
        if (point >= 0)
        {
            exponent -= text.Length - point - 1;
            text = text.Remove(point, 1);
        }

        text = text.TrimStart('0');
        var digits = text.TrimEnd('0');
        return digits.Length == 0 ? ("0", 0) : (sign + digits, exponent + text.Length - digits.Length);
    }

    private static object ToNumber(object value, Type target, Type requested)
    {
        var source = value.GetType();
        if (!IsNumber(source))
        {
            throw new InvalidCastException($"No conversion from '{source}' to '{requested}'.");
        }

        if (IsInteger(target))
        {
            return ToIntegerType(IntegerValue(value, requested), target);
        }

        if (target == typeof(decimal))
        {
            return value switch
            {
                decimal exact => exact,
                double number => DecimalOf(number, number.ToString("R", CultureInfo.InvariantCulture)),
                float number => DecimalOf(number, number.ToString("R", CultureInfo.InvariantCulture)),
                _ => (decimal)ToInteger(value),
            };
        }

        if (value is decimal fromDecimal)
        {
            // The binary number nearest the decimal's digits, which must print as those digits.
            var text = fromDecimal.ToString(CultureInfo.InvariantCulture);
            // Each arm boxes on its own: a ?: of double and float would widen the float first.
            var nearest = target == typeof(double)
                ? (object)double.Parse(text, CultureInfo.InvariantCulture)
                : float.Parse(text, CultureInfo.InvariantCulture);
            return ToNumber(nearest, typeof(decimal), target) is decimal back && back == fromDecimal
                ? nearest
                : throw Inexact(value, target);
        }

        var asDouble = value switch
        {
            double exact => exact,
            float exact => exact,
            _ => (double)ToInteger(value) is var rounded && (Int128)rounded == ToInteger(value)
                ? rounded
                : throw Inexact(value, target),
        };

        if (target == typeof(double))
        {
            return asDouble;
        }

        var asSingle = (float)asDouble;
        return double.IsNaN(asDouble) || asSingle == asDouble ? asSingle : throw Inexact(value, target);
    }

    // The integer an integral or fractional number holds exactly, or an overflow.
    private static Int128 IntegerValue(object value, Type target) => value switch
    {
        decimal number => decimal.Truncate(number) == number ? (Int128)number : throw Inexact(value, target),
        double or float => System.Convert.ToDouble(value, CultureInfo.InvariantCulture) is var number
            && double.IsFinite(number) && Math.Truncate(number) == number && Math.Abs(number) < 1e38
                ? (Int128)number
                : throw Inexact(value, target),
        _ => ToInteger(value),
    };

    // The decimal of a binary number's round-trip text, when it holds every digit of it: 1e-30
    // and 1e30 do not fit, and NaN and the infinities have no digits.
    private static decimal DecimalOf(object number, string roundTripText)
    {
        try
        {
            return ParseDecimal(roundTripText);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException)
        {
            throw Inexact(number, typeof(decimal));
        }
    }

    private static object ToIntegerType(Int128 number, Type target)
    {
        try
        {
            return target switch
            {
                _ when target == typeof(sbyte) => checked((sbyte)number),
                _ when target == typeof(byte) => checked((byte)number),
                _ when target == typeof(short) => checked((short)number),
                _ when target == typeof(ushort) => checked((ushort)number),
                _ when target == typeof(int) => checked((int)number),
                _ when target == typeof(uint) => checked((uint)number),
                _ when target == typeof(long) => checked((long)number),
                _ => (object)checked((ulong)number),
            };
        }
        catch (OverflowException exception)
        {
            throw new OverflowException($"{number} does not fit in '{target}'.", exception);
        }
    }

    private static Int128 ToInteger(object value) => value switch
    {
        sbyte number => number,
        byte number => number,
        short number => number,
        ushort number => number,
        int number => number,
        uint number => number,
        long number => number,
        ulong number => number,
        _ => throw new InvalidCastException($"'{value.GetType()}' is not an integer type."),
    };

    private static OverflowException Inexact(object value, Type target) =>
        new($"'{target}' cannot hold {System.Convert.ToString(value, CultureInfo.InvariantCulture)} exactly.");

    private static bool IsInteger(Type type) =>
        type == typeof(sbyte) || type == typeof(byte) || type == typeof(short) || type == typeof(ushort)
        || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong);

    private static bool IsNumber(Type type) =>
        IsInteger(type) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);
}
