using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Chummer.Contracts.Characters;

/// <summary>Bounded, fixed-source purchase math shared by live and historical admission.</summary>
public static partial class CharacterCreationLoadoutRules
{
    public const int MaximumSourceNodeLength = 65_536;
    public const int MaximumBasketLines = 128;
    public const int MaximumQuantityPerLine = 20;
    private const string SourceNodeSchema = "chummer.sr5.creation-loadout.source-node.v1";
    private const string SourceCategorySchema = "chummer.sr5.creation-loadout.source-category.v1";
    private const int MaximumSelectedOptions = MaximumBasketLines * 2;
    private static readonly string[] s_RequiredTextFields = ["name", "category", "source", "page"];

    private static readonly HashSet<string> s_CommonFields = new(StringComparer.Ordinal)
    {
        "id", "name", "translate", "category", "avail", "cost", "source", "page", "altpage",
        "weight", "altnotes", "notes", "notesColor", "stolen", "rating", "ratinglabel"
    };
    private static readonly HashSet<string> s_WeaponFields = new(StringComparer.Ordinal)
    {
        "type", "conceal", "accuracy", "reach", "damage", "ap", "mode", "rc", "ammo",
        "accessorymounts", "spec", "spec2", "ammocategory", "range", "alternaterange",
        "weapontype", "sizecategory", "useskill", "useskillspec", "allowaccessory", "requireammo"
    };
    private static readonly HashSet<string> s_PlainBladeFields = new(StringComparer.Ordinal)
    {
        "type", "conceal", "accuracy", "reach", "damage", "ap", "mode", "rc", "ammo", "spec", "weapontype"
    };
    private static readonly HashSet<string> s_ArmorFields = new(StringComparer.Ordinal)
    { "armor", "armoroverride", "armorcapacity", "encumbrance" };

    public static string Compute<T>(T value) => CharacterCreationFinalizationDigest.Compute(value);
    public static string ComputeSourceNodeDigest(string xml)
        => CharacterCreationFinalizationDigest.ComputeSourceXmlEnvelope(SourceNodeSchema, xml);
    public static string ComputeSourceCategoryDigest(string xml)
        => CharacterCreationFinalizationDigest.ComputeSourceXmlEnvelope(SourceCategorySchema, xml);
    public static string ComputeOptionDigest(CharacterCreationLoadoutCatalogOption value)
        => Compute(value with { OptionDigest = string.Empty });
    public static string ComputeLineDigest(CharacterCreationLoadoutLine value)
        => Compute(value with { LineDigest = string.Empty });
    public static string ComputeAuthorityDigest(CharacterCreationLoadoutAuthority value)
        => Compute(value with { AuthorityDigest = string.Empty });
    public static string ComputeSelectedAuthorityDigest(CharacterCreationSelectedLoadoutAuthority value)
        => Compute(value with { WitnessDigest = string.Empty });

    public static bool IsValidAuthority(CharacterCreationLoadoutAuthority? authority)
        => authority is not null && authority.IsAuthoritative
           && authority.Schema == CharacterCreationLoadoutSchemas.AuthorityV1
           && ValidBinding(authority.RulesetId, authority.SettingsProfileId,
               authority.MaximumAvailability, authority.MaximumBasketLines, authority.MaximumQuantityPerLine,
               authority.SourceAnchorIds, authority.SourceDigest, authority.ProfileDigest,
               authority.RulesDigest, authority.RuntimeDigest, authority.AuthorityDigest)
           && authority.Blockers is { Count: 0 }
           && authority.Options is { Count: > 0 and <= 65_536 }
           && ValidOptions(authority.Options, authority.MaximumAvailability)
           && Equal(authority.AuthorityDigest, ComputeAuthorityDigest(authority));

    public static bool IsValidOption(CharacterCreationLoadoutCatalogOption? option)
        => IsValidOption(option, null);

