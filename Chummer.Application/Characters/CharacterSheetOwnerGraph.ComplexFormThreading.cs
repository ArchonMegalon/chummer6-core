using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    internal CharacterComplexFormThreadingCatalog ProjectComplexFormThreading(CharacterSheetDerivedSection sheet)
    {
        CharacterComplexFormThreadingCatalog Block(string reason) => new([], [reason]);
        if (!Flag(root, "created", false) || !Flag(root, "resenabled", false)
            || !Flag(root, "technomancer", false) || Flag(root, "magenabled", false))
            return new([], []) { IsApplicable = false };
        // Canonical condition is source-derived below; Play applies the live tracks once.
        // Legacy aliases, sustaining and drugs still lack an admitted contextual consumer.
        if (new[] { "physicalfilled", "stunfilled" }.Any(f => Int(root, f, 0) != 0)
            || new[] { "sustainedspells", "sustainedobjects", "drugs" }.Any(f => Node(root, f)?.HasElements == true))
            return Block("Threading setup with legacy condition fields, sustained effects or drugs needs a contextual rules consumer.");
        if (sheet.Condition is not { } condition)
            return Block("Source-derived condition rules are required for threading.");
        var resonance = sheet.Attributes.SingleOrDefault(a => a.Name == "RES");
        var software = sheet.Skills.SingleOrDefault(s => s.Name == "Software");
        if (resonance is null || software?.EffectiveRating is not > 0 || software.UnavailableReason is not null
            || software.Specializations.Count != 0 || software.Attribute != "LOG"
            || software.DicePool != Math.Max(0, checked(software.EffectiveRating.Value
                    + sheet.Attributes.Single(a => a.Name == "LOG").Total + condition.WoundModifier)))
            return Block("This ordinary setup needs trained, unmodified Software without a specialization.");
        var stream = owners.SingleOrDefault(o => o.Kind == "Tradition" && Text(o.Saved, "traditiontype", "") == "RES");
        var streamSource = stream?.Source;
        string streamDigest = stream is null ? "" : CharacterCreationFinalizationDigest.Compute(stream.Source.ToString());
        if (streamSource is null && Node(root, "tradition") is null
            && Text(root, "stream", "").Length == 0 && Text(root, "traditionname", "").Length == 0
            && context is ICharacterComplexFormThreadingSourceContext defaults
            && defaults.TryResolveDefaultThreadingStream(out var defaultXml, out var defaultDigest))
        {
            // SR5's source-defined Default stream has no book/page fields and is
            // not an authored owner. Admit it only when no stream choice is saved.
            streamSource = Parse(defaultXml); streamDigest = defaultDigest;
            checks.Add(() => defaults.TryResolveDefaultThreadingStream(out var currentXml, out var currentDigest)
                && currentXml == defaultXml && currentDigest == defaultDigest);
        }
        int resistance = 0;
        bool resistanceResolved = streamSource is not null && (ImportedPriority5699
            ? CharacterCreationNativeMagic1430.TryEvaluateOwnedDrain5699(streamSource, true, sheet, this, out resistance)
            : CharacterCreationNativeMagic1430.TryEvaluateCurrentDrain(root, streamSource, true, out resistance));
        if (!resistanceResolved)
            return Block("The saved source-bound stream has no supported current Fading resistance expression.");
        if (sheet.MatrixDevices?.Count(d => d.Name == "Living Persona") != 1)
            return Block("The source-owned living persona is required for this ordinary visible-device setup.");
        var choices = new List<CharacterComplexFormThreadingChoice>();
        var blockers = new List<string>();
        foreach (var form in ComplexForms3474)
        {
            var owner = owners.Single(o => o.Kind == "ComplexForm" && o.Id == form.OwnerId);
            if (form.SourceId != Guid.Parse("704abd70-c0e6-4f06-b186-53a7cb856584")
                || form.Name != "Resonance Spike" || form.Target != "Device" || form.Duration != "I"
                || Text(owner.Source, "source") != "SR5" || Text(owner.Source, "useskill", "") is not ("" or "Software"))
            {
                blockers.Add(form.Name + ": this form's action semantics are not supported by the ordinary Resonance Spike setup.");
                continue;
            }
            var choice = new CharacterComplexFormThreadingChoice(form.OwnerId, form.SourceId, form.Name,
                CharacterCreationFinalizationDigest.Compute(string.Join('\0', form.SourceDigest, streamDigest, sheet.AuthorityDigest)),
                Text(owner.Source, "source"), Text(owner.Source, "page"), resonance.Total,
                checked(software.EffectiveRating.Value + resonance.Total), resistance, form.FadingExpression);
            if (CharacterComplexFormThreadingRules.TryPrepare(choice, 1, true, out _)) choices.Add(choice);
            else blockers.Add(form.Name + ": the current source Fading expression or pool is unsupported.");
        }
        if (choices.Count == 0 && blockers.Count == 0) blockers.Add("No supported learned complex form is owned by this runner.");
        return new(choices, blockers);
    }
}
