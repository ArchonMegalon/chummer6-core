using System.Text;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Contracts.Characters;
using P = Chummer.Application.Characters.CharacterCreationSourcebookSelectionProjection;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private bool _sourcebooks800;
    private static readonly byte[] SourcebookEnvelope800 = Encoding.ASCII.GetBytes("CHMR-SOURCEBOOKS-800\0");

    // Only the owner/history/current-environment admitted, synchronous frozen
    // operation can mint this evidence. It is never serialized as authority.
    [ThreadStatic] private static FrozenSourcebookExecution11202? _frozenSourcebookExecution11202;

    internal static IDisposable? BeginFrozenSourcebookExecution11202(CharacterCreationRuleSourceCapture capture,
        string profile, string fingerprint, string schema, out string? blocker)
    {
        blocker = null;
        if (capture is not RuleSourceCapture retained || retained.CompatibilityProfile is null) return null;
        if (!retained.HasSourcebookRecipe11202)
        {
            blocker = "creation-sourcebooks-reexport-required";
            return null;
        }
        if (schema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
            && !RetainedCharacterRuleSourceInputs.HasVehicleWorkshopRecipe2330(
                retained.SourcebookExecutionInputs11202.DependencyRecipe1244))
        {
            blocker = "creation-vehicles-reexport-required";
            return null;
        }
        if (retained.HasCompatibilityExecution11202) return null;
        blocker = "creation-sourcebooks-execution-authority-required";
        if (schema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4) return null;
        try
        {
            var inputs = retained.SourcebookExecutionInputs11202;
            if (CharacterRetainedSettingsFile.IsFileSelector(inputs.ProfileId)
                || !VerifySourcebookInputs800(inputs, out var authority, out var payload)) return null;
            var historical = ProjectFrozenSourcebooks11202(inputs, capture.IntegrityDigest, authority!, null, null);
            var current = ProjectFrozenSourcebooks11202(inputs, capture.IntegrityDigest, authority!, profile, fingerprint);
            // Complete per-domain equivalence, including catalogue, profile book
            // list, every source-bearing row, filtering exceptions and eligibility.
            // A changed/unsupported current interpretation must keep its refusal.
            if (historical is null || current is null
                || CharacterCreationFinalizationDigest.Compute(historical)
                    != CharacterCreationFinalizationDigest.Compute(current)) return null;
            var execution = new FrozenSourcebookExecution11202(
                RetainedCharacterRuleSourceInputs.Digest(payload!), authority!, current);
            _frozenSourcebookExecution11202 = execution;
            blocker = null;
            return execution;
        }
        catch (Exception error) when (IsCaptureRejection(error)) { return null; }
    }

    private static P.Result? ProjectFrozenSourcebooks11202(RetainedCharacterRuleSourceInputs inputs,
        string captureDigest, CharacterCreationSourcebookSelectionAuthority authority,
        string? profile, string? fingerprint)
    {
        var accounting = new RuleSourceAccounting(inputs, captureDigest, sourcebooks800: true,
            sourceExecutionSchema: CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4);
        if (profile is not null && !accounting.EnableCurrentEnvironmentSourceSemantics(profile, fingerprint!)) return null;
        using var operation = ((ICharacterSourceDataResolverOperationScopeFactory)accounting.Resolver).CreateOperationScope();
        if (operation.TryCreateContext(inputs.CharacterXml) is not SourceDataContext context
            || !context.MatchesRetainedSelection(inputs)
            || !context.TryResolveCreationEffectivePolicy(out var policy) || policy?.PolicyDigest != inputs.PolicyDigest)
            return null;
        string probe = CharacterCreationFinalizationDigest.Compute("frozen-sourcebook-execution11202");
        var result = context.ProjectSourcebooks800(new(probe, policy.ProfileInputsDigest,
            policy.BooksInputsDigest!, captureDigest, probe));
        return context.SourcebookAuthority800() == authority ? result : null;
    }

    private sealed class FrozenSourcebookExecution11202(string payloadDigest,
        CharacterCreationSourcebookSelectionAuthority authority, P.Result projection) : IDisposable
    {
        private readonly FrozenSourcebookExecution11202? previous = _frozenSourcebookExecution11202;
        private bool retired;
        internal bool IsActive => !retired && ReferenceEquals(_frozenSourcebookExecution11202, this);
        internal bool Matches(ReadOnlySpan<byte> payload, CharacterCreationSourcebookSelectionAuthority selection)
            => IsActive && payloadDigest == RetainedCharacterRuleSourceInputs.Digest(payload) && authority == selection;
        internal bool MatchesNativeCapture4045(RetainedCharacterRuleSourceInputs inputs, string digest,
            CharacterCreationSourcebookSelectionAuthority selection, P.Result expected)
        {
            if (!IsActive || !ReferenceEquals(projection, expected)
                || projection.Binding.RuleSourceCaptureDigest != payloadDigest) return false;
            byte[] payload = inputs.Export();
            if (!Matches(payload, selection)
                || payload.Length > RetainedCharacterRuleSourceInputs.MaximumArchiveBytes - SourcebookEnvelope800.Length)
                return false;
            // Only the exact retained payload gaining the sourcebook carrier may
            // change this binding. An active grant does not authorize other digests.
            var archive = new byte[payload.Length + SourcebookEnvelope800.Length];
            SourcebookEnvelope800.CopyTo(archive, 0);
            payload.CopyTo(archive.AsSpan(SourcebookEnvelope800.Length));
            return digest == RetainedCharacterRuleSourceInputs.Digest(archive);
        }
        internal CharacterCreationRuleSourceResolution? CreateResolution(RetainedCharacterRuleSourceInputs inputs,
            string digest, string? schema)
        {
            if (!IsActive || schema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4) return null;
            try
            {
                // Replay the original projection in full before the native
                // factory rebuilds its binding and dependent digests together.
                if (RuleSourceAccounting.CreateNativeExecution4045(inputs, digest, authority, schema, projection, this)
                    is RuleSourceAccounting native)
                    return new FrozenNativeResolution4148(this, native);
            }
            catch (Exception error) when (IsCaptureRejection(error)) { }
            // Ineligible inputs retain exactly the existing sourcebooks-only
            // execution. Import warnings alone cannot grant Complete accounting.
            return new FrozenSourcebookResolution11202(this,
                new RuleSourceAccounting(inputs, digest, sourcebooks800: true, sourceExecutionSchema: schema));
        }
        internal bool MatchesProjection(P.Result result)
            => IsActive && result.Schema == projection.Schema
                && result.CatalogueInputsDigest == projection.CatalogueInputsDigest
                && result.CatalogueXmlDigest == projection.CatalogueXmlDigest
                && CharacterCreationFinalizationDigest.Compute(result.EnabledBooks)
                    == CharacterCreationFinalizationDigest.Compute(projection.EnabledBooks)
                && CharacterCreationFinalizationDigest.Compute(result.Scopes)
                    == CharacterCreationFinalizationDigest.Compute(projection.Scopes);
        public void Dispose()
        {
            if (retired) return;
            retired = true;
            _frozenSourcebookExecution11202 = previous;
        }
    }

    // This generic adapter grants only the executed domain. All other consumption,
    // scope-report and Complete capabilities retain the base refusal. Merely
    // reading a spell/lifestyle row does not execute its imported effects.
    private class FrozenSourcebookResolution11202(FrozenSourcebookExecution11202 evidence,
        RuleSourceAccounting accounting) : CharacterCreationRuleSourceResolution
    {
        public override ICharacterSourceDataResolver Resolver => evidence.IsActive
            ? accounting.Resolver : throw RetainedCharacterRuleSourceInputs.Rejected();
        public override bool EnableCandidateSourcebookSelection()
            => evidence.IsActive && accounting.EnableCandidateSourcebookSelection();
        public override IReadOnlyDictionary<string, string> ConsumeSkillLimits(IReadOnlyDictionary<string, int> completedLimits)
            => new Dictionary<string, string>(StringComparer.Ordinal);
        public override P.Result? ConsumeSourcebookSelection(CharacterCreationCompletionReviewInputs current,
            CharacterCreationCompletionReviewRequest request)
        {
            if (!evidence.IsActive) return null;
            var result = accounting.ConsumeSourcebookSelection(current, request);
            return result is not null && evidence.MatchesProjection(result) ? result : null;
        }
    }

    // Only the native factory's exact retained-package replay can construct this
    // adapter. Keep the synchronous frozen grant on every call; all receipts
    // still come from the same real accounting/merger, never from this wrapper.
    private sealed class FrozenNativeResolution4148 : FrozenSourcebookResolution11202
    {
        private readonly FrozenSourcebookExecution11202 evidence;
        private readonly RuleSourceAccounting accounting;

        internal FrozenNativeResolution4148(FrozenSourcebookExecution11202 evidence, RuleSourceAccounting accounting)
            : base(evidence, accounting)
        {
            this.evidence = evidence;
            this.accounting = accounting;
        }

        public override bool EnablePurchaseSourceExecution()
            => evidence.IsActive && accounting.EnablePurchaseSourceExecution();
        public override bool EnableCompleteSkillCapSourceExecution()
            => evidence.IsActive && accounting.EnableCompleteSkillCapSourceExecution();
        public override void EnableNativeLifestyleComplete4018(CharacterCreationCompletionReviewRequest request)
        {
            if (evidence.IsActive) accounting.EnableNativeLifestyleComplete4018(request);
        }
        internal bool IsActiveFor(RuleSourceAccounting candidate)
            => evidence.IsActive && ReferenceEquals(accounting, candidate);
        public override ICharacterSourceDataResolver? CreateCompiledGraphRead(CharacterCreationCompiledGraphRead invocation)
        {
            if (!evidence.IsActive) return null;
            var view = accounting.CreateFrozenCompiledGraphRead4148(this, invocation);
            return view is null ? null : new FrozenNativeCompiledGraphResolver4148(evidence, view);
        }
        public override IReadOnlyDictionary<string, string> ConsumeSkillLimits(IReadOnlyDictionary<string, int> completedLimits)
            => evidence.IsActive ? accounting.ConsumeSkillLimits(completedLimits) : base.ConsumeSkillLimits(completedLimits);
        public override IReadOnlyDictionary<string, string> ConsumeSkillsSource(
            CharacterCreationSkillsAuthority authority, CharacterCreationCompletionSelections selections,
            CharacterCreationAttributeSkillsPreview evaluated)
            => evidence.IsActive ? accounting.ConsumeSkillsSource(authority, selections, evaluated)
                : base.ConsumeSkillsSource(authority, selections, evaluated);
        public override IReadOnlyDictionary<string, string> ConsumeGearAndQualitySources(
            CharacterCreationGearAuthority gear, CharacterCreationQualitiesAuthority qualities,
            IReadOnlyList<CharacterCreationGearLine> lines, CharacterCreationGearBudget budget,
            CharacterCreationQualitiesCompletionEvaluation evaluatedQualities,
            IReadOnlyList<CharacterCreationTalentGearSource> grantedGear)
            => evidence.IsActive
                ? accounting.ConsumeGearAndQualitySources(gear, qualities, lines, budget, evaluatedQualities, grantedGear)
                : base.ConsumeGearAndQualitySources(gear, qualities, lines, budget, evaluatedQualities, grantedGear);
        public override IReadOnlyDictionary<string, string> ConsumeGrantedQualitySources8906(
            CharacterCreationQualitiesAuthority authority, CharacterCreationQualitiesCompletionEvaluation evaluated,
            IReadOnlyList<CharacterCreationTalentQualitySource> racial,
            IReadOnlyList<CharacterCreationTalentQualitySource> talent, string execution)
            => evidence.IsActive ? accounting.ConsumeGrantedQualitySources8906(authority, evaluated, racial, talent, execution)
                : base.ConsumeGrantedQualitySources8906(authority, evaluated, racial, talent, execution);
        public override IReadOnlyList<CharacterCreationRuleSourceScopeResult> ExecuteRemainingSourceScopes(
            CharacterCreationRuleSourceScopeInvocation invocation)
            => evidence.IsActive ? accounting.ExecuteRemainingSourceScopes(invocation) : [];
        public override bool HasExecutedSourceScope955(CharacterCreationRuleSourceScopeInvocation invocation,
            CharacterCreationRuleSourceScopeResult report)
            => evidence.IsActive && accounting.HasExecutedSourceScope955(invocation, report);
        public override string? ExecuteNativeLifestyleAmendment4016(CharacterCreationRuleSourceScopeInvocation invocation,
            CharacterCreationRuleSourceScopeResult report, CharacterCreationPolicySource source)
            => evidence.IsActive ? accounting.ExecuteNativeLifestyleAmendment4016(invocation, report, source) : null;
        public override bool HasExecutedProfileSetting1203(CharacterCreationRuleSourceScopeInvocation invocation,
            CharacterCreationRuleSourceScopeResult report, int operationOrder)
            => evidence.IsActive && accounting.HasExecutedProfileSetting1203(invocation, report, operationOrder);
        public override bool TryGetExecutedProfileMetadata1209(CharacterCreationRuleSourceScopeInvocation invocation,
            string field, out string? digest)
        {
            digest = null;
            return evidence.IsActive && accounting.TryGetExecutedProfileMetadata1209(invocation, field, out digest);
        }
        public override string? ExecuteAmendmentAbsence954()
            => evidence.IsActive ? accounting.ExecuteAmendmentAbsence954() : null;
        public override CharacterCreationEssenceExecution1222? ExecuteEssence1222(CharacterCreationEssenceInvocation1222 invocation)
            => evidence.IsActive ? accounting.ExecuteEssence1222(invocation) : null;
        public override bool HasExecutedEssence1222(CharacterCreationEssenceInvocation1222 invocation,
            CharacterCreationEssenceExecution1222 execution)
            => evidence.IsActive && accounting.HasExecutedEssence1222(invocation, execution);
    }

    private sealed class FrozenNativeCompiledGraphResolver4148(FrozenSourcebookExecution11202 evidence,
        ICharacterSourceDataResolver resolver)
        : ICharacterSourceDataResolver, ICharacterSourceDataResolverOperationScopeFactory
    {
        public ICharacterSourceDataContext? TryCreateContext(string xml)
            => evidence.IsActive ? resolver.TryCreateContext(xml) : null;
        public ICharacterSourceDataResolver? ForCreationSourceExecution(string? schema)
            => evidence.IsActive && resolver.ForCreationSourceExecution(schema) is not null ? this : null;
        public ICharacterSourceDataResolverOperationScope CreateOperationScope()
        {
            if (!evidence.IsActive) throw RetainedCharacterRuleSourceInputs.Rejected();
            return new Operation(evidence,
                ((ICharacterSourceDataResolverOperationScopeFactory)resolver).CreateOperationScope());
        }

        private sealed class Operation(FrozenSourcebookExecution11202 evidence,
            ICharacterSourceDataResolverOperationScope scope) : ICharacterSourceDataResolverOperationScope,
            ICharacterCreationRetainedSheetScope8573, ICharacterCreationRetainedSheetScopeFactory8573
        {
            public ICharacterSourceDataContext? TryCreateContext(string xml)
                => evidence.IsActive ? scope.TryCreateContext(xml) : null;
            public ICharacterSourceDataResolver? ForCreationSourceExecution(string? schema)
                => evidence.IsActive && scope.ForCreationSourceExecution(schema) is not null ? this : null;
            public ICharacterSourceDataResolverOperationScope? CreateRetainedCreationSheetScope8573()
            {
                if (!evidence.IsActive) return null;
                var nested = (scope as ICharacterCreationRetainedSheetScopeFactory8573)?.CreateRetainedCreationSheetScope8573();
                return nested is null ? null : new Operation(evidence, nested);
            }
            public bool IsRetainedCreationSheetScope8573()
                => evidence.IsActive && scope is ICharacterCreationRetainedSheetScope8573 retained
                    && retained.IsRetainedCreationSheetScope8573();
            public void Dispose() => scope.Dispose();
        }
    }

    public bool TryCaptureSourcebookRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
    {
        using var reads = CreateValidatedReadScope();
        return CaptureSourcebookRuleSources800(reads, characterXml, out capture);
    }

    public bool TryCaptureVehicleCompletionRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
    {
        using var reads = CreateValidatedReadScope();
        return CaptureSourcebookRuleSources800(reads, characterXml, out capture, includeVehicles: true);
    }

    private static bool CaptureSourcebookRuleSources800(ValidatedReadScope reads, string characterXml,
        out CharacterCreationRuleSourceCapture? capture, bool includeVehicles = false)
    {
        capture = null;
        try
        {
            RetainedCharacterRuleSourceInputs retained;
            using (var operation = new SynchronousOperationScope(reads))
            {
                if (operation.TryCreateContext(characterXml, captureBounded: true) is not SourceDataContext context)
                    return false;
                reads.ValidateOperationBoundary([context]);
                if (includeVehicles && !context.TryResolveVehicleWorkshopCatalog(out _)) return false;
                if (!context.TryCaptureSourcebookInputs800(characterXml, out var original)
                    || original is null || !original.TryCreatePortable(out var portable) || portable is null)
                    return false;
                retained = portable;
                reads.ValidateOperationBoundary([context]);
            }
            // Publication is after the original live scope's exit fence.
            if (!reads.TryVerifySourcebookInputs5778(retained, out var authority, out var payload)) return false;
            capture = new SourcebookCapture800(retained, authority!, payload!);
            return true;
        }
        catch (Exception error) when (IsCaptureRejection(error)) { return false; }
    }

    private static bool VerifySourcebookInputs800(RetainedCharacterRuleSourceInputs inputs,
        out CharacterCreationSourcebookSelectionAuthority? authority, out byte[]? verifiedPayload,
        ValidatedReadScope? retainedReads = null)
    {
        authority = null;
        verifiedPayload = null;
        // A compatibility label alone is not authority. Require its supported
        // interpretation, complete dependency recipe and exact retained replay.
        // Preserve diagnostics and execution restrictions in the new envelope.
        if (!inputs.IsPortable || inputs.CompatibilityProfile is not null
            && (!Chummer5aLegacyImportCompatibility.IsSupportedProfile(inputs.CompatibilityProfile)
                || !RetainedCharacterRuleSourceInputs.HasSourcebookRecipe11202(inputs.DependencyRecipe1244)
                || inputs.CompatibilityDiagnostics.Any(row => row.Severity
                    == Chummer.Contracts.Content.RulePackResolutionSeverityLevels.Error))) return false;
        using var ownedReads = retainedReads is null ? CreateRetainedResolver(inputs).CreateValidatedReadScope() : null;
        var reads = retainedReads ?? ownedReads!;
        using var operation = reads.CreateOperationScope();
        if (operation.TryCreateContext(inputs.CharacterXml) is not SourceDataContext context
            || !context.MatchesRetainedSelection(inputs)
            || !context.TryResolveCreationEffectivePolicy(out var policy) || policy?.PolicyDigest != inputs.PolicyDigest
            || !context.TryCaptureSourcebookInputs800(inputs.CharacterXml, out var observed) || observed is null) return false;
        byte[] observedPayload = observed.ToPortable().Export();
        byte[] payload = inputs.Export();
        if (!observedPayload.AsSpan().SequenceEqual(payload)) return false;
        authority = context.SourcebookAuthority800();
        if (!authority.IsValid()) return false;
        // These immutable inputs just supplied the exact bytes compared above.
        // Carry that serialization to the private envelope; retain every replay/fence.
        verifiedPayload = payload;
        return true;
    }

    // Decode the retained inputs without changing their externally committed byte identity.
    // Both private carrier boundaries use this before the full capture replay validation.
    internal static RetainedCharacterRuleSourceInputs ImportCaptureInputs(ReadOnlySpan<byte> bytes, string digest,
        bool retainCanonicalEncoding = false)
    {
        if (!bytes.StartsWith(SourcebookEnvelope800))
            return RetainedCharacterRuleSourceInputs.Import(bytes, digest, retainCanonicalEncoding: retainCanonicalEncoding);
        if (bytes.Length > RetainedCharacterRuleSourceInputs.MaximumArchiveBytes
            || RetainedCharacterRuleSourceInputs.Digest(bytes) != digest)
            throw RetainedCharacterRuleSourceInputs.Rejected();
        var payload = bytes[SourcebookEnvelope800.Length..];
        // Envelope verification and payload construction keep their independent
        // sourcebook path; the retained comparison buffer is for plain captures.
        return RetainedCharacterRuleSourceInputs.Import(payload, RetainedCharacterRuleSourceInputs.Digest(payload));
    }

    // One invocation-local decode supplies portability and the private capture.
    // No parsed graph, admission result or authority survives on a shared cache.
    // ImportCaptureInputs still verifies the full archive digest and canonical
    // encoding; both restore branches retain their policy/dependency checks.
    internal static bool TryRestorePortableRuleSourceCapture(ReadOnlySpan<byte> bytes, string digest,
        CancellationToken cancellationToken, out CharacterCreationRuleSourceCapture? capture, out bool portable)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputs = ImportCaptureInputs(bytes, digest, retainCanonicalEncoding: true);
        portable = inputs.IsPortable;
        capture = null;
        cancellationToken.ThrowIfCancellationRequested();
        // Preserve the decoder's explicit legacy-format refusal before replay.
        if (!portable) return false;
        bool restored = bytes.StartsWith(SourcebookEnvelope800)
            ? RestoreSourcebooks800(bytes, digest, out capture)
            : TryRestoreImportedRuleSourceCapture(inputs, out capture);
        cancellationToken.ThrowIfCancellationRequested();
        return restored;
    }

    // Only describe source values here, never admission or execution authority.
    // The sealed capture constructed and privately owns both the decoded inputs
    // and their canonical archive. Their only mutation is operation retirement;
    // checking the complete archive again also rejects a retired capture.
    internal static (bool IsPortable, string CharacterXml, string ProfileId) DescribeCaptureInputs(
        CharacterCreationRuleSourceCapture capture)
    {
        if (capture is RuleSourceCapture retained)
        {
            if (retained.ComputePrivateInputsDigest() != retained.IntegrityDigest)
                throw RetainedCharacterRuleSourceInputs.Rejected();
            return retained.DescribeOwnedInputs();
        }

        // Extensible and sourcebook captures retain their full independent decode.
        byte[] archive = capture.ExportPrivateInputs();
        var inputs = ImportCaptureInputs(archive, capture.IntegrityDigest);
        return (inputs.IsPortable, inputs.CharacterXml, inputs.ProfileId);
    }

    // Only the export that just reopened this capture may lend it to its own
    // canonical closure decode. A live/custom capture cannot substitute for an
    // import: the closed factory sets the witness after full archive decoding,
    // compatibility/privacy checks and retained policy/dependency replay.
    internal static bool TryReuseRestoredPortableExportCapture(
        CharacterCreationRuleSourceCapture candidate, ReadOnlySpan<byte> archive,
        string digest, CancellationToken cancellationToken,
        out CharacterCreationRuleSourceCapture? capture)
    {
        cancellationToken.ThrowIfCancellationRequested();
        capture = null;
        if (candidate is not RuleSourceCapture restored
            || !restored.MatchesRestoredPortableExport(archive, digest)) return false;
        cancellationToken.ThrowIfCancellationRequested();
        capture = restored;
        return true;
    }

    private sealed partial class RuleSourceCapture
    {
        internal bool MatchesRestoredPortableExport(ReadOnlySpan<byte> archive, string digest)
            => _restoredFromArchive && MatchesPortableExport(archive, digest);

        internal bool MatchesPortableExport(ReadOnlySpan<byte> archive, string digest)
            => _inputs.IsPortable && IntegrityDigest == digest
                && HasIntactPrivateInputs() && archive.SequenceEqual(_privateInputs);

        internal RetainedCharacterRuleSourceInputs SourcebookExecutionInputs11202 => _inputs;
        internal bool HasSourcebookRecipe11202
            => RetainedCharacterRuleSourceInputs.HasSourcebookRecipe11202(_inputs.DependencyRecipe1244);
        internal bool HasCompatibilityExecution11202 => CanCreateCompatibilityExecution;
        internal (bool IsPortable, string CharacterXml, string ProfileId) DescribeOwnedInputs()
            => (_inputs.IsPortable, _inputs.CharacterXml, _inputs.ProfileId);
    }

    private static bool RestoreSourcebooks800(ReadOnlySpan<byte> bytes, string digest,
        out CharacterCreationRuleSourceCapture? capture)
    {
        capture = null;
        try
        {
            if (!bytes.StartsWith(SourcebookEnvelope800)) return false;
            var inputs = ImportCaptureInputs(bytes, digest);
            if (!VerifySourcebookInputs800(inputs, out var authority, out var payload)) return false;
            var restored = new SourcebookCapture800(inputs, authority!, payload!, restoredFromArchive: true);
            if (!restored.ExportPrivateInputs().AsSpan().SequenceEqual(bytes)) return false;
            capture = restored;
            return true;
        }
        catch (Exception error) when (IsCaptureRejection(error)) { return false; }
    }

    // Storage admission only. Preserve historical parameterless execution and
    // admit an additional capture only through the sealed native V4 proof below.
    // Actual execution still binds and validates the caller's complete request.
    internal static bool CanRetainExecutionCapture(CharacterCreationRuleSourceCapture? capture)
        => capture?.CreateExecutionResolution() is not null
            || capture is SourcebookCapture800 sourcebook && sourcebook.CanRetainNativeExecution4045();

    // A restored, portable book envelope can supply historical inputs to a
    // single condition operation. It grants no export, display or execution
    // authority. Frozen execution and observed replay keep independent imports.
    internal static bool MatchesRestoredConditionHistory(CharacterCreationRuleSourceCapture candidate,
        ReadOnlySpan<byte> archive, string digest, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool matches = candidate is SourcebookCapture800 book
            && _frozenSourcebookExecution11202 is null && ActiveCurrentCatalogTrace.Value is null
            && _compatibilityDiagnostics is null
            && RetainedCharacterRuleSourceInputs.CaptureNativePlayInputPreparationCheck() is null
            && book.MatchesRestoredHistory(archive, digest);
        cancellationToken.ThrowIfCancellationRequested();
        return matches;
    }

    private sealed class SourcebookCapture800 : CharacterCreationRuleSourceCapture
    {
        private readonly bool restoredHistory;
        private readonly RetainedCharacterRuleSourceInputs inputs;
        private readonly byte[] archive;
        private readonly FrozenSourcebookExecution11202? frozenExecution;
        private readonly RuleSourceCapture metadata;
        public SourcebookCapture800(RetainedCharacterRuleSourceInputs inputs,
            CharacterCreationSourcebookSelectionAuthority authority, ReadOnlySpan<byte> payload,
            bool restoredFromArchive = false)
        {
            this.inputs = inputs;
            restoredHistory = restoredFromArchive && _frozenSourcebookExecution11202 is null
                && ActiveCurrentCatalogTrace.Value is null && _compatibilityDiagnostics is null
                && RetainedCharacterRuleSourceInputs.CaptureNativePlayInputPreparationCheck() is null;
            metadata = new RuleSourceCapture(inputs);
            frozenExecution = _frozenSourcebookExecution11202 is { } execution && execution.Matches(payload, authority)
                ? execution : null;
            SourcebookSelection = authority;
            if (payload.Length > RetainedCharacterRuleSourceInputs.MaximumArchiveBytes - SourcebookEnvelope800.Length)
                throw RetainedCharacterRuleSourceInputs.Rejected();
            archive = new byte[payload.Length + SourcebookEnvelope800.Length];
            SourcebookEnvelope800.CopyTo(archive, 0);
            payload.CopyTo(archive.AsSpan(SourcebookEnvelope800.Length));
            IntegrityDigest = RetainedCharacterRuleSourceInputs.Digest(archive);
        }
        public override string IntegrityDigest { get; }
        public override string EffectivePolicyDigest => inputs.PolicyDigest;
        public override string? CompatibilityProfile => metadata.CompatibilityProfile;
        public override string CompatibilityStatus => inputs.CompatibilityProfile is null ? base.CompatibilityStatus : metadata.CompatibilityStatus;
        public override string? RequiredPackageSetDigest => metadata.RequiredPackageSetDigest;
        public override IReadOnlyList<Chummer.Contracts.Content.ArtifactVersionReference> RequiredRulePacks => metadata.RequiredRulePacks;
        public override IReadOnlyList<Chummer.Contracts.Content.RulePackAssetDescriptor> RequiredAssets => metadata.RequiredAssets;
        public override IReadOnlyList<Chummer.Contracts.Content.RulePackAssetDescriptor> OrderedCustomSources => metadata.OrderedCustomSources;
        public override IReadOnlyList<Chummer.Contracts.Content.RulePackResolutionDiagnostic> CompatibilityDiagnostics
            => inputs.CompatibilityProfile is null ? base.CompatibilityDiagnostics : metadata.CompatibilityDiagnostics;
        public override CharacterCreationSourcebookSelectionAuthority SourcebookSelection { get; }
        internal bool MatchesRestoredHistory(ReadOnlySpan<byte> fresh, string digest)
            => restoredHistory && frozenExecution is null && inputs.IsPortable
                && IntegrityDigest == digest && fresh.StartsWith(SourcebookEnvelope800)
                && fresh.SequenceEqual(archive)
                && metadata.MatchesPortableExport(fresh[SourcebookEnvelope800.Length..], metadata.IntegrityDigest);

        public override byte[] ExportPrivateInputs() => archive.ToArray();
        public override bool MatchesOriginalCharacter(string characterXml) => inputs.CharacterXml == characterXml;
        // Existing original/history comparisons retain the original resolver semantics.
        // Explicit current/selected execution obtains its filtered resolver below.
        public override ICharacterSourceDataResolver CreateReplayResolver() => CreateRetainedResolver(inputs);
        private bool CanExecute => inputs.CompatibilityProfile is null
            || !CharacterRetainedSettingsFile.IsFileSelector(inputs.ProfileId) && inputs.CompatibilityDiagnostics.Count == 0;
        public override CharacterCreationRuleSourceResolution? CreateExecutionResolution()
            => CanExecute ? new RuleSourceAccounting(inputs, IntegrityDigest, sourcebooks800: true) : null;
        internal bool CanRetainNativeExecution4045()
            // Recompute the full projection on every retention check, independently
            // of any ambient frozen grant. The sourcebooks-only fallback cannot pass.
            => CreateSelectedSourcebookResolution1132(inputs, IntegrityDigest, SourcebookSelection,
                    CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)
                is RuleSourceAccounting native && native.MatchesRetainedNativeExecution4045(inputs, IntegrityDigest);
        public override CharacterCreationRuleSourceResolution? CreateExecutionResolution(string? schema)
            => !CanExecute ? frozenExecution?.CreateResolution(inputs, IntegrityDigest, schema)
                    ?? CreateSelectedSourcebookResolution1132(inputs, IntegrityDigest, SourcebookSelection, schema)
                : schema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                ? new RuleSourceAccounting(inputs, IntegrityDigest, sourcebooks800: true, sourceExecutionSchema: schema)
                : base.CreateExecutionResolution(schema);
        public override string ToString() => nameof(CharacterCreationRuleSourceCapture);
    }

    private sealed partial class RuleSourceAccounting
    {
        private readonly bool sourcebookSelection800;

        public override bool EnableCandidateSourcebookSelection()
        {
            if (!sourcebookSelection800) return false;
            resolver._sourcebooks800 = true;
            return true;
        }

        public override P.Result? ConsumeSourcebookSelection(CharacterCreationCompletionReviewInputs current,
            CharacterCreationCompletionReviewRequest request)
        {
            if (!sourcebookSelection800 || current.SourcebookSelection is null
                || current.SourcebookSelection != request.SourcebookSelection
                || current.SnapshotDigest != CharacterCreationCompletionReviewRules.ComputeInputsDigest(current)
                || current.SnapshotDigest != request.InputsSnapshotDigest
                || current.RuleSourceCaptureDigest != request.RuleSourceCaptureDigest) return null;
            using var operation = resolver.CreateOperationScope();
            if (operation.TryCreateContext(inputs.CharacterXml) is not SourceDataContext context
                || current.EffectivePolicy is not { } policy || policy.BooksInputsDigest is null) return null;
            var binding = new P.Binding(current.SnapshotDigest, policy.ProfileInputsDigest, policy.BooksInputsDigest,
                request.RuleSourceCaptureDigest!, CharacterCreationFinalizationDigest.Compute(request.Selections));
            // An independent invocation rebuilds the original catalogue and every scope,
            // performs the same source gates used by target consumers, then asks the
            // separate 793 kernel to compare those actual decisions with policy membership.
            var projection = context.ProjectSourcebooks800(binding);
            return context.SourcebookAuthority800() == current.SourcebookSelection
                && MatchesNativeSourcebookProjection4045(context, request, projection) ? projection : null;
        }
    }

    private sealed partial class SourceInputSnapshot
    {
        public bool TryObserveRetainedMembers800(ContentOverlayCatalog catalog)
        {
            lock (_sync)
            {
                if (_retained is null) return false;
                ObserveCaptureMembers(catalog);
                return !HasSourceDrift;
            }
        }
    }

    private sealed partial class SourceDataContext
    {
        // SourceInputSnapshot.Enter scopes inputs with AsyncLocal; it does not
        // serialize callers sharing this context. Inventory reads must follow
        // that execution flow too, including nested reads and finally restores.
        private readonly AsyncLocal<bool> _sourcebookInventoryRead800 = new();
        private bool _readingSourcebooks800
        {
            get => _sourcebookInventoryRead800.Value;
            set => _sourcebookInventoryRead800.Value = value;
        }
        private string? _catalogueXml800;
        private string? _catalogueInputs800;
        private string? _profileBooks800;
        private HashSet<string>? _catalogueCodes800;
        private P.Scope[]? _sourcebookInventory800;

        private static InvalidOperationException SourcebooksRejected800()
            => new(CharacterCreationSourcebookSelectionAuthority.Invalid);

        private void ReadCatalogue800()
        {
            if (_catalogueCodes800 is not null) return;
            bool previous = _readingSourcebooks800;
            _readingSourcebooks800 = true;
            try
            {
                ValidateCatalogueContributors800();
                if (!TryLoadEffectiveDocument(_catalog, "books.xml", out var raw) || raw?.Root is not { } root
                    || root.Name != "chummer" || root.Elements("books").Count() != 1
                    || root.Elements().Any(node => node.Name != "books")
                    || root.Element("books")!.HasAttributes
                    || root.Element("books")!.Nodes().Any(node => node is XText text && !string.IsNullOrWhiteSpace(text.Value))
                    || root.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration
                        && attribute.Name != XName.Get("schemaLocation", "http://www.w3.org/2001/XMLSchema-instance"))
                    || !TryEnumerateTargets("books.xml", ["books"], "book", out var books)
                    || !TryComputeEffectiveInputDigest(_catalog, "books.xml", out var baseDigest)
                    || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId, string.Empty, out var profile)
                    || profile is null || profile.Elements("books").Count() != 1)
                    throw SourcebooksRejected800();
                // Raw duplicates cannot disappear through target-locator normalization.
                ValidateCatalogueRows800(root.Element("books")!.Elements().ToArray());
                ValidateCatalogueRows800(books);
                _catalogueXml800 = new XElement("chummer", new XElement("books", books.Select(row => new XElement(row))))
                    .ToString(SaveOptions.DisableFormatting);
                _catalogueInputs800 = CharacterCreationFinalizationDigest.Compute(new
                    { Base = baseDigest, Selected = _selectedCustomDataInputsDigest, Catalogue = _catalogueXml800 });
                _profileBooks800 = profile.Element("books")!.ToString(SaveOptions.DisableFormatting);
                _catalogueCodes800 = books.Select(row => row.Element("code")!.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // Use the reused parser to validate the EXACT profile book list before
                // the resolver's case-insensitive set can hide duplicates or whitespace.
                string digest = CharacterCreationFinalizationDigest.Compute("sourcebooks800-admission");
                var probe = new P.Input(new(digest, digest, CharacterCreationFinalizationDigest.Compute(_profileBooks800), digest, digest),
                    _catalogueInputs800, _catalogueXml800, _profileBooks800, _enabledSourcebooks.Order(StringComparer.Ordinal).ToArray(),
                    [new("catalogue", digest)], [new(new("catalogue", digest), [], [], [])]);
                if (!P.TryExecute(probe, out _, out _)) throw SourcebooksRejected800();
            }
            finally { _readingSourcebooks800 = previous; }
        }

        private void ValidateCatalogueContributors800()
        {
            void Validate(string path, bool complete)
            {
                if (!SourceFileExists(path)) return;
                if (!TryLoadXml(path, out var document) || document?.Root is null) throw SourcebooksRejected800();
                var containers = document.Root.Elements("books").ToArray();
                if (containers.Length != 1) throw SourcebooksRejected800();
                var rows = containers[0].Elements().ToArray();
                if (complete) { ValidateCatalogueRows800(rows); return; }
                // Amend fragments may select by name/id and omit code. They still must
                // not hide duplicate catalogue identities in a single contribution.
                foreach (string field in new[] { "id", "code" })
                {
                    if (rows.Any(row => row.Name != "book" || row.Elements(field).Count() > 1)) throw SourcebooksRejected800();
                    var values = rows.Select(row => row.Element(field)?.Value).Where(value => value is not null).ToArray();
                    if (values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Length) throw SourcebooksRejected800();
                }
            }
            Validate(Path.Combine(_catalog.BaseDataPath, "books.xml"), complete: true);
            foreach (var pack in _catalog.Overlays.Where(pack => pack.Enabled)
                .OrderBy(pack => pack.Priority).ThenBy(pack => pack.Id, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(pack.DataPath) || !SourceDirectoryExists(pack.DataPath)) continue;
                if (pack.Mode == ContentOverlayModes.ReplaceFile) Validate(Path.Combine(pack.DataPath, "books.xml"), complete: true);
                else if (pack.Mode == ContentOverlayModes.MergeCatalog)
                {
                    foreach (var path in EnumerateSourceFiles(pack.DataPath, "*.xml", SearchOption.TopDirectoryOnly)
                        .OrderBy(SourcePathOrderKey, StringComparer.Ordinal))
                        if (string.Equals(ResolveCatalogTargetFileName(Path.GetFileName(path)), "books.xml", StringComparison.OrdinalIgnoreCase))
                            Validate(path, complete: false);
                }
                else throw SourcebooksRejected800();
            }
            foreach (var directory in _customDirectories)
            foreach (var path in EnumerateSourceFiles(directory.Path, "*_books.xml", SearchOption.AllDirectories))
                if (new[] { "override_", "custom_", "amend_" }.Any(prefix => Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    Validate(path, complete: false);
        }

        private static void ValidateCatalogueRows800(IReadOnlyList<XElement> rows)
        {
            if (rows.Count is 0 or > 4096) throw SourcebooksRejected800();
            var ids = new HashSet<Guid>();
            var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (row.Name != "book" || row.HasAttributes || row.Elements("id").Count() != 1
                    || row.Elements("code").Count() != 1 || row.Element("id")!.HasElements || row.Element("code")!.HasElements
                    || row.Element("id")!.HasAttributes || row.Element("code")!.HasAttributes
                    || !Guid.TryParseExact(row.Element("id")!.Value, "D", out var id) || id == Guid.Empty
                    || !ids.Add(id)
                    || row.Element("code")!.Value is not { Length: >= 1 and <= 32 } code
                    || code.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') || !codes.Add(code))
                    throw SourcebooksRejected800();
            }
        }

        private (string Book, P.SourceRule Rule, bool Eligible) SourceGate800(string file, XElement row, bool skillRow = false)
        {
            ReadCatalogue800();
            // Find the first direct source once. Check all remaining siblings for
            // duplicates without allocating an array per catalogue row.
            var source = row.Element("source");
            if (source is not null)
            {
                if (source.HasElements || source.HasAttributes) throw SourcebooksRejected800();
                for (var sibling = source.NextNode; sibling is not null; sibling = sibling.NextNode)
                    if (sibling is XElement element && element.Name == source.Name) throw SourcebooksRejected800();
            }
            string book = source is null ? string.Empty : source.Value.Trim();
            bool ignore = false;
            // Only the existing skill-row parser owns this exception; other XML nodes
            // cannot gain it merely by carrying the same element name.
            if (file == "skills.xml" && skillRow && row.Name == "skill"
                && !TryReadOptionalStrictBoolean(row, "ignoresourcedisabled", false, out ignore))
                throw SourcebooksRejected800();
            if (book.Length != 0 && !_catalogueCodes800!.Contains(book)) throw SourcebooksRejected800();
            var rule = book.Length == 0 ? P.SourceRule.BuiltIn : ignore ? P.SourceRule.IgnoreDisabled : P.SourceRule.Required;
            // Keep exactly IsEnabledSource's source-less and empty-selection semantics.
            return (book, rule, ignore || IsEnabledSource(book));
        }

        private bool FilterSourcebookTarget800(string file, ref XElement? target, bool skillRow = false)
        {
            if (!_sourceInputs.Sourcebooks800 || _readingSourcebooks800 || target is null
                || file == SettingsFile || file == "books.xml") return true;
            if (!SourceGate800(file, target, skillRow).Eligible) { target = null; return true; }
            // Visit even the descendants of disabled nodes before removing them.
            // Most rows need no removals and therefore no list or array.
            List<XElement>? disabled = null;
            foreach (var node in target.Descendants())
                if (node.Element("source") is not null && !SourceGate800(file, node).Eligible)
                    (disabled ??= new()).Add(node);
            if (disabled is not null)
                foreach (var node in disabled) node.Remove();
            return true;
        }

        private bool FilterSourcebookTargets800(string file, ref XElement[] targets, bool skillRows = false)
        {
            if (!_sourceInputs.Sourcebooks800 || _readingSourcebooks800 || file == SettingsFile || file == "books.xml") return true;
            // Skills must retain disabled rows until ProjectSkills performs its duplicate,
            // malformed-row and skip-accounting checks. That parser calls the same source
            // membership predicate, with its original strict ignoresourcedisabled branch.
            if (file == "skills.xml")
            {
                foreach (var row in targets) _ = SourceGate800(file, row, skillRows);
                return true;
            }
            var allowed = new List<XElement>();
            foreach (var row in targets)
            {
                XElement? target = row;
                if (!FilterSourcebookTarget800(file, ref target)) return false;
                if (target is not null) allowed.Add(target);
            }
            targets = allowed.ToArray();
            return true;
        }

        private P.Scope[] ReadSourcebookInventory800()
        {
            if (_sourcebookInventory800 is not null) return _sourcebookInventory800;
            ReadCatalogue800();
            bool previous = _readingSourcebooks800;
            _readingSourcebooks800 = true;
            try
            {
                var scopes = new List<P.Scope>();
                using var inventoryHash = new SourcebookInventoryHash800();
                // Reuse only the XML writer buffers during this inventory read. Each
                // node is still serialized independently, including nested source gates.
                using var inventoryXml = new ElementXmlWriter();
                // Exhaustiveness comes from the original policy's fixed source recipes,
                // plus the quality-level dependency actually read by its consumers.
                foreach (string scope in CharacterCreationEffectivePolicyContext.RulesScopes.Where(scope => scope != "profile")
                    .Append("qualitylevels"))
                {
                    string file = scope + ".xml";
                    if (!TryLoadEffectiveDocument(_catalog, file, out var document) || document?.Root is null
                        || !TryComputeEffectiveInputDigest(_catalog, file, out var digest)) throw SourcebooksRejected800();
                    ValidateFilterShape800(document.Root);
                    var shapes = document.Root.Elements().SelectMany(container => container.Elements()
                        .Where(row => row.Element("id") is not null || row.Element("name") is not null || row.Element("source") is not null)
                        .Select(row => (Container: container.Name.LocalName, Entry: row.Name.LocalName))).ToHashSet();
                    // Selected amendments may introduce new entry families. Their bytes and
                    // membership are captured by the same source snapshot as ordinary targets.
                    foreach (var directory in _customDirectories)
                    foreach (var path in EnumerateSourceFiles(directory.Path, "*_" + file, SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileName(path);
                        if (!new[] { "override_", "custom_", "amend_" }.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) continue;
                        if (!TryLoadXml(path, out var custom) || custom?.Root is null) throw SourcebooksRejected800();
                        ValidateFilterShape800(custom.Root);
                        foreach (var container in custom.Root.Elements())
                        foreach (var row in container.Elements().Where(row => row.Element("id") is not null || row.Element("name") is not null || row.Element("source") is not null))
                            shapes.Add((container.Name.LocalName, row.Name.LocalName));
                    }
                    var choices = new List<P.Choice>();
                    var eligible = new List<string>();
                    var effectiveRows = new List<string>();
                    foreach (var shape in shapes.OrderBy(row => row.Container, StringComparer.Ordinal).ThenBy(row => row.Entry, StringComparer.Ordinal))
                    {
                        if (!TryEnumerateTargets(file, [shape.Container], shape.Entry, out var rows)) throw SourcebooksRejected800();
                        for (int index = 0; index < rows.Length; index++)
                        {
                            string xml = inventoryXml.Serialize(rows[index]);
                            effectiveRows.Add(xml);
                            int nodeIndex = 0;
                            var rootRow = rows[index];
                            foreach (var row in rootRow.DescendantsAndSelf())
                            {
                                if (row != rootRow && row.Element("source") is null) continue;
                                var gate = SourceGate800(file, row, row == rootRow && shape.Entry == "skill"
                                    && shape.Container is "skills" or "knowledgeskills");
                                // The root was serialized above; SourceGate800 only reads it.
                                // Descendants keep their own serialization and every gate/hash still runs.
                                string nodeDigest = inventoryHash.Node(
                                    row == rootRow ? xml : inventoryXml.Serialize(row));
                                string identity = inventoryHash.Identity(scope, shape.Container, shape.Entry, index, nodeIndex++, nodeDigest);
                                choices.Add(new(identity, nodeDigest, gate.Book, gate.Rule));
                                if (gate.Eligible) eligible.Add(identity);
                                if (choices.Count > 100000) throw SourcebooksRejected800();
                            }
                        }
                    }
                    var identityScope = new P.ScopeIdentity(scope, inventoryHash.Scope(digest, effectiveRows));
                    scopes.Add(new(identityScope, choices.ToArray(), eligible.ToArray(), []));
                }
                if (_sourceInputs.BaseDependencyRecipe2330 == RetainedCharacterRuleSourceInputs.EssenceDependencyRecipe1244)
                    scopes.AddRange(ReadEssenceDependencyInventory1244().Scopes);
                return _sourcebookInventory800 = scopes.ToArray();
            }
            finally { _readingSourcebooks800 = previous; }
        }

        // Scratch writer owned by one inventory construction. Hash every value afresh;
        // retain no source, digest, or admission result across values or observations.
        // These fixed envelopes use the same ordinal property order and default JSON
        // escaping as CharacterCreationFinalizationDigest.Compute. Streaming their
        // scalar fields avoids a serialize/parse/canonicalize round trip per row.
        private sealed class SourcebookInventoryHash800 : System.Buffers.IBufferWriter<byte>, IDisposable
        {
            private readonly System.Security.Cryptography.IncrementalHash hash =
                System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            private byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(4096);
            private readonly System.Text.Json.Utf8JsonWriter writer;

            internal SourcebookInventoryHash800() => writer = new(this);

            internal string Node(string xml)
            {
                writer.WriteStringValue(xml);
                return Finish();
            }

            internal string Identity(string scope, string container, string entry, int index, int node, string nodeDigest)
            {
                writer.WriteStartObject();
                writer.WriteString("Container", container);
                writer.WriteString("Entry", entry);
                writer.WriteNumber("Node", node);
                writer.WriteNumber("index", index);
                writer.WriteString("nodeDigest", nodeDigest);
                writer.WriteString("scope", scope);
                writer.WriteEndObject();
                return Finish();
            }

            internal string Scope(string digest, IReadOnlyList<string> rows)
            {
                writer.WriteStartObject();
                writer.WriteStartArray("Rows");
                foreach (string row in rows) writer.WriteStringValue(row);
                writer.WriteEndArray();
                writer.WriteString("digest", digest);
                writer.WriteEndObject();
                return Finish();
            }

            private string Finish()
            {
                writer.Flush();
                Span<byte> digest = stackalloc byte[System.Security.Cryptography.SHA256.HashSizeInBytes];
                hash.GetHashAndReset(digest);
                string result = "sha256:" + Convert.ToHexStringLower(digest);
                writer.Reset(this);
                return result;
            }

            public void Advance(int count)
            {
                if ((uint)count > (uint)buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
                hash.AppendData(buffer.AsSpan(0, count));
            }

            public Memory<byte> GetMemory(int sizeHint = 0) { EnsureCapacity(sizeHint); return buffer; }
            public Span<byte> GetSpan(int sizeHint = 0) { EnsureCapacity(sizeHint); return buffer; }

            private void EnsureCapacity(int sizeHint)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
                if (sizeHint <= buffer.Length) return;
                byte[] replacement = System.Buffers.ArrayPool<byte>.Shared.Rent(sizeHint);
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                buffer = replacement;
            }

            public void Dispose()
            {
                writer.Dispose();
                hash.Dispose();
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        private static void ValidateFilterShape800(XElement root)
        {
            // The supported catalogue shape is root/container/entry. Do not silently
            // omit a new source-bearing wrapper that target enumeration cannot address.
            if (root.Element("source") is not null) throw SourcebooksRejected800();
            foreach (var container in root.Elements())
            {
                if (container.Element("source") is not null) throw SourcebooksRejected800();
                foreach (var row in container.Elements())
                    if (row.Descendants("source").Any() && row.Element("id") is null
                        && row.Element("name") is null && row.Element("source") is null)
                        throw SourcebooksRejected800();
            }
        }

        internal CharacterCreationSourcebookSelectionAuthority SourcebookAuthority800()
        {
            var scopes = ReadSourcebookInventory800();
            return new(CharacterCreationSourcebookSelectionAuthority.SchemaV1, _catalogueInputs800!,
                CharacterCreationFinalizationDigest.Compute(_catalogueXml800!),
                CharacterCreationFinalizationDigest.Compute(scopes.Select(scope => new { scope.Identity, scope.Choices }).ToArray()));
        }

        internal P.Result ProjectSourcebooks800(P.Binding binding)
        {
            using var entered = _sourceInputs.Enter();
            var scopes = ReadSourcebookInventory800();
            var input = new P.Input(binding, _catalogueInputs800!, _catalogueXml800!, _profileBooks800!,
                _enabledSourcebooks.Order(StringComparer.Ordinal).ToArray(), scopes.Select(scope => scope.Identity).ToArray(), scopes);
            // P.Result is deeply read-only. Exact input JSON covers every
            // binding field, book, scope, choice and selected/eligible identity.
            // Rebuilding the input above preserves the ordinary source reads.
            var projections2354 = captureProjections2354 is { IsCurrent: true } active2354 ? active2354 : null;
            string? key2354 = projections2354 is null ? null : System.Text.Json.JsonSerializer.Serialize(input);
            if (key2354 is not null && projections2354!.TrySourcebooks(key2354, out var retained2354))
                return retained2354;
            if (!P.TryExecute(input, out var result, out _) || result is null) throw SourcebooksRejected800();
            if (key2354 is not null) projections2354!.RememberSourcebooks(key2354, result);
            return result;
        }

        internal bool TryCaptureSourcebookInputs800(string characterXml, out RetainedCharacterRuleSourceInputs? retained)
        {
            retained = null;
            using var entered = _sourceInputs.Enter();
            // Replay already owns validated, detached input bytes. Observe the same
            // membership under the snapshot lock without serializing an intermediate
            // capture. The enlarged export below still validates every retained file.
            if (_sourceInputs.HasImmutableRetainedInputs7956)
            {
                if (!TryObserveCaptureInputs(out var initial) || initial is null
                    || !_sourceInputs.TryObserveRetainedMembers800(_catalog)) return false;
            }
            else if (!TryCaptureInputs(characterXml, out _)) return false;
            if (!TryResolveCreationEffectivePolicy(out var policy) || policy is null)
                return false;
            var authority = SourcebookAuthority800();
            string probe = CharacterCreationFinalizationDigest.Compute("sourcebooks800-capture");
            _ = ProjectSourcebooks800(new(probe, policy.ProfileInputsDigest, policy.BooksInputsDigest!, probe, probe));
            if (!authority.IsValid() || !_sourceInputs.TryAdmitReuse(_catalog)) return false;
            retained = _sourceInputs.Export(_catalog, characterXml, policy.PolicyDigest, _settingsProfileId, RetainedSelection());
            return !_sourceInputs.HasSourceDrift;
        }

        private void CaptureSourcebookDependencies11202()
        {
            // Reuse the real authority consumers, including absence checks and
            // catalogue contributors. Never synthesize inventories or add files
            // from the host when replaying a retained archive.
            if (!TryResolveCreationEffectivePolicy(out var policy) || policy is null)
                throw SourcebooksRejected800();
            var authority = SourcebookAuthority800();
            string probe = CharacterCreationFinalizationDigest.Compute("sourcebooks800-capture");
            _ = ProjectSourcebooks800(new(probe, policy.ProfileInputsDigest, policy.BooksInputsDigest!, probe, probe));
            if (!authority.IsValid()) throw SourcebooksRejected800();
        }
    }
}
