using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationLegacySourceProjector
{
    internal const int MaximumCareerGearCatalogRatingChoices = 256;

    // The catalog consumer creates one instance from its freshly source-resolved settings,
    // uses it only in that synchronous evaluation, then drops it. This is price data, never
    // source admission or mutation authority; every call still validates and projects its row.
    internal sealed class CareerGearPricePolicyEvaluation
    {
        internal CharacterCareerGearPurchaseRules.PricePolicy Policy { get; }

        internal CareerGearPricePolicyEvaluation(string settingsXml)
            => Policy = CharacterCareerGearPurchaseRules.PricePolicy.Parse(settingsXml);

        internal bool TryReadPrecision(string legality, out int? decimals)
            => Policy.TryRead(legality, out _, out decimals);

        internal bool TryBuildPurchasedGear(CharacterCareerGearPurchaseSource authority,
            CharacterCareerGearPurchaseRequest request, Guid gearId,
            out string payload, out decimal unitCost, out decimal total, out int availability,
            out string legality, out string error)
            => TryBuildCareerPurchasedGearCore(authority, request, null, Policy, gearId,
                out payload, out unitCost, out total, out availability, out legality, out error);

        // One exact settings string is parsed by this catalog-local value owner.
        // The source tree is still validated and serialized by the canonical
        // kernel on every probe; no row, request, result or authority is cached.
        internal bool TryBuildPurchasedGearFromSource(XElement source,
            CharacterCareerGearPurchaseRequest request, Guid gearId,
            out string payload, out decimal unitCost, out decimal total, out int availability,
            out string legality, out string error)
            => TryBuildCareerGearFromSource(source, request, null, Policy, gearId,
                out payload, out unitCost, out total, out availability, out legality, out error);

        internal bool TryBuildPurchasedGear(CareerGearRowEvaluation row,
            CharacterCareerGearPurchaseRequest request, Guid gearId,
            out string payload, out decimal unitCost, out decimal total, out int availability,
            out string legality, out string error)
            => row.TryBuildPurchasedGear(request, null, Policy, gearId,
                out payload, out unitCost, out total, out availability, out legality, out error);

        internal bool ValidateCatalogRating(CareerGearRowEvaluation row,
            CharacterCareerGearPurchaseRequest request)
            => row.TryEvaluate(request, null, Policy, request.SourceId, materialize: false,
                out _, out _, out _, out _, out _, out _);
    }

    // One exact source row, scoped to one synchronous catalog evaluation. Only the constructor
    // parses source XML; no XElement, array, saved payload or admission authority is retained.
    // Invalid facts are remembered, but reported at the same request-validation stage as before.
    internal sealed class CareerGearRowEvaluation
    {
        private readonly Guid sourceId;
        private readonly bool sourceValid;
        private readonly string sourceError;
        private readonly bool ratingsValid;
        private readonly string ratingsError = "gear_rating_unsupported";
        private readonly int minimum;
        private readonly int maximum;
        private readonly string ratingExpression = "";
        private readonly string minimumExpression = "";
        private readonly string costExpression = "";
        private readonly string availExpression = "";
        private readonly GearDefinition? definition;

        internal CareerGearRowEvaluation(CharacterCareerGearPurchaseSource authority)
            : this(authority.SourceId, ReadSource(authority)) { }

        // The retained focus/ammunition readers already validated and detached
        // this source. Consume fixed facts once; never retain its mutable tree.
        internal CareerGearRowEvaluation(Guid sourceId, XElement source)
            : this(sourceId, (source, string.Empty)) { }

        private static (XElement? Source, string Error) ReadSource(CharacterCareerGearPurchaseSource authority)
            => TryReadCareerGearSource(authority, out var source, out string error)
                ? (source, error) : (null, error);

        private CareerGearRowEvaluation(Guid sourceId, (XElement? Source, string Error) input)
        {
            this.sourceId = sourceId;
            var source = input.Source;
            sourceError = input.Error;
            sourceValid = source is not null;
            if (!sourceValid) return;
            ratingsValid = TryReadCareerGearRatings(source!, out minimum, out maximum,
                out ratingExpression, out minimumExpression, out ratingsError);
            if (!ratingsValid) return;
            costExpression = ReadOptionalScalar(source!, "cost") ?? "";
            availExpression = ReadOptionalScalar(source!, "avail") ?? "";
            if (source!.Element("cost") is null || source.Element("avail") is null) return;
            // Validate all fixed fields with the canonical reader. Its four varying cost/avail
            // fields are neutral seeds only: each request checks their resolved nonnegative values,
            // and the serializer below always replaces their XML with the original expressions.
            try
            {
                if (TryReadCareerGearSavedDefinition(source, 0m, 0, "", out var parsed)) definition = parsed;
            }
            catch (Exception ex) when (ex is XmlException or ArgumentException or InvalidOperationException or OverflowException)
            { /* Report gear_saved_shape_unsupported after the per-request expression checks. */ }
        }

        internal bool TryBuildPurchasedGear(CharacterCareerGearPurchaseRequest request, string? settingsXml,
            CharacterCareerGearPurchaseRules.PricePolicy? policy, Guid gearId,
            out string payload, out decimal unitCost, out decimal total, out int availability,
            out string legality, out string error)
            => TryEvaluate(request, settingsXml, policy, gearId, materialize: true,
                out payload, out unitCost, out total, out availability, out legality, out error);

        internal bool TryEvaluate(CharacterCareerGearPurchaseRequest request, string? settingsXml,
            CharacterCareerGearPurchaseRules.PricePolicy? policy, Guid gearId, bool materialize,
            out string payload, out decimal unitCost, out decimal total, out int availability,
            out string legality, out string error)
        {
            payload = legality = string.Empty; unitCost = total = 0m; availability = 0;
            error = "gear_source_shape_unsupported";
            if (sourceId != request.SourceId) return false;
            error = sourceError;
            if (!sourceValid) return false;
            try
            {
                if (request.ParentGearId is not null) { error = "gear_parent_capacity_unsupported"; return false; }
                if (request.StackTargetId is not null) { error = "gear_stack_purchase_unsupported"; return false; }
                // Eligibility still needs an independently compiled quality/category mapping.
                if (request.BlackMarketDiscount) { error = "gear_black_market_eligibility_unsupported"; return false; }
                error = ratingsError;
                if (!ratingsValid) return false;
                if (request.Rating < minimum || request.Rating > maximum) { error = "gear_rating_out_of_range"; return false; }
                if (!TryEvaluateCareerGearExpressions(costExpression, availExpression, request.Rating,
                    out decimal cost, out availability, out legality, out error)) return false;
                error = "gear_saved_shape_unsupported";
                // The canonical reader requires a nonnegative decimal cost and a nonnegative
                // Int32 availability. Invariant rendering of these values always roundtrips.
                if (definition is null || cost < 0m || availability < 0) return false;
                return TryProjectCareerGearValue(definition, request, settingsXml, policy, gearId,
                    costExpression, availExpression, minimumExpression, ratingExpression, maximum, legality,
                    out payload, out unitCost, out total, out error, materialize);
            }
            catch (Exception ex) when (ex is XmlException or ArgumentException or InvalidOperationException or OverflowException)
            { return false; }
        }
    }

    internal static CharacterCareerGearPurchaseCatalogRow DescribeCareerGearPurchaseSource(
        CharacterCareerGearPurchaseSource authority, string settingsXml, CharacterCareerGearPurchaseBinding binding)
        => DescribeCareerGearCatalogRow(authority, new CareerGearPricePolicyEvaluation(settingsXml), binding);

    internal static CharacterCareerGearPurchaseCatalogRow DescribeCareerGearCatalogRow(
        CharacterCareerGearPurchaseSource authority, CareerGearPricePolicyEvaluation pricing, CharacterCareerGearPurchaseBinding binding)
    {
        var options = new CharacterCareerGearPurchaseCatalogOptions(
            new(CharacterCareerGearPurchaseRules.MinimumMarkupPercent, CharacterCareerGearPurchaseRules.MaximumMarkupPercent,
                CharacterCareerGearPurchaseRules.MarkupIncrement, 0m),
            new(false, "gear_black_market_eligibility_unsupported"), new(false, "gear_parent_capacity_unsupported"),
            new(false, "gear_stack_purchase_unsupported"));
        CharacterCareerGearPurchaseCatalogRow Blocked(string error, CharacterCareerGearPurchaseCatalogRatings? ratings = null)
            => new(authority.SourceId, authority.Name, authority.SourceBook, false, ratings, null, options, [error], null);
        if (TryCareerAutosoftSelector(authority, out _, out _) && authority.Autosoft is null)
            return Blocked("gear_autosoft_choices_unavailable");
        if (!TryReadCareerPurchaseSource(authority, out var source, out var choices, out string error)) return Blocked(error);
        IReadOnlyList<CharacterCareerGearPurchaseAutosoftSelection>? autosofts = null;
        if (authority.Autosoft is not null)
        {
            if (!TryCareerAutosoftChoices(authority, out autosofts)) return Blocked("gear_autosoft_choices_unavailable");
            options = options with { ParentGear = new(true) };
        }
        if (!TryReadCareerGearRatings(source!, out int minimum, out int maximum,
            out string ratingExpression, out string minimumExpression, out error)) return Blocked(error);
        // A huge custom range is unknown to this bounded query, never silently truncated or declared eligible.
        if ((long)maximum - minimum + 1 > MaximumCareerGearCatalogRatingChoices)
            return Blocked("gear_catalog_rating_range_limit", new(minimum, maximum, []));
        // Only composite purchases need a serialized probe for their child or selection checks.
        bool scalar = choices is null && authority.Autosoft is null && authority.Included is null;
        var values = new List<CharacterCareerGearPurchaseCatalogRating>(maximum - minimum + 1);
        CharacterCareerGearPurchaseCatalogQuantity? quantity = null;
        for (long value = minimum; value <= maximum; value++)
        {
            int rating = (int)value;
            if (!TryReadCareerGearDefinition(source!, rating, out var definition,
                out string costExpression, out string availExpression, out _, out string legality, out error))
            { values.Add(new(rating, [error])); continue; }
            if (!pricing.TryReadPrecision(legality, out int? decimals))
            { values.Add(new(rating, ["gear_price_policy_unresolved"])); continue; }
            if (!CharacterGearQuantityRules.TryResolvePrecision(definition.Name, definition.Category, decimals,
                out int places, out decimal increment))
            { values.Add(new(rating, ["gear_quantity_invalid"])); continue; }
            var unit = definition.Name.StartsWith("Nuyen", StringComparison.Ordinal) ? CharacterCareerGearPurchaseQuantityUnit.Nuyen
                : definition.Category == "Currency" ? CharacterCareerGearPurchaseQuantityUnit.Currency
                : choices is not null ? CharacterCareerGearPurchaseQuantityUnit.Round : CharacterCareerGearPurchaseQuantityUnit.Item;
            var candidate = new CharacterCareerGearPurchaseCatalogQuantity(unit, places, increment,
                autosofts is null ? CharacterGearQuantityRules.MaximumQuantity : 1m, increment, 1m, definition.PackageQuantity);
            // Probe the minimum legal amount using the definition already verified for this rating.
            var request = new CharacterCareerGearPurchaseRequest(binding.WorkspaceId, authority.SourceId, authority.SourceId,
                rating, increment, DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Unspecified))
                { Ammunition = choices?.First(), Autosoft = autosofts?.First(), ParentGearId = authority.Autosoft?.Hosts.First().GearId };
            if (scalar)
            {
                try
                {
                    if (!TryProjectCareerGearValue(definition, request, null, pricing.Policy, authority.SourceId,
                        costExpression, availExpression, minimumExpression, ratingExpression, maximum, legality,
                        out _, out _, out _, out error, materialize: false))
                    { values.Add(new(rating, [error])); continue; }
                }
                catch (Exception ex) when (ex is XmlException or ArgumentException or InvalidOperationException or OverflowException)
                {
                    // Match TryBuildCareerGearFromSource: refuse only this rating.
                    values.Add(new(rating, [error]));
                    continue;
                }
            }
            else if (!pricing.TryBuildPurchasedGear(authority, request, authority.SourceId,
                out _, out _, out _, out _, out _, out error))
            { values.Add(new(rating, [error])); continue; }
            quantity = candidate;
            values.Add(new(rating, []));
        }
        bool supported = values.Any(value => value.Blockers.Count == 0);
        return new(authority.SourceId, authority.Name, authority.SourceBook, supported,
            new(minimum, maximum, Array.AsReadOnly(values.ToArray())), quantity, options,
            supported ? [] : Array.AsReadOnly(values.SelectMany(value => value.Blockers).Distinct(StringComparer.Ordinal).ToArray()),
            supported ? new(authority.SourceId, binding) : null)
        {
            AmmunitionChoices = supported ? choices : null, AutosoftChoices = supported ? autosofts : null,
            AutosoftHosts = supported ? authority.Autosoft?.Hosts : null
        };
    }

    /// <summary>Career adapter to the canonical Gear.Create/Save serializer; no Creation state is consulted or mutated.</summary>
    internal static bool TryBuildCareerPurchasedGear(CharacterCareerGearPurchaseSource authority,
        CharacterCareerGearPurchaseRequest request, string settingsXml, Guid gearId,
        out string payload, out decimal unitCost, out decimal total, out int availability,
        out string legality, out string error)
        => TryBuildCareerPurchasedGearCore(authority, request, settingsXml, null, gearId,
            out payload, out unitCost, out total, out availability, out legality, out error);

    // Existing, source-backed stock packages are replacement-price reads, not
    // acquisition authority. Keep the ordinary purchase grammar unchanged.
    internal static bool TryProjectRetainedGearPackage(CharacterCareerGearPurchaseSource authority,
        IReadOnlyList<CharacterCreationGearIncludedSource> includedSources, XElement actual,
        CharacterCareerGearPurchaseRequest request, string settingsXml, Guid gearId,
        out string payload, out decimal unitCost, out decimal total, out int availability,
        out string legality)
    {
        payload = legality = string.Empty; unitCost = total = 0m; availability = 0;
        var source = ReadIncludedSource(authority.SourceXml);
        if (source?.Element("gears") is null || gearId == Guid.Empty
            || request.SourceId != authority.SourceId || request.Quantity < 1
            || request.Quantity > int.MaxValue || request.Quantity != decimal.Truncate(request.Quantity)
            || !TryBuildIncludedTree(source, includedSources, gearId.ToString("D"),
                (int)request.Quantity, out var expected)
            || !CharacterCreationOwnedGearGraph1233.SameStructure1277(expected, actual)) return false;

        // Native CreateChild grants the recursively projected children at zero
        // cost. Prove that persisted tree before decomposing the root for the
        // shared quantity, legality and settings price policy.
        var scalar = new XElement(source);
        scalar.Element("gears")!.Remove();
        if (!TryBuildCareerPurchasedGear(authority with { SourceXml = scalar.ToString(SaveOptions.DisableFormatting) },
            request, settingsXml, gearId, out var scalarPayload, out unitCost, out total,
            out availability, out legality, out _)) return false;
        var projected = XElement.Parse(scalarPayload);
        projected.Element("children")!.ReplaceWith(new XElement(expected.Element("children")!));
        if (!CharacterCreationOwnedGearGraph1233.SameStructure1277(projected, actual)) return false;
        payload = projected.ToString(SaveOptions.DisableFormatting);
        return true;
    }

    private static bool TryBuildCareerPurchasedGearCore(CharacterCareerGearPurchaseSource authority,
        CharacterCareerGearPurchaseRequest request, string? settingsXml,
        CharacterCareerGearPurchaseRules.PricePolicy? policy, Guid gearId,
        out string payload, out decimal unitCost, out decimal total, out int availability,
        out string legality, out string error)
    {
        payload = legality = string.Empty; unitCost = total = 0m; availability = 0;
        error = "gear_source_shape_unsupported";
        if (request.Autosoft is not null || authority.Autosoft is not null)
        {
            if (!TryPrepareCareerAutosoft(authority, request, out var scalar, out error)) return false;
            if (!TryBuildCareerPurchasedGearCore(scalar, request with { Autosoft = null, ParentGearId = null },
                settingsXml, policy, gearId, out payload, out unitCost, out total, out availability, out legality, out error)) return false;
            if (unitCost <= 0m || total <= 0m) { error = "gear_autosoft_paid_copy_required"; return false; }
            var copy = XElement.Parse(payload);
            copy.Element("extra")!.Value = request.Autosoft!.Name;
            copy.Element("parentid")!.Value = request.ParentGearId!.Value.ToString("D");
            payload = copy.ToString(SaveOptions.DisableFormatting);
            return true;
        }
        if (authority.SourceId != request.SourceId
            || !TryReadCareerPurchaseSource(authority, out var source, out var choices, out error)) return false;
        if (choices is null ? request.Ammunition is not null : request.Ammunition is null || !choices.Contains(request.Ammunition))
        { error = "gear_ammunition_category_required_or_stale"; return false; }
        if (!TryBuildCareerGearFromSource(source!, request, settingsXml, policy, gearId,
            out payload, out unitCost, out total, out availability, out legality, out error)) return false;
        if (authority.Included is not null
            && !TryAppendCareerIncludedGear(authority, request, gearId, ref payload, out error)) return false;
        if (request.Ammunition is { } choice)
        {
            var gear = XElement.Parse(payload);
            gear.Element("extra")!.Value = choice.WeaponCategory;
            payload = gear.ToString(SaveOptions.DisableFormatting);
        }
        return true;
    }

    private static bool TryBuildCareerGearFromSource(XElement source,
        CharacterCareerGearPurchaseRequest request, string? settingsXml,
        CharacterCareerGearPurchaseRules.PricePolicy? policy, Guid gearId,
        out string payload, out decimal unitCost, out decimal total, out int availability,
        out string legality, out string error)
    {
        payload = legality = string.Empty; unitCost = total = 0m; availability = 0;
        error = "gear_source_shape_unsupported";
        try
        {
            if (request.ParentGearId is not null) { error = "gear_parent_capacity_unsupported"; return false; }
            if (request.StackTargetId is not null) { error = "gear_stack_purchase_unsupported"; return false; }
            // Black-market eligibility needs an independently compiled quality/category mapping.
            // Do not trust a saved flag or silently turn a requested discount off.
            if (request.BlackMarketDiscount) { error = "gear_black_market_eligibility_unsupported"; return false; }
            if (!TryReadCareerGearRatings(source!, out int minimum, out int maximum,
                out string ratingExpression, out string minimumExpression, out error)) return false;
            if (request.Rating < minimum || request.Rating > maximum) { error = "gear_rating_out_of_range"; return false; }
            if (!TryReadCareerGearDefinition(source!, request.Rating, out var definition,
                out string costExpression, out string availExpression, out availability, out legality, out error)) return false;
            return TryProjectCareerGearValue(definition, request, settingsXml, policy, gearId,
                costExpression, availExpression, minimumExpression, ratingExpression, maximum, legality,
                out payload, out unitCost, out total, out error);
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException or InvalidOperationException or OverflowException)
        { return false; }
    }

    // Both raw-input calls and repeated probes use the same pricing, quantity and XML writer.
    // BuildSavedGear creates a fresh tree; all per-request fields are overwritten before exposure.
    private static bool TryProjectCareerGearValue(GearDefinition definition,
        CharacterCareerGearPurchaseRequest request, string? settingsXml,
        CharacterCareerGearPurchaseRules.PricePolicy? policy, Guid gearId,
        string costExpression, string availExpression, string minimumExpression,
        string ratingExpression, int maximum, string legality,
        out string payload, out decimal unitCost, out decimal total, out string error, bool materialize = true)
    {
        payload = string.Empty; unitCost = total = 0m; error = string.Empty;
        var costState = new CharacterGearCostSnapshot(request.Rating, request.Quantity, costExpression,
            definition.PackageQuantity, false, definition.ChildCostMultiplier, []);
        error = "gear_price_policy_unresolved";
        int? decimals;
        bool priced = policy is null
            ? CharacterCareerGearPurchaseRules.TryPrice(costState, request.Quantity, request.MarkupPercent, legality, settingsXml!,
                out unitCost, out total, out decimals)
            : policy.TryPrice(costState, request.Quantity, request.MarkupPercent, legality,
                out unitCost, out total, out decimals);
        if (!priced) return false;
        error = "gear_quantity_invalid";
        if (!CharacterGearQuantityRules.TryResolvePrecision(definition.Name, definition.Category, decimals, out _, out decimal increment)
            || !CharacterGearQuantityRules.IsValidAmount(request.Quantity, increment)) return false;
        // Catalog admission consumes only success. Every source/shape, rating,
        // expression, overflow, price-policy and quantity check above is shared
        // with purchases. The remaining writer has fixed element names and only
        // XML-reader-validated strings or invariant numeric/Guid values; it adds
        // no rejection predicate. Do not construct and discard a saved gear tree
        // and payload for every rating. Mutation callers retain the same writer.
        if (!materialize) { error = string.Empty; return true; }
        var gear = BuildSavedGear(definition, gearId.ToString("D"), 1);
        gear.Element("rating")!.Value = request.Rating.ToString(CultureInfo.InvariantCulture);
        gear.Element("minrating")!.Value = minimumExpression;
        gear.Element("maxrating")!.Value = maximum == 0 ? "" : ratingExpression;
        gear.Element("qty")!.Value = request.Quantity.ToString(CultureInfo.InvariantCulture);
        gear.Element("cost")!.Value = costExpression;
        gear.Element("avail")!.Value = availExpression;
        payload = gear.ToString(SaveOptions.DisableFormatting);
        error = string.Empty;
        return true;
    }

    private static bool TryReadCareerPurchaseSource(CharacterCareerGearPurchaseSource authority,
        out XElement? source, out IReadOnlyList<CharacterCareerGearPurchaseAmmunitionSelection>? choices, out string error)
    {
        choices = null;
        if (authority.Autosoft is not null)
        {
            source = null; error = "gear_autosoft_choices_unavailable";
            if (!TryCareerAutosoftChoices(authority, out _) || !TryCareerAutosoftSelector(authority, out var scalar, out _)) return false;
            return TryReadCareerGearSourceShape(authority with { SourceXml = scalar!.ToString(SaveOptions.DisableFormatting), Autosoft = null }, out source, out error);
        }
        if (!TryReadCareerGearSourceShape(authority, out source, out error)) return false;
        if (string.IsNullOrWhiteSpace(ReadOptionalScalar(source!, "ammoforweapontype")))
        {
            if (authority.Ammunition is null) return true;
            error = "gear_ammunition_category_source_mismatch"; return false;
        }
        if (TryReadCareerAmmunitionChoices(authority, source!, out choices)) return true;
        error = "gear_ammunition_weapon_category_selection_unsupported"; return false;
    }

    private static bool TryReadCareerGearSource(CharacterCareerGearPurchaseSource authority,
        out XElement? source, out string error)
    {
        if (!TryReadCareerGearSourceShape(authority, out source, out error)) return false;
        if (!string.IsNullOrWhiteSpace(ReadOptionalScalar(source!, "ammoforweapontype")))
        { error = "gear_ammunition_weapon_category_selection_unsupported"; return false; }
        return true;
    }

    // Match ParseBoundedSource's LoadOptions.None on the first read so the
    // detached scalar tree can use the same guards without an XML round trip.
    private static bool TryReadCareerGearSourceShape(CharacterCareerGearPurchaseSource authority,
        out XElement? source, out string error)
    {
        source = null;
        error = "gear_source_shape_unsupported";
        if (authority.SourceXml is not { Length: > 0 and <= CharacterCreationGearRules.MaximumSourceNodeLength }) return false;
        try
        {
            using var reader = XmlReader.Create(new StringReader(authority.SourceXml), new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = CharacterCreationGearRules.MaximumSourceNodeLength,
                    IgnoreWhitespace = true });
            var original = XElement.Load(reader);
            if (original.Name != "gear" || original.HasAttributes || original.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))) return false;
            if (original.Element("gears") is not null)
            {
                if (!TryReadCareerIncludedSources(authority, out _))
                { error = "gear_included_sources_unresolved"; return false; }
                // Only the scalar price reader omits the already validated tree.
                // The quote retains the full source and materializes its free children.
                original.Element("gears")!.Remove();
            }
            else if (authority.Included is not null)
            { error = "gear_included_source_mismatch"; return false; }
            var unsupported = original.Elements().FirstOrDefault(e => e.Name.NamespaceName.Length != 0 || (!s_GearSourceChildren.Contains(e.Name.LocalName) && e.Name != "addoncategory"));
            if (unsupported is not null) { error = "gear_source_field_unsupported:" + unsupported.Name.LocalName; return false; }
            // Like the existing granted-gear adapter, retain addon categories in source evidence;
            // they constrain future attachment UI and are not saved instance fields.
            if (original.Elements("addoncategory").Any(e => e.HasAttributes || e.HasElements || string.IsNullOrWhiteSpace(e.Value))) return false;
            original.Elements("addoncategory").Remove();
            source = ValidateBoundedSource(original, "gear", s_GearSourceChildren);
            if (source is null || !TryReadGuid(source, "id", out var id) || id != authority.SourceId
                || ReadOptionalScalar(source, "name") != authority.Name || ReadOptionalScalar(source, "source") != authority.SourceBook) return false;
            if (authority.Name == "Custom Item") { error = "gear_custom_name_selection_unsupported"; return false; }
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException or InvalidOperationException or OverflowException)
        { return false; }
    }

    private static bool TryReadCareerGearRatings(XElement source, out int minimum, out int maximum,
        out string ratingExpression, out string minimumExpression, out string error)
    {
        minimum = maximum = 0;
        ratingExpression = ReadOptionalScalar(source, "rating") ?? "";
        minimumExpression = ReadOptionalScalar(source, "minrating") ?? "";
        error = "gear_rating_unsupported";
        if (!int.TryParse(ratingExpression, NumberStyles.None, CultureInfo.InvariantCulture, out maximum) || maximum < 0) return false;
        minimum = maximum == 0 ? 0 : 1;
        if (minimumExpression.Length != 0)
        {
            if (!int.TryParse(minimumExpression, NumberStyles.None, CultureInfo.InvariantCulture, out minimum) || minimum < 0) return false;
            if (minimum == 0 && maximum > 0) minimum = 1; // Gear.MinRatingValue.
        }
        if (minimum > maximum) { error = "gear_rating_out_of_range"; return false; }
        error = string.Empty;
        return true;
    }

    private static bool TryReadCareerGearDefinition(XElement source, int rating,
        out GearDefinition definition, out string costExpression, out string availExpression,
        out int availability, out string legality, out string error)
    {
        definition = null!;
        availability = 0;
        legality = availExpression = string.Empty;
        costExpression = ReadOptionalScalar(source, "cost") ?? "";
        availExpression = ReadOptionalScalar(source, "avail") ?? "";
        if (!TryEvaluateCareerGearExpressions(costExpression, availExpression, rating,
            out decimal cost, out availability, out legality, out error)) return false;
        error = "gear_saved_shape_unsupported";
        if (!TryReadCareerGearSavedDefinition(source, cost, availability, legality, out definition)) return false;
        error = string.Empty;
        return true;
    }

    private static bool TryEvaluateCareerGearExpressions(string costExpression, string availExpression, int rating,
        out decimal cost, out int availability, out string legality, out string error)
    {
        cost = 0m; availability = 0; legality = string.Empty;
        error = "gear_cost_expression_unsupported";
        if (string.IsNullOrWhiteSpace(costExpression)
            || !CharacterGearQuantityRules.TryEvaluateCostExpression(costExpression, rating, out cost)) return false;
        error = "gear_availability_expression_unsupported";
        if (string.IsNullOrWhiteSpace(availExpression)) return false;
        string numeric = availExpression;
        if (numeric.EndsWith('R') || numeric.EndsWith('F')) { legality = numeric[^1..]; numeric = numeric[..^1]; }
        if (string.IsNullOrWhiteSpace(numeric) || !CharacterGearQuantityRules.TryEvaluateCostExpression(numeric, rating, out decimal resolved)
            || resolved != decimal.Truncate(resolved) || resolved > int.MaxValue) return false;
        availability = (int)resolved;
        error = string.Empty;
        return true;
    }

    private static bool TryReadCareerGearSavedDefinition(XElement source, decimal cost, int availability,
        string legality, out GearDefinition definition)
    {
        source = new XElement(source);
        // Normalize only the three already evaluated fields for the existing definition reader.
        // Every other field still passes its canonical allowlist, parser and serializer.
        source.Element("rating")!.Value = "0";
        source.Elements("minrating").Remove();
        source.Element("cost")!.Value = cost.ToString(CultureInfo.InvariantCulture);
        source.Element("avail")!.Value = availability.ToString(CultureInfo.InvariantCulture) + legality;
        return TryReadGearDefinition(source, out definition);
    }
}
