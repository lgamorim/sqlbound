using System.Globalization;

namespace SqlBound;

/// <summary>
/// Converts a provider's scalar value to a requested type by fixed rules that are the same on
/// every provider and in every culture. A number converts only to a type that holds it exactly;
/// text is parsed only into the types providers store as text, with the invariant culture; every
/// other combination fails.
/// </summary>
internal static class ScalarConverter
{
    // Decimal text as SQLite stores it: a sign, digits, a point and an exponent, but no thousands
    // separator, so "1,5" fails instead of reading as 15.
    private const NumberStyles DecimalText =
        NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign
        | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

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
                ? decimal.Parse(text, DecimalText, CultureInfo.InvariantCulture)
                : ToNumber(value, target, target);
        }

        return (target, value) switch
        {
            _ when target == typeof(bool) && IsInteger(value.GetType()) => ToBoolean(ToInteger(value)),
            _ when target == typeof(Guid) && value is string text => Guid.Parse(text),
            _ when target == typeof(Guid) && value is byte[] bytes => bytes.Length == 16
                ? new Guid(bytes)
                : throw new FormatException($"A '{typeof(Guid)}' takes 16 bytes, not {bytes.Length}."),
            _ when target == typeof(DateTime) && value is string text => DateTime.Parse(text, CultureInfo.InvariantCulture),
            _ when target == typeof(DateOnly) && value is DateTime dateTime => dateTime.TimeOfDay == TimeSpan.Zero
                ? DateOnly.FromDateTime(dateTime)
                : throw new OverflowException($"'{dateTime:O}' has a time of day, which a '{typeof(DateOnly)}' would lose."),
            _ when target == typeof(DateOnly) && value is string text => DateOnly.Parse(text, CultureInfo.InvariantCulture),
            _ when target == typeof(TimeOnly) && value is TimeSpan timeSpan => timeSpan >= TimeSpan.Zero && timeSpan < TimeSpan.FromDays(1)
                ? TimeOnly.FromTimeSpan(timeSpan)
                : throw new OverflowException($"'{timeSpan}' is not a time of day."),
            _ when target == typeof(TimeOnly) && value is string text => TimeOnly.Parse(text, CultureInfo.InvariantCulture),
            _ when target == typeof(DateTimeOffset) && value is DateTime dateTime => dateTime.Kind == DateTimeKind.Utc
                ? new DateTimeOffset(dateTime)
                : throw new InvalidCastException(
                    $"A '{typeof(DateTime)}' of kind {dateTime.Kind} names no offset, so it has no single '{typeof(DateTimeOffset)}'."),
            _ when target == typeof(DateTimeOffset) && value is string text => ParseDateTimeOffset(text),
            _ when target == typeof(TimeSpan) && value is string text => TimeSpan.Parse(text, CultureInfo.InvariantCulture),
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

    // Text with no offset would otherwise take the machine's local one; it names no single instant.
    private static DateTimeOffset ParseDateTimeOffset(string text) =>
        DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).Kind == DateTimeKind.Unspecified
            ? throw new FormatException($"'{text}' names no offset, so it has no single '{typeof(DateTimeOffset)}'.")
            : DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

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
                double or float => DecimalFromBinary(System.Convert.ToDouble(value, CultureInfo.InvariantCulture)),
                _ => (decimal)ToInteger(value),
            };
        }

        var asDouble = value switch
        {
            double exact => exact,
            float exact => exact,
            decimal number => (double)number is var rounded && (decimal)rounded == number
                ? rounded
                : throw Inexact(value, target),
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

    private static decimal DecimalFromBinary(double number)
    {
        if (!double.IsFinite(number) || Math.Abs(number) > (double)decimal.MaxValue)
        {
            throw Inexact(number, typeof(decimal));
        }

        var rounded = (decimal)number;
        return (double)rounded == number ? rounded : throw Inexact(number, typeof(decimal));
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
