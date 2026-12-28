using System.Globalization;

namespace Chummer.Application.Workspaces;

/// <summary>Lossless invariant decimal text shared by workspace imports and native projections.</summary>
public static class WorkspaceDecimal
{
    public static bool TryParseExact(string? text, out decimal value)
    {
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && Normalize(text!) == Normalize(value.ToString(CultureInfo.InvariantCulture)))
            return true;

        value = default;
        return false;
    }

    private static string? Normalize(string text)
    {
        // Decimal.TryParse can succeed after rounding or underflow. Compare
        // coefficient/exponent text so a successful parse is also lossless.
        string mantissa = text.Trim();
        long exponent = 0;
        int exponentIndex = mantissa.IndexOfAny(['e', 'E']);
        if (exponentIndex >= 0)
        {
            if (!int.TryParse(mantissa.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out int parsedExponent))
                return null;
            exponent = parsedExponent;
            mantissa = mantissa[..exponentIndex];
        }

        bool negative = mantissa.StartsWith("-", StringComparison.Ordinal);
        mantissa = mantissa.TrimStart('+', '-');
        int point = mantissa.IndexOf('.');
        if (point >= 0)
            exponent -= mantissa.Length - point - 1;
        string digits = mantissa.Replace(".", string.Empty, StringComparison.Ordinal).TrimStart('0');
        string significant = digits.TrimEnd('0');
        if (significant.Length == 0)
            return "0";
        exponent += digits.Length - significant.Length;
        return (negative ? "-" : string.Empty) + significant + "e" + exponent.ToString(CultureInfo.InvariantCulture);
    }
}
