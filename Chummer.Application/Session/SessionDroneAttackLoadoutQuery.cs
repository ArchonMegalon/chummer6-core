using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Application.Session;

/// <summary>Reviews the current source-bound loadout without creating an event or spending ammunition.</summary>
public static class SessionDroneAttackLoadoutQuery
{
    public static SessionDroneAttackLoadoutReview Review(string rulesetId,
        CharacterCareerGearEquipmentCatalog catalog, SessionDroneAttackSelection selection)
    {
        if (selection.ConsoleId is Guid consoleId)
        {
            var rcc = CharacterRccAutosoftQuery.Review(rulesetId, catalog,
                new(consoleId, selection.DroneId, selection.ProgramId, selection.WeaponId));
            return new(catalog.Binding, selection, rcc.Drone, rcc.Weapon, rcc.Copy, rcc.CompatibilityBlocker)
            {
                RccInspection = rcc,
                AttackBlocker = rcc.CompatibilityBlocker ?? rcc.SharingBlocker
                // Deliberately no Pilot+Targeting pool for an unsupported sharing mode.
            };
        }
        var drones = catalog.Autosofts?.Drones.Where(d => d.Id == selection.DroneId).ToArray() ?? [];
        var drone = drones.Length == 1 ? drones[0] : null;
        var weapons = drone?.Weapons?.Where(w => w.Id == selection.WeaponId).ToArray() ?? [];
        var weapon = weapons.Length == 1 ? weapons[0] : null;
        var copies = drone?.Assigned.Where(p => p.Id == selection.ProgramId).ToArray() ?? [];
        var program = copies.Length == 1 ? copies[0] : null;
        string? blocker = rulesetId != "sr5" ? "Autonomous drone attacks require an SR5 runner."
            : catalog.Binding.ContentRevision <= 0 || catalog.Binding.ContentRevision != catalog.Binding.SavedRevision
                ? "Save and reopen the runner before reviewing its drone."
            : catalog.AutosoftError is not null ? catalog.AutosoftError
            : drone is null || drone.Id == Guid.Empty ? "Choose one owned drone."
            : drone.Blocker is not null ? drone.Blocker
            : weapon is null || weapon.Id == Guid.Empty || weapon.SourceId == Guid.Empty || weapon.MountId == Guid.Empty
                ? "Choose an installed ranged weapon on this drone."
            : weapon.Blocker is not null ? weapon.Blocker
            : program is null || program.Id == Guid.Empty ? "Choose a Targeting copy assigned to this drone."
            : program.Blocker is not null ? program.Blocker
            : program.SourceId != CharacterDroneAutosoftTransaction.TargetingSourceId
                || program.Name != "[Weapon] Targeting Autosoft" || program.Rating is < 1 or > 6
                ? "Choose a source-validated Targeting autosoft."
            : program.Model != weapon.Name ? "Targeting must match the installed weapon's exact source name."
            : program.Equipped != true ? "Equip the assigned Targeting copy before reviewing an attack."
            : new[] { drone.Fingerprint, weapon.Fingerprint, program.Fingerprint }
                .Any(f => !CharacterCareerGearEquipmentTransaction.IsDigest(f)) ? "Reload the current equipment sources."
            : null;
        var sources = catalog.Autosofts?.Attacks?.Where(s => s.DroneId == selection.DroneId
            && s.WeaponId == selection.WeaponId).ToArray() ?? [];
        var source = sources.Length == 1 ? sources[0] : null;
        var ranges = source?.Ranges.Where(r => r.Name == selection.Range).Take(2).ToArray() ?? [];
        var range = ranges.Length == 1 ? ranges[0] : null;
        string? previewBlocker = blocker
            ?? (source?.CanPreview != true ? source?.Blocker ?? "Source Pilot and Accuracy are unavailable." : null)
            ?? (program!.Rating > source!.Pilot ? "This Targeting rating exceeds the drone's Pilot. RCC sharing is not supported here." : null)
            ?? (!selection.RunLocallyAlone ? "Choose to run this Targeting copy locally as the only running program for this test; no RCC sharing." : null)
            ?? (range is null ? "Choose a source-defined range band." : null);
        long? total = previewBlocker is null ? (long?)source!.Pilot + program!.Rating + range!.Modifier : null;
        int? pool = total is > 0 and <= 100 ? (int)total.Value : null;
        string? attackBlocker = previewBlocker
            ?? (pool is null ? "The source-derived pool cannot be rolled in this mode." : null)
            ?? (source!.AttackReady ? null : source.Blocker ?? "This attack is not ready to roll.");
        return new(catalog.Binding, selection, drone, weapon, program, blocker)
        { Source = source, DicePool = pool, AttackBlocker = attackBlocker };
    }

