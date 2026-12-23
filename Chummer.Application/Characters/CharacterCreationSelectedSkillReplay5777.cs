using System.Text.Json;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

// One canonical skill evaluation, owned by a single selected Replay invocation.
// Neither retained previews nor caller-supplied execution evidence can populate it.
internal sealed class CharacterCreationSelectedSkillReplay5777
{
    private readonly byte[] arguments;
    private readonly bool allowDiceOnlyGrants;
    private byte[]? preview;

    private CharacterCreationSelectedSkillReplay5777(byte[] arguments,
        CharacterCreationFoundationResult<CharacterCreationAttributeSkillsPreview> result, bool allowDiceOnlyGrants)
    {
        this.arguments = arguments;
        this.allowDiceOnlyGrants = allowDiceOnlyGrants;
        Result = result;
        if (result.Outcome == CharacterCreationFoundationOutcomes.Success
            && result.Blockers.Count == 0 && result.Value is { Blockers.Count: 0 } value)
            preview = JsonSerializer.SerializeToUtf8Bytes(value);
    }

    internal CharacterCreationFoundationResult<CharacterCreationAttributeSkillsPreview> Result { get; }

    internal static CharacterCreationSelectedSkillReplay5777 Evaluate(
        CharacterCreationSkillsCompletionInputs inputs, CharacterCreationCompletionSelections choices,
        CancellationToken cancellationToken, bool projectFundedGroups = true,
        IReadOnlyList<CharacterCreationQualitySelection>? qualities = null,
        IEnumerable<string>? grantedQualityXml = null, bool allowDiceOnlyGrants = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes = SerializeArguments(inputs, choices, projectFundedGroups, qualities, grantedQualityXml, allowDiceOnlyGrants);
        // Evaluate the exact private snapshot recorded in the key, including nested
        // lists. A mutable caller cannot change authority between keying and validation.
        var frozen = JsonSerializer.Deserialize<Arguments>(bytes)!;
        var result = frozen.Qualities is { } selections
            ? CharacterCreationSkillsService.PreviewCompletionKnowledgePurchases(frozen.Inputs, frozen.Choices,
                selections, frozen.GrantedQualityXml!, cancellationToken, captureExecution: true,
                allowDiceOnlyGrants: frozen.AllowDiceOnlyGrants, projectFundedGroups: frozen.ProjectFundedGroups)
            : CharacterCreationSkillsService.PreviewCompletionPurchases(frozen.Inputs,
                frozen.Choices.AttributeAllocations, frozen.Choices.SkillAllocations, frozen.Choices.GroupAllocations,
                frozen.Choices.SkillKarmaPurchases, cancellationToken, captureExecution: true,
                projectFundedGroups: frozen.ProjectFundedGroups);
        return new(bytes, result, frozen.AllowDiceOnlyGrants);
    }

    internal bool TryReuse(CharacterCreationSkillsCompletionInputs inputs, CharacterCreationCompletionSelections choices,
        out CharacterCreationFoundationResult<CharacterCreationAttributeSkillsPreview>? result,
        bool projectFundedGroups = true, IReadOnlyList<CharacterCreationQualitySelection>? qualities = null,
        IEnumerable<string>? grantedQualityXml = null, bool allowDiceOnlyGrants = false)
    {
        result = null;
        if (preview is null) return false;
        var grants = qualities is null ? null : (grantedQualityXml ?? []).ToArray();
        // Complete V4 permits dice-only grants, but policy consumption retains its
        // stricter gate. Check that gate even when all other work can be reused.
        // The flag affects only this gate in PreviewCompletionKnowledgePurchases.
        if (this.allowDiceOnlyGrants && !allowDiceOnlyGrants && qualities is not null
            && !CharacterCreationSkillsService.HasUnsupportedCompletionSkillModifiers(grants!))
            allowDiceOnlyGrants = true;
        if (!arguments.AsSpan().SequenceEqual(
                SerializeArguments(inputs, choices, projectFundedGroups, qualities, grants, allowDiceOnlyGrants)))
            return false;
        // The returned result may have exposed arrays. Reconstitute our private
        // result bytes, then consume this single-use receipt. The caller still
        // compares the entire canonical preview with the actual evaluation.
        result = new(CharacterCreationFoundationOutcomes.Success,
            JsonSerializer.Deserialize<CharacterCreationAttributeSkillsPreview>(preview)!, []);
        preview = null;
        return true;
    }

    private static byte[] SerializeArguments(CharacterCreationSkillsCompletionInputs inputs,
        CharacterCreationCompletionSelections choices, bool projectFundedGroups,
        IReadOnlyList<CharacterCreationQualitySelection>? qualities, IEnumerable<string>? grantedQualityXml,
        bool allowDiceOnlyGrants)
        => JsonSerializer.SerializeToUtf8Bytes(new Arguments(inputs, choices, projectFundedGroups, qualities,
            qualities is null ? null : (grantedQualityXml ?? []).ToArray(), allowDiceOnlyGrants));

    private sealed record Arguments(CharacterCreationSkillsCompletionInputs Inputs,
        CharacterCreationCompletionSelections Choices, bool ProjectFundedGroups,
        IReadOnlyList<CharacterCreationQualitySelection>? Qualities,
        IReadOnlyList<string>? GrantedQualityXml, bool AllowDiceOnlyGrants);
}