    private static bool IsValidOption(CharacterCreationLoadoutCatalogOption? option, XmlReaderSettings? readerSettings,
        CharacterCreationFinalizationDigest.LoadoutDigestWriter? digests = null)
    {
        if (option is null || option.Kind is not (CharacterCreationLoadoutKinds.Weapon or CharacterCreationLoadoutKinds.Armor)
            || option.SourceId == Guid.Empty || option.OptionId != $"{option.Kind}:{option.SourceId:D}"
            || string.IsNullOrWhiteSpace(option.Name) || string.IsNullOrWhiteSpace(option.Category)
            || option.UnitCost < 0m || option.Availability < 0
            || option.Legality is not (CharacterCreationGearLegality.Legal or CharacterCreationGearLegality.Restricted
                or CharacterCreationGearLegality.Forbidden)
            || option.Blockers is null || option.Blockers.Any(string.IsNullOrWhiteSpace)
            || option.IsSelectable != (option.Blockers.Count == 0)
            || option.SourceAnchorIds is not { Count: > 0 } || option.SourceAnchorIds.Any(string.IsNullOrWhiteSpace)
            || !Digest(option.SourceNodeDigest) || !Digest(option.SourceCategoryDigest) || !Digest(option.OptionDigest)
            || !Equal(option.SourceNodeDigest,
                digests?.Envelope(SourceNodeSchema, option.SourceNodeXml) ?? ComputeSourceNodeDigest(option.SourceNodeXml))
            || !Equal(option.SourceCategoryDigest,
                digests?.Envelope(SourceCategorySchema, option.SourceCategoryXml) ?? ComputeSourceCategoryDigest(option.SourceCategoryXml))
            || !TryReadNode(option.SourceNodeXml, option.Kind, out XElement? source, readerSettings)
            || !Guid.TryParse(Scalar(source!, "id"), out Guid sourceId) || sourceId != option.SourceId
            || Scalar(source!, "name") != option.Name || Scalar(source!, "category") != option.Category
            || Scalar(source!, "source") != option.SourceBook || Scalar(source!, "page") != option.Page)
            return false;
        if (option.PricingIsExact && (!TryReadFixedCost(Scalar(source!, "cost"), out decimal cost) || cost != option.UnitCost))
            return false;
        if (option.AvailabilityIsExact && (!TryReadAvailability(Scalar(source!, "avail"), out int availability,
                out string legality) || availability != option.Availability || legality != option.Legality))
            return false;
        return (!option.IsSelectable || option.PricingIsExact && option.AvailabilityIsExact
                && IsParsedSourceProjectable(option.Kind, source!, option.SourceCategoryXml, readerSettings))
               && Equal(option.OptionDigest, digests?.Option(option) ?? ComputeOptionDigest(option));
    }

    public static bool IsValidLine(CharacterCreationLoadoutLine? line)
    {
        if (line is null || line.Quantity is < 1 or > MaximumQuantityPerLine
            || line.Kind == CharacterCreationLoadoutKinds.Armor && line.Quantity != 1
            || !Digest(line.LineDigest)) return false;
        try
        {
            if (line.TotalCost != checked(line.UnitCost * line.Quantity)) return false;
            var option = new CharacterCreationLoadoutCatalogOption(line.OptionId, line.Kind, line.SourceId,
                line.Name, line.Category, line.UnitCost, line.Availability, line.Legality, line.SourceBook,
                line.Page, true, true, true, [], line.SourceAnchorIds, line.SourceNodeXml, line.SourceNodeDigest,
                line.SourceCategoryXml, line.SourceCategoryDigest, string.Empty);
            option = option with { OptionDigest = ComputeOptionDigest(option) };
            return IsValidOption(option) && Equal(line.LineDigest, ComputeLineDigest(line));
        }
        catch (OverflowException) { return false; }
    }

    public static bool TryProjectBasket(CharacterCreationLoadoutSelections? selections,
        CharacterCreationLoadoutAuthority? authority, out CharacterCreationLoadoutLine[] lines,
        out decimal cost, out string[] blockers)
        => Project(selections, authority?.Options, authority?.MaximumBasketLines ?? 0,
            authority?.MaximumQuantityPerLine ?? 0, IsValidAuthority(authority), out lines, out cost, out blockers);

    // Application can retain this pure calculation only after its private source
    // issuer admits one evaluation. The factory owns and validates every byte of
    // the nested DTO; neither a digest nor a caller-owned list issues this object.
    internal sealed class ValidatedLoadoutEvaluation6218
    {
        private ValidatedLoadoutEvaluation6218(CharacterCreationLoadoutAuthority authority)
            => Authority = authority;

