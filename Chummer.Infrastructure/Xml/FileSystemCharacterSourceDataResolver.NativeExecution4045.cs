using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using P = Chummer.Application.Characters.CharacterCreationSourcebookSelectionProjection;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class RuleSourceAccounting
    {
        // Private, immutable projection from the original selected-sourcebook
        // factory. Compatibility metadata and diagnostics are never rewritten.
        private readonly P.Result? nativeSourcebookProjection4045;

        private RuleSourceAccounting(RetainedCharacterRuleSourceInputs inputs, string captureDigest,
            bool sourcebooks800, string? sourceExecutionSchema, P.Result? nativeProjection4045)
            : this(inputs, captureDigest, sourcebooks800, sourceExecutionSchema)
        {
            nativeSourcebookProjection4045 = nativeProjection4045;
        }

        private bool HasNativeLifestyleInputs4045
            => inputs.CompatibilityProfile is null || nativeSourcebookProjection4045 is not null;

        internal bool MatchesRetainedNativeExecution4045(RetainedCharacterRuleSourceInputs expectedInputs,
            string expectedDigest)
            => ReferenceEquals(inputs, expectedInputs) && captureDigest == expectedDigest
                && sourcebookSelection800
                && resolver._creationSourceExecutionSchema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                && nativeSourcebookProjection4045 is { } projection
                && projection.Binding.RuleSourceCaptureDigest == expectedDigest;

        internal bool HasRetainedNativeEssenceLifestyle4110(SourceDataContext context,
            CharacterCreationEssenceInvocation1222 invocation)
            => invocation.RequestDigest == nativeLifestyleCompleteRequest4018
                && invocation.CaptureDigest == captureDigest
                && invocation.CapturePolicyDigest == inputs.PolicyDigest
                && invocation.OriginalXml == inputs.CharacterXml
                && invocation.ProfileId == inputs.ProfileId
                && HasRetainedNativeLifestyle4018(context)
                && context.HasPinnedNativeLifestyleCatalog4045();

        internal static CharacterCreationRuleSourceResolution? CreateNativeExecution4045(
            RetainedCharacterRuleSourceInputs inputs, string digest,
            CharacterCreationSourcebookSelectionAuthority authority, string? schema, P.Result projection,
            FrozenSourcebookExecution11202? frozenExecution = null)
        {
            if (schema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                || inputs.CompatibilityProfile is not (Chummer5aLegacyImportCompatibility.ProfileV2
                    or Chummer5aLegacyImportCompatibility.ProfileV3)
                || !inputs.IsPortable || inputs.ProfileId != NativeSr5CreationProfiles.Priority
                || inputs.SelectionInputs.Count != 1 || inputs.Catalog.Overlays.Any(pack => pack.Enabled)
                || !RetainedCharacterRuleSourceInputs.HasVehicleWorkshopRecipe2330(inputs.DependencyRecipe1244)
                || inputs.CompatibilityDiagnostics.Count == 0
                || inputs.CompatibilityDiagnostics.Any(row => row.Severity != RulePackResolutionSeverityLevels.Warning
                    || row.MessageKey is not ("chummer5a-import.selected-effects-unverified"
                        or "chummer5a-import.amend-semantics-unverified"))) return null;
            if (frozenExecution is not null
                ? !frozenExecution.MatchesNativeCapture4045(inputs, digest, authority, projection)
                : projection.Binding.RuleSourceCaptureDigest != digest) return null;

            // Validate on a disposable reader so the returned accounting is
            // untouched when Application enables the actual Complete request.
            var probe = new RuleSourceAccounting(inputs, digest, sourcebooks800: true, sourceExecutionSchema: schema);
            using (var operation = probe.resolver.CreateOperationScope())
            {
                if (operation.TryCreateContext(inputs.CharacterXml) is not SourceDataContext context) return null;
                using var read = context.SourceInputs.Enter();
                if (!context.SourceInputs.HasImmutableRetainedInputs7956
                    || !context.MatchesNativeLifestyleSelection4018(inputs)
                    || !context.HasPinnedNativeLifestyleCatalog4045()
                    || !context.TryResolveCreationEffectivePolicy(out var policy) || policy?.PolicyDigest != inputs.PolicyDigest
                    || context.SourcebookAuthority800() != authority
                    || CharacterCreationFinalizationDigest.Compute(context.ProjectSourcebooks800(projection.Binding))
                        != CharacterCreationFinalizationDigest.Compute(projection)
                    || context.SourceInputs.HasSourceDrift) return null;
                // The full original replay above remains mandatory. Only the
                // proven frozen carrier change can rebuild the capture binding;
                // the kernel recomputes both dependent digests from retained inputs.
                if (projection.Binding.RuleSourceCaptureDigest != digest)
                {
                    var rebound = context.ProjectSourcebooks800(
                        projection.Binding with { RuleSourceCaptureDigest = digest });
                    if (frozenExecution is null || !frozenExecution.MatchesProjection(rebound)) return null;
                    projection = rebound;
                }
                if (context.SourceInputs.HasSourceDrift) return null;
            }
            return new RuleSourceAccounting(inputs, digest, sourcebooks800: true, sourceExecutionSchema: schema,
                nativeProjection4045: projection);
        }

        internal ICharacterSourceDataResolver? CreateFrozenCompiledGraphRead4148(FrozenNativeResolution4148 owner,
            CharacterCreationCompiledGraphRead invocation)
            => owner.IsActiveFor(this) ? CreateCompiledGraphReadForOwner(owner, invocation) : null;

        private bool MatchesNativeSourcebookProjection4045(SourceDataContext context,
            CharacterCreationCompletionReviewRequest request, P.Result result)
        {
            if (nativeSourcebookProjection4045 is not { } expected) return true;
            // The probe's request/snapshot bindings necessarily differ. All
            // source bindings and every projected book/decision must still match
            // at consumption, in addition to the ordinary live request binding.
            // This preserves the prior sourcebooks-only use; native lifestyle
            // consumption separately requires the actual Complete opt-in.
            return request.RuleSourceExecutionSchema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                && request.RuleSourceCaptureDigest == captureDigest
                && ReferenceEquals(context.SourceInputs.Accounting, this)
                && context.SourceInputs.HasImmutableRetainedInputs7956
                && context.MatchesNativeLifestyleSelection4018(inputs) && context.HasPinnedNativeLifestyleCatalog4045()
                && result.Schema == expected.Schema
                && result.Binding.ProfileInputsDigest == expected.Binding.ProfileInputsDigest
                && result.Binding.BooksInputsDigest == expected.Binding.BooksInputsDigest
                && result.Binding.RuleSourceCaptureDigest == expected.Binding.RuleSourceCaptureDigest
                && result.CatalogueInputsDigest == expected.CatalogueInputsDigest
                && result.CatalogueXmlDigest == expected.CatalogueXmlDigest
                && CharacterCreationFinalizationDigest.Compute(result.EnabledBooks)
                    == CharacterCreationFinalizationDigest.Compute(expected.EnabledBooks)
                && CharacterCreationFinalizationDigest.Compute(result.Scopes)
                    == CharacterCreationFinalizationDigest.Compute(expected.Scopes)
                && !context.SourceInputs.HasSourceDrift;
        }
    }

    private sealed partial class SourceDataContext
    {
        // Essence runs before the completed lifestyle scope. Re-execute the
        // pinned package's real merger here, without minting a source-scope or
        // amendment-completion receipt. The immutable digest is consumed only
        // inside this invocation's ordinary Essence execution receipt.
        private bool TryExecuteNativeEssenceLifestyle4110(CharacterCreationEssenceInvocation1222 invocation,
            CharacterCreationEffectivePolicyContext policy, CharacterCreationPolicySource source,
            XElement stock, out NativeLifestyleMerge4017? observed)
        {
            observed = null;
            try
            {
                using var read = _sourceInputs.Enter();
                if (source.SourceId != "lifestyles" || source.Kind != CharacterCreationPolicySourceKind.Rules
                    || _sourceInputs.Accounting is not { } accounting
                    || !accounting.HasRetainedNativeEssenceLifestyle4110(this, invocation)
                    || _sourceInputs.CreationSourceExecutionSchema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                    || policy.PolicyDigest != invocation.CapturePolicyDigest
                    || policy.ProfileInputsDigest != invocation.ProfileDigest
                    || !HasLifestyleMechanics2684 || !CreationEnvelope718(stock, "lifestyles")) return false;

                var amendments = policy.Sources.Where(row => row.Kind != CharacterCreationPolicySourceKind.Rules).ToArray();
                var rules = policy.Sources.Where(row => row.Kind == CharacterCreationPolicySourceKind.Rules
                    && row.SourceId == "lifestyles").ToArray();
                if (amendments is not [var amendment] || amendment.Kind != CharacterCreationPolicySourceKind.SelectedAmend
                    || amendment.Order != 0 || amendment.SourceId != "amend"
                    || !CharacterCreationFinalizationDigest.IsCanonical(amendment.ContentDigest)
                    || rules is not [var rule] || rule != source
                    || !CharacterCreationFinalizationDigest.IsCanonical(rule.ContentDigest)) return false;

                // HasRetainedNativeLifestyle4018 re-enters the ordered profile
                // selector and validates the manifest, exact recursive inventory
                // and both pinned package byte hashes through retained custody.
                var directory = _customDirectories[0];
                var files = EnumerateSourceFiles(directory.Path, "*", SearchOption.AllDirectories)
                    .OrderBy(path => Path.GetRelativePath(directory.Path, path), StringComparer.Ordinal).ToArray();
                if (!files.Select(path => Path.GetRelativePath(directory.Path, path).Replace('\\', '/'))
                    .SequenceEqual(new[] { "amend_lifestyles.xml", "manifest.xml" }, StringComparer.Ordinal)) return false;
                var inventory = files.Select(path =>
                {
                    var fragment = _sourceInputs.DescribeCurrentCatalogFragment7644(path);
                    return new { File = Path.GetFileName(path), fragment.Identity, fragment.Digest };
                }).ToArray();
                if (!TryLoadXml(files[0], out var package) || package?.Root is not { } packageRoot
                    || stock.Elements("qualities").Elements("quality")
                        .Where(row => ReadValue(row, "id") == NativeLifestyleQuality4017).ToArray() is not [var original])
                    return false;

                var trace = new NativeLifestyleTrace4017(_sourceInputs);
                XElement? actual;
                var previous = ActiveNativeLifestyleTrace4017.Value;
                try
                {
                    if (previous is not null) return false;
                    ActiveNativeLifestyleTrace4017.Value = trace;
                    if (!TryResolveTarget("lifestyles.xml", ["qualities"], "quality", NativeLifestyleQuality4017,
                            string.Empty, out actual) || actual is null) return false;
                }
                finally { ActiveNativeLifestyleTrace4017.Value = previous; }
                if (!trace.Verify(packageRoot, original, actual)) return false;

                var stitched = new XElement(stock);
                stitched.Element("qualities")!.Elements("quality")
                    .Single(row => ReadValue(row, "id") == NativeLifestyleQuality4017).ReplaceWith(new XElement(actual));
                foreach (var group in new[] { ("lifestyles", "lifestyle"), ("qualities", "quality"),
                    ("comforts", "comfort"), ("neighborhoods", "neighborhood"), ("securities", "security") })
                {
                    if (!TryEnumerateTargets("lifestyles.xml", [group.Item1], group.Item2, out var resolved)
                        || !stitched.Element(group.Item1)!.Elements().Select(Xml4017).Order(StringComparer.Ordinal)
                            .SequenceEqual(resolved.Select(Xml4017).Order(StringComparer.Ordinal), StringComparer.Ordinal)) return false;
                }
                if (_sourceInputs.HasSourceDrift || !CreationEnvelope718(stitched, "lifestyles")) return false;
                observed = new(stitched, rule, amendment, CharacterCreationFinalizationDigest.Compute(new
                {
                    Operation = "resolve-native-priority-essence-lifestyle4110",
                    invocation.CaptureDigest, invocation.CapturePolicyDigest, invocation.PolicyDigest,
                    invocation.ProfileId, invocation.ProfileDigest, invocation.RequestDigest, invocation.InputsDigest,
                    invocation.OwnerRevisionDigest, invocation.GraphDigest,
                    Settings = NativeSettingsDigest4017, Stock = NativeLifestylesDigest4017,
                    ManifestId = directory.ManifestId, Version = string.Join('.', directory.Version.Parts),
                    Inventory = inventory, Rules = rule, Amendment = amendment, Operations = trace.Operations,
                    EffectiveXml = Xml4017(stitched)
                }));
                return true;
            }
            catch (Exception error) when (NativeLifestyleRejection4017(error)) { return false; }
        }

        internal bool HasPinnedNativeLifestyleCatalog4045()
        {
            using var read = _sourceInputs.Enter();
            return _sourceInputs.DescribeCurrentCatalogFragment7644(Path.Combine(_catalog.BaseDataPath, SettingsFile)).Digest
                    == NativeSettingsDigest4017
                && _sourceInputs.DescribeCurrentCatalogFragment7644(Path.Combine(_catalog.BaseDataPath, "lifestyles.xml")).Digest
                    == NativeLifestylesDigest4017
                && !_sourceInputs.HasSourceDrift;
        }
    }
}
