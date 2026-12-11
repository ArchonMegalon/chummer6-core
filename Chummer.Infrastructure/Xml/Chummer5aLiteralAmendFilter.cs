using System.Xml.Linq;

namespace Chummer.Infrastructure.Xml;

/// <summary>The portable subset of Chummer5a filters compares element text or direct child ID literals.</summary>
internal sealed class Chummer5aLiteralAmendFilter
{
    private readonly string? text;
    private readonly string[] ids;

    private Chummer5aLiteralAmendFilter(string? text, string[] ids)
    {
        this.text = text;
        this.ids = ids;
    }

    public bool Matches(XElement candidate) => text is not null
        ? string.Equals(candidate.Value, text, StringComparison.Ordinal)
        : candidate.Elements("id").Any(child => Array.IndexOf(ids, child.Value) >= 0);

    public static bool TryParse(string expression, out Chummer5aLiteralAmendFilter? filter)
    {
        filter = null;
        if (expression.Length is 0 or > 512) return false;
        var input = TrimXmlSpaces(expression.AsSpan());
        if (input.StartsWith(".", StringComparison.Ordinal))
        {
            input = input[1..];
            if (!TryReadLiteral(ref input, out var value) || !input.IsEmpty) return false;
            filter = new(value, []);
            return true;
        }

        var terms = new List<string>();
        while (input.StartsWith("id", StringComparison.Ordinal))
        {
            input = input[2..];
            if (terms.Count == 8 || !TryReadLiteral(ref input, out var id)
                || !Guid.TryParseExact(id, "D", out _) || id.Length != 36) return false;
            terms.Add(id);
            if (input.IsEmpty)
            {
                filter = new(null, terms.ToArray());
                return true;
            }
            if (!input.StartsWith("or", StringComparison.Ordinal) || input.Length < 3 || !IsXmlSpace(input[2])) return false;
            input = TrimXmlSpaces(input[2..]);
        }
        return false;
    }

    private static bool TryReadLiteral(ref ReadOnlySpan<char> input, out string value)
    {
        value = string.Empty;
        input = TrimXmlSpaces(input);
        if (input.IsEmpty || input[0] != '=') return false;
        input = TrimXmlSpaces(input[1..]);
        if (input.IsEmpty || input[0] is not ('\'' or '"')) return false;
        int end = input[1..].IndexOf(input[0]);
        if (end is < 0 or > 128) return false;
        value = input.Slice(1, end).ToString();
        input = TrimXmlSpaces(input[(end + 2)..]);
        return true;
    }

    private static bool IsXmlSpace(char c) => c is ' ' or '\t' or '\r' or '\n';

    private static ReadOnlySpan<char> TrimXmlSpaces(ReadOnlySpan<char> value)
    {
        while (!value.IsEmpty && IsXmlSpace(value[0])) value = value[1..];
        return value;
    }
}