        internal CharacterCreationLoadoutAuthority Authority { get; }

        internal static ValidatedLoadoutEvaluation6218? Create(CharacterCreationLoadoutAuthority value)
        {
            if (value is null || value.Options is null || value.SourceAnchorIds is null
                || value.Blockers is null || value.Options.Any(option => option is null
                    || option.Blockers is null || option.SourceAnchorIds is null)) return null;
            var owned = value with
            {
                Options = Array.AsReadOnly(value.Options.Select(option => option with
                {
                    Blockers = Array.AsReadOnly(option.Blockers.ToArray()),
                    SourceAnchorIds = Array.AsReadOnly(option.SourceAnchorIds.ToArray())
                }).ToArray()),
                SourceAnchorIds = Array.AsReadOnly(value.SourceAnchorIds.ToArray()),
                Blockers = Array.AsReadOnly(value.Blockers.ToArray())
            };
            return IsValidAuthority(owned) ? new(owned) : null;
        }

        // All selection, quantity, availability, overflow and line-digest checks
        // still execute. Only validation of the owned immutable catalog is reused.
        internal bool TryProjectBasket(CharacterCreationLoadoutSelections? selections,
            out CharacterCreationLoadoutLine[] lines, out decimal cost, out string[] blockers)
            => Project(selections, Authority.Options, Authority.MaximumBasketLines,
                Authority.MaximumQuantityPerLine, true, out lines, out cost, out blockers);
    }

    public static bool TryCaptureSelectedAuthority(CharacterCreationLoadoutAuthority authority,
        CharacterCreationLoadoutSelections originalSelections, CharacterCreationLoadoutSelections proposedSelections,
        out CharacterCreationSelectedLoadoutAuthority? selected)
    {
        selected = null;
        if (authority is null || originalSelections is null || proposedSelections is null) return false;
        try
        {
            // Retain the very arrays being validated, not caller-owned mutable lists.
            authority = JsonSerializer.Deserialize<CharacterCreationLoadoutAuthority>(JsonSerializer.SerializeToUtf8Bytes(authority))!;
            var original = CopySelections(originalSelections);
            var proposed = CopySelections(proposedSelections);
            if (!TryProjectBasket(original, authority, out _, out _, out _)
                || !TryProjectBasket(proposed, authority, out _, out _, out _)) return false;
            HashSet<string> required = Ids(original).Concat(Ids(proposed)).ToHashSet(StringComparer.Ordinal);
            var candidate = new CharacterCreationSelectedLoadoutAuthority(
                CharacterCreationSelectedLoadoutAuthority.SchemaV1, authority.AuthorityDigest,
                authority.RulesetId, authority.SettingsProfileId, authority.MaximumAvailability,
                authority.MaximumBasketLines, authority.MaximumQuantityPerLine, original, proposed,
                authority.Options.Where(option => required.Contains(option.OptionId)).OrderBy(option => option.OptionId,
                    StringComparer.Ordinal).ToArray(), authority.SourceAnchorIds.ToArray(), authority.SourceDigest,
                authority.ProfileDigest, authority.RulesDigest, authority.RuntimeDigest, string.Empty);
            candidate = candidate with { WitnessDigest = ComputeSelectedAuthorityDigest(candidate) };
            if (!IsValidSelectedAuthority(candidate)) return false;
            selected = candidate;
            return true;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or NullReferenceException)
        { return false; }
    }

    public static bool IsValidSelectedAuthority(CharacterCreationSelectedLoadoutAuthority? selected)
    {
        if (selected is null || selected.Schema != CharacterCreationSelectedLoadoutAuthority.SchemaV1
            || !ValidBinding(selected.RulesetId, selected.SettingsProfileId, selected.MaximumAvailability,
                selected.MaximumBasketLines, selected.MaximumQuantityPerLine, selected.SourceAnchorIds,
                selected.SourceDigest, selected.ProfileDigest, selected.RulesDigest, selected.RuntimeDigest,
                selected.AuthorityDigest)
            || selected.Options is not { Count: <= MaximumSelectedOptions }
            || !ValidOptions(selected.Options, selected.MaximumAvailability)
            || !Digest(selected.WitnessDigest)
            || !ValidSelections(selected.OriginalSelections, selected.MaximumBasketLines, selected.MaximumQuantityPerLine)
            || !ValidSelections(selected.ProposedSelections, selected.MaximumBasketLines, selected.MaximumQuantityPerLine)) return false;
        HashSet<string> required = Ids(selected.OriginalSelections).Concat(Ids(selected.ProposedSelections)).ToHashSet(StringComparer.Ordinal);
        if (!required.SetEquals(selected.Options.Select(option => option.OptionId))) return false;
        return Project(selected.OriginalSelections, selected.Options, selected.MaximumBasketLines,
                   selected.MaximumQuantityPerLine, true, out _, out _, out _)
               && Project(selected.ProposedSelections, selected.Options, selected.MaximumBasketLines,
                   selected.MaximumQuantityPerLine, true, out _, out _, out _)
               && Equal(selected.WitnessDigest, ComputeSelectedAuthorityDigest(selected));
    }

