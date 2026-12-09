using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Fresh, clean, owner-bound read. No character, source or Play journal writes.</summary>
public sealed class CharacterComplexFormThreadingService(
    IWorkspaceStore store, ICharacterSourceDataResolver sources, IOwnerContextLeaseAccessor owners)
{
    public CharacterComplexFormThreadingCatalog Read(OwnerContextStamp expected, CharacterWorkspaceId id, long revision)
    {
        CharacterComplexFormThreadingCatalog Unavailable() => new([], ["Save and reopen the current runner before reviewing complex-form setup."]);
        if (!expected.IsValid || revision <= 0 || owners.Capture() != expected || !owners.TryAcquire(expected, out var lease))
            return Unavailable();
        try
        {
            using (lease)
            {
            // Reuse the store's generic read-only retained-source callback. No
            // recovery lookup/execute or other mutation is invoked. This keeps
            // adopted Windows amendments inside their existing admission scope.
            if (store is ICharacterSr5NaturalRecoveryCurrentEnvironmentStore retained && retained.SupportsRetainedNaturalRecovery)
                return retained.ReadNaturalRecovery(owners, lease, id, sources, (saved, admitted, _, _) =>
                    saved.Id == id && saved.Document.RulesetId == "sr5"
                        && saved.ContentRevision == revision && saved.SavedRevision == revision
                        ? CharacterSheetDerivedQuery.ParseComplexFormThreading(saved, admitted) : Unavailable());
            var read = expected.Owner.IsLocalSingleUser ? store.Get(id) : store.Get(expected.Owner, id);
            if (!read.Success || read.Value is not { } saved || saved.Id != id || saved.Document.RulesetId != "sr5"
                || saved.ContentRevision != revision || saved.SavedRevision != revision)
                return Unavailable();
            var catalog = CharacterSheetDerivedQuery.ParseComplexFormThreading(saved, sources);
            var final = expected.Owner.IsLocalSingleUser ? store.Get(id) : store.Get(expected.Owner, id);
            return lease.Stamp == expected && owners.Capture() == expected && final.Success && final.Value is { } current
                && current.ContentRevision == revision && current.SavedRevision == revision
                && current.Document.Content == saved.Document.Content
                && current.Document.AuxiliaryStateDigest == saved.Document.AuxiliaryStateDigest
                ? catalog : Unavailable();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { return Unavailable(); }
    }
}
