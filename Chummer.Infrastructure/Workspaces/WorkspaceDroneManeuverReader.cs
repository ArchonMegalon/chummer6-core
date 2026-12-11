using System.Xml.Linq;
using System.Text.Json;
using System.Threading;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Infrastructure.Workspaces;

public sealed class WorkspaceDroneManeuverReader(IWorkspaceStore store, IOwnerContextAccessor owners,
    ICharacterCareerGearEquipmentService equipment, DurableSessionPlayService play) : ISessionDroneManeuverReader
{
    public SessionDroneManeuverReview Review(OwnerContextStamp owner, CharacterCareerGearEquipmentBinding expected,
        SessionDroneManeuverSelection selection, SessionOverlaySnapshot snapshot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (store is not FileWorkspaceStore files || !CharacterCareerGearEquipmentTransaction.MatchesOwner(owner.Owner, expected))
            throw new InvalidOperationException("Current owned-source evidence is unavailable.");
        var catalog = equipment.Read(owner, expected.WorkspaceId, token).Catalog;
        if (catalog is null || !CharacterCareerGearEquipmentTransaction.Same(catalog.Binding, expected))
            throw new InvalidOperationException("Reload the saved drone equipment.");
        if (owners is not IOwnerContextLeaseAccessor accessor || !accessor.TryAcquire(owner, out var lease)
            || lease is null)
            throw new InvalidOperationException("The original owner is unavailable. Reopen Play.");
        SessionApiResult<SessionDashboardProjection> live;
        using (lease)
            live = play.WithOwnerLease(accessor, owner, lease).GetCharacterProjection(owner.Owner, expected.WorkspaceId.Value);
        if (live.Failure is not null || live.Payload?.Overlay is not { } current
            || current.OverlayId != snapshot.OverlayId || current.BaseCharacterVersion != snapshot.BaseCharacterVersion
            || current.Play?.ReplicaCursor != snapshot.Play?.ReplicaCursor || current.Play is null)
            throw new InvalidOperationException("Reload current Play before reviewing Maneuvering.");
        return files.WithCurrentRuleEnvironment(owners, owner, expected.WorkspaceId, (saved, resolver) =>
        {
            if (saved.ContentRevision != expected.ContentRevision || saved.SavedRevision != expected.SavedRevision
                || saved.ContentRevision != saved.SavedRevision || saved.LocalHistory?.IncarnationId != expected.IncarnationId
                || saved.Document.RulesetId != "sr5"
                || saved.Document.AuxiliaryStateDigest != expected.AuxiliaryDigest
                || CharacterCareerGearEquipmentTransaction.Hash(JsonSerializer.Serialize(new
                { saved.Document.Format, saved.Document.RulesetId, saved.Document.SchemaVersion, saved.Document.PayloadKind,
                    PayloadDigest = CharacterCareerGearEquipmentTransaction.Hash(saved.Document.Content) })) != expected.SourceDigest
                || current.BaseCharacterVersion.VersionId != saved.SavedRevision.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new InvalidOperationException("The saved runner changed. Reload Play.");
            var basis = CharacterDroneManeuverBasisQuery.Review("sr5", saved.Document.Content, resolver, selection.Basis);
            string? blocker = basis.Blocker;
            var admittedDrone = catalog.Autosofts?.Drones.SingleOrDefault(d => d.Id == selection.Basis.DroneId);
            var admittedCopy = selection.Basis.ConsoleId is { } consoleId
                ? catalog.Autosofts?.Consoles?.SingleOrDefault(c => c.Id == consoleId)?.Copies.SingleOrDefault(p => p.Id == selection.Basis.ProgramId)
                : admittedDrone?.Assigned.SingleOrDefault(p => p.Id == selection.Basis.ProgramId);
            if (basis.CanQuote && (basis.DroneFingerprint != admittedDrone?.Fingerprint
                || basis.ProgramFingerprint != admittedCopy?.Fingerprint))
                blocker ??= "Current equipment and retained rule evidence disagree. Reload the drone loadout.";
            // The existing budget service's major/minor rules are SR6. No SR5 combat
            // allowance is invented. This is a regular test outside initiative only.
            // The durable reducer uses null for inactive tracking, including an explicit
            // departure after combat. A score of zero remains active; history is retained.
            if (!selection.OutsideInitiative || current.Play.InitiativeScore is not null)
                blocker ??= "Combat turns require a supported drone action budget. Use this regular test outside initiative.";
            if (current.Play.MechanicalEffects?.Instances.Any(e => e.Active) == true
                || current.Play.ElementalEffects?.Effects.Count > 0
                || live.Payload.ElementalEffects?.Effects.Count > 0
                || current.Play.History.Any(e => e.EventType == SessionEventTypes.EffectAdd))
                blocker ??= "Resolve active or annotated effects before this clear-conditions Maneuvering test.";
            SessionRccConfigurationState? shared = null;
            if (selection.Basis.ConsoleId is not null)
            {
                var (state, reason) = ReviewSharedConfiguration(catalog, selection, current);
                blocker ??= reason;
                if (admittedCopy?.Equipped != true)
                    blocker ??= "Equip the saved RCC Maneuvering copy before reviewing this test.";
                if (blocker is null) shared = state;
            }
            else
            {
                if (!selection.RunLocallyAlone)
                    blocker ??= "Explicitly run this installed Maneuvering copy alone, with all other local programs stopped and no RCC sharing.";
                if (current.Play.RccConfiguration?.Configurations.Any(c => c.Selection.ConnectedDroneIds.Contains(selection.Basis.DroneId)) == true)
                    blocker ??= "This drone has a committed RCC connection. Reconcile that setup before using local Maneuvering.";
                var xml = XElement.Parse(saved.Document.Content);
                var drone = xml.Elements("vehicles").Elements("vehicle").SingleOrDefault(v => (string?)v.Element("guid") == selection.Basis.DroneId.ToString("D"));
                var copy = drone?.Elements("gears").Elements("gear").SingleOrDefault(g => (string?)g.Element("guid") == selection.Basis.ProgramId.ToString("D"));
                if (copy is null || !bool.TryParse((string?)copy.Element("equipped"), out bool equipped) || !equipped)
                    blocker ??= "This installed local Maneuvering copy is not saved as equipped. Prepare an equipped copy before rolling.";
                if (basis.Maneuvering > basis.Pilot)
                    blocker ??= "The local autosoft rating exceeds this drone's Pilot.";
                // One active local program fits ceil(Pilot / 2), with rating <= Pilot.
                // Installed/equipped copies do not assert running state for a shared test.
            }
            return new SessionDroneManeuverReview(expected, selection, basis, current.OverlayId, current.Play.ReplicaCursor, blocker)
                { RccConfiguration = shared };
        }, token);
    }

    private static (SessionRccConfigurationState? State, string? Blocker) ReviewSharedConfiguration(
        CharacterCareerGearEquipmentCatalog catalog, SessionDroneManeuverSelection selection, SessionOverlaySnapshot current)
    {
        if (selection.RunLocallyAlone)
            return (null, "Choose the saved RCC as the only program source; local and shared programs cannot run together.");
        var projection = current.Play?.RccConfiguration;
        var states = projection?.Configurations.Where(c => c.Selection.ConsoleId == selection.Basis.ConsoleId).Take(2).ToArray();
        if (states is not { Length: 1 } || projection is null)
            return (null, "Confirm this RCC configuration in Before Run first.");
        var state = states[0];
        if (state.Selection.DroneId != selection.Basis.DroneId
            || !state.Selection.ConnectedDroneIds.Contains(selection.Basis.DroneId)
            || !state.Selection.RunningAutosofts.Any(p => p.ProgramId == selection.Basis.ProgramId && p.WeaponId is null)
            || state.Selection.LocalProgramIds.Count != 0
            || projection.Configurations.Any(c => c.Selection.ConsoleId != state.Selection.ConsoleId
                && c.Selection.ConnectedDroneIds.Contains(selection.Basis.DroneId)))
            return (null, "This drone and Maneuvering copy are not active together in the saved RCC sharing setup.");
        // Reuse the complete source-bound roster/capacity quote. An installed copy,
        // RCC slots or a caller declaration cannot substitute for committed sharing.
        var quote = CharacterRccConfigurationQuery.Review(current.BaseCharacterVersion.RulesetId, catalog, new(state.Parent, state.Selection));
        if (!quote.CanConfigure || quote.QuoteDigest != state.QuoteDigest
            || SessionPlayEncoding.Digest(state with { Digest = "" }) != state.Digest
            || projection.Actions.Count(a => a.EventId == state.EventId && a.ActorId == catalog.Binding.OwnerId) != 1)
            return (null, "The saved RCC configuration or its source evidence changed. Review the current setup in Before Run.");
        return (state, null);
    }
}