    public static bool TryProjectSelectedBasket(CharacterCreationLoadoutSelections? selections,
        CharacterCreationSelectedLoadoutAuthority? selected, out CharacterCreationLoadoutLine[] lines,
        out decimal cost, out string[] blockers)
        => Project(selections, selected?.Options, selected?.MaximumBasketLines ?? 0,
            selected?.MaximumQuantityPerLine ?? 0, IsValidSelectedAuthority(selected)
                && (Equal(Compute(selections), Compute(selected!.OriginalSelections))
                    || Equal(Compute(selections), Compute(selected.ProposedSelections))), out lines, out cost, out blockers);

    private static bool Project(CharacterCreationLoadoutSelections? selections,
        IReadOnlyList<CharacterCreationLoadoutCatalogOption>? options, int maximumLines, int maximumQuantity,
        bool authorityValid, out CharacterCreationLoadoutLine[] lines, out decimal cost, out string[] blockers)
    {
        lines = []; cost = 0m;
        if (!authorityValid)
        { blockers = [CharacterCreationLoadoutBlockers.AuthorityUnavailable]; return false; }
        if (!ValidSelections(selections, maximumLines, maximumQuantity))
        { blockers = [CharacterCreationLoadoutBlockers.InvalidBasket]; return false; }
        var result = new List<CharacterCreationLoadoutLine>();
        var findings = new List<string>();
        var catalog = options!.ToDictionary(option => option.OptionId, StringComparer.Ordinal);
        foreach (var selection in selections!.Weapons.Select(item => (item.OptionId, item.Quantity, Kind: CharacterCreationLoadoutKinds.Weapon))
                     .Concat(selections.Armor.Select(item => (item.OptionId, item.Quantity, Kind: CharacterCreationLoadoutKinds.Armor))))
        {
            if (!catalog.TryGetValue(selection.OptionId, out var option) || option.Kind != selection.Kind)
            { findings.Add(CharacterCreationLoadoutBlockers.InvalidOption); continue; }
            if (!option.IsSelectable)
            { findings.AddRange(option.Blockers); continue; }
            try
            {
                decimal total = checked(option.UnitCost * selection.Quantity);
                var line = new CharacterCreationLoadoutLine(option.OptionId, option.Kind, option.SourceId,
                    option.Name, option.Category, selection.Quantity, option.UnitCost, total, option.Availability,
                    option.Legality, option.SourceBook, option.Page, option.SourceAnchorIds.ToArray(),
                    option.SourceNodeXml, option.SourceNodeDigest, option.SourceCategoryXml, option.SourceCategoryDigest, string.Empty);
                result.Add(line with { LineDigest = ComputeLineDigest(line) });
                cost = checked(cost + total);
            }
            catch (OverflowException) { findings.Add(CharacterCreationLoadoutBlockers.InvalidBasket); }
        }
        blockers = findings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (blockers.Length != 0) { cost = 0m; return false; }
        lines = result.OrderBy(line => line.OptionId, StringComparer.Ordinal).ToArray();
        return true;
    }

    private static bool ValidSelections(CharacterCreationLoadoutSelections? selections, int maxLines, int maxQuantity)
        => selections?.Weapons is { } weapons && selections.Armor is { Count: <= 1 } armor
           && weapons.Count <= maxLines && armor.Count <= maxLines - weapons.Count
           && weapons.All(item => item is not null && !string.IsNullOrWhiteSpace(item.OptionId)
               && item.Quantity > 0 && item.Quantity <= maxQuantity)
           && armor.All(item => item is not null && !string.IsNullOrWhiteSpace(item.OptionId) && item.Quantity == 1)
           && Ids(selections).Distinct(StringComparer.Ordinal).Count() == weapons.Count + armor.Count;

