using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public sealed partial class CharacterCreationRuleSourceExecutionContext
{
    public CharacterCreationVehicleObservation? ObserveCompletionVehicles(CharacterCreationCompletionReviewInputs inputs,
        CharacterCreationCompletionReviewRequest proposal, string ownerId, CancellationToken cancellationToken = default)
        => Resolve(inputs, proposal, cancellationToken)?.ObserveVehicles(ownerId);
}

internal sealed partial class CharacterCreationCompleteRuleSourceExecution
{
    internal CharacterCreationVehicleObservation? ObserveVehicles(string owner)
    {
        try { return ObserveVehiclesCore(owner); }
        catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException
            or ArgumentException or FormatException or OverflowException or System.Xml.XmlException) { return null; }
    }

    private CharacterCreationVehicleObservation? ObserveVehiclesCore(string owner)
    {
        if (Inputs.OriginalCharacter is not { } saved || Inputs.RuleSourceCaptureDigest is not { } capture
            || string.IsNullOrWhiteSpace(admittedOwnerId8725) || owner != admittedOwnerId8725
            || !original.MatchesInputs(Inputs.SnapshotDigest)) return null;
        var root = XElement.Parse(saved.RawCharacterXml);
        var context = resolution.Resolver.TryCreateContext(saved.RawCharacterXml);
        if (context is null || !context.TryResolveVehicleWorkshopCatalog(out var catalog)
            || !catalog.Binding.Exact || catalog.Binding.RulesetId != CharacterVehicleWorkshopRules.RulesetId
            || catalog.Binding.ProfileId != (string?)root.Element("settings")
            || catalog.DeclaredCatalogDigest != CharacterVehicleWorkshopRules.ComputeCatalogDigest(catalog)
            || CharacterCreationOriginalInventory3475.HasInventory(root)
                && !CharacterCreationOriginalInventory3475.TryCapture(root, resolution.Resolver, out _,
                    original.PriorityGrants3563(resolution.Resolver))) return null;
        // The inventory admission intentionally requires at least one owner. Prove
        // absence separately from the raw document, never from a model's empty list.
        // Absence alone does not satisfy a role: the explicit requirements are still evaluated.
        if (!root.Elements("vehicles").Elements().Any()
            && (!CharacterCreationOwnedGearGraph1233.Empty(root, "vehicles")
                || root.Descendants().Any(e => e.Name.LocalName.Equals("vehicle", StringComparison.OrdinalIgnoreCase)
                    || e.Name.LocalName.Equals("vehicles", StringComparison.OrdinalIgnoreCase) && (e.Name != "vehicles" || e.Parent != root)))) return null;
        var retained = new List<CharacterCreationVehicleOwner>();
        foreach (var row in root.Elements("vehicles").Elements("vehicle"))
        {
            if (!Guid.TryParse((string?)row.Element("guid"), out var instance) || instance == Guid.Empty
                || !Guid.TryParse((string?)row.Element("sourceid"), out var source) || source == Guid.Empty
                || retained.Any(r => r.InstanceId == instance)) return null;
            var matches = catalog.Chassis.Where(c => c.SourceId.Value == source).ToArray();
            if (matches.Length != 1 || matches[0].ProjectionStatus != CharacterVehicleWorkshopProjectionStatus.Exact) return null;
            var chassis = matches[0];
            retained.Add(new(instance, source, chassis.Kind, chassis.Seats, chassis.Pilot));
        }
        var enabled = catalog.Chassis.Where(c => context.TryIsBookEnabled(c.SourceBook, out var yes) && yes)
            .Select(c => c.SourceId.Value).ToArray();
        var observation = new CharacterCreationVehicleObservation(Inputs.SnapshotDigest, capture, owner,
            saved.WorkspaceId.ToString(), saved.ContentRevision, CharacterVehicleWorkshopRules.ComputeCharacterDigest(saved.RawCharacterXml),
            CharacterVehicleWorkshopRules.ComputeCharacterDigest(string.Join("\0", root.Elements("vehicles").Select(v => v.ToString(SaveOptions.DisableFormatting)))),
            catalog, retained, enabled, [], "");
        return observation with { ObservationDigest = CharacterCreationFinalizationDigest.Compute(observation) };
    }

    internal CharacterCreationVehicleCompletionReview EvaluateVehicles(decimal available)
    {
        var selection = request.Selections.Vehicles!;
        var observation = ObserveVehicles(selection.OwnerId);
        var review = CharacterCreationVehicleCompletionEvaluator.Evaluate(observation, selection, available,
            Inputs.Lifestyles.Gear.State.Authority.MaximumAvailability);
        if (selection.PurchaseSourceIds.Count > 0 && (compiledVehicleInventory is null
            || compiledVehicleReview != CharacterCreationFinalizationDigest.Compute(review)))
            review = review with { Blockers = review.Blockers.Append(CharacterCreationVehicleCompletionBlockers.Realization).Distinct().ToArray() };
        return review;
    }
}

