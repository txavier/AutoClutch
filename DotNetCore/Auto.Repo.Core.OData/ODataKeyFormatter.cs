using System.Globalization;

namespace AutoClutch.Repo.Core.OData;

/// <summary>Formats a single key value as an OData v4 key segment literal.</summary>
/// <remarks>
/// Strings are quoted with single quotes and embedded quotes doubled; GUIDs, booleans, numbers, and
/// date/time values are unquoted per OData v4 URL conventions. Composite keys are not supported.
/// </remarks>
public static class ODataKeyFormatter
{
    /// <summary>Formats <paramref name="key"/> for use inside a key segment such as <c>Products(1)</c>.</summary>
    public static string Format(object key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return key switch
        {
            string text => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'",
            char character => $"'{character}'",
            Guid guid => guid.ToString("D", CultureInfo.InvariantCulture),
            bool boolean => boolean ? "true" : "false",
            DateTime dateTime => dateTime.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
            Enum enumValue => Convert.ToInt64(enumValue, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => $"'{key.ToString()!.Replace("'", "''", StringComparison.Ordinal)}'",
        };
    }
}
