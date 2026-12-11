using System.Text.Json.Serialization;
using Chummer.Contracts.Characters;

namespace Chummer.Contracts.Workspaces;

// Closed domain commands. No document, XML patch, resolver or caller-provided
// mutation delegate crosses the workspace boundary.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "operation")]
[JsonDerivedType(typeof(WorkspaceCalendarAdd), "calendar-add")]
[JsonDerivedType(typeof(WorkspaceCalendarEdit), "calendar-edit")]
[JsonDerivedType(typeof(WorkspaceCalendarDelete), "calendar-delete")]
[JsonDerivedType(typeof(WorkspaceEdgeUse), "edge")]
[JsonDerivedType(typeof(WorkspaceWeaponFire), "fire")]
[JsonDerivedType(typeof(WorkspaceAttributeAdvance), "attribute")]
[JsonDerivedType(typeof(WorkspaceActiveSkillAdvance), "active-skill")]
[JsonDerivedType(typeof(WorkspaceKnowledgeSkillAdvance), "knowledge-skill")]
[JsonDerivedType(typeof(WorkspaceAttributeCorrection), "attribute-correction")]
[JsonDerivedType(typeof(WorkspaceAliasEdit), "alias-edit")]
[JsonDerivedType(typeof(WorkspaceConditionCorrection), "condition-correction")]
[JsonDerivedType(typeof(WorkspaceManualKarmaEdit), "manual-karma")]
[JsonDerivedType(typeof(WorkspaceKarmaExpenseEdit), "karma-expense-edit")]
[JsonDerivedType(typeof(WorkspaceNuyenExpenseEdit), "nuyen-expense-edit")]
[JsonDerivedType(typeof(WorkspaceManualNuyenEdit), "manual-nuyen")]
[JsonDerivedType(typeof(WorkspaceRunContacts), "run-contacts")]
[JsonDerivedType(typeof(WorkspaceDrugDoseApply), "drug-dose-apply")]
[JsonDerivedType(typeof(WorkspaceDrugDoseAdvanceTime), "drug-dose-time")]
[JsonDerivedType(typeof(WorkspaceDrugDoseInspect), "drug-dose-review")]
public abstract record WorkspaceWizardAction;

// Complete replacement, including an explicit empty selection. RewardId is the
// same caller-owned logical identity used by After Run, not a table action/overlay ID.
public sealed record WorkspaceRunContacts(Guid RewardId, Guid? ExpectedRewardId,
    IReadOnlyList<Guid> ExpectedContactIds, IReadOnlyList<Guid> ContactIds) : WorkspaceWizardAction;

public sealed record WorkspaceConditionCorrection(bool Physical, int ExpectedFilled,
    int ExpectedMaximum, int Filled, string SourceAuthorityDigest, bool Confirmed) : WorkspaceWizardAction;

// Literal metadata text (including empty/whitespace aliases when the character
// still has a legal display name). The bound is UTF-16 code units, not XML bytes.
public sealed record WorkspaceAliasEdit(string Alias) : WorkspaceWizardAction
{
    public const int MaximumAliasLength = 256;
}
public sealed record WorkspaceCalendarAdd(string CalendarRevision, string SourceAuthorityDigest,
    CharacterCareerCalendarWeekIdentity NewIdentity, int FirstYear, int FirstWeek) : WorkspaceWizardAction;
public sealed record WorkspaceCalendarEdit(string CalendarRevision, string SourceAuthorityDigest,
    CharacterCareerCalendarWeekState ExpectedWeek, string LogicalRevision, string SourceRevision,
    string Notes, string NotesColor) : WorkspaceWizardAction;
public sealed record WorkspaceCalendarDelete(string CalendarRevision, string SourceAuthorityDigest,
    CharacterCareerCalendarWeekState ExpectedWeek, string LogicalRevision, string SourceRevision,
    bool Confirmed) : WorkspaceWizardAction;
public sealed record WorkspaceEdgeUse(CharacterCareerEdgeUseState ExpectedState,
    CharacterCareerEdgeUseAction Action) : WorkspaceWizardAction;
public sealed record WorkspaceWeaponFire(CharacterWeaponFireIdentity Identity, string NodeRevision,
    CharacterWeaponFireMode Mode, bool ConfirmedPartial) : WorkspaceWizardAction;
