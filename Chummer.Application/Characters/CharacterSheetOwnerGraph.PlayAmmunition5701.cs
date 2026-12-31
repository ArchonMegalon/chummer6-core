using System.Xml.Linq;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    // Called only by the complete sheet calculation, or its private retained
    // evaluation. Neither the context nor this owner graph is returned to Play.
    internal bool MatchesAmmunitionContext5701(XElement calculation, ICharacterSourceDataContext candidate)
        => ReferenceEquals(context, candidate) && MatchesAmmunitionGraph5701(calculation);

    private bool MatchesAmmunitionGraph5701(XElement calculation)
    {
        if (!CharacterCreationFinalizationDigest.IsCanonical(AuthorityDigest) || !checks.All(check => check())) return false;
        string originalDigest = CharacterCreationOwnedGearGraph1233.GraphDigest(root);
        string calculationDigest = CharacterCreationOwnedGearGraph1233.GraphDigest(calculation);
        if (originalDigest == calculationDigest) return true;
        // The current-environment compiler uses the exact reconciled effects.
        // No other field, owner, clip, source byte or selected value may change.
        var compiled = new XElement(root);
        compiled.Elements("improvements").Remove();
        compiled.Add(new XElement("improvements", Effects.Select(row => new XElement(row))));
        // Only the private copy is changed above; calculation has no intervening
        // writer or source callback. Reuse its exact digest within this comparison,
        // after every source check, without retaining authority for another read.
        return CharacterCreationOwnedGearGraph1233.GraphDigest(compiled) == calculationDigest;
    }

    // Domain classification shares the actual consumers: Other's scalar
    // channels, the sheet's defaulting predicate, and the existing typed skill
    // purchase-cost kernel. A shot has no purchase interval; the physical
    // routine additionally requires a learned skill, and never defaults.
    // This does not price a purchase or discard any reconciled effect.
    internal static bool HasPhysicalNonAttackConsumer5701(string type)
        => OtherScalarChannels5701.ContainsKey(type) || IsDefaultingChannel5701(type)
            || CharacterCreationSkillKarmaModifierRules.IsSupportedType(type)
            || IsPhysicalPriorityChannel10965(type)
            || CharacterCareerReputationProjector.IsReputationEffect(type);

    internal bool ConsumesPhysicalNonAttack5701(XElement calculation, string type)
        => (type == "FriendsInHighPlaces" || HasPhysicalNonAttackConsumer5701(type))
            && MatchesAmmunitionGraph5701(calculation)
            && (!IsPhysicalPriorityChannel10965(type) || ConsumesPhysicalPriority10965(type))
            && (type != "FriendsInHighPlaces" || ConsumesPhysicalContactBudget11225(calculation))
            && (!CharacterCareerReputationProjector.IsReputationEffect(type)
                || ConsumesPhysicalReputation10799(calculation));

    // Resolve compiled the native flag's exact source shape and reconciled every
    // saved effect to its owner before issuing AuthorityDigest. Recheck that same
    // graph and current sources here; a type name alone supplies no authority.
    // Ambidextrous changes hand use, not round custody. It remains attack-gated.
    internal bool AllowsAmmunitionCustodyEffect5701(XElement calculation, string type)
    {
        if (type != "Ambidextrous" || !MatchesAmmunitionGraph5701(calculation)) return false;
        var rows = Effects.Where(row => Text(row, "improvementttype") == type).ToArray();
        return rows.Length > 0 && rows.All(row => Text(row, "condition").Length == 0);
    }

    // Filled only by this graph's actual Matrix device consumer, before custody
    // projection. A saved device, public sheet DTO or source name is not proof.
    private IReadOnlyList<CharacterSheetMatrixDeviceValue> consumedMatrixDevices12589 = [];

    internal bool ConsumesTechnomancerCustody12589(XElement calculation, XElement row)
    {
        string type = Text(row, "improvementttype");
        if (type is not ("Gear" or "Skill" or "SpecialTab" or "SpecialSkills")
            || (Flag(root, "created") && !nativeCareerCustody) || !Flag(root, "resenabled", false)
            || !Flag(root, "technomancer", false) || !MatchesAmmunitionGraph5701(calculation)) return false;
        var talents = owners.Where(owner => owner.Kind == "Quality"
            && owner.SourceId == Guid.Parse("c4b35412-bd91-45b4-b428-29da7edd5ff4")
            && nativePriorityQualityOwners9569.Contains(owner.Id)
            && owner.Enabled && !suppressedOwners.Contains(owner.Id)).ToArray();
        if (talents is not [var talent]) return false;
        // BindGrantedGear3474 executed the source's grant and linked this exact
        // owner to the native priority talent. MatrixDevices3474 must also have
        // executed that active device; dormant or unrelated gear cannot qualify.
        var personas = owners.Where(owner => IsGrantedLivingPersona11131(owner)
            && Text(owner.Saved, "parentid", "") == talent.Id.ToString("D")
            && owner.Enabled && !suppressedOwners.Contains(owner.Id)).ToArray();
        if (personas is not [var persona] || !consumedMatrixDevices12589.Any(device =>
            device.OwnerId == persona.Id && device.SourceId == persona.SourceId
            && device.Active && device.SourceDigest == AuthorityDigest)) return false;

        string target = type switch { "Gear" => persona.Id.ToString("D"), "Skill" => "Computer", _ => "Technomancer" };
        var expectedRow = Improvement(talent, "", true, type, target, type == "Skill" ? 2 : 0,
            0, 0, 0, 0, false, type == "Skill" ? "Matrix Perception" : "",
            type == "SpecialTab" ? 0 : 1, type == "SpecialTab" ? "enabletab" : "", "");
        string key = Key(expectedRow);
        if (Key(row) != key || Effects.Count(effect => Key(effect) == key) != 1) return false;
        // ValidateAwakenedFlags and CompileSkillUnlock3778 executed the native
        // tab/unlock. For the conditional bonus, use the existing scoped modifier
        // projection and conditional skill gate: no Computer dice are granted to
        // this cartridge operation, and its generic skill pool stays unavailable.
        if (type == "Skill" && (!HasConditionalSkill(target, "", "", "")
            || RuleModifiers()?.Count(modifier => modifier == new CharacterSheetRuleModifier(
                talent.Id, CharacterSheetRuleModifierKind.ConditionalSkill, target, 2, "Matrix Perception")) != 1))
            return false;
        return MatchesAmmunitionGraph5701(calculation);
    }

    // This native flag changes the creation contact budget, never a cartridge.
    // Execute that consumer against the same source-reconciled graph: classifying
    // the flag alone must not waive missing or overspent contact authority.
    private bool ConsumesPhysicalContactBudget11225(XElement calculation)
    {
        var evaluated = CharacterCreationContactsAuthorityEvaluator.Evaluate(
            new Chummer.Contracts.Workspaces.WorkspaceDocument(
                calculation.ToString(SaveOptions.DisableFormatting), "sr5"));
        return !evaluated.CharacterCreated && evaluated.AuthorityBlockers.Count == 0
            && evaluated.ContactBudget is { IsExact: true, Overspend: 0, Blockers.Count: 0 }
            && evaluated.HighPlacesBudget is { IsExact: true, Overspend: 0, Blockers.Count: 0 }
            && MatchesAmmunitionGraph5701(calculation);
    }

    // Classification alone is only a diagnostic preflight. Actual custody must
    // join every row to this sheet's executed native grant and owner consumers.
    private static bool IsPhysicalPriorityChannel10965(string type)
        => type is "SkillBase" or "SkillGroupBase" or "SpecialTab" or "SpecialSkills";

    private bool ConsumesPhysicalPriority10965(string type)
    {
        var rows = Effects.Where(row => Text(row, "improvementttype") == type).ToArray();
        if (rows.Length == 0) return false;
        if (type is "SkillBase" or "SkillGroupBase")
            // These exact rows populated the skill/group bases used by the
            // completed sheet calculation. Never apply their ratings again.
            return rows.All(row => IsPrioritySkillGrant3563(row)
                && Dec(row, "val") == (type == "SkillBase"
                    ? PrioritySkillBase3563(Text(row, "improvedname"))
                    : PriorityGroupBase3563(Text(row, "improvedname"))));
        // The ordinary magician's native talent has already executed the tab
        // flag and magical skill-unlock compilers. Neither allocates a cartridge
        // nor changes this physical attack. Other unlocks remain unsupported.
        return Flag(root, "magenabled", false) && Flag(root, "magician", false)
            && rows.All(row => Text(row, "improvedname") == "Magician" && Active(row)
                && Text(row, "condition", "").Length == 0
                && Guid.TryParse(Text(row, "sourcename"), out var owner)
                && nativePriorityQualityOwners9569.Contains(owner));
    }

    // A reputation flag such as Erased does not modify a cartridge or attack.
    // Keep its owner/effect and execute the existing reputation consumer on the
    // same graph instead of rejecting it or adding it to an action ignore list.
    private bool ConsumesPhysicalReputation10799(XElement calculation)
    {
        if (!bool.TryParse(calculation.Element("created")?.Value, out bool created)
            || !context.TryResolveCareerReputationSettings(out var settings, out var rules)
            || settings is null || string.IsNullOrEmpty(rules)
            || !CharacterCareerReputationProjector.TryEvaluateGraph(calculation, settings,
                created ? CharacterCareerReputationProjector.CharacterReputationPhase.Career
                    : CharacterCareerReputationProjector.CharacterReputationPhase.Creation,
                out var evaluated, out _) || evaluated is null) return false;
        var rows = calculation.Element("improvements")?.Elements("improvement").ToArray() ?? [];
        for (int index = 0; index < rows.Length; index++)
        {
            string type = rows[index].Element("improvementttype")?.Value ?? "";
            if (CharacterCareerReputationProjector.IsReputationEffect(type)
                && !evaluated.Improvements.Any(row => row.ImprovementIndex == index && row.ImprovementType == type)) return false;
        }
        return context.TryResolveCareerReputationSettings(out var after, out var afterRules)
            && settings == after && rules == afterRules && MatchesAmmunitionGraph5701(calculation);
    }

    internal IReadOnlyList<CharacterWeaponFireState> ProjectAmmunition5701(XElement calculation,
        List<SessionPlayDiagnostic> diagnostics, out SessionPlayAmmunition? ammunition)
    {
        ammunition = null;
        if (!MatchesAmmunitionGraph5701(calculation) || DefenseUnavailableReason is not null
            || CharacterPhysicalRoutineEffectBoundary3828.UnsupportedCustodyReason5701(calculation, this) is not null) return [];
        var result = SessionPlayWeaponAuthority.ResolveForSheet5701(calculation, context, this, diagnostics, out var projected);
        if (!MatchesAmmunitionGraph5701(calculation)) return [];
        ammunition = projected;
        return result;
    }

    // Cover personal owners exactly once with either a projected fire state or
    // the same source-proved ammo-free blade exclusion used by sheet custody.
    // Mounted states must remain with their separate, already proved consumer.
    internal bool TryGetPersonalWeaponFireCover5701(XElement calculation,
        IReadOnlyList<CharacterWeaponFireState> fire, out HashSet<Guid> ammoFreeWeaponIds)
    {
        ammoFreeWeaponIds = [];
        if (!MatchesAmmunitionGraph5701(calculation)) return false;
        var remainingFire = fire.Select(state => state.Identity.WeaponId).ToHashSet();
        if (remainingFire.Contains(Guid.Empty) || remainingFire.Count != fire.Count) return false;
        var personalIds = new HashSet<Guid>();
        var excluded = new List<XElement>();
        foreach (var weapon in calculation.Elements("weapons").Elements("weapon"))
        {
            if (weapon.Elements("guid").ToArray() is not [var identity]
                || identity.HasAttributes || identity.HasElements
                || !Guid.TryParse(identity.Value, out var id) || id == Guid.Empty
                || !personalIds.Add(id)) return false;
            if (!remainingFire.Remove(id)) excluded.Add(weapon);
        }
        if (remainingFire.Count != 0) return false;
        if (excluded.Count == 0) return MatchesAmmunitionGraph5701(calculation);
        if (context is not ICharacterSheetOwnerSourceContext sources
            || !TryReadCurrentStockAuthority(out var authority, validate: true)) return false;
        string authorityDigest = CharacterCreationFinalizationDigest.Compute(authority);
        var witnesses = new List<(XElement Weapon, CharacterSheetOwnerSource Source)>();
        foreach (var weapon in excluded)
        {
            if (!SessionPlayWeaponAuthority.TryGetAmmoFreeStockBlade3828(calculation, weapon,
                    authority, sources, out var witness) || witness is null) return false;
            witnesses.Add((weapon, witness));
        }
        if (!TryReadCurrentStockAuthority(out var after, validate: true)
            || CharacterCreationFinalizationDigest.Compute(after) != authorityDigest) return false;
        foreach (var witness in witnesses)
            if (!SessionPlayWeaponAuthority.TryGetAmmoFreeStockBlade3828(calculation, witness.Weapon,
                    after, sources, out var latest) || latest != witness.Source) return false;
        if (!MatchesAmmunitionGraph5701(calculation)) return false;
        ammoFreeWeaponIds = excluded.Select(weapon => Id(weapon, "guid")).ToHashSet();
        return true;
    }

    internal bool IsCapacityFreeAmmunition5701(XElement node)
        => node.Name == "gear" && node.Parent?.Name == "gears" && node.Parent.Parent?.Name == "character"
            && owners.Any(owner => owner.Kind == "Gear"
                && CharacterCreationOwnedGearGraph1233.GraphDigest(owner.Saved) == CharacterCreationOwnedGearGraph1233.GraphDigest(node))
            && checks.All(check => check())
            && CharacterCreationOriginalInventory3475.IsCapacityFreeOrdinaryAmmunition5701(node, context)
            && checks.All(check => check());
}
