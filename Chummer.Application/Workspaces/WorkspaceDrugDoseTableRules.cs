using System.Security.Cryptography;
using System.Text.Json;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

/// <summary>
/// A bounded campaign-ruling profile over the existing recipe compiler. It does
/// not fill the missing published custom-drug duration/aftermath rules with zero.
/// Only the exact Standard/Tank catalog case has been reviewed for this profile.
/// </summary>
public static class WorkspaceDrugDoseTableRules
{
    public const string Profile = "sr5.custom.tank.table-ruling.v1";
    public const string ChoiceCode = "drug-dose-table-ruling-required";
    public const string ChoiceReason = "Automatic custom-drug duration, delivery and aftermath rules are unavailable. "
        + "For Standard/Tank only, explicitly confirm a campaign duration and Injection delivery ruling, and acknowledge "
        + "that crash/addiction remain outstanding. This records a table ruling, not complete published SR5 rules. "
        + "Overlapping use and re-dose while aftermath is outstanding are unsupported.";
    private static readonly Guid Tank = Guid.Parse("33ae6b1c-62f6-4824-967d-0e2b37c7d1b9");
    private static readonly Guid Standard = Guid.Parse("b00a075a-2c2c-4816-bb4a-0d0a33d06370");
    // Frozen compatibility evidence, not a rulebook citation. See the accompanying
    // rule-evidence document for the distinction and the absent published facts.
    private const string SourcePrefix = "git:0ada76e0160a8eaf37f75dc888cbbb16718c0855:Chummer/";
    private static readonly string[] Sources =
    [
        SourcePrefix + "data/drugcomponents.xml#drugcomponent:33ae6b1c-62f6-4824-967d-0e2b37c7d1b9 (CF 190)",
        SourcePrefix + "Backend/Equipment/Drugs.cs#Speed (9 seconds plus component modifiers)",
        SourcePrefix + "Forms/Creation Forms/CreateCustomDrug.cs#cmdOK_Click (one initial dose)"
    ];
    private static readonly string[] Obligations =
    [
        "Crash/comedown policy is unresolved; zero additional component damage is not a no-crash rule.",
        "Addiction timing, test and consequences require table resolution; rating/threshold are recipe facts only.",
        "Stacking and re-dose are unsupported. No further use is admitted while these obligations remain outstanding."
    ];

    public static bool ValidRuling(WorkspaceDrugDoseTableRuling? ruling)
        => ruling is { Confirmed: true, AcknowledgePendingAftermath: true, DurationSeconds: > 0 }
           && ruling.Delivery == "Injection" && Text(ruling.RulingReference, 512);

