using Chummer.Contracts.Characters;

namespace Chummer.Rulesets.Sr6;

/// <summary>
/// Completion admission for learned complex forms, separate from historical draft payloads.
/// The maintained German 2024 Core facts at pp180-185/189-191/201 admit identities
/// and variants only (docs/SR6_CREATION_METHODS_20260921.md). Neither published
/// SR6_RULEFACT_REGISTRY.generated.json supplies their runtime statistics. A source
/// anchor or the registry's overall readiness verdict does not admit those statistics.
/// No drain, duration, target, effects or GM approval may be inferred from a name.
/// </summary>
public static class Sr6CreationComplexFormProfiles
{
    /// <summary>
    /// Matches the projector's current completion rule: every selected form, including
    /// Editor, blocks completion. Null means no form selection; an empty reviewed
    /// selection has no runtime blocker. Malformed or unknown rows fail closed.
    /// This does not replace full saved-ledger validation or mandatory-step review.
    /// </summary>
    public static string? GetCompletionBlocker(Sr6CreationComplexFormPreview? preview)
    {
        if (preview is null) return null;
        if (preview.Forms is null) return Sr6CreationComplexFormBlockers.RuntimeStats;
        foreach (var form in preview.Forms)
        {
            if (form?.Choice is null) return Sr6CreationComplexFormBlockers.RuntimeStats;
            if (Sr6CreationComplexFormRules.GetCompletionBlocker(form.Choice.CatalogId) is { } blocker)
                return blocker;
        }
        return null;
    }
}
