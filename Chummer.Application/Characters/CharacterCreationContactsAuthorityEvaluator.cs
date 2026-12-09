using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>
/// Deterministic, read-only SR5 authority used on both sides of the mutation
/// boundary. Receipt fields are projections of this evaluator, never caller facts.
/// </summary>
public static class CharacterCreationContactsAuthorityEvaluator
{
    private const int MinimumConnection = 1;
    private const int MinimumLoyalty = 1;
    private const int MaximumLoyalty = 6;

    private static readonly string s_RulesDigest =
        CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new
        {
            CharacterCreationContactsSchemas.RulesV1,
            StepId = CharacterCreationWizardStepIds.ContactsLifestyles,
            ConnectionMinimum = MinimumConnection,
            CreationConnectionMaximum = 6,
            LoyaltyMinimum = MinimumLoyalty,
            LoyaltyMaximum = MaximumLoyalty,
            Cost = "free?0:ceiling(max(connection+loyalty+(family?1:0)+(blackmail?2:0)+discount,2+minimum))",
            Budget = "contacts excluding groups; FIH connection>=8 uses CHA*4 pool",
            Career = "rejected",
            SourceAnchors = CharacterCreationContactSourceAnchors.All
        });

    // This revision describes Evaluate/EvaluateInputs and the contact edit resolver,
    // not the package containing them. Bump it for semantic changes even when the
    // wire schema and declared rules remain unchanged. Assembly branding, version,
    // MVID and location are deliberately not rules authority.
    private const string SemanticsRevision = "chummer.core.sr5-creation-contacts/v1";

    // The identical v1 evaluator shipped on Android with this persisted runtime
    // identity. Preserve that identity ONLY for this exact semantic descriptor:
    // evaluator + resolver + schema + semantic revision + actual RulesDigest.
    // This is a local compatibility encoding, never an accepted caller digest or
    // an alias for the old hosted runtime. Historical hosted reviews must be read
    // again from current owner/source inputs and explicitly confirmed anew.
    private const string ProvenV1SemanticDigest =
        "sha256:16d46c717e9d7909b8c7abadd9bc4fe83a9eab8c18e96aec9564f78f54c67ccf";
    private const string PersistedAndroidV1RuntimeDigest =
        "sha256:2d2604dc09a813e42ce45993af1c79d78faade22ede8e32c7af933f54537997b";

    private static readonly string s_RuntimeDigest = ComputeRuntimeDigest(
        CharacterCreationContactsSchemas.RuntimeV1, SemanticsRevision, s_RulesDigest);

    // Only the evaluator's own constants feed the authoritative runtime above.
    // Keeping this pure also lets regressions exercise future revisions without
    // replacing any source, policy, owner or review-binding comparison.
    private static string ComputeRuntimeDigest(string schema, string revision, string rulesDigest)
    {
        string semanticDigest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new
        {
            Schema = schema,
            Evaluator = typeof(CharacterCreationContactsAuthorityEvaluator).FullName,
            ContactSemantics = typeof(CharacterContactEditSemanticsResolver).FullName,
            SemanticsRevision = revision,
            RulesDigest = rulesDigest
        });
        return string.Equals(semanticDigest, ProvenV1SemanticDigest, StringComparison.Ordinal)
            ? PersistedAndroidV1RuntimeDigest
            : semanticDigest;
    }

    internal static string RulesDigest => s_RulesDigest;
    internal static string RuntimeDigest => s_RuntimeDigest;

    public static CharacterCreationContactsAuthoritySnapshot Evaluate(WorkspaceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var blockers = new List<string>();
        if (!string.Equals(
                RulesetDefaults.NormalizeOptional(document.RulesetId),
                RulesetDefaults.Sr5,
                StringComparison.Ordinal))
        {
            blockers.Add(CharacterCreationContactsBlockers.RulesetSr5Required);
        }

        XDocument parsed;
        XElement root;
        try
        {
            parsed = XDocument.Parse(document.Content, LoadOptions.PreserveWhitespace);
            root = parsed.Root ?? throw new XmlException();
            if (!string.Equals(root.Name.LocalName, "character", StringComparison.Ordinal))
                throw new XmlException();
        }
        catch (XmlException)
        {
            parsed = new XDocument(new XElement("character"));
            root = parsed.Root!;
            blockers.Add(CharacterCreationContactsBlockers.CharacterDocumentInvalid);
        }

        bool created = ParseBool(ReadValue(root, "created"));
        if (created)
            blockers.Add(CharacterCreationContactsBlockers.CareerModeRejected);

        var inputs = (root.Element("contacts")?.Elements("contact") ?? [])
            .Where(contact => ReadValue(contact, "type").Length == 0
                || string.Equals(ReadValue(contact, "type"), "Contact", StringComparison.OrdinalIgnoreCase))
            .Select(contact => CharacterContactEditSemanticsResolver.ReadInput(root, contact)).ToArray();
        bool totalExact = TryParseNonNegativeInt(ReadValue(root, "contactpoints"), out int total);
        bool charismaExact = TryReadCharismaValue(root, out int charisma);
        return EvaluateInputs(created, ComputeSourceDigest(root), total, totalExact, charisma, charismaExact,
            inputs, CharacterContactEditSemanticsResolver.ReadEffects(root), blockers);
    }

    // Both the original-document evaluator and completion use this same math.
    // Only source-admitted application callers may supply projected facts here.
    internal static CharacterCreationContactsAuthoritySnapshot EvaluateInputs(
        bool created, string sourceDigest, int contactTotal, bool contactTotalExact,
        int charisma, bool charismaExact, IReadOnlyList<CharacterContactEditInput> inputs,
        IReadOnlyList<CharacterContactRuleEffect> effects, IReadOnlyList<string> initialBlockers)
    {
        var blockers = new List<string>(initialBlockers);
        bool friendsInHighPlaces = HasApplicableImprovement(
            effects,
            "FriendsInHighPlaces",
            improvedName: null,
            careerMode: false);
        var contacts = new List<CharacterCreationContactAuthorityCost>();
        var identities = new HashSet<Guid>();
        foreach (CharacterContactEditInput contact in inputs)
        {
            if (!Guid.TryParseExact(contact.ContactId, "D", out Guid id)
                || id == Guid.Empty)
            {
                blockers.Add(CharacterCreationContactsBlockers.ContactInvalid);
                continue;
            }
            if (!identities.Add(id))
            {
                blockers.Add(CharacterCreationContactsBlockers.ContactAmbiguous);
                continue;
            }
            if (!CharacterContactEditSemanticsResolver.TryResolve(
                    contact,
                    effects,
                    out CharacterContactEditSemantics semantics)
                || !TryComputeContactCost(effects, semantics, out int cost))
            {
                blockers.Add(CharacterCreationContactsBlockers.AuthorityUnavailable);
                continue;
            }

            bool highPlaces = !semantics.IsGroup
                              && !semantics.Free
                              && semantics.Connection >= 8
                              && friendsInHighPlaces;
            contacts.Add(new CharacterCreationContactAuthorityCost(
                id,
                cost,
                CountsAgainstContactBudget: !semantics.IsGroup && !semantics.Free && !highPlaces,
                CountsAgainstHighPlacesBudget: highPlaces));
        }
        if (contacts.Count != inputs.Count)
            blockers.Add(CharacterCreationContactsBlockers.ContactInvalid);

        if (!contactTotalExact)
            blockers.Add(CharacterCreationContactsBlockers.BudgetAuthorityRequired);
        bool contactUsedExact = TrySumContactCosts(
            contacts,
            contact => contact.CountsAgainstContactBudget,
            out int contactUsed);
        if (!contactUsedExact)
            blockers.Add(CharacterCreationContactsBlockers.AuthorityUnavailable);

        int highPlacesTotal = 0;
        bool highPlacesExact = true;
        if (friendsInHighPlaces && !charismaExact)
        {
            highPlacesExact = false;
            blockers.Add(CharacterCreationContactsBlockers.FriendsInHighPlacesAuthorityRequired);
        }
        else if (friendsInHighPlaces)
        {
            try
            {
                highPlacesTotal = checked(charisma * 4);
            }
            catch (OverflowException)
            {
                highPlacesExact = false;
                blockers.Add(CharacterCreationContactsBlockers.FriendsInHighPlacesAuthorityRequired);
            }
        }
        bool highPlacesUsedExact = TrySumContactCosts(
            contacts,
            contact => contact.CountsAgainstHighPlacesBudget,
            out int highPlacesUsed);
        if (!highPlacesUsedExact)
            blockers.Add(CharacterCreationContactsBlockers.AuthorityUnavailable);

        return new CharacterCreationContactsAuthoritySnapshot(
            created,
            sourceDigest,
            s_RulesDigest,
            s_RuntimeDigest,
            contacts.OrderBy(contact => contact.ContactId).ToArray(),
            BuildBudget(
                CharacterCreationContactBudgetIds.Contacts,
                contactTotal,
                contactUsed,
                contactTotalExact && contactUsedExact,
                CharacterCreationContactsBlockers.BudgetExceeded),
            BuildBudget(
                CharacterCreationContactBudgetIds.FriendsInHighPlaces,
                highPlacesTotal,
                highPlacesUsed,
                highPlacesExact && highPlacesUsedExact,
                CharacterCreationContactsBlockers.HighPlacesBudgetExceeded),
            blockers.Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray());
    }

    private static bool TryComputeContactCost(
        IReadOnlyList<CharacterContactRuleEffect> effects,
        CharacterContactEditSemantics semantics,
        out int cost)
    {
        cost = 0;
        if (semantics.Free)
            return true;
        if (!TrySumApplicableImprovement(effects, "ContactKarmaDiscount", out decimal discount)
            || !TrySumApplicableImprovement(effects, "ContactKarmaMinimum", out decimal minimum))
        {
            return false;
        }
        return CharacterCreationContactCostRules.TryCalculate(semantics.Connection, semantics.Loyalty,
            semantics.Free, semantics.Family, semantics.Blackmail, discount, minimum, out cost);
    }

    private static bool TrySumApplicableImprovement(IReadOnlyList<CharacterContactRuleEffect> effects,
        string type, out decimal total)
    {
        total = 0;
        foreach (CharacterContactRuleEffect improvement in effects)
        {
            if (!string.Equals(improvement.ImprovementType, type, StringComparison.Ordinal)
                || !CharacterContactEditSemanticsResolver.IsApplicable(improvement, careerMode: false))
            {
                continue;
            }
            if (!decimal.TryParse(
                    improvement.Value,
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out decimal value))
            {
                return false;
            }
            try
            {
                total = checked(total + value);
            }
            catch (OverflowException)
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasApplicableImprovement(
        IReadOnlyList<CharacterContactRuleEffect> effects,
        string type,
        string? improvedName,
        bool careerMode) =>
        effects.Any(improvement =>
            string.Equals(improvement.ImprovementType, type, StringComparison.Ordinal)
            && (improvedName is null
                || string.Equals(improvement.ImprovedName, improvedName, StringComparison.OrdinalIgnoreCase))
            && CharacterContactEditSemanticsResolver.IsApplicable(improvement, careerMode));

    private static bool TryReadCharismaValue(XElement root, out int value)
    {
        value = 0;
        XElement[] candidates = (root.Element("attributes")?.Elements("attribute") ?? [])
            .Where(attribute => string.Equals(ReadValue(attribute, "name"), "CHA", StringComparison.Ordinal))
            .Take(2)
            .ToArray();
        if (candidates.Length != 1)
            return false;
        XElement charisma = candidates[0];
        if (TryParseNonNegativeInt(ReadValue(charisma, "totalvalue"), out value)
            || TryParseNonNegativeInt(ReadValue(charisma, "value"), out value))
        {
            return true;
        }
        if (!TryParseNonNegativeInt(ReadValue(charisma, "base"), out int basis)
            || !TryParseNonNegativeInt(ReadValue(charisma, "karma"), out int karma)
            || !TryParseNonNegativeInt(ReadValue(charisma, "metatypemin"), out int minimum))
        {
            return false;
        }
        try
        {
            value = checked(basis + karma + minimum);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static bool TrySumContactCosts(
        IEnumerable<CharacterCreationContactAuthorityCost> contacts,
        Func<CharacterCreationContactAuthorityCost, bool> applies,
        out int total)
    {
        total = 0;
        try
        {
            foreach (CharacterCreationContactAuthorityCost contact in contacts)
            {
                if (applies(contact))
                    total = checked(total + contact.ContactPointCost);
            }
            return true;
        }
        catch (OverflowException)
        {
            total = 0;
            return false;
        }
    }

    private static CharacterCreationContactBudget BuildBudget(
        string id,
        int total,
        int used,
        bool exact,
        string exceededBlocker)
    {
        int normalizedTotal = Math.Max(0, total);
        int normalizedUsed = Math.Max(0, used);
        int remaining = Math.Max(0, normalizedTotal - normalizedUsed);
        int overspend = Math.Max(0, normalizedUsed - normalizedTotal);
        return new CharacterCreationContactBudget(
            id,
            normalizedTotal,
            normalizedUsed,
            remaining,
            overspend,
            exact,
            !exact
                ? [CharacterCreationContactsBlockers.BudgetAuthorityRequired]
                : overspend > 0 ? [exceededBlocker] : [],
            CharacterCreationContactSourceAnchors.All);
    }

    private static string ComputeSourceDigest(XElement root)
    {
        string[] improvements = (root.Element("improvements")?.Elements("improvement") ?? [])
            .Where(improvement => ReadValue(improvement, "improvementttype") is
                "FriendsInHighPlaces" or "ContactForceGroup" or "ContactMakeFree"
                or "ContactForcedLoyalty" or "ContactKarmaDiscount" or "ContactKarmaMinimum")
            .Select(improvement => improvement.ToString(SaveOptions.DisableFormatting))
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        string legacy = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new
        {
            Schema = "chummer.character_creation_contacts.source.v1",
            Settings = ReadValue(root, "settings"),
            BuildMethod = ReadValue(root, "buildmethod"),
            ContactPoints = ReadValue(root, "contactpoints"),
            Charisma = (root.Element("attributes")?.Elements("attribute") ?? [])
                .FirstOrDefault(attribute => string.Equals(ReadValue(attribute, "name"), "CHA", StringComparison.Ordinal))
                ?.ToString(SaveOptions.DisableFormatting) ?? string.Empty,
            Improvements = improvements,
            SourceAnchors = CharacterCreationContactSourceAnchors.All
        });
        string inputs = ReadValue(root, CharacterCreationContactsDraftRules.InputMarker);
        return inputs.Length == 0 ? legacy : CharacterCreationFinalizationDigest.Compute(new { Legacy = legacy, Inputs = inputs });
    }

    private static bool TryParseNonNegativeInt(string value, out int parsed)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
           && parsed >= 0;

    private static bool ParseBool(string value)
        => bool.TryParse(value, out bool parsed) && parsed
           || string.Equals(value, "1", StringComparison.Ordinal);

    private static string ReadValue(XElement parent, string name)
        => parent.Element(name)?.Value.Trim() ?? string.Empty;
}

public sealed record CharacterCreationContactAuthorityCost(
    Guid ContactId,
    int ContactPointCost,
    bool CountsAgainstContactBudget,
    bool CountsAgainstHighPlacesBudget);

public sealed record CharacterCreationContactsAuthoritySnapshot(
    bool CharacterCreated,
    string SourceDigest,
    string RulesDigest,
    string RuntimeDigest,
    IReadOnlyList<CharacterCreationContactAuthorityCost> Contacts,
    CharacterCreationContactBudget ContactBudget,
    CharacterCreationContactBudget HighPlacesBudget,
    IReadOnlyList<string> AuthorityBlockers);
