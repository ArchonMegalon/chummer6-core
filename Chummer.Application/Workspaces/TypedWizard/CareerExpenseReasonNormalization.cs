namespace Chummer.Application.Workspaces.TypedWizard;

internal interface ICareerExpenseReasonNormalizationAuthority
{
    string LanguageCode { get; }
    string NormalizeLoadedReason(string savedReason);
}

// Pinned Chummer5 5.225 String_Expense_Refund values, matching the existing
// editor. The request carries a language identity, never a normalization delegate.
internal sealed record CareerExpenseReasonNormalization(string LanguageCode, string RefundLabel)
    : ICareerExpenseReasonNormalizationAuthority
{
    public static CareerExpenseReasonNormalization ForLanguage(string language) => language switch
    {
        "en-us" => new(language, "Refund"),
        "de-de" => new(language, "Rückerstattung"),
        "fr-fr" => new(language, "Rembourser"),
        "ja-jp" => new(language, "払い戻し"),
        "pt-br" => new(language, "Reembolso"),
        "zh-cn" => new(language, "退还"),
        _ => throw new InvalidOperationException("The expense reason normalization language is unavailable.")
    };

    public string NormalizeLoadedReason(string savedReason)
    {
        string suffix = " (" + RefundLabel + ")";
        string normalized = savedReason.EndsWith(suffix, StringComparison.Ordinal)
            ? savedReason[..^suffix.Length] : savedReason;
        return normalized.Replace("🡒", "->", StringComparison.Ordinal);
    }
}