public sealed record WorkspaceAttributeAdvance(CharacterCareerAttributeAdvanceQuote ExpectedAttribute,
    string LogicalRevision, string SourceRevision, string RuleDigest, bool Confirmed,
    Guid ExpenseId, DateTime ExpenseDateLocal) : WorkspaceWizardAction;
public sealed record WorkspaceAttributeCorrection(CharacterCareerAttributeAdvanceReceipt OriginalReceipt,
    string ReceiptDigest, bool Confirmed, Guid CorrectionId, string Reason) : WorkspaceWizardAction;
public sealed record WorkspaceActiveSkillAdvance(CharacterCareerActiveSkillAdvanceQuote ExpectedSkill,
    string RuleDigest, bool Confirmed, Guid ExpenseId, DateTime ExpenseDateLocal) : WorkspaceWizardAction;
public sealed record WorkspaceKnowledgeSkillAdvance(CharacterCareerKnowledgeSkillAdvanceQuote ExpectedSkill,
    string RuleDigest, bool Confirmed, Guid ExpenseId, DateTime ExpenseDateLocal,
    Guid? LearningSourceSkillId = null, string? LearningName = null, string? LearningCategory = null) : WorkspaceWizardAction;
public sealed record WorkspaceManualKarmaEdit(CharacterCareerManualKarmaState ExpectedState,
    CharacterCareerManualKarmaAction Action, int Amount, string Reason, DateTime ExpenseDateLocal,
    bool Refund, bool KarmaNuyenExchange, bool ForceCareerVisible) : WorkspaceWizardAction;
public sealed record WorkspaceKarmaExpenseEdit(int ExpectedAvailableKarma,
    CharacterCareerKarmaExpenseEntry ExpectedExpense, decimal Amount, string Reason, DateTime ExpenseDateLocal,
    string ExpectedReasonNormalizationLanguage = "en-us") : WorkspaceWizardAction;
public sealed record WorkspaceNuyenExpenseEdit(decimal ExpectedAvailableNuyen,
    CharacterCareerNuyenExpenseEntry ExpectedExpense, decimal Amount, string Reason,
    DateTime ExpenseDateLocal) : WorkspaceWizardAction;
public sealed record WorkspaceManualNuyenEdit(CharacterCareerManualNuyenState ExpectedState,
    CharacterCareerManualNuyenAction Action, int Amount, decimal Percent, string Reason, DateTime ExpenseDateLocal,
    bool Refund, bool KarmaNuyenExchange, bool ForceCareerVisible) : WorkspaceWizardAction;
public sealed record WorkspaceWizardRequest(CharacterWorkspaceId WorkspaceId, long ExpectedContentRevision,
    Guid OperationId, WorkspaceWizardAction Action);
public sealed record WorkspaceWizardCommand(WorkspaceWizardRequest Request, string BindingDigest);
public enum WorkspaceWizardOutcome { Available, Legacy, Applied, Replayed, Rejected, Unknown, NotFound }
public sealed record WorkspaceWizardReceipt(CharacterWorkspaceId WorkspaceId, string OwnerId, Guid OperationId,
    string CommandDigest, long PreviousRevision, long CommittedRevision, string PayloadDigest,
    CharacterCareerAttributeAdvanceReceipt? AttributeReceipt, string ReceiptDigest,
    CharacterCareerAttributeCorrectionPlan? AttributeCorrection = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CharacterRunContactPlan? RunContacts { get; init; }
}
public sealed record WorkspaceWizardResult(WorkspaceWizardOutcome Outcome, WorkspaceWizardCommand? Command = null,
    WorkspaceWizardReceipt? Receipt = null, string? Error = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CharacterRunContactsReview? RunContacts { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceDrugDoseReview? DrugDose { get; init; }
    public bool Applied => Outcome is WorkspaceWizardOutcome.Applied or WorkspaceWizardOutcome.Replayed;
}
public sealed record WorkspaceWizardAdvancementCatalog(WorkspaceWizardOutcome Outcome, CharacterWorkspaceId WorkspaceId,
    long ContentRevision, IReadOnlyList<CharacterCareerAttributeAdvanceQuote> Attributes,
    IReadOnlyList<CharacterCareerActiveSkillAdvanceQuote> ActiveSkills, int OmittedCount,
    IReadOnlyList<CharacterCareerAttributeAdvanceReceipt> RecoverableReceipts, int OmittedReceiptCount,
    string? Error = null);
