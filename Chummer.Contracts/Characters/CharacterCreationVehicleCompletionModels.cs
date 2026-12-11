using System.Text.Json.Serialization;

namespace Chummer.Contracts.Characters;

// Unspecified deliberately differs from an explicitly reviewed external-transport
// or no-drone preference. Neither an archetype label nor an empty inventory opts in.
public enum CharacterCreationMobilityRequirement { Unspecified, ExternalTransport, OwnedTransport }
public enum CharacterCreationDroneRequirement { Unspecified, NotRequired, OwnedDrone }

public sealed record CharacterCreationVehicleRequirements(
    CharacterCreationMobilityRequirement Mobility, CharacterCreationDroneRequirement Drones,
    int MinimumSeats, int MinimumDronePilot, bool PermitPurchases)
{
    public bool IsValid() => Enum.IsDefined(Mobility) && Enum.IsDefined(Drones)
        && Mobility != CharacterCreationMobilityRequirement.Unspecified
        && Drones != CharacterCreationDroneRequirement.Unspecified
        && (Mobility == CharacterCreationMobilityRequirement.OwnedTransport ? MinimumSeats is > 0 and <= 100 : MinimumSeats == 0)
        && (Drones == CharacterCreationDroneRequirement.OwnedDrone ? MinimumDronePilot is > 0 and <= 12 : MinimumDronePilot == 0);
}

public sealed record CharacterCreationVehicleOwner(Guid InstanceId, Guid SourceId,
    CharacterVehicleChassisKind Kind, int Seats, int Pilot);

public sealed record CharacterCreationVehicleObservation(string InputsDigest, string SourceCaptureDigest,
    string OwnerId, string WorkspaceId, long ContentRevision, string OriginalDigest,
    string InventoryDigest, CharacterVehicleWorkshopCatalog Catalog,
    IReadOnlyList<CharacterCreationVehicleOwner> Retained, IReadOnlyList<Guid> EnabledChassis,
    IReadOnlyList<string> Blockers, string ObservationDigest);

public sealed record CharacterCreationVehicleCompletionRequest(string OwnerId, string ObservationDigest,
    CharacterCreationVehicleRequirements Requirements, IReadOnlyList<Guid> PurchaseSourceIds);

public sealed record CharacterCreationVehicleCompletionReview(string ObservationDigest,
    string RequirementsDigest, string RetainedInventoryDigest, bool RequirementsSatisfied,
    bool NoPurchase, decimal QuotedCost, decimal RemainingNuyen,
    IReadOnlyList<CharacterVehicleWorkshopQuote> Quotes, IReadOnlyList<string> Blockers);

public static class CharacterCreationVehicleCompletionBlockers
{
    public const string Authority = "creation-vehicle-completion-authority-unavailable";
    public const string Conflict = "creation-vehicle-completion-observation-conflict";
    public const string Requirements = "creation-vehicle-completion-requirements-unfulfilled";
    public const string Permission = "creation-vehicle-completion-purchase-permission-required";
    public const string Legality = "creation-vehicle-completion-source-or-availability-unavailable";
    // A workshop quote is not a creation compiler, owner/effect admission or Apply witness.
    public const string Realization = "creation-vehicle-completion-creation-realization-unavailable";
}
