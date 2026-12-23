using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class RuleSourceAccounting
    {
        private string? nativeLifestyleCompleteRequest4018;

        // The application calls this only for an actual V4 Complete request,
        // after enabling purchase/Complete accounting and before resolver access.
        // Complete skill-cap accounting alone also serves Essence-only requests.
        public override void EnableNativeLifestyleComplete4018(CharacterCreationCompletionReviewRequest request)
        {
            if (request.PolicyRequirement != CharacterCreationPolicyRequirement.Complete
                || request.RuleSourceExecutionSchema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                || request.RuleSourceCaptureDigest != captureDigest
                || currentInterpretationLocked || files.Count != 0 || purchaseCatalogues.Count != 0
                || !CapturePurchases || !captureCompleteSkillCaps || UsePrePurchaseInputs
                || CurrentSourceSemantics || currentEnvironmentProfile is not null
                || resolver._creationSourceExecutionSchema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                || !HasNativeLifestyleInputs4045
                || inputs.ProfileId != NativeSr5CreationProfiles.Priority || inputs.SelectionInputs.Count != 1) return;
            nativeLifestyleCompleteRequest4018 ??= CharacterCreationFinalizationDigest.Compute(request);
        }

        internal bool HasRetainedNativeLifestyle4018(SourceDataContext context)
            => nativeLifestyleCompleteRequest4018 is not null && CapturePurchases && captureCompleteSkillCaps && !UsePrePurchaseInputs
                && !CurrentSourceSemantics && currentEnvironmentProfile is null
                && HasNativeLifestyleInputs4045
                && inputs.ProfileId == NativeSr5CreationProfiles.Priority && inputs.SelectionInputs.Count == 1
                && ReferenceEquals(context.SourceInputs.Accounting, this)
                && context.SourceInputs.HasImmutableRetainedInputs7956
                && context.MatchesNativeLifestyleSelection4018(inputs);

        // Opening and Complete replay must project identical retained inputs.
        // This admits only the input grammar; Complete opt-in and authenticated
        // merger/consumer execution remain separate requirements.
        internal bool HasRetainedNativeLifestyleInputProjection4018(SourceDataContext context)
            => sourcebookSelection800
                && resolver._creationSourceExecutionSchema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                && !UsePrePurchaseInputs && !CurrentSourceSemantics && currentEnvironmentProfile is null
                && HasNativeLifestyleInputs4045
                && inputs.ProfileId == NativeSr5CreationProfiles.Priority && inputs.SelectionInputs.Count == 1
                && ReferenceEquals(context.SourceInputs.Accounting, this)
                && context.SourceInputs.HasImmutableRetainedInputs7956 && !context.SourceInputs.HasSourceDrift
                && context.MatchesNativeLifestyleSelection4018(inputs)
                && context.HasPinnedNativeLifestyleCatalog4045()
                && !context.SourceInputs.HasSourceDrift;
    }

    private sealed partial class SourceDataContext
    {
        // A private retained-reader capability, never an amendment execution or
        // source completion receipt. The consumer still needs the real merger.
        private bool UsesRetainedNativeLifestyle4018
            => _sourceInputs.Accounting?.HasRetainedNativeLifestyle4018(this) == true;

        private bool UsesRetainedNativeLifestyleInputProjection4018
            => _sourceInputs.Accounting?.HasRetainedNativeLifestyleInputProjection4018(this) == true;

        internal bool MatchesNativeLifestyleSelection4018(RetainedCharacterRuleSourceInputs retained)
        {
            using var read = _sourceInputs.Enter();
            if (retained.ProfileId != NativeSr5CreationProfiles.Priority || retained.SelectionInputs.Count != 1
                || _sourceInputs.CreationSourceExecutionSchema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                || _settingsProfileId != NativeSr5CreationProfiles.Priority
                || SettingsFile != NativeSr5CreationProfiles.SettingsFile
                || _buildMethod != CharacterCreationBuildMethods.Priority
                || _sourceInputs.StandaloneSettings5691 is not null
                || _sourceInputs.HasSourceDrift || _catalog.Overlays.Any(pack => pack.Enabled)
                || _customDirectories.Count != 1 || !MatchesRetainedSelection(retained)
                || CharacterCreationSkillsDigest.ComputeUtf8(retained.CharacterXml) != _rawCharacterXmlDigest
                || _character.Name != "character"
                || !ExactNativeSelectionLeaf4011(_character, "settings", _settingsProfileId)
                || !ExactNativeSelectionLeaf4011(_character, "buildmethod", CharacterCreationBuildMethods.Priority)
                || !ExactNativeSelectionLeaf4011(_character, "gameedition", "SR5")
                || !ExactNativeSelectionLeaf4011(_character, CharacterCreationLifestyleMechanicsRules.CapabilityElement,
                    CharacterCreationLifestyleMechanicsRules.Capability)
                || _character.Elements().Where(node => node.Name.LocalName == "created").ToArray() is not [var created]
                || created.Name != "created" || created.HasAttributes || created.Nodes().ToArray() is not [XText text]
                || text.GetType() != typeof(XText) || !bool.TryParse(text.Value, out bool isCreated) || isCreated
                || _character.Elements().Where(node => node.Name.LocalName == "customdatadirectorynames")
                    .ToArray() is not [var savedSelection]
                || !PlainNativeSelectionContainer4011(savedSelection, "customdatadirectorynames")
                || savedSelection.Elements().Count() != 1
                || !ExactNativeSelectionLeaf4011(savedSelection, "directoryname", _customDirectories[0].Name)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId, string.Empty, out var profile)
                || profile is null || profile.Name != "setting" || profile.HasAttributes
                || !ExactNativeSelectionLeaf4011(profile, "id", _settingsProfileId)
                || !ExactNativeSelectionLeaf4011(profile, "buildmethod", CharacterCreationBuildMethods.Priority)
                || profile.Elements().Where(node => node.Name.LocalName == "customdatadirectorynames")
                    .ToArray() is not [var selection]
                || !PlainNativeSelectionContainer4011(selection, "customdatadirectorynames")
                || selection.Elements().ToArray() is not [var entry]
                || !PlainNativeSelectionContainer4011(entry, "customdatadirectoryname")
                || !entry.Elements().Select(node => node.Name).SequenceEqual(
                    new XName[] { "directoryname", "enabled", "order" })
                || !ExactNativeSelectionLeaf4011(entry, "directoryname", NativeSr5CreationProfiles.PackageSelectionKey)
                || !ExactNativeSelectionLeaf4011(entry, "enabled", "True")
                || !ExactNativeSelectionLeaf4011(entry, "order", "0")
                || !TryResolveProfileDirectories(profile, _catalog, out var resolved)
                || resolved.Length != 1
                || !retained.MatchesSelection(_settingsProfileId, resolved.Select(directory =>
                    new RetainedCharacterRuleSourceInputs.Selection(directory.Name, directory.Path,
                        directory.ManifestId?.ToString("D") ?? string.Empty, string.Join('.', directory.Version.Parts))))
                // Validate the actual inventory, manifest and both pinned byte
                // hashes. A matching profile or package name is insufficient.
                || !TryValidateNativeCreationPackage(_character, _settingsProfileId, profile, resolved)) return false;
            return !_sourceInputs.HasSourceDrift;
        }
    }
}