/// <summary>Fresh source-priced decisions. Quotes never grant creation realization
/// or permission; the normal owner-bound review supplies the private observation.</summary>
public static class CharacterCreationVehicleCompletionEvaluator
{
    public static CharacterCreationVehicleCompletionReview Evaluate(CharacterCreationVehicleObservation? observation,
        CharacterCreationVehicleCompletionRequest selection, decimal available, int maximumAvailability)
    {
        var blockers = new List<string>();
        var quotes = new List<CharacterVehicleWorkshopQuote>();
        var requirements = selection.Requirements;
        if (observation is null) blockers.Add(CharacterCreationVehicleCompletionBlockers.Authority);
        else if (observation.OwnerId != selection.OwnerId || observation.ObservationDigest != selection.ObservationDigest
            || observation.ObservationDigest != CharacterCreationFinalizationDigest.Compute(observation with { ObservationDigest = "" }))
            blockers.Add(CharacterCreationVehicleCompletionBlockers.Conflict);
        if (requirements?.IsValid() != true || selection.PurchaseSourceIds is null
            || selection.PurchaseSourceIds.Count > 4 || selection.PurchaseSourceIds.Any(id => id == Guid.Empty)
            || selection.PurchaseSourceIds.Distinct().Count() != selection.PurchaseSourceIds.Count || available < 0 || maximumAvailability < 0)
            blockers.Add(CharacterCreationCompletionPlanBlockers.RequestInvalid);
        if (blockers.Count != 0) return Result(false);
        blockers.AddRange(observation!.Blockers);
        var capacity = observation.Retained.ToList();
        if (selection.PurchaseSourceIds!.Count > 0 && !requirements!.PermitPurchases)
            blockers.Add(CharacterCreationVehicleCompletionBlockers.Permission);
        decimal spent = 0;
        foreach (var id in selection.PurchaseSourceIds)
        {
            var rows = observation.Catalog.Chassis.Where(c => c.SourceId.Value == id).ToArray();
            if (rows.Length != 1 || !observation.EnabledChassis.Contains(id)
                || rows[0].Posture != CharacterVehicleChassisPosture.Stock
                || rows[0].Availability.AddToParent || rows[0].Availability.Value > maximumAvailability
                || rows[0].Availability.Legality == CharacterVehicleWorkshopLegality.Forbidden)
            { blockers.Add(CharacterCreationVehicleCompletionBlockers.Legality); continue; }
            // Quote against the same remaining wallet after all other Finish purchases.
            var preparation = new CharacterVehicleWorkshopPreparation(true, [], observation.ContentRevision,
                observation.OriginalDigest, Math.Max(0, available - spent), observation.Catalog.Binding,
                observation.Catalog.DeclaredCatalogDigest, observation.Catalog.Chassis,
                observation.Catalog.Modifications, observation.Catalog.WeaponMountComponents, []);
            var instance = new Guid(Convert.FromHexString(CharacterVehicleWorkshopRules.ComputeCharacterDigest(CharacterCreationFinalizationDigest.Compute(new { observation.ObservationDigest, id }))[..32]));
            var quote = CharacterVehicleWorkshopRules.Quote(preparation, new(new(id), new(instance), "", "", [], []));
            quotes.Add(quote);
            blockers.AddRange(quote.Blockers);
            if (!quote.Exact) continue;
            // The shared workshop quote can include Career-only restricted-price
            // multipliers. Creation realizes the stock source price; refuse an
            // alternate pricing branch until it has a Creation consumer.
            if (quote.TotalCost != rows[0].Cost)
            { blockers.Add(CharacterCreationVehicleCompletionBlockers.Realization); continue; }
            spent = checked(spent + quote.TotalCost);
            capacity.Add(new(instance, id, rows[0].Kind, rows[0].Seats, rows[0].Pilot));
        }
        bool satisfied = (requirements!.Mobility == CharacterCreationMobilityRequirement.ExternalTransport
            || capacity.Any(c => c.Kind == CharacterVehicleChassisKind.Vehicle && c.Seats >= requirements.MinimumSeats))
            && (requirements.Drones == CharacterCreationDroneRequirement.NotRequired
            || capacity.Any(c => c.Kind == CharacterVehicleChassisKind.Drone && c.Pilot >= requirements.MinimumDronePilot));
        if (!satisfied) blockers.Add(CharacterCreationVehicleCompletionBlockers.Requirements);
        if (spent > available) blockers.Add(CharacterCreationResourcesBlockers.InsufficientNuyen);
        return Result(satisfied);

        CharacterCreationVehicleCompletionReview Result(bool satisfied) => new(observation?.ObservationDigest ?? "",
            CharacterCreationFinalizationDigest.Compute(requirements), observation?.InventoryDigest ?? "", satisfied,
            selection.PurchaseSourceIds is { Count: 0 }, quotes.Where(q => q.Exact).Sum(q => q.TotalCost),
            available - quotes.Where(q => q.Exact).Sum(q => q.TotalCost), quotes,
            blockers.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
    }
}