    private static IEnumerable<string> Ids(CharacterCreationLoadoutSelections selections)
        => selections.Weapons.Select(item => item.OptionId).Concat(selections.Armor.Select(item => item.OptionId));
    private static CharacterCreationLoadoutSelections CopySelections(CharacterCreationLoadoutSelections source)
        => new(source.Weapons.ToArray(), source.Armor.ToArray());
    private static bool ValidOptions(IReadOnlyList<CharacterCreationLoadoutCatalogOption> options, int maxAvailability)
    {
        using var digests = new CharacterCreationFinalizationDigest.LoadoutDigestWriter();
        XmlReaderSettings? readerSettings = null;
        int index = 0;
        foreach (var option in options)
        {
            // Share only XML name interning scratch within this validation. Every
            // row still gets a fresh bounded reader and all source/digest checks.
            // Reset in bounded batches so arbitrary source names cannot accumulate
            // across a large catalog. Nothing survives this synchronous call.
            if (index++ % 64 == 0)
                readerSettings = new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                    MaxCharactersInDocument = MaximumSourceNodeLength, NameTable = new NameTable() };
            if (!IsValidOption(option, readerSettings, digests) || option.IsSelectable && option.Availability > maxAvailability)
                return false;
        }
        return options.Select(option => option.OptionId).Distinct(StringComparer.Ordinal).Count() == options.Count;
    }
    private static bool ValidBinding(string ruleset, string profile, int availability, int maxLines, int maxQuantity,
        IReadOnlyList<string>? anchors, params string[] digests)
        => ruleset == "sr5" && !string.IsNullOrWhiteSpace(profile) && availability >= 0
           && maxLines is > 0 and <= MaximumBasketLines && maxQuantity is > 0 and <= MaximumQuantityPerLine
           && anchors is { Count: > 0 } && anchors.All(anchor => !string.IsNullOrWhiteSpace(anchor))
           && digests.All(Digest);
    private static bool Digest(string? value) => CharacterCreationFinalizationDigest.IsCanonical(value);
    private static bool Equal(string? left, string? right) => CharacterCreationFinalizationDigest.EqualsFixedTime(left, right);

    /// <summary>Only plain, unloaded firearms, ordinary Blades and one plain armor are supported in v1.
    /// Blades retain the stock STR-plus-literal damage expression; other expressions,
    /// unknown source children, intrinsic children and improvements are rejected.</summary>
    public static bool IsSourceProjectable(string kind, string xml, string categoryXml)
        => TryReadNode(xml, kind, out XElement? source) && IsParsedSourceProjectable(kind, source, categoryXml);

    // Only these two callers supply a fresh, locally owned TryReadNode result for this kind.
    // Reuse its tree within IsValidOption; keep every grammar check and never retain or mutate it.
    private static bool IsParsedSourceProjectable(string kind, XElement source, string categoryXml,
        XmlReaderSettings? readerSettings = null)
    {
        if (source.HasAttributes
            || !TryReadNode(categoryXml, "category", out XElement? category, readerSettings)
            || category!.HasElements || category.Value != Scalar(source, "category")
            || category.Attributes().Any(attribute => attribute.Name.NamespaceName.Length != 0
                || attribute.Name.LocalName is not ("type" or "blackmarket" or "gunneryspec" or "translate"))
            || !Guid.TryParse(Scalar(source, "id"), out Guid id) || id == Guid.Empty
            || s_RequiredTextFields.Any(field => string.IsNullOrWhiteSpace(Scalar(source, field)))
            || !TryReadFixedCost(Scalar(source, "cost"), out _)
            || !TryReadAvailability(Scalar(source, "avail"), out _, out _)
            || !HasValidSourceFields(source, kind)
            || Scalar(source, "rating") is not ("" or "0")
            || source.Element("notesColor") is { } notesColor
                && !Regex.IsMatch(notesColor.Value, "^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant)
            || !OptionalBoolean(source, "stolen")) return false;
        if (kind == CharacterCreationLoadoutKinds.Armor)
            return NonnegativeInteger(Scalar(source, "armor")) && NonnegativeInteger(Scalar(source, "armorcapacity"))
                   && (Scalar(source, "armoroverride") == "" || NonnegativeInteger(Scalar(source, "armoroverride")))
                   && OptionalBoolean(source, "encumbrance");
        // Route conflicting melee/gun declarations through the same narrow predicate.
        // An explicit gun override must not turn a blade into a supported firearm.
        if (kind == CharacterCreationLoadoutKinds.Weapon
            && (Scalar(source, "type") == "Melee" || Scalar(source, "category") == "Blades"
                || (string?)category.Attribute("type") == "melee"))
            return IsPlainBladeSource(source, category);
        if (kind != CharacterCreationLoadoutKinds.Weapon || Scalar(source, "type") != "Ranged"
            || (Scalar(source, "weapontype") is { Length: > 0 } weaponType ? weaponType : (string?)category.Attribute("type")) != "gun"
            || !NonnegativeInteger(Scalar(source, "accuracy")) || !NonnegativeInteger(Scalar(source, "rc"))
            || Scalar(source, "reach") != "0" || !Integer(Scalar(source, "conceal"))
            || !Regex.IsMatch(Scalar(source, "damage"), "^[0-9]+[PS]$", RegexOptions.CultureInvariant)
            || !NonnegativeInteger(Scalar(source, "damage")[..^1])
            || !(Scalar(source, "ap") == "-" || Integer(Scalar(source, "ap")))
            || !Regex.IsMatch(Scalar(source, "ammo"), "^[1-9][0-9]*\\((c|cy|b|m|d)\\)$", RegexOptions.CultureInvariant)
            || !NonnegativeInteger(Scalar(source, "ammo").Split('(')[0])
            || !Scalar(source, "mode").Split('/').All(mode => mode is "SS" or "SA" or "BF" or "FA")
            || !OptionalBoolean(source, "allowaccessory") || !OptionalBoolean(source, "requireammo")
            || source.Element("requireammo") is { } requireAmmo && !bool.Parse(requireAmmo.Value)) return false;
        XElement? range = source.Element("range");
        if (range is not null && (range.Attributes().Any(attribute => attribute.Name != "multiply")
                || range.Attribute("multiply") is { } multiply
                && (!decimal.TryParse(multiply.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal factor)
                    || factor <= 0m))) return false;
        XElement? mounts = source.Element("accessorymounts");
        return mounts is null || !mounts.HasAttributes
            && !mounts.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value))
            && mounts.Elements().All(mount => mount.Name == "mount" && !mount.HasAttributes && !mount.HasElements
                && !string.IsNullOrWhiteSpace(mount.Value) && !mount.Value.Contains('/'));
    }

    // One pass over this row only. Nested mounts and range attributes still
    // have their own grammar checks after the common field checks.
    private static bool HasValidSourceFields(XElement source, string kind)
    {
        var specific = kind == CharacterCreationLoadoutKinds.Weapon ? s_WeaponFields : s_ArmorFields;
        var seen = new HashSet<XName>();
        foreach (var node in source.Nodes())
        {
            if (node is XText text && !string.IsNullOrWhiteSpace(text.Value)) return false;
            if (node is not XElement element) continue;
            var name = element.Name;
            if (name.NamespaceName.Length != 0 || !seen.Add(name)
                || !s_CommonFields.Contains(name.LocalName) && !specific.Contains(name.LocalName))
                return false;
            if (name.LocalName != "accessorymounts"
                && (element.HasElements || element.HasAttributes && name.LocalName != "range"))
                return false;
        }
        return true;
    }

    private static bool IsPlainBladeSource(XElement source, XElement category)
    {
        // Knife and the same ordinary stock mechanics only. Spec is source metadata,
        // never a granted skill/specialization. The sheet owner graph still requires
        // its resolved trained Blades skill and consumes the actual active effects.
        if (Scalar(source, "type") != "Melee" || Scalar(source, "category") != "Blades"
            || (string?)category.Attribute("type") != "melee" || category.Attribute("gunneryspec") is not null
            || source.Element("weapontype") is { } weaponType && weaponType.Value != "melee"
            || source.Elements().Any(element => !s_CommonFields.Contains(element.Name.LocalName)
                && !s_PlainBladeFields.Contains(element.Name.LocalName))
            || !PlainBladeUnsignedInteger(Scalar(source, "accuracy"))
            || !PlainBladeUnsignedInteger(Scalar(source, "reach"))
            || !PlainBladeInteger(Scalar(source, "conceal"))
            || !PlainBladeInteger(Scalar(source, "ap"))
            || Scalar(source, "mode") != "0" || Scalar(source, "rc") != "0" || Scalar(source, "ammo") != "0"
            || !PlainBladeFixedCost(Scalar(source, "cost"), out decimal cost) || cost <= 0m
            || !Regex.IsMatch(Scalar(source, "avail"), @"\A[0-9]+[RF]?\z", RegexOptions.CultureInvariant)
            || source.Element("weight") is { } weight && !PlainBladeFixedCost(weight.Value, out _)) return false;

        // Preserve the expression verbatim. Admission does not calculate strength,
        // damage, reach bonuses, accuracy limits or a melee test pool.
        Match damage = Regex.Match(Scalar(source, "damage"), @"\A\(\{STR\}\+([1-9][0-9]*)\)P\z",
            RegexOptions.CultureInvariant);
        return damage.Success && PlainBladeUnsignedInteger(damage.Groups[1].Value);
    }

    private static bool PlainBladeUnsignedInteger(string value)
        => Regex.IsMatch(value, @"\A[0-9]+\z", RegexOptions.CultureInvariant) && NonnegativeInteger(value);
    private static bool PlainBladeInteger(string value)
        => Regex.IsMatch(value, @"\A[+-]?[0-9]+\z", RegexOptions.CultureInvariant) && Integer(value);
    private static bool PlainBladeFixedCost(string value, out decimal cost)
    {
        cost = 0m;
        if (!Regex.IsMatch(value, @"\A[0-9]+(?:\.[0-9]+)?\z", RegexOptions.CultureInvariant)
            || !TryReadFixedCost(value, out cost)) return false;
        // Decimal parsing can round excessive fractional precision. A fixed price
        // is exact only when the parsed decimal retains every significant digit.
        static string Normalize(string text)
            => (text.Contains('.') ? text.TrimEnd('0').TrimEnd('.') : text).TrimStart('0');
        return Normalize(value) == Normalize(cost.ToString(CultureInfo.InvariantCulture));
    }

    public static bool TryReadFixedCost(string text, out decimal cost)
        => decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out cost) && cost >= 0m;
    public static bool TryReadAvailability(string text, out int availability, out string legality)
    {
        availability = 0; legality = CharacterCreationGearLegality.Legal;
        if (string.IsNullOrEmpty(text)) return false;
        char suffix = text[^1];
        if (suffix is 'R' or 'F')
        {
            legality = suffix == 'R' ? CharacterCreationGearLegality.Restricted : CharacterCreationGearLegality.Forbidden;
            text = text[..^1];
        }
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out availability) && availability >= 0;
    }

    private static bool TryReadNode(string? xml, string kind, [NotNullWhen(true)] out XElement? source,
        XmlReaderSettings? readerSettings = null)
    {
        source = null;
        if (xml is not { Length: > 0 and <= MaximumSourceNodeLength }) return false;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), readerSettings ?? new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumSourceNodeLength });
            var document = XDocument.Load(reader);
            source = document.Root;
            return source is not null && source.Name == kind
                && !source.DescendantsAndSelf().Any(node => node.Name.NamespaceName.Length != 0);
        }
        catch (XmlException) { return false; }
    }

    private static string Scalar(XElement source, XName name)
    {
        // Blocked catalog rows also use this reader before a projectability
        // check. Reject a second matching sibling without building an array.
        var value = source.Element(name);
        if (value is null || value.HasElements) return string.Empty;
        for (var node = value.NextNode; node is not null; node = node.NextNode)
            if (node is XElement sibling && sibling.Name == name) return string.Empty;
        return value.Value;
    }

    private static bool Integer(string value) => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
    private static bool NonnegativeInteger(string value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= 0;
    private static bool OptionalBoolean(XElement source, string field)
        => source.Element(field) is null || bool.TryParse(Scalar(source, field), out _);
}
