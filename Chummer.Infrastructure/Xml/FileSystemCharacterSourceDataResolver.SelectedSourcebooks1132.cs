using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using P = Chummer.Application.Characters.CharacterCreationSourcebookSelectionProjection;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    // A selected package's import warnings are not an execution witness. For
    // new native V4 reads, independently execute the complete sourcebook
    // projection under both interpretations, retaining only this one domain.
    // This does not admit a workspace, history, amendment effect or Complete.
    private static CharacterCreationRuleSourceResolution? CreateSelectedSourcebookResolution1132(
        RetainedCharacterRuleSourceInputs inputs, string digest,
        CharacterCreationSourcebookSelectionAuthority authority, string? schema)
    {
        if (schema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
            || inputs.CompatibilityProfile is not (Chummer5aLegacyImportCompatibility.ProfileV2
                or Chummer5aLegacyImportCompatibility.ProfileV3)
            || !inputs.IsPortable || CharacterRetainedSettingsFile.IsFileSelector(inputs.ProfileId)
            || !RetainedCharacterRuleSourceInputs.HasVehicleWorkshopRecipe2330(inputs.DependencyRecipe1244)
            || inputs.Catalog.Overlays.Any(pack => pack.Enabled)
            || inputs.SelectionInputs.Count == 0
            || inputs.CompatibilityDiagnostics.Count == 0
            || inputs.CompatibilityDiagnostics.Any(row => row.Severity != RulePackResolutionSeverityLevels.Warning
                || row.MessageKey is not ("chummer5a-import.selected-effects-unverified"
                    or "chummer5a-import.amend-semantics-unverified"))) return null;
        try
        {
            // The profile and saved directory list have already been replayed
            // byte-for-byte by VerifySourcebookInputs800. Limit this successor
            // to the existing native Priority/Sum-to-Ten source interpretation.
            var character = XDocument.Parse(inputs.CharacterXml).Root;
            if (character is null || character.Elements("settings").ToArray() is not [var setting]
                || setting.HasAttributes || setting.HasElements || setting.Value != inputs.ProfileId
                || character.Elements("buildmethod").ToArray() is not [var method]
                || method.HasAttributes || method.HasElements
                || method.Value is not (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen)
                || !CharacterCreationBootstrapProfiles.IsExactCanonicalTuple(method.Value, setting.Value)
                || character.Elements(CharacterCreationLifestyleMechanicsRules.CapabilityElement).ToArray() is not [var marker]
                || marker.HasAttributes || marker.HasElements
                || marker.Value != CharacterCreationLifestyleMechanicsRules.Capability) return null;
            var historical = ProjectFrozenSourcebooks11202(inputs, digest, authority, null, null);
            var current = ProjectFrozenSourcebooks11202(inputs, digest, authority,
                CurrentCharacterRuleSourceSemantics.ProfileV7, CurrentCharacterRuleSourceSemantics.FingerprintV7);
            if (historical is null || current is null
                || CharacterCreationFinalizationDigest.Compute(historical)
                    != CharacterCreationFinalizationDigest.Compute(current)) return null;
            // Only the independently validated native Priority package can use
            // Complete accounting. The generic adapter remains sourcebooks-only.
            return RuleSourceAccounting.CreateNativeExecution4045(inputs, digest, authority, schema, current)
                ?? new SelectedSourcebookResolution1132(new RuleSourceAccounting(inputs, digest,
                sourcebooks800: true, sourceExecutionSchema: schema), current);
        }
        catch (Exception error) when (IsCaptureRejection(error)) { return null; }
    }

    // Like the owner-admitted frozen adapter, this supplies sourcebook filtering
    // only. Other execution capabilities retain their base refusal. Every use
    // reruns the projection against the exact captured authority and bindings.
    private sealed class SelectedSourcebookResolution1132(RuleSourceAccounting accounting, P.Result projection)
        : CharacterCreationRuleSourceResolution
    {
        public override ICharacterSourceDataResolver Resolver => accounting.Resolver;
        public override bool EnableCandidateSourcebookSelection() => accounting.EnableCandidateSourcebookSelection();
        public override IReadOnlyDictionary<string, string> ConsumeSkillLimits(IReadOnlyDictionary<string, int> completedLimits)
            => new Dictionary<string, string>(StringComparer.Ordinal);
        public override P.Result? ConsumeSourcebookSelection(CharacterCreationCompletionReviewInputs current,
            CharacterCreationCompletionReviewRequest request)
        {
            var result = accounting.ConsumeSourcebookSelection(current, request);
            return result is not null && result.Schema == projection.Schema
                && result.CatalogueInputsDigest == projection.CatalogueInputsDigest
                && result.CatalogueXmlDigest == projection.CatalogueXmlDigest
                && CharacterCreationFinalizationDigest.Compute(result.EnabledBooks)
                    == CharacterCreationFinalizationDigest.Compute(projection.EnabledBooks)
                && CharacterCreationFinalizationDigest.Compute(result.Scopes)
                    == CharacterCreationFinalizationDigest.Compute(projection.Scopes) ? result : null;
        }
    }
}
