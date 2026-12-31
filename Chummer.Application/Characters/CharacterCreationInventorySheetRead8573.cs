using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Application.Characters;

// Only this private compiled graph can open a read shared between transfer
// and stock comparison. A public operation factory may observe different data
// at each open and must keep the original two independent operations.
internal interface ICharacterCreationCompiledGraphResolver :
    ICharacterSourceDataResolver, ICharacterSourceDataResolverOperationScopeFactory
{
}

// Only the concrete retained Creation resolver's synchronous scopes implement
// this seam. Public adapters and imported current-environment reads cannot opt in.
internal interface ICharacterCreationRetainedSheetScope8573
{
    bool IsRetainedCreationSheetScope8573();
}

// Ordinary retained read wrappers do not promise a synchronous lifetime. Only
// their concrete factory may open the checked nested scope for this comparison.
internal interface ICharacterCreationRetainedSheetScopeFactory8573
{
    ICharacterSourceDataResolverOperationScope? CreateRetainedCreationSheetScope8573();
}

// One original-inventory comparison owns this object and disposes it before its
// source scope. Retain only successful calculations' immutable digests/owner IDs, never
// a mutable sheet, save capability, or observation shared with another operation.
internal sealed class CharacterCreationInventorySheetRead8573 : IDisposable
{
    private readonly ICharacterSourceDataResolver resolver;
    private readonly CharacterCreationPriorityGrantAuthority3563? priorityGrants;
    private readonly int thread = Environment.CurrentManagedThreadId;
    private readonly Dictionary<(string Xml, bool Loaded), Entry> entries = new();
    private bool retired;
    private bool invalidated;

    private sealed record Entry(ICharacterSourceDataContext Context, string Digest, IReadOnlyList<Guid>? LoadedOwners);

    internal CharacterCreationInventorySheetRead8573(ICharacterSourceDataResolver resolver,
        CharacterCreationPriorityGrantAuthority3563? priorityGrants)
    { this.resolver = resolver; this.priorityGrants = priorityGrants; }

    internal bool TryRead(string xml, ICharacterSourceDataResolver requested,
        CharacterCreationPriorityGrantAuthority3563? grants, out string? digest)
        => TryReadCore(xml, requested, grants, false, out digest, out _);

    internal bool TryReadLoaded(string xml, ICharacterSourceDataResolver requested,
        CharacterCreationPriorityGrantAuthority3563? grants, out string? digest, out IReadOnlyList<Guid>? owners)
        => TryReadCore(xml, requested, grants, true, out digest, out owners);

    private bool TryReadCore(string xml, ICharacterSourceDataResolver requested,
        CharacterCreationPriorityGrantAuthority3563? grants, bool loaded, out string? digest,
        out IReadOnlyList<Guid>? owners)
    {
        digest = null;
        owners = null;
        if (retired || invalidated || Environment.CurrentManagedThreadId != thread
            || !ReferenceEquals(requested, resolver) || !ReferenceEquals(grants, priorityGrants)) return false;
        // No cache is installed for live, imported, or public resolver paths.
        if (priorityGrants?.IsImported5693 == true
            || resolver is not ICharacterCreationRetainedSheetScope8573 scope)
            return TryReadColdCore(xml, resolver, priorityGrants, loaded, out digest, out owners);

        invalidated = true; // Failed admission or exceptions permanently retire reuse.
        if (!scope.IsRetainedCreationSheetScope8573())
        {
            bool cold = TryReadColdCore(xml, resolver, priorityGrants, loaded, out digest, out owners);
            invalidated = !cold;
            return cold;
        }
        var context = resolver.TryCreateContext(xml);
        if (context is not IRetainedCurrentSourceSnapshot8110 retained
            || !retained.IsCurrentRetainedSourceSnapshot8110()) return false;
        var key = (xml, loaded);
        // The complete loaded calculation also ran the ordinary sheet compiler;
        // its digest can satisfy an ordinary read, never the reverse.
        bool hit = entries.TryGetValue(key, out var entry)
            || !loaded && entries.TryGetValue((xml, true), out entry);
        string? calculated;
        IReadOnlyList<Guid>? calculatedOwners;
        if (hit)
        {
            if (!ReferenceEquals(entry!.Context, context)) return false;
            calculated = entry.Digest;
            calculatedOwners = entry.LoadedOwners;
        }
        else if (!TryReadColdCore(xml, resolver, priorityGrants, loaded, out calculated, out calculatedOwners)) return false;

        // Fresh source membership/byte-owner checks also follow the calculation
        // or hit. The enclosing scope independently rechecks on disposal.
        if (!scope.IsRetainedCreationSheetScope8573()
            || !ReferenceEquals(context, resolver.TryCreateContext(xml))
            || !retained.IsCurrentRetainedSourceSnapshot8110()) return false;
        if (!hit && entries.Count < 2) entries.Add(key, new(context, calculated!, calculatedOwners));
        invalidated = false;
        digest = calculated;
        owners = calculatedOwners;
        if (hit) CharacterCreationCompletionCost3340.Log.Checkpoint(8573);
        return true;
    }

    internal static bool TryReadCold(string xml, ICharacterSourceDataResolver resolver,
        CharacterCreationPriorityGrantAuthority3563? grants, out string? digest)
        => TryReadColdCore(xml, resolver, grants, false, out digest, out _);

    private static bool TryReadColdCore(string xml, ICharacterSourceDataResolver resolver,
        CharacterCreationPriorityGrantAuthority3563? grants, bool loaded, out string? digest,
        out IReadOnlyList<Guid>? owners)
    {
        owners = null;
        CharacterSheetDerivedSection sheet;
        if (loaded)
        {
            // This is the same complete sheet/custody compiler used by the
            // physical routine reader. Retain no mutable sheet or round ledger.
            sheet = CharacterSheetDerivedQuery.ParsePhysicalAmmunition5701(xml, resolver,
                new List<SessionPlayDiagnostic>(), out _, out var weapons, out var custody, grants);
            if (sheet.UnavailableReason is not null || custody is null)
            { digest = null; return false; }
            owners = Array.AsReadOnly(weapons.Select(state => state.Identity.WeaponId).ToArray());
        }
        else sheet = CharacterSheetDerivedQuery.ParseWithPriorityGrants3563(xml, resolver, grants);
        digest = sheet.UnavailableReason is null && CharacterCreationFinalizationDigest.IsCanonical(sheet.AuthorityDigest)
            ? sheet.AuthorityDigest : null;
        return digest is not null;
    }

    public void Dispose() { retired = true; entries.Clear(); }
}
