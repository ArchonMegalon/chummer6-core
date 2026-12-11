using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

/// <summary>Read-only saved RCC inspection. No sharing/running authority or attack pool is issued.</summary>
public static class CharacterRccAutosoftQuery
{
    public const string SharingUnavailable = "RCC sharing is unavailable: the current rules do not supply a sharing allocation, "
        + "drone connection or simultaneous local/shared program review. Program slots are not a sharing quotation. "
        + "Use the supported local autonomous test or manage this setup on Windows.";

    public static CharacterRccAutosoftReview Review(string rulesetId, CharacterCareerGearEquipmentCatalog catalog,
        CharacterRccAutosoftSelection selection)
    {
        var consoles = catalog.Autosofts?.Consoles?.Where(c => c.Id == selection.ConsoleId).ToArray() ?? [];
        var console = consoles.Length == 1 ? consoles[0] : null;
        var drones = catalog.Autosofts?.Drones.Where(d => d.Id == selection.DroneId).ToArray() ?? [];
        var drone = drones.Length == 1 ? drones[0] : null;
        var copies = console?.Copies.Where(c => c.Id == selection.ProgramId).ToArray() ?? [];
        var copy = copies.Length == 1 ? copies[0] : null;
        var weapons = drone?.Weapons?.Where(w => w.Id == selection.WeaponId).ToArray() ?? [];
        var weapon = weapons.Length == 1 ? weapons[0] : null;
        string? blocker = rulesetId != "sr5" ? "RCC autosoft inspection requires an SR5 runner."
            : catalog.Binding.ContentRevision <= 0 || catalog.Binding.ContentRevision != catalog.Binding.SavedRevision
                ? "Save and reopen the runner before reviewing RCC equipment."
            : catalog.AutosoftError ?? (console is null || console.Id == Guid.Empty || console.SourceId == Guid.Empty
                ? "Choose one owned RCC from the saved gear." : console.Blocker)
            ?? (drone is null || drone.Id == Guid.Empty ? "Choose one owned drone." : drone.Blocker)
            ?? (copy is null || copy.Id == Guid.Empty ? "Choose an autosoft saved directly under this RCC. Inventory and drone-local copies are not shared copies." : copy.Blocker);
        if (blocker is null)
        {
            if (new[] { console!.Fingerprint, drone!.Fingerprint, copy!.Fingerprint }
                .Any(f => !CharacterCareerGearEquipmentTransaction.IsDigest(f)))
                blocker = "Reload the current saved RCC and drone sources.";
            else
            {
                // Reuse Core's exact model/weapon applicability without treating a local
                // assignment or a duplicate installed type as a sharing/running rule.
                var candidate = drone with { Assigned = [] };
                blocker = CharacterDroneAutosoftTransaction.Blocker(candidate, copy,
                    new(drone.Id, copy.Id) { WeaponId = selection.WeaponId });
            }
        }
        return new(catalog.Binding, selection, console, drone, copy, weapon, blocker, SharingUnavailable);
    }
}
