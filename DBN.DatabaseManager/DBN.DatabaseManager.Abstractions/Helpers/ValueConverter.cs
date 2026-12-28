using System.Globalization;

namespace DBN.DatabaseManager.Abstractions.Helpers
{
    /// <summary>
    /// Converts raw database values to .NET types. Shared by the column helpers, the scalar methods and the object mapper
    /// so that every path converts the same value in the same way.
    /// </summary>
    internal static class ValueConverter
    {
        private static readonly string[] CompactDateFormats = ["yyyyMMdd", "yyyyMMddHHmmss"];

        private static readonly HashSet<string> TrueValues = new(StringComparer.OrdinalIgnoreCase)
        {
            "TRUE", "1", "Y", "YES", "ON", "ENABLED", "ACTIVE", "T", "OK", "PASS", "SUCCESS", "UP", "OPEN", "VALID", "CONFIRM", "AGREE", "ALLOW"
        };

        private static readonly HashSet<string> FalseValues = new(StringComparer.OrdinalIgnoreCase)
        {
            "FALSE", "0", "N", "NO", "OFF", "DISABLED", "INACTIVE", "F", "FAIL", "ERROR", "DOWN", "CLOSED", "INVALID", "REJECT", "DISALLOW"
        };

        /// <summary>Converts to <typeparamref name="T"/>. Null, DBNull and blank strings become <c>default</c>.</summary>
        public static T? To<T>(object? value, string? format = null)
        {
            var result = ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), format);
            return result == null ? default : (T)result;
        }

        /// <summary>Converts to <paramref name="targetType"/>, which must not be a <see cref="Nullable{T}"/>.</summary>
        /// <exception cref="InvalidCastException">The value cannot be represented as the target type.</exception>
        public static object? ChangeType(object? value, Type targetType, string? format = null)
        {
            if (value == null || value is DBNull)
            {
                return null;
            }

            try
            {
                if (value is string text)
                {
                    return FromString(text, targetType, format);
                }

                return value.GetType() == targetType ? value : FromObject(value, targetType);
            }
            catch (Exception exc) when (exc is not InvalidCastException && exc is not FormatException)
            {
                throw new InvalidCastException($"Unable to convert value '{value}' to {targetType.Name}.", exc);
            }
        }

        /// <summary>True for types that are read from a single column rather than mapped property by property.</summary>
        public static bool IsSimpleType(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;

            return type.IsPrimitive || type.IsEnum
                || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid) || type == typeof(byte[])
                || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
                || type == typeof(DateOnly) || type == typeof(TimeOnly);
        }

        private static object? FromString(string raw, Type targetType, string? format)
        {
            var text = raw.Trim();

            if (text.Length == 0)
            {
                return null;
            }

            if (targetType == typeof(string)) return text;

            var culture = CultureInfo.InvariantCulture;

            if (targetType == typeof(int)) return int.TryParse(text, NumberStyles.Any, culture, out var i) ? i : throw Invalid(text, targetType);
            if (targetType == typeof(long)) return long.TryParse(text, NumberStyles.Any, culture, out var l) ? l : throw Invalid(text, targetType);
            if (targetType == typeof(double)) return double.TryParse(text, NumberStyles.Any, culture, out var d) ? d : throw Invalid(text, targetType);
            if (targetType == typeof(float)) return float.TryParse(text, NumberStyles.Any, culture, out var f) ? f : throw Invalid(text, targetType);
            if (targetType == typeof(decimal)) return decimal.TryParse(text, NumberStyles.Any, culture, out var m) ? m : throw Invalid(text, targetType);
            if (targetType == typeof(Guid)) return Guid.TryParse(text, out var guid) ? guid : throw Invalid(text, targetType);
            if (targetType == typeof(DateTime)) return ParseDate(text, format);

            if (targetType == typeof(bool))
            {
                if (TrueValues.Contains(text)) return true;
                if (FalseValues.Contains(text)) return false;
                throw Invalid(text, targetType);
            }

            if (targetType.IsEnum) return Enum.TryParse(targetType, text, true, out var parsed) ? parsed : throw Invalid(text, targetType);
            if (targetType == typeof(DateTimeOffset)) return DateTimeOffset.TryParse(text, culture, DateTimeStyles.None, out var offset) ? offset : throw Invalid(text, targetType);
            if (targetType == typeof(DateOnly)) return DateOnly.FromDateTime(ParseDate(text, format));
            if (targetType == typeof(TimeSpan)) return TimeSpan.TryParse(text, culture, out var span) ? span : throw Invalid(text, targetType);
            if (targetType == typeof(TimeOnly)) return TimeOnly.TryParse(text, culture, DateTimeStyles.None, out var time) ? time : throw Invalid(text, targetType);

            return Convert.ChangeType(raw, targetType, culture);
        }

        private static DateTime ParseDate(string text, string? format)
        {
            var culture = CultureInfo.InvariantCulture;

            if (!string.IsNullOrWhiteSpace(format))
            {
                return DateTime.TryParseExact(text, format, culture, DateTimeStyles.None, out var exact)
                    ? exact
                    : throw new InvalidCastException($"Could not convert '{text}' to DateTime using format '{format}'.");
            }

            if (DateTime.TryParse(text, culture, DateTimeStyles.None, out var date)
                || DateTime.TryParseExact(text, CompactDateFormats, culture, DateTimeStyles.None, out date))
            {
                return date;
            }

            throw Invalid(text, typeof(DateTime));
        }

        private static object FromObject(object value, Type targetType)
        {
            var culture = CultureInfo.InvariantCulture;

            if (targetType == typeof(string)) return value.ToString()!;
            if (targetType == typeof(int)) return Convert.ToInt32(value, culture);
            if (targetType == typeof(long)) return Convert.ToInt64(value, culture);
            if (targetType == typeof(double)) return Convert.ToDouble(value, culture);
            if (targetType == typeof(float)) return Convert.ToSingle(value, culture);
            if (targetType == typeof(decimal)) return ToDecimal(value);

            if (targetType == typeof(bool))
            {
                return value is IConvertible ? Convert.ToDecimal(value, culture) != 0 : throw Invalid(value, targetType);
            }

            // Oracle returns NUMBER as decimal, which Enum.ToObject rejects, so go through the enum's own integer type.
            if (targetType.IsEnum) return Enum.ToObject(targetType, Convert.ChangeType(value, Enum.GetUnderlyingType(targetType), culture));

            // Oracle RAW(16) and MySQL BINARY(16) are common ways of storing a GUID.
            if (targetType == typeof(Guid)) return value is byte[] { Length: 16 } bytes ? new Guid(bytes) : throw Invalid(value, targetType);

            if (targetType == typeof(DateTime)) return value is DateTimeOffset dto ? dto.DateTime : throw Invalid(value, targetType);
            if (targetType == typeof(DateTimeOffset) && value is DateTime dt) return new DateTimeOffset(dt);
            if (targetType == typeof(DateOnly) && value is DateTime date) return DateOnly.FromDateTime(date);
            if (targetType == typeof(TimeOnly) && value is TimeSpan span) return TimeOnly.FromTimeSpan(span);
            if (targetType == typeof(TimeOnly) && value is DateTime time) return TimeOnly.FromDateTime(time);

            return targetType.IsInstanceOfType(value) ? value : Convert.ChangeType(value, targetType, culture);
        }

        // .NET 11 converts a floating-point value to every digit of its binary form: 12.34 becomes 12.339999999999999857...
        // Round to the digits the type can hold, as earlier versions do, so that the result does not depend on the runtime.
        private static decimal ToDecimal(object value)
        {
            var culture = CultureInfo.InvariantCulture;

            return value switch
            {
                double d when double.IsFinite(d) => decimal.Parse(d.ToString("G15", culture), NumberStyles.Float, culture),
                float f when float.IsFinite(f) => decimal.Parse(f.ToString("G7", culture), NumberStyles.Float, culture),
                _ => Convert.ToDecimal(value, culture)
            };
        }

        private static InvalidCastException Invalid(object value, Type targetType)
        {
            return new InvalidCastException($"Could not convert '{value}' to {targetType.Name}.");
        }
    }
}
