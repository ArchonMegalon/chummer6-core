using System.Text.Json;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterCreationCompleteRuleSourceExecution
{
    // Two bounded diagnostic snapshots per private source execution. Resolve creates this
    // execution for the current request; it is never a wire or retained capability.
    // Actual source consumption, campaign observations and Apply still execute.
    private readonly int assessmentThread = Environment.CurrentManagedThreadId;
    private string? assessmentKey;
    private byte[]? assessmentJson;
    private string? authorityDiagnosticKey;
    private byte[]? authorityDiagnosticJson;
    private const int MaximumAssessmentBytes = 1024 * 1024;

    internal CharacterCreationCompleteAssessment FullAuthorityDiagnostic(
        CharacterCreationCompletionReviewInputs currentInputs, CharacterCreationCompletionReviewRequest currentRequest,
        Func<CharacterCreationCompleteAssessment> evaluate)
    {
        string Key()
        {
            // Full review usually supplies this execution's own graphs. Digest
            // each distinct graph once per guard. Nothing survives into the
            // separate guard after evaluation or deserialization.
            string inputDigest = CharacterCreationFinalizationDigest.Compute(currentInputs);
            string requestDigest = CharacterCreationFinalizationDigest.Compute(currentRequest);
            return DiagnosticKey(
                CharacterCreationFinalizationDigest.Compute(new { Inputs = inputDigest, Request = requestDigest }),
                ReferenceEquals(currentInputs, Inputs) ? inputDigest : CharacterCreationFinalizationDigest.Compute(Inputs),
                ReferenceEquals(currentRequest, request) ? requestDigest : CharacterCreationFinalizationDigest.Compute(request));
        }
        return ReuseDiagnostic(Key, evaluate, ref assessmentKey, ref assessmentJson);
    }

    // Full and selected routes independently reconstruct their policy projection.
    // Reuse only the pure diagnostic of the exact arguments they then supply.
    // This retains neither a witness admission nor executed consumer coverage.
    internal CharacterCreationCompleteAssessment AuthorityDiagnostic(object arguments,
        Func<CharacterCreationCompleteAssessment> evaluate)
        => ReuseDiagnostic(() => DiagnosticKey(CharacterCreationFinalizationDigest.Compute(arguments),
                CharacterCreationFinalizationDigest.Compute(Inputs), CharacterCreationFinalizationDigest.Compute(request)),
            evaluate, ref authorityDiagnosticKey, ref authorityDiagnosticJson);

    private string DiagnosticKey(string arguments, string inputsDigest, string requestDigest)
        => CharacterCreationFinalizationDigest.Compute(new
        {
            Arguments = arguments,
            ExecutionInputs = inputsDigest,
            ExecutionRequest = requestDigest,
            HasNativeFocusSources1339
        });

    private CharacterCreationCompleteAssessment ReuseDiagnostic(Func<string> currentKey,
        Func<CharacterCreationCompleteAssessment> evaluate, ref string? retainedKey, ref byte[]? retainedJson)
    {
        if (Environment.CurrentManagedThreadId != assessmentThread) return evaluate();
        // Hash the actual complete graphs on every access, including the private
        // execution's inputs/request. Caller-supplied snapshot digests alone
        // cannot retain a diagnostic after any selection, source or policy edit.
        string key = currentKey();
        if (retainedKey == key && retainedJson is { } retained)
        {
            // No mutable obligation list is shared with a caller or consumer.
            var restored = JsonSerializer.Deserialize<CharacterCreationCompleteAssessment>(retained)!;
            if (currentKey() == key) return restored;
            retainedKey = null; retainedJson = null;
            return evaluate();
        }
        var result = evaluate();
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(result);
        if (bytes.Length <= MaximumAssessmentBytes && currentKey() == key)
        { retainedKey = key; retainedJson = bytes; }
        else { retainedKey = null; retainedJson = null; }
        return result;
    }
}
