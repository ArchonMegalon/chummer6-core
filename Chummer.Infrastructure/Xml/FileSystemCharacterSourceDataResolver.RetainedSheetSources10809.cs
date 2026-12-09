using Chummer.Application.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class RuleSourceAccounting
    {
        internal (string? Profile, string? Fingerprint) SheetSourceSemantics10809
            => (currentEnvironmentProfile, currentEnvironmentFingerprint);
    }

    private sealed partial class SourceDataContext
    {
        private sealed record SheetSourceKey10809(string Kind, string Identity, bool Grade,
            bool Sourcebooks, string? Profile, string? Fingerprint);
        private readonly int sheetSourceThread10809 = Environment.CurrentManagedThreadId;
        private readonly Dictionary<SheetSourceKey10809, CharacterSheetOwnerSource> sheetSources10809 = new();
        private long sheetSourceBytes10809;

        // The policy inventory is identical for every source row of this one
        // private immutable character/source context. Retain only its computed
        // digest, with exactly the same admission as the existing row cache.
        // Source-file/custom-data reads, enabled-book checks and row resolution
        // still run for each receipt; live and temporary policy contexts stay cold.
        private (SheetSourceKey10809 Key, string Digest)? sheetPolicyDigest10816;

        private bool TryResolveRetainedSheetPolicyDigest10816(out string digest)
        {
            digest = string.Empty;
            var key = RetainedSheetPolicyKey1935();
            if (key is not null && sheetPolicyDigest10816 is { } cached && cached.Key == key
                && key == RetainedSheetPolicyKey1935())
            {
                digest = cached.Digest;
                return true;
            }
            if (!TryResolveCreationEffectivePolicy(out var policy) || policy is null) return false;
            digest = policy.PolicyDigest;
            if (key is not null && key == RetainedSheetPolicyKey1935())
                sheetPolicyDigest10816 = (key, digest);
            return true;
        }

        // Current policy inventory is deterministic only inside the concrete
        // retained evaluation. Its existing key checks the complete current
        // binding, exact source/capture/query ownership, grammar, thread and
        // temporary-policy exclusions before and after each digest reuse. Keep
        // every source-row lookup and receipt comparison on the ordinary path.
        private SheetSourceKey10809? RetainedSheetPolicyKey1935()
            => _sourceInputs.Accounting is { CurrentSourceSemantics: true }
                ? RetainedCatalogKey1833("policy-inventory")
                : RetainedSheetSourceKey10809("policy-inventory", string.Empty, false);

        private SheetSourceKey10809? RetainedSheetSourceKey10809(string kind, string identity, bool grade)
        {
            // Only this concrete context's immutable archive and private character
            // can reuse a source-row calculation. Live/public sources stay cold.
            // Temporary catalog/legacy reads and standalone profiles stay cold too.
            if (Environment.CurrentManagedThreadId != sheetSourceThread10809
                || !_sourceInputs.HasImmutableRetainedInputs7956 || _readingSourcebooks800
                || _sourceInputs.Accounting is not { CurrentSourceSemantics: false }
                || UsesLegacyQualityKnowledgePolicy6530 || _sourceInputs.StandaloneSettings5691 is not null
                || !_sourceInputs.TryAdmitReuse(_catalog)) return null;
            var semantics = _sourceInputs.Accounting?.SheetSourceSemantics10809 ?? default;
            return new(kind, identity, grade, _sourceInputs.Sourcebooks800, semantics.Profile, semantics.Fingerprint);
        }

        private bool TryReadRetainedSheetSource10809(SheetSourceKey10809 key, out CharacterSheetOwnerSource? source)
        {
            source = null;
            if (!sheetSources10809.TryGetValue(key, out var value)
                || key != RetainedSheetSourceKey10809(key.Kind, key.Identity, key.Grade)) return false;
            // This sealed record contains strings and a Guid only. No mutable
            // source tree, compiler report, sheet, campaign or save authority is retained.
            source = value;
            return true;
        }

        private void RetainSheetSource10809(SheetSourceKey10809? key, CharacterSheetOwnerSource? source)
        {
            if (key is null || source is null || sheetSources10809.Count >= 64
                || sheetSources10809.ContainsKey(key)
                || key != RetainedSheetSourceKey10809(key.Kind, key.Identity, key.Grade)) return;
            long bytes = 2L * (source.Kind.Length + source.Name.Length + source.SourceBook.Length
                + source.SourceXml.Length + source.CatalogDigest.Length + source.CustomDataDigest.Length
                + source.ProfileDigest.Length + source.PolicyDigest.Length + key.Identity.Length);
            if (bytes > 2 * 1024 * 1024 - sheetSourceBytes10809) return;
            sheetSources10809.Add(key, source);
            sheetSourceBytes10809 += bytes;
        }
    }
}
