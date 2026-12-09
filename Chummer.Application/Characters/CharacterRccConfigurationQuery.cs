using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>Quotes a complete autosoft-only RCC roster for a connected owned drone.
/// All arithmetic lives in Core. The catalog must come from the existing saved-source resolver.</summary>
public static class CharacterRccConfigurationQuery
{
    public const string StandardPolicy = "sr5-rcc-267-269-270/v1";
    public const string OverrideElement = "rccconfigurationpolicy";

    public static CharacterRccConfigurationParent Parent(CharacterCareerGearEquipmentCatalog catalog)
        => new(catalog.Binding, CharacterCareerGearEquipmentTransaction.Hash(
            System.Text.Json.JsonSerializer.Serialize(catalog.Autosofts)));

    public static CharacterRccConfigurationReview Review(string rulesetId,
        CharacterCareerGearEquipmentCatalog catalog, CharacterRccConfigurationRequest request)
    {
        var parent = Parent(catalog);
        var selection = request.Selection;
        var policy = catalog.Autosofts?.RccConfigurationPolicy;
        var issues = new List<CharacterRccConfigurationIssue>();
        var programs = new List<CharacterRccConfigurationProgram>();
        var console = One(catalog.Autosofts?.Consoles?.Where(c => c.Id == selection.ConsoleId));
        var drone = One(catalog.Autosofts?.Drones.Where(d => d.Id == selection.DroneId));
        void Fail(string code, string message) => issues.Add(new(code, message));
        if (rulesetId != "sr5") Fail("sr5-required", "RCC configuration requires an SR5 runner.");
        if (!CharacterCareerGearEquipmentTransaction.Same(parent, request.ExpectedParent))
            Fail("parent-changed", "The saved runner or its source environment changed. Review the current RCC configuration again.");
        var binding = catalog.Binding;
        if (binding.ContentRevision <= 0 || binding.ContentRevision != binding.SavedRevision)
            Fail("saved-parent-required", "Save and reopen the runner before configuring the RCC.");
        if (string.IsNullOrWhiteSpace(binding.OwnerId) || string.IsNullOrWhiteSpace(binding.WorkspaceId.Value)
            || new[] { binding.SourceDigest, binding.AuxiliaryDigest, binding.EnvironmentDigest, binding.RuntimeDigest }
                .Any(value => !CharacterCareerGearEquipmentTransaction.IsDigest(value))
            || !CharacterCareerGearEquipmentTransaction.IsGeneration(binding.IncarnationId)
            || !CharacterCareerGearEquipmentTransaction.IsGeneration(binding.SlotGeneration))
            Fail("parent-authority-required", "The complete saved owner, character and retained rule environment are required.");
        if (catalog.AutosoftError is not null) Fail("source-unavailable", catalog.AutosoftError);
        bool knownPolicy = rulesetId == "sr5" && policy is { PolicyId: StandardPolicy, Book: "SR5", Pages: "267,269-270" }
            && CharacterCareerGearEquipmentTransaction.IsDigest(policy.SettingsDigest)
            && CharacterCareerGearEquipmentTransaction.IsDigest(policy.AuthorityDigest);
        if (!knownPolicy)
            Fail("rcc-policy-unavailable", "The selected source does not establish supported SR5 RCC sharing and program rules. Review the rule environment on Windows.");
        if (console is null || console.Id == Guid.Empty || console.SourceId == Guid.Empty
            || !CharacterCareerGearEquipmentTransaction.IsDigest(console.Fingerprint) || console.Blocker is not null)
            Fail("owned-console-required", console?.Blocker ?? "Choose one source-backed owned RCC.");
        else if (!console.Equipped) Fail("console-not-equipped", "Equip the owned RCC before configuring it.");
        if (console?.ConfigurationBlocker is { } configurationBlocker)
            Fail("console-source-unsupported", configurationBlocker);
        if (drone is null || drone.Id == Guid.Empty || drone.SourceId == Guid.Empty
            || !CharacterCareerGearEquipmentTransaction.IsDigest(drone.Fingerprint) || drone.Blocker is not null)
            Fail("owned-drone-required", drone?.Blocker ?? "Choose one source-backed owned drone.");

        // Structural bounds are admission limits, not game rules.
        bool bounded = selection.ConnectedDroneIds is { Count: <= 300 }
            && selection.RunningAutosofts is { Count: <= 100 }
            && selection.LocalProgramIds is { Count: <= 100 };
        if (!bounded) Fail("roster-required", "Supply complete bounded connection, RCC autosoft and local program rosters.");
        else
        {
            if (selection.ConnectedDroneIds.Count != selection.ConnectedDroneIds.Distinct().Count())
                Fail("duplicate-connection", "A drone can appear only once in the proposed connection roster.");
            if (!selection.ConnectedDroneIds.Contains(selection.DroneId))
                Fail("connection-required", "Connect the selected owned drone to this RCC in the proposed configuration.");
            foreach (var id in selection.ConnectedDroneIds)
            {
                var connected = One(catalog.Autosofts?.Drones.Where(d => d.Id == id));
                if (id == Guid.Empty || connected is null || connected.SourceId == Guid.Empty || connected.Blocker is not null
                    || !CharacterCareerGearEquipmentTransaction.IsDigest(connected.Fingerprint))
                    Fail("connection-ownership", "Every proposed connection must identify one source-backed owned drone.");
            }
            // SR5 p270 is stricter than p267's shorthand: any local program prevents shared use.
            if (selection.LocalProgramIds.Count != 0)
                Fail("local-shared-conflict", "Stop all programs on the selected drone before using the RCC roster; local and shared programs cannot run together.");
            if (selection.RunningAutosofts.Any(p => p is null || p.ProgramId == Guid.Empty)
                || selection.RunningAutosofts.Select(p => p?.ProgramId).Distinct().Count() != selection.RunningAutosofts.Count)
                Fail("duplicate-or-invalid-program", "Choose each owned RCC autosoft once.");
            else if (console is not null && drone is not null)
            {
                foreach (var item in selection.RunningAutosofts)
                {
                    var review = CharacterRccAutosoftQuery.Review(rulesetId, catalog,
                        new(selection.ConsoleId, selection.DroneId, item.ProgramId, item.WeaponId));
                    if (review.CompatibilityBlocker is not null)
                        Fail("program-incompatible", review.CompatibilityBlocker);
                    else if (review.Copy is { } copy)
                    {
                        if (copy.SourceId != CharacterDroneAutosoftTransaction.TargetingSourceId && item.WeaponId is not null)
                            Fail("unexpected-weapon", "Only a Targeting autosoft takes an installed weapon selection.");
                        if (review.Weapon is { } weapon && !CharacterCareerGearEquipmentTransaction.IsDigest(weapon.Fingerprint))
                            Fail("weapon-authority-required", "Reload the installed weapon's saved source proof.");
                        programs.Add(new(copy, review.Weapon));
                    }
                }
                if (programs.GroupBy(p => (p.Copy.SourceId, p.Copy.Model)).Any(g => g.Count() > 1))
                    Fail("duplicate-program-type", "The RCC cannot run multiple copies of the same autosoft and model or weapon selection.");
            }
        }

        int? allocation = null, sharing = null, slots = null, connections = null;
        if (console?.DeviceRating is not (>= 1 and <= 100) || console.ProgramSlots is not (>= 0 and <= 100))
            Fail("capacity-source-required", "The RCC needs current source-backed Device Rating and program capacity.");
        else if (bounded && knownPolicy && console.Blocker is null && console.ConfigurationBlocker is null)
        {
            // Compare before subtracting to keep malformed integers outside arithmetic.
            if (selection.Sharing < 0 || selection.NoiseReduction < 0
                || selection.Sharing > console.DeviceRating || selection.NoiseReduction > console.DeviceRating
                || (long)selection.Sharing + selection.NoiseReduction > console.DeviceRating)
                Fail("allocation-capacity", "Sharing plus noise reduction must not exceed the RCC Device Rating (SR5 p267).");
            else allocation = console.DeviceRating - selection.Sharing - selection.NoiseReduction;
            sharing = selection.Sharing >= 0 && selection.Sharing <= console.DeviceRating
                ? selection.Sharing - selection.RunningAutosofts.Count : null;
            slots = console.ProgramSlots - selection.RunningAutosofts.Count;
            connections = console.DeviceRating * 3 - selection.ConnectedDroneIds.Count;
            if (sharing < 0) Fail("sharing-capacity", "The running autosoft count exceeds the sharing allocation (SR5 p267).");
            if (slots < 0) Fail("program-capacity", "The complete running roster exceeds this RCC's source-backed program capacity.");
            if (connections < 0) Fail("connection-capacity", "The connection roster exceeds three times the RCC Device Rating (SR5 p267).");
        }
        CharacterRccConfigurationIssue[] requirements = [
            new("complete-roster", "This quote replaces the whole proposed RCC roster with the listed autosofts; other RCC programs must be stopped. Cyberprogram effects are outside this operation."),
            new("play-state-required", "Apply and persist the connection, allocation and running rosters through a saved, source-bound play-state operation before shared use. This quote changes nothing."),
            new("action-required", "In Play, allocation changes require Change Device Mode (SR5 p267/163). The committing play operation must also account for program activation and swap actions; this quote spends no action."),
            new("shared-attack-unavailable", "Shared attack review still needs committed connection and running-state authority. This configuration quote does not grant a dice pool or roll.") ];
        var result = new CharacterRccConfigurationReview(parent, selection, policy, console, drone, programs,
            allocation, sharing, slots, connections, issues, requirements, null);
        return issues.Count != 0 ? result : result with { QuoteDigest = CharacterCareerGearEquipmentTransaction.Hash(
            System.Text.Json.JsonSerializer.Serialize(result)) };
    }

    private static T? One<T>(IEnumerable<T>? values) where T : class
    {
        var found = values?.Take(2).ToArray();
        return found is { Length: 1 } ? found[0] : null;
    }
}
