using System.Globalization;
using System.Xml.Linq;
using System.Xml.XPath;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // Calculation evidence, never acquisition authority. Both declarations come
    // from the exact reconciled owner/source, with live whole-graph fences.
    internal sealed record StandaloneGearCapacity6604(Guid InstanceId, Guid SourceId,
        int Rating, decimal Quantity, decimal Remaining, decimal PluginCapacity,
        decimal ArmorCapacity, decimal ArmorPluginCapacity);

    // The same canonical included tree used by Creation, reached through the
    // reconciled current owner graph. No saved zero or parent marker is proof.
    internal IReadOnlySet<XElement> CurrentZeroCapacityIncludedGear(XElement calculation)
    {
        var result = new HashSet<XElement>();
        if (!MatchesAmmunitionGraph5701(calculation)) return result;
        var sourceRows = owners.Where(owner => owner.Kind == "Gear")
            .DistinctBy(owner => owner.SourceId).Select(owner => owner.Source).ToArray();
        foreach (var node in calculation.Elements("gears").Elements("gear"))
        {
            var matches = owners.Where(owner => owner.Kind == "Gear"
                && (string?)node.Element("guid") == owner.Id.ToString("D")
                && ReferenceEquals(owner.Saved.Parent?.Parent, root)).ToArray();
            if (matches is not [var owner] || owner.Source.Element("gears") is null
                || !CharacterCreationOwnedGearGraph1233.SameStructure1277(owner.Saved, node)) continue;
            if (!CharacterCreationLegacySourceProjector.IsZeroCapacityIncludedStock(
                    owner.Source.ToString(SaveOptions.DisableFormatting), sourceRows, node)
                && (sources is null || !context.TryResolveCareerSettingsProfile(out string settings, out var state)
                    || !IsZeroCapacityRccWithPaidAutosofts(sources, owner.Source, sourceRows, node, settings,
                        checkedRccSelections11177)
                    || !context.TryResolveCareerSettingsProfile(out var finalSettings, out var finalState)
                    || settings != finalSettings || state != finalState)) continue;
            result.UnionWith(node.DescendantsAndSelf("gear"));
        }
        return MatchesAmmunitionGraph5701(calculation) ? result : new HashSet<XElement>();
    }

    // A calculation-only stock projection: remove only source-qualified paid
    // copies whose exact native selections the whole owner compiler consumed.
    // The original stock subtree must still pass its unchanged exact-tree rule.
    private static bool IsZeroCapacityRccWithPaidAutosofts(ICharacterSheetOwnerSourceContext sources,
        XElement source, IEnumerable<XElement> sourceRows, XElement actual, string settings,
        IReadOnlySet<Guid> checkedSelections)
    {
        try
        {
            if ((string?)source.Element("category") != "Rigger Command Consoles"
                || !Guid.TryParseExact((string?)actual.Element("guid"), "D", out var host) || host == Guid.Empty
                || actual.Elements("children").ToArray() is not [var children]
                || children.HasAttributes || children.Elements().Any(e => e.Name != "gear")) return false;
            var copies = children.Elements("gear").Where(c => Guid.TryParseExact((string?)c.Element("guid"),
                "D", out var id) && checkedSelections.Contains(id)).ToArray();
            if (copies.Length is 0 or > 64) return false;
            var ids = new HashSet<Guid>();
            foreach (var copy in copies)
            {
                if (!ids.Add(Guid.Parse(copy.Element("guid")!.Value))
                    || !CharacterCurrentRuleEnvironmentConsumers.IsCurrentPaidDeviceAutosoftForCapacity(
                        sources, copy, host, settings)) return false;
                int rating = int.Parse(copy.Element("rating")!.Value, CultureInfo.InvariantCulture);
                // The paid-copy proof compares both saved declarations against
                // the current source; saved zeroes alone never qualify.
                if (!TryStandaloneCapacityDeclaration6604((string?)copy.Element("capacity") ?? "", rating,
                        out decimal remaining, out decimal plugin)
                    || !TryStandaloneCapacityDeclaration6604((string?)copy.Element("armorcapacity") ?? "", rating,
                        out decimal armor, out decimal armorPlugin, armorDeclaration: true)
                    || remaining != 0m || plugin != 0m || armor != 0m || armorPlugin != 0m) return false;
            }
            var stock = new XElement(actual);
            stock.Element("children")!.Elements("gear").Where(c => Guid.TryParseExact(
                (string?)c.Element("guid"), "D", out var id) && ids.Contains(id)).Remove();
            return CharacterCreationLegacySourceProjector.IsZeroCapacityIncludedStock(
                source.ToString(SaveOptions.DisableFormatting), sourceRows, stock);
        }
        catch (Exception error) when (error is InvalidDataException or FormatException or OverflowException
            or DivideByZeroException or ArgumentException or InvalidOperationException)
        { return false; }
    }

    internal bool TryEvaluateStandaloneGearCapacity6604(XElement calculation, XElement node,
        out StandaloneGearCapacity6604? capacity)
    {
        capacity = null;
        if (node.Name != "gear" || node.Parent?.Name != "gears"
            || !ReferenceEquals(node.Parent.Parent, calculation)
            || !MatchesAmmunitionGraph5701(calculation)) return false;
        try
        {
            var matches = owners.Where(owner => owner.Kind == "Gear"
                && owner.Id == Id(node, "guid")).ToArray();
            if (matches is not [var owner]
                || !ReferenceEquals(owner.Saved.Parent?.Parent, root)
                || CharacterCreationOwnedGearGraph1233.GraphDigest(owner.Saved)
                    != CharacterCreationOwnedGearGraph1233.GraphDigest(node)
                || Id(node, "sourceid") != owner.SourceId
                || Node(owner.Source, "requireparent") is not null
                || Text(node, "parentid", "") is not ("" or "00000000-0000-0000-0000-000000000000")
                    && !IsGrantedLivingPersona11131(owner)) return false;

            // No child allocations, generated children, attachments or installed
            // owners are inferred from an empty saved collection alone.
            foreach (string field in new[] { "children", "gears", "gear", "addgears", "weapons",
                "addweapon", "mods", "armormods", "accessories", "cyberwares", "biowares" })
                if (!Empty3474(node, field) || !Empty3474(owner.Source, field)) return false;
            decimal quantity = Dec(node, "qty");
            if (quantity <= 0m || quantity > CharacterGearQuantityRules.MaximumQuantity) return false;
            string declared = Text(owner.Source, "capacity", "");
            string armorDeclared = Text(owner.Source, "armorcapacity", "");
            if (Text(node, "capacity") != declared || Text(node, "armorcapacity") != armorDeclared
                || !TryStandaloneCapacityDeclaration6604(declared, owner.Rating, out decimal remaining, out decimal plugin)
                || !TryStandaloneCapacityDeclaration6604(armorDeclared, owner.Rating, out decimal armor, out decimal armorPlugin, armorDeclaration: true)
                || !MatchesAmmunitionGraph5701(calculation)) return false;

            // Gear.CapacityRemaining is per item, not multiplied by the stack
            // quantity. Bracketed costs apply to an installed parent only; this
            // proven standalone owner has none. Preserve those costs as evidence.
            capacity = new(owner.Id, owner.SourceId, owner.Rating, quantity,
                remaining, plugin, armor, armorPlugin);
            return true;
        }
        catch (Exception error) when (error is InvalidDataException or FormatException
            or OverflowException or DivideByZeroException or ArgumentException or InvalidOperationException)
        { return false; }
    }

    private static bool TryStandaloneCapacityDeclaration6604(string declaration, int rating,
        out decimal remaining, out decimal plugin, bool armorDeclaration = false)
    {
        remaining = plugin = 0m;
        if (declaration.Length == 0) return true; // Gear's explicit absent-capacity branch.
        // Legacy classifies brackets on the raw declaration. Whitespace outside
        // brackets must not turn an unsupported spelling into a plugin cost.
        string expression = declaration;
        bool consumes = expression.StartsWith('[') && expression.EndsWith(']');
        if (consumes) expression = expression[1..^1];
        // Single scalar reservoirs/costs use the existing bounded Core Rating
        // expression evaluator. Dual capacities, wildcards and FixedValues can
        // change the reservoir/cost shape and need their own supported branch.
        if (expression.Length == 0 || expression.Contains('[') || expression.Contains(']')
            || expression.Contains("FixedValues", StringComparison.Ordinal)) return false;
        decimal value = Expression(expression, rating);
        // The bounded evaluator accepts unary '+', while legacy strips only
        // leading '+' before using XPath syntax. Preserve the native numeric
        // branch (including its whitespace), and only compile expression syntax.
        if (expression.Contains('+') || !decimal.TryParse(expression.Trim(), NumberStyles.Number,
            CultureInfo.InvariantCulture, out _))
        {
            string ratingValue = rating.ToString(CultureInfo.InvariantCulture);
            try
            {
                XPathExpression.Compile(expression.Replace("{Rating}", ratingValue, StringComparison.Ordinal)
                    .Replace("Rating", ratingValue, StringComparison.Ordinal)
                    .Replace("/", " div ", StringComparison.Ordinal).TrimStart('+'));
            }
            catch (XPathException) { return false; }
        }
        if (value < 0m) return false;
        // Match Gear.GetCalculatedCapacity's decimal formatting before the
        // remaining/plugin value is read back. Armor's plain numeric branch
        // retains its decimal precision; bracketed and evaluated armor values
        // use the same two-decimal formatting as ordinary gear capacity.
        if (!armorDeclaration || consumes || !decimal.TryParse(expression, NumberStyles.Number,
            CultureInfo.InvariantCulture, out _))
            value = decimal.Parse(value.ToString("#,0.##", CultureInfo.InvariantCulture),
                NumberStyles.Number, CultureInfo.InvariantCulture);
        if (consumes) plugin = value;
        else remaining = value;
        return true;
    }
}
