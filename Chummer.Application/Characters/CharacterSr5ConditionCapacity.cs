using System.Globalization;
using System.Xml.Linq;

namespace Chummer.Application.Characters;

// Reconcile the desktop root declaration with an independently resolved SR5
// capacity. This is never a source resolver, damage counter or write admission.
internal static class CharacterSr5ConditionCapacity
{
    internal static int? ReadDeclaration(XElement root)
    {
        string? value = Scalar(root, "physicalcmoverflow");
        if (value is null) return null;
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int capacity)
            || capacity < 0) throw Invalid();
        return capacity;
    }

    internal static void Validate(XElement root, int body, int overflowModifier)
    {
        if (root.Name != "character" || root.HasAttributes
            || Scalar(root, "gameedition") != "SR5" || !Flag(root, "created")
            || Flag(root, "ai") || Flag(root, "depenabled")
            || Flag(root, "physicalcmiscorecm") || Flag(root, "stuncmismatrixcm")
            || body <= 0) throw Invalid();
        int capacity = checked(body + overflowModifier);
        if (capacity < 0) throw Invalid();
        int? declared = ReadDeclaration(root);
        // Native saves may omit the field; older adapters use zero as a sentinel.
        // Neither creates an overflow allowance. A nonzero root value is supported
        // only as a declaration of the exact current, nonterminal capacity.
        // Legacy calculatedvalues/physicalcmoverflow includes a death-marker box
        // (BOD + modifiers + 1), is not loaded by Character.Load, and is not read here.
        if (declared is > 0 && declared != capacity) throw Invalid();
    }

    private static string? Scalar(XElement root, string name)
    {
        var nodes = root.Elements().Where(n => n.Name.LocalName == name).ToArray();
        if (nodes.Length > 1 || nodes.Any(n => n.Name != name || n.HasAttributes || n.HasElements)) throw Invalid();
        return nodes.SingleOrDefault()?.Value;
    }

    private static bool Flag(XElement root, string name)
    {
        string? value = Scalar(root, name);
        return value is null ? false : bool.TryParse(value, out bool flag) ? flag : throw Invalid();
    }

    private static InvalidDataException Invalid() => new(
        "sheet:saved-overflow-capacity-unavailable:condition/physicalcmoverflow");
}