    /// <summary>Resolve an RCC Targeting preview against the confirmed configuration in this Play session.</summary>
    public static SessionDroneAttackLoadoutReview ReviewSharedTargeting(string rulesetId,
        CharacterCareerGearEquipmentCatalog catalog, SessionDroneAttackSelection selection, SessionOverlaySnapshot snapshot)
    {
        var review = Review(rulesetId, catalog, selection);
        SessionDroneAttackLoadoutReview Unavailable(string reason) => review with { DicePool = null, AttackBlocker = reason };
        if (selection.ConsoleId is not Guid consoleId || selection.RunLocallyAlone)
            return Unavailable("Choose the RCC as the only program source for this test.");
        if (review.LoadoutBlocker is not null || review.Program is null || review.Weapon is null)
            return Unavailable(review.LoadoutBlocker ?? "Choose a matching RCC Targeting program and installed weapon.");
        if (snapshot.BaseCharacterVersion.RulesetId != rulesetId ||
            snapshot.BaseCharacterVersion.CharacterId != catalog.Binding.WorkspaceId.Value ||
            snapshot.BaseCharacterVersion.VersionId != catalog.Binding.SavedRevision.ToString(System.Globalization.CultureInfo.InvariantCulture))
            return Unavailable("Reopen Play for the current saved runner.");
        var configuration = snapshot.Play?.RccConfiguration;
        var states = configuration?.Configurations.Where(s => s.Selection.ConsoleId == consoleId).Take(2).ToArray();
        if (states is not { Length: 1 } || configuration is null)
            return Unavailable("Confirm this RCC configuration in Before Run first.");
        var state = states[0];
        if (state.Selection.DroneId != selection.DroneId ||
            !state.Selection.RunningAutosofts.Any(p => p.ProgramId == selection.ProgramId && p.WeaponId == selection.WeaponId))
            return Unavailable("This Targeting program and weapon are not active for the selected drone.");
        var quote = CharacterRccConfigurationQuery.Review(rulesetId, catalog, new(state.Parent, state.Selection));
        if (!quote.CanConfigure || quote.QuoteDigest != state.QuoteDigest ||
            SessionPlayEncoding.Digest(state with { Digest = "" }) != state.Digest ||
            configuration.Actions.Count(a => a.EventId == state.EventId) != 1)
            return Unavailable("The confirmed RCC configuration changed. Reopen its review.");
        if (review.Program.SourceId != CharacterDroneAutosoftTransaction.TargetingSourceId)
            return Unavailable("Choose a source-validated Targeting program.");
        var sources = catalog.Autosofts?.Attacks?.Where(s => s.DroneId == selection.DroneId && s.WeaponId == selection.WeaponId).Take(2).ToArray();
        if (sources is not { Length: 1 } || !sources[0].CanPreview)
            return Unavailable(sources is { Length: 1 } ? sources[0].Blocker ?? "Source Pilot and Accuracy are unavailable." : "Reload the drone and weapon sources.");
        var source = sources[0];
        var ranges = source.Ranges.Where(r => r.Name == selection.Range).Take(2).ToArray();
        if (ranges.Length != 1)
            return Unavailable("Choose a source-defined range band.");
        var pool = (long)source.Pilot!.Value + review.Program.Rating + ranges[0].Modifier;
        if (pool is <= 0 or > 100)
            return Unavailable("The source-derived pool cannot be rolled in this mode.");
        return review with { Source = source, DicePool = (int)pool,
            AttackBlocker = source.AttackReady ? null : source.Blocker ?? "This attack is not ready to roll." };
    }
}