    private static bool Text(string? value, int maximum) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximum && !value.Any(char.IsControl);
    private static bool Hex(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static bool Supports(CharacterCustomDrugQuote quote)
    {
        var effects = quote.Effects;
        return quote.Exact && quote.GradeId.Value == Standard && quote.Components.Count == 1
            && quote.Components[0].ComponentId.Value == Tank && quote.Components[0].Level == 0
            && quote.Components[0].SourceBook == "CF" && quote.Components[0].Page == "190"
            && quote.AddictionRating == 6 && quote.AddictionThreshold == 2
            && effects.Attributes.Count == 3
            && effects.Attributes.Count(a => a.Attribute == "BOD" && a.Value == 2) == 1
            && effects.Attributes.Count(a => a.Attribute == "CHA" && a.Value == -2) == 1
            && effects.Attributes.Count(a => a.Attribute == "WIL" && a.Value == 1) == 1
            && effects.Qualities.Count == 1 && effects.Qualities[0].Name == "High Pain Tolerance"
            && effects.Qualities[0].Rating == 3 && effects.Limits.Count == 0 && effects.Information.Count == 0
            && effects.Initiative == 0 && effects.InitiativeDice == 0 && effects.Speed == 0
            && effects.Duration == 0 && effects.CrashDamage == 0;
    }

    public static bool TryPlan(WorkspaceDrugDoseReview review, CharacterCustomDrugQuote quote,
        WorkspaceDrugDoseTime? time, WorkspaceDrugDoseTableRuling? ruling,
        out WorkspaceDrugDosePlan? plan, out string error)
    {
        plan = null;
        error = "This recipe, grade or effect is not supported by the reviewed Standard/Tank table-ruling profile.";
        if (!Supports(quote)) return false;
        error = ChoiceReason;
        if (!ValidRuling(ruling) || time is not { Seconds: >= 0 } || !Text(time.ClockId, 128)) return false;
        // Checked arithmetic rejects overflow; no duration cap masquerades as a rule.
        if (time.Seconds > long.MaxValue - 9 || ruling!.DurationSeconds > long.MaxValue - time.Seconds - 9)
        { error = "The explicit campaign time or duration is outside the supported clock range."; return false; }
        var evidence = new WorkspaceDrugDoseTableEvidence(ruling, review.RecipeDigest, review.CatalogDigest,
            review.RulesDigest, review.RuleStateDigest, quote.AddictionRating, quote.AddictionThreshold,
            quote.Effects.CrashDamage, Sources.ToArray(), Obligations.ToArray());
        var contributions = quote.Effects.Attributes.Select(a => new WorkspaceDrugDoseContribution("attribute:" + a.Attribute, a.Value))
            .Concat(quote.Effects.Qualities.Select(q => new WorkspaceDrugDoseContribution("quality:" + q.Name, q.Rating))).ToArray();
        plan = new(review.TargetDrugId, 1, WorkspaceWizardTransaction.Hash(new
        { review.RecipeDigest, review.CatalogDigest, review.RulesDigest, review.RuleStateDigest, Profile }),
            Profile, ruling.Delivery, time, time.Seconds + 9, time.Seconds + 9 + ruling.DurationSeconds,
            contributions, WorkspaceDrugDoseAftermath.PendingTableResolution) { TableEvidence = evidence };
        error = "";
        return true;
    }

    public static Guid OperationIdentity(OwnerScope owner, CharacterWorkspaceId workspace, long revision,
        WorkspaceWizardAction action) => new(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { Owner = owner.NormalizedValue, Workspace = workspace, Revision = revision,
            ActionDigest = WorkspaceWizardTransaction.Hash(action) }))[..16]);

    public static bool ValidEvidence(WorkspaceDrugDosePlan plan)
    {
        var evidence = plan.TableEvidence;
        return plan.RuleProfileId == Profile && plan.Doses == 1 && evidence is not null
            && ValidRuling(evidence.Ruling) && plan.Delivery == evidence.Ruling.Delivery
            && plan.ConsumedAt.Seconds <= long.MaxValue - 9 && plan.StartsAtSeconds == plan.ConsumedAt.Seconds + 9
            && plan.ExpiresAtSeconds - plan.StartsAtSeconds == evidence.Ruling.DurationSeconds
            && Hex(evidence.RecipeDigest) && Hex(evidence.CatalogDigest) && Hex(evidence.RulesDigest) && Hex(evidence.RuleStateDigest)
            && evidence.AddictionRating == 6 && evidence.AddictionThreshold == 2 && evidence.AdditionalCrashDamage == 0
            && evidence.SourceReferences is not null && evidence.SourceReferences.SequenceEqual(Sources)
            && evidence.OutstandingObligations is not null && evidence.OutstandingObligations.SequenceEqual(Obligations)
            && plan.SourceAuthorityDigest == WorkspaceWizardTransaction.Hash(new
            { evidence.RecipeDigest, evidence.CatalogDigest, evidence.RulesDigest, evidence.RuleStateDigest, Profile })
            && plan.Contributions is { Count: 4 }
            && plan.Contributions.Count(c => c is { Target: "attribute:BOD", Delta: 2 }) == 1
            && plan.Contributions.Count(c => c is { Target: "attribute:CHA", Delta: -2 }) == 1
            && plan.Contributions.Count(c => c is { Target: "attribute:WIL", Delta: 1 }) == 1
            && plan.Contributions.Count(c => c is { Target: "quality:High Pain Tolerance", Delta: 3 }) == 1;
    }
}
