using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterCreationCompleteRuleSourceExecution
{
    private string? compiledVehicleInventory;
    private string? compiledVehicleReview;

    // Private, per-execution compiler evidence; never accepted from a request or receipt.
    internal bool HasExactVehicleInventory(XElement graph)
        => compiledVehicleInventory is not null && graph.Elements("vehicles").Count() == 1
            && CharacterCreationOwnedGearGraph1233.GraphDigest(graph.Element("vehicles")!) == compiledVehicleInventory;

    internal bool ApplyVehicles(XElement root, decimal? available,
        ICollection<CharacterCreationFinalizationDelta> deltas, ref int order)
    {
        compiledVehicleInventory = null;
        compiledVehicleReview = null;
        if (request.Selections.Vehicles is not { } selection) return true;
        var observation = ObserveVehicles(selection.OwnerId);
        decimal? funds = available;
        if (observation is null || funds is null || Inputs.OriginalCharacter is not { } saved) return false;
        var review = CharacterCreationVehicleCompletionEvaluator.Evaluate(observation, selection, funds.Value,
            Inputs.Lifestyles.Gear.State.Authority.MaximumAvailability);
        if (review.Blockers.Count != 0) return false;
        var originalVehicles = XElement.Parse(saved.RawCharacterXml).Element("vehicles");
        if (root.Elements("vehicles").Count() > 1
            || !CharacterCreationOwnedGearGraph1233.SameStructure1277(originalVehicles, root.Element("vehicles"))) return false;
        if (selection.PurchaseSourceIds.Count == 0)
        {
            if (root.Element("vehicles") is { } retained)
                compiledVehicleInventory = CharacterCreationOwnedGearGraph1233.GraphDigest(retained);
            compiledVehicleReview = CharacterCreationFinalizationDigest.Compute(review);
            return true;
        }
        // Build all source-backed stock nodes before appending any. Check every
        // generated child identity as well as the chassis against manual inventory.
        var ids = new HashSet<Guid>();
        foreach (var guid in root.Descendants("guid"))
            if (!Guid.TryParse(guid.Value, out var id) || id == Guid.Empty || !ids.Add(id)) return false;
        var additions = new List<XElement>();
        foreach (var quote in review.Quotes)
        {
            if (!quote.Exact) return false;
            var chassis = observation.Catalog.Chassis.Single(row => row.SourceId == quote.ChassisSourceId);
            var vehicle = CharacterVehicleStockSerializer.Create(chassis, quote.VehicleInstanceId);
            foreach (var guid in vehicle.Descendants("guid"))
                if (!Guid.TryParse(guid.Value, out var id) || id == Guid.Empty || !ids.Add(id)) return false;
            additions.Add(vehicle);
        }
        if (additions.Count != selection.PurchaseSourceIds.Count) return false;
        var target = root.Element("vehicles");
        if (target is null) { target = new XElement("vehicles"); root.Add(target); }
        target.Add(additions);
        foreach (var quote in review.Quotes)
            deltas.Add(new(++order, "vehicle:" + quote.VehicleInstanceId.Value.ToString("D"), "vehicle",
                quote.VehicleInstanceId.Value.ToString("D"), null, "1", 0m, quote.TotalCost,
                ["vehicle:" + quote.ChassisSourceId.Value.ToString("D")]) { TargetName = quote.DisplayName });
        compiledVehicleInventory = CharacterCreationOwnedGearGraph1233.GraphDigest(target);
        compiledVehicleReview = CharacterCreationFinalizationDigest.Compute(review);
        return true;
    }
}
