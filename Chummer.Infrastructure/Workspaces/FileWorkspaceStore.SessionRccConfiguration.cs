using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    internal T WithSessionRccConfiguration<T>(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
        IOwnerContextLease lease, CharacterWorkspaceId id, ICharacterSourceDataResolver unboundSources,
        WorkspaceSessionPlayAuthorityResolver authority,
        Func<SessionPlayAuthority, CharacterCareerGearEquipmentCatalog, Action, T> apply)
    {
        void CheckOwner() => SessionPlayEncoding.Conflict(expected.IsValid && owners.Capture() == expected && lease.Stamp == expected, "session-owner-lease-changed");
        CheckOwner();
        if (!CareerGearEquipmentGuardsInstalled)
            throw new SessionPlayException(SessionPlayFailures.Unavailable("rcc-workspace-guards-unavailable"));
        string? path = TryGetPath(expected.Owner, id);
        if (path is null) throw new SessionPlayException(SessionPlayFailures.Unavailable("owner-workspace-unavailable"));
        using var operation = AcquireWorkspaceOperation(expected.Owner, path, recoverStaleTempFiles: false);
        var record = ReadPrivateRecord(path);
        // Do not repair/migrate a record or replace a missing retained current
        // closure with ambient source bytes at this new mechanical read boundary.
        if (!TryMaterializeRecord(record, out _, out _, out _, out bool migration) || migration
            || record.RetainedRuleSources is { CurrentEnvironment: null })
            throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-admission-unavailable"));
        var read = ReadGearWorkspaceUnderLease(expected.Owner, id, path, owners, lease, expected, out _, out var environment);
        using var current = environment;
        if (!read.Success || read.Value is not { } saved || HasPendingGearEquipment(saved))
            throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-admission-unavailable"));
        var resolver = current is null ? unboundSources : current.Capture.CreateCurrentEnvironmentResolution(
            current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint)?.Resolver
                ?? throw new SessionPlayException(SessionPlayFailures.Unavailable("session-current-source-resolution-unavailable"));
        string? environmentDigest = current is null ? null : SessionPlayEncoding.Digest(new {
            current.Capture.IntegrityDigest, current.Capture.EffectivePolicyDigest,
            current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint });
        CharacterCurrentRuleEnvironmentContext? imported = null;
        if (current is not null && CurrentCharacterRuleSourceSemantics.IsImportedPriorityCareerProfile5667(
                current.Execution.ExecutionProfile, current.Execution.ExecutionProfileFingerprint))
        {
            imported = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(saved,
                current.Capture, _retainedCharacterQueries!);
            if (imported is null || imported.SemanticsProfile != current.Execution.ExecutionProfile
                || imported.SemanticsFingerprint != current.Execution.ExecutionProfileFingerprint
                || !imported.VerifyRetainedArchive())
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-imported-current-context-unavailable"));
        }

        if (!TryReadGearCatalog(expected.Owner, saved, unboundSources, current, out var catalog, ReadContinuationSlotUnderLease(path)))
            throw new SessionPlayException(SessionPlayFailures.Unavailable("rcc-current-catalog-unavailable"));
        var play = authority.ResolveObserved5262(expected.Owner, id.Value, saved, resolver, true, environmentDigest, imported);
        void Validate()
        {
            if (imported is not null && !imported.VerifyRetainedArchive())
                throw new SessionPlayException(SessionPlayFailures.Unavailable("session-imported-current-context-changed"));
            current?.ValidateReadObservation(); CheckOwner();
        }
        Validate();
        return apply(play, catalog!, Validate);
    }
}
