using System.Globalization;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Infrastructure.Files;

public sealed partial class FileSessionLedgerStore
{
    private sealed partial class Transaction
    {
        public IReadOnlyList<SessionNaturalRecoveryStored> ReadNaturalRecoveries()
        {
            var files = ScopeFiles("*.recovery-intent.json").Order(StringComparer.Ordinal).ToArray();
            Require(files.Length <= SessionNaturalRecoveryRules.MaximumOperations, "recovery-capacity-invalid");
            foreach (string suffix in new[] { ".recovery-fence.json", ".recovery-ack.json", ".recovery-no-effect.json" })
                Conflict(ScopeFiles("*" + suffix).All(f => File.Exists(f.Replace(suffix, ".recovery-intent.json", StringComparison.Ordinal))), "recovery-orphan-ack");
            var origin = ReadOrigin(); var list = new List<SessionNaturalRecoveryStored>(); var ids = new HashSet<Guid>();
            for (int i = 0; i < files.Length; i++)
            {
                string prefix = (i + 1).ToString("D6", CultureInfo.InvariantCulture);
                Conflict(Path.GetFileName(files[i]) == prefix + ".recovery-intent.json", "recovery-sequence-gap");
                var intent = Read<SessionNaturalRecoveryIntent>(prefix + ".recovery-intent.json")!;
                SessionNaturalRecoveryRules.ValidateReview(intent.Review,
                    owner == OwnerScope.LocalSingleUser.NormalizedValue ? OwnerScope.LocalSingleUser : new OwnerScope(owner), character);
                Conflict(origin is not null && Digest(origin) == intent.Review.OriginDigest && origin.OverlayId == intent.Review.OverlayId
                    && ids.Add(intent.Command.Request.OperationId) && intent.Command == intent.Review.Recovery.Command with { ExplicitlyConfirmed = true }
                    && CharacterSr5NaturalRecoveryTransaction.ValidCommand(intent.Command), "recovery-origin-divergence");
                var fence = Read<SessionNaturalRecoveryReceipt>(prefix + ".recovery-fence.json");
                var receipt = Read<SessionNaturalRecoveryReceipt>(prefix + ".recovery-ack.json");
                var noEffect = Read<SessionNaturalRecoveryNoEffect>(prefix + ".recovery-no-effect.json");
                if (noEffect is not null)
                {
                    SessionNaturalRecoveryRules.ValidateNoEffect(noEffect, intent);
                    Conflict(fence is null && receipt is null, "recovery-no-effect-divergence");
                }
                if (fence is not null)
                {
                    SessionNaturalRecoveryRules.ValidateReceipt(fence, intent);
                    Conflict(fence.Operation.Activity.Phase == Sr5RecoveryPhase.RollUnresolved, "recovery-fence-invalid");
                }
                if (receipt is not null)
                {
                    SessionNaturalRecoveryRules.ValidateReceipt(receipt, intent);
                    // A legacy fence can precede a receipt. Atomic rolls have only the
                    // validated final receipt, and a fence alone is never a result.
                    Conflict(receipt.Operation.Activity.Phase != Sr5RecoveryPhase.RollUnresolved, "recovery-terminal-invalid");
                }
                Conflict(receipt is not null || noEffect is not null || i == files.Length - 1, "recovery-pending-predecessor");
                list.Add(new(i + 1, intent, fence, receipt) { NoEffect = noEffect });
            }
            return list;
        }
        public void ValidateNaturalRecovery(SessionNaturalRecoveryIntent intent)
        {
            var prospective = ValidateNaturalRecoveryIntent(intent);
            _ = ValidateWrite(prospective.File, intent, 0, false, recoveryAfter: prospective.Allowance);
        }
        public SessionNaturalRecoveryStored PrepareNaturalRecovery(SessionNaturalRecoveryIntent intent)
        {
            var prospective = ValidateNaturalRecoveryIntent(intent);
            Write(prospective.File, intent, 0, false, recoveryAfter: prospective.Allowance);
            return prospective.Stored;
        }
        private (SessionNaturalRecoveryStored Stored, string File, JournalAllowance Allowance)
            ValidateNaturalRecoveryIntent(SessionNaturalRecoveryIntent intent)
        {
            Conflict(ReadFocusContinuations7490().All(x => x.Receipt is not null
                && x.Intent.ExpectedReceipt.Command.Request.OperationId.ToString("D") != intent.Command.Request.OperationId.ToString("D")),
                "focus-continuation-requires-original-recovery");
            var list = ReadNaturalRecoveries(); string id = intent.Command.Request.OperationId.ToString("D");
            Conflict(list.All(x => x.IsTerminal && x.Intent.Command.Request.OperationId != intent.Command.Request.OperationId)
                && ReadConditionTransfers().All(x => x.Receipt is not null && x.Intent.Review.OperationId != id)
                && ReadOperations().All(x => x.Result is not null && x.Intent.OperationId != id), "recovery-pending-or-duplicate");
            Require(SessionNaturalRecoveryRules.HasOperationCapacity(list.Count, intent.Command.Request.Action),
                "recovery-capacity-reached");
            SessionNaturalRecoveryRules.ValidateReview(intent.Review,
                owner == OwnerScope.LocalSingleUser.NormalizedValue ? OwnerScope.LocalSingleUser : new OwnerScope(owner), character);
            // Recovery always has an existing origin/scope. Its preflight never
            // needs to allocate or reclaim a character directory.
            var origin = ReadOrigin();
            Conflict(origin is not null && Digest(origin) == intent.Review.OriginDigest, "recovery-origin-divergence");
            Conflict(intent.Command == intent.Review.Recovery.Command with { ExplicitlyConfirmed = true }
                && CharacterSr5NaturalRecoveryTransaction.ValidCommand(intent.Command), "recovery-origin-divergence");
            Require(JsonSerializer.SerializeToUtf8Bytes(intent, Json).Length <= MaximumRecoveryIntentPayloadBytes, "recovery-result-capacity");
            var stored = new SessionNaturalRecoveryStored(list.Count + 1L, intent, null, null);
            return (stored, stored.Ordinal.ToString("D6", CultureInfo.InvariantCulture) + ".recovery-intent.json",
                NaturalRecoveryAllowance(list.Append(stored).ToArray()));
        }
        public void AcknowledgeNaturalRecovery(SessionNaturalRecoveryStored original, SessionNaturalRecoveryReceipt receipt)
        {
            var rows = ReadNaturalRecoveries();
            var current = rows.SingleOrDefault(x => x.Ordinal == original.Ordinal);
            Conflict(current is not null && current.NoEffect is null && Digest(current.Intent) == Digest(original.Intent), "recovery-ack-divergence");
            SessionNaturalRecoveryRules.ValidateReceipt(receipt, original.Intent);
            bool fence = receipt.Operation.Activity.Phase == Sr5RecoveryPhase.RollUnresolved;
            var prior = fence ? current!.Unresolved : current!.Receipt;
            if (prior is not null) { Conflict(Digest(prior) == Digest(receipt), "recovery-original-result-changed"); return; }
            Conflict(current!.Receipt is null, "recovery-already-acknowledged");
            var acknowledged = fence ? current! with { Unresolved = receipt } : current! with { Receipt = receipt };
            Write(original.Ordinal.ToString("D6", CultureInfo.InvariantCulture) + (fence ? ".recovery-fence.json" : ".recovery-ack.json"), receipt, 0, false,
                recoveryAfter: NaturalRecoveryAllowance(rows.Select(x => x.Ordinal == original.Ordinal ? acknowledged : x).ToArray()));
        }
        public void ResolveNaturalRecoveryNoEffect(SessionNaturalRecoveryStored original, SessionNaturalRecoveryNoEffect result)
        {
            var rows = ReadNaturalRecoveries();
            var current = rows.SingleOrDefault(x => x.Ordinal == original.Ordinal);
            Conflict(current is not null && Digest(current.Intent) == Digest(original.Intent)
                && current.Receipt is null && current.Unresolved is null, "recovery-no-effect-divergence");
            SessionNaturalRecoveryRules.ValidateNoEffect(result, original.Intent);
            if (current!.NoEffect is { } prior)
            {
                Conflict(Digest(prior) == Digest(result), "recovery-original-result-changed");
                return;
            }
            Conflict(CanProveNoWriteAttempted, "recovery-journal-publication-unresolved");
            Write(original.Ordinal.ToString("D6", CultureInfo.InvariantCulture) + ".recovery-no-effect.json", result, 0, false,
                recoveryAfter: NaturalRecoveryAllowance(rows.Select(x => x.Ordinal == original.Ordinal ? x with { NoEffect = result } : x).ToArray()));
            Conflict(Digest(ReadNaturalRecoveries().Single(x => x.Ordinal == original.Ordinal).NoEffect) == Digest(result),
                "recovery-no-effect-readback-changed");
        }
        private Dictionary<string, JournalAllowance> RecoveryReservations(IEnumerable<string> files)
        {
            var reservations = new Dictionary<string, JournalAllowance>(StringComparer.Ordinal);
            foreach (string directory in files.Where(f => f.EndsWith(".recovery-intent.json", StringComparison.Ordinal))
                .Select(f => Path.GetDirectoryName(f)!).Distinct(StringComparer.Ordinal))
            {
                // Reopen every affected scope through the normal envelope, identity,
                // sequence and receipt validators. An ack filename alone frees nothing.
                using var reader = new Transaction(root, directory, "", "", writable: false);
                var origin = reader.Read<SessionPlayOrigin>("origin.json");
                Conflict(origin is not null, "recovery-origin-divergence");
                var binding = origin!.Authority.Binding;
                string expected = Path.Combine(root, Hash(JsonSerializer.Serialize(new[] { binding.OwnerId, binding.Version.CharacterId }, Json)));
                Conflict(directory == expected, "recovery-scope-divergence");
                using var validated = new Transaction(root, directory, binding.OwnerId, binding.Version.CharacterId, writable: false);
                reservations.Add(directory, NaturalRecoveryAllowance(validated.ReadNaturalRecoveries()));
            }
            return reservations;
        }
    }
}
