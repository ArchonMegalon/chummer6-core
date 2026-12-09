namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private void BindStockDroneModifications1855(Owner owner)
    {
        // Share saved-configuration reconciliation with autonomous play. The
        // current chassis/source reader already binds this factory instruction.
        Need(CharacterStockDroneFactory1855.TryRead(owner.Saved, context, out var modifications),
            "drone-factory-modification-source-mismatch", owner.Path);
        foreach (var child in modifications)
        {
            Need(instances.Add(Id(child, "guid")), "duplicate-owner-instance", owner.Path);
            retainedVehicleMods10798.Add(child);
        }
    }
}
