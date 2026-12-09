using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class RuleSourceAccounting
    {
        private CharacterCreationPrerequisiteDraft? retainedPrerequisite;
        internal bool UsePrePurchaseInputs { get; private set; }

        public override bool EnablePrePurchaseInputReconstruction()
        {
            if (currentInterpretationLocked || CurrentSourceSemantics || CapturePurchases
                || retainedPrerequisite is not null || UsePrePurchaseInputs) return false;
            UsePrePurchaseInputs = true;
            return true;
        }

        public override bool BindRetainedPrerequisite(CharacterCreationPrerequisiteDraft prerequisite)
        {
            if (currentInterpretationLocked || CurrentSourceSemantics || CapturePurchases || retainedPrerequisite is not null)
                return false;
            // Resolve from this capture's frozen bytes, never from a caller's
            // serialized authority. Only the exact historical catalog can match.
            var context = resolver.TryCreateContext(inputs.CharacterXml);
            if (context is null || !context.TryResolveCreationPrerequisiteAuthority(out var current)
                || !current.IsAuthoritative || current.Blockers.Count != 0
                || current.AuthorityDigest != CharacterCreationPrerequisiteAuthorityDigest.Compute(current)
                || prerequisite.AuthorityDigest != current.AuthorityDigest
                    && !CharacterCreationPriorityAuthorityCompatibility.MatchesLegacyPendingDraftAuthority(prerequisite, current))
                return false;
            retainedPrerequisite = JsonSerializer.Deserialize<CharacterCreationPrerequisiteDraft>(
                JsonSerializer.SerializeToUtf8Bytes(prerequisite))!;
            // An interpretation selected for historical replay cannot later be
            // activated as a current rule environment on this resolution.
            currentInterpretationLocked = true;
            return true;
        }

        internal bool TryApplyRetainedPrerequisite(ref CharacterCreationPrerequisiteAuthority authority)
        {
            if (retainedPrerequisite is null || retainedPrerequisite.AuthorityDigest == authority.AuthorityDigest)
                return true;
            if (!CharacterCreationPriorityAuthorityCompatibility.TryReconstructLegacyPendingDraftAuthority(
                    retainedPrerequisite, authority, out var historical)) return false;
            authority = historical!;
            return true;
        }
    }
}
