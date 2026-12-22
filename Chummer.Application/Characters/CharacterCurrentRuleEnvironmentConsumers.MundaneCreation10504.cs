using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class CharacterCurrentRuleEnvironmentConsumers
{
    private static (XElement Graph, string AuthorityDigest)? CurrentPendingMagicAttributes10504(
        CharacterCurrentRuleEnvironmentContext current, XElement root, ICharacterSourceDataContext source)
    {
        var auxiliary = current.Current.Document.AuxiliaryState;
        bool mundane = CharacterCreationFinalizationProjector.IsMundaneTalent(auxiliary.CharacterCreationPrerequisiteDraft);
        if (current.Stage != CharacterCurrentRuleStage.Creation || !UsesPriorityCurrent3027(current)
            || !current.IsUnchanged || auxiliary.CharacterCreationAttributesDraft is not { } draft
            || !mundane && (auxiliary.CharacterCreationMagicResonanceDraft is not null
                || auxiliary.CharacterCreationMagicResonanceReceipts is not null
                || auxiliary.CharacterCreationCompletionDrafts is not null)
            || auxiliary.CharacterCreationPrerequisiteDraft?.HeritageSelection is not { } heritage
            || heritage.MetavariantSourceId is not null
            || !mundane && (heritage.BaseBonuses is not null
                || heritage.RacialQualitySources is { Count: > 0 })) return null;

        // Only an unapplied ordinary draft, with no selected Magic history for
        // an awakened talent. Never replace a saved owner graph or use cached
        // totals/improvements as current source authority.
        if (root.Elements().GroupBy(node => node.Name).Any(group => group.Count() != 1)
            || new[] { "attributes", "qualities", "improvements", "cyberwares", "biowares", "tradition",
                "powers", "spells", "complexforms", "spirits", "sustainedobjects", "arts", "metamagics", "critterpowers" }
            .Any(name => root.Elements(name).Any(node => node.HasAttributes || node.HasElements || DirectSkillText1949(node)))
            || new[] { "metatype", "metatypeguid", "metavariant", "metavariantguid" }
                .Any(name => root.Elements(name).Any(node => node.HasAttributes || node.HasElements || node.Value.Length != 0))
            || new[] { "magenabled", "resenabled", "depenabled", "adept", "magician", "technomancer", "ai", "ignorerules" }
                .Any(name => !ReadSkillSwitch1950(root, name, false, out bool enabled) || enabled)
            || IntTalents1949(root, "initiategrade", 0) != 0 || IntTalents1949(root, "submersiongrade", 0) != 0) return null;

        var service = new CharacterCreationAttributesService(new WorkspaceContinuationReadView(current.Current),
            new CreationExactSource1949(current.CharacterXml, source));
        var loaded = service.LoadCurrentObservation3053(new(current.Current.Id));
        var state = loaded.Value;
        if (state is null || state.PendingDraft?.DraftDigest != draft.DraftDigest
            || state.PrerequisiteDraft?.DraftDigest != auxiliary.CharacterCreationPrerequisiteDraft.DraftDigest
            || loaded.Blockers.Any(code => code != CharacterCreationAttributesBlockers.PersistenceAuthorityRequired)
            || !current.IsUnchanged) return null;
        if (!PendingMagicQualitiesHaveNoEffects(current, source)) return null;

        var graph = new XElement(root);
        graph.Elements("attributes").Remove();
        int order = 0;
        // LoadCurrentObservation re-evaluates these exact saved allocations and
        // compares every projected row. State.Attributes is the unallocated UI
        // baseline; the validated pending rows contain the player's purchases.
        graph.Add(CharacterCreationFinalizationProjector.BuildAttributes(state.PendingDraft!.Attributes, [], ref order));
        if (mundane && (heritage.BaseBonuses is not null || heritage.RacialQualitySources is { Count: > 0 }))
        {
            // The observation authenticates the original prerequisite and compares
            // every selected heritage source/value to current authority, including
            // base bonuses, racial sources and movement. Reuse finalization's
            // complete heritage graph on this read-only copy; a name is no authority.
            if (!TryApplyPendingMundaneHeritage10504(graph, state.PrerequisiteDraft!)) return null;
        }
        else
        {
            graph.SetElementValue("metatypeguid", heritage.MetatypeSourceId);
            graph.SetElementValue("metatype", heritage.MetatypeName);
        }
        // These flags belong to the same freshly source-validated attribute
        // rows. A pending Mage has MAG before choosing a tradition or spells;
        // evaluating that read must not require a fabricated Magic draft.
        graph.SetElementValue("magenabled", state.PendingDraft.Attributes.Any(row => row.AttributeId == "MAG" && row.IsEnabled) ? "True" : "False");
        graph.SetElementValue("resenabled", state.PendingDraft.Attributes.Any(row => row.AttributeId == "RES" && row.IsEnabled) ? "True" : "False");
        return current.IsUnchanged ? (graph, state.SnapshotDigest) : null;
    }

    private static bool TryApplyPendingMundaneHeritage10504(
        XElement graph, CharacterCreationPrerequisiteDraft prerequisite)
    {
        if (prerequisite.HeritageSelection is not { } heritage
            || heritage.Kind != CharacterCreationPriorityChildKinds.Metatype
            || heritage.MetavariantSourceId is not null || heritage.Movement.IsSpecial
            || new[] { "metatypeid", "metavariantid" }.Any(name => graph.Elements()
                .Where(node => node.Name.LocalName == name)
                .Any(node => node.Name != name || node.HasAttributes || node.HasElements || node.Value.Length != 0)))
            return false;
        try
        {
            var deltas = new List<CharacterCreationFinalizationDelta>();
            int order = 0;
            CharacterCreationHeritageGraph832.ApplyIdentity(graph, heritage);
            if (!CharacterCreationMetatypeBaseBonusMaterializer.TryApply(heritage, graph, deltas, ref order))
                return false;
            CharacterCreationHeritageGraph832.ApplyMovement(graph, heritage);
            if (graph.Element("qualities") is null) graph.Add(new XElement("qualities"));
            return CharacterCreationPriorityRacialQualities.TryApply(graph, heritage, prerequisite.DraftDigest,
                deltas, ref order);
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException
            or ArgumentException or OverflowException or FormatException or System.Xml.XmlException)
        {
            return false;
        }
    }

    private static bool PendingMagicQualitiesHaveNoEffects(
        CharacterCurrentRuleEnvironmentContext current, ICharacterSourceDataContext source)
    {
        var saved = current.Current.Document.AuxiliaryState.CharacterCreationQualitiesDraft;
        if (saved is not { SelectedOptionIds.Count: > 0 }) return true;
        // A selected quality is not automatically an attribute effect. Validate
        // its original receipt/source binding, then join the selected source to
        // today's retained row and ask the existing compiler for its effects.
        // Any actual improvement still needs the complete selected graph path.
        var replay = current.Capture.CreateReplayResolver();
        using var scope = (replay as ICharacterSourceDataResolverOperationScopeFactory)?.CreateOperationScope();
        var resolver = scope ?? replay;
        var view = new WorkspaceContinuationReadView(current.Current);
        var reader = new CharacterCreationQualitiesService(view, resolver,
            new CharacterCreationPrerequisiteService(view, current.Queries, resolver),
            new CharacterCreationAttributesService(view, resolver), current.Queries);
        var loaded = reader.LoadCompletionInputs(new(current.Current.Id));
        if (loaded.Blockers.Count != 0 || loaded.Value?.SavedQualitiesState?.PendingDraft is not { } verified
            || verified.DraftDigest != saved.DraftDigest) return false;
        foreach (var selection in verified.Selections)
            if (!source.TryResolveCareerQualitySource(selection.SourceId, out var currentSource)
                || currentSource is null
                || !SameTalentsXml1949(ParseTalents1949(currentSource.RawSourceXml), selection.SourceNodeXml)
                || !CharacterCreationLegacySourceProjector.TryBuildQualityGraph(selection, verified.DraftDigest,
                    out _, out var improvements) || improvements.Length != 0) return false;
        return current.IsUnchanged;
    }
}
