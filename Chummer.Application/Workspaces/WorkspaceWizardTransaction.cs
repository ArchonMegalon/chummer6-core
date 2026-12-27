using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces.TypedWizard;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Workspaces;

public static class WorkspaceWizardTransaction
{
    public static WorkspaceWizardAdvancementCatalog ReadAdvancement(WorkspaceStoredDocument saved,
        ICharacterSourceDataResolver sources, bool attributes)
    {
        if (attributes)
        {
            var value = CareerAttributeAdvanceEditorProjector.Project(saved.Document.Content,saved.Id,saved.ContentRevision,null,sources);
            return new(WorkspaceWizardOutcome.Available,saved.Id,saved.ContentRevision,value.Attributes,[],value.OmittedAttributeCount,
                value.RecoverableReceipts,value.OmittedReceiptCount);
        }
        var skills = CareerActiveSkillAdvanceEditorProjector.Project(saved.Document.Content,saved.Id,saved.ContentRevision,null,sources);
        return new(WorkspaceWizardOutcome.Available,saved.Id,saved.ContentRevision,[],skills.Skills,skills.OmittedSkillCount,[],0);
    }
    public static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    public static string RequestDigest(WorkspaceWizardRequest request) => WorkspaceDrugDoseLifecycle.IsAction(request.Action)
        ? WorkspaceDrugDoseLifecycle.RequestDigest(request) : Hash(request);
    public static Guid OperationIdentity(CharacterWorkspaceId id, long revision, WorkspaceWizardAction action)
        => new(SHA256.HashData(Encoding.UTF8.GetBytes(Hash(new { id, revision, action })))[..16]);
    public static bool Valid(WorkspaceWizardRequest? request) => request is { ExpectedContentRevision: > 0 and < long.MaxValue }
        && !string.IsNullOrWhiteSpace(request.WorkspaceId.Value) && request.OperationId != Guid.Empty
        && (request.Action switch
        {
            WorkspaceCalendarAdd a => a.NewIdentity is not null,
            WorkspaceCalendarEdit a => a.ExpectedWeek is not null,
            WorkspaceCalendarDelete a => a.ExpectedWeek is not null,
            WorkspaceEdgeUse a => a.ExpectedState is not null,
            WorkspaceWeaponFire a => a.Identity is not null,
            WorkspaceAttributeAdvance a => a.ExpectedAttribute is not null,
            WorkspaceActiveSkillAdvance a => a.ExpectedSkill is not null,
            WorkspaceKnowledgeSkillAdvance a => a.ExpectedSkill is not null
                && (a.LearningSourceSkillId.HasValue || a.LearningName is null && a.LearningCategory is null),
            WorkspaceAttributeCorrection a => a.OriginalReceipt is not null,
            WorkspaceAliasEdit a => ValidAlias(a.Alias),
            WorkspaceConditionCorrection a => a.Confirmed && a.ExpectedFilled >= 0
                && a.ExpectedMaximum is > 0 and <= 1000 && a.ExpectedFilled <= a.ExpectedMaximum
                && a.Filled >= 0 && a.Filled <= a.ExpectedMaximum && a.Filled != a.ExpectedFilled
                && a.SourceAuthorityDigest is { Length: > 0 },
            WorkspaceManualKarmaEdit a => a.ExpectedState is not null,
            WorkspaceKarmaExpenseEdit a => a.ExpectedExpense is not null,
            WorkspaceNuyenExpenseEdit a => a.ExpectedExpense is not null,
            WorkspaceManualNuyenEdit a => a.ExpectedState is not null,
            WorkspaceRunContacts a => CharacterRunContacts.ValidAction(a),
            WorkspaceDrugDoseApply or WorkspaceDrugDoseAdvanceTime => WorkspaceDrugDoseLifecycle.ValidAction(request.Action),
            WorkspaceDrugDoseInspect a => a.TargetDrugId != Guid.Empty,
            _ => false
        });

    private static bool ValidAlias(string? alias)
    {
        if (alias is null || alias.Length > WorkspaceAliasEdit.MaximumAliasLength) return false;
        try { XmlConvert.VerifyXmlChars(alias); return true; }
        catch (XmlException) { return false; }
    }
    // Detach nested quote collections before binding or executing them. A caller
    // retaining an array must not change a prepared command during publication.
    public static WorkspaceWizardRequest Freeze(WorkspaceWizardRequest request)
        => WorkspaceDrugDoseLifecycle.IsAction(request.Action) ? request
        : JsonSerializer.Deserialize<WorkspaceWizardRequest>(JsonSerializer.SerializeToUtf8Bytes(request))
            ?? throw new InvalidDataException("Wizard request is unavailable.");
    public static bool ValidLedger(CharacterWorkspaceId id, long revision, IReadOnlyList<WorkspaceWizardReceipt>? receipts)
        => receipts is null || receipts.All(r => r is not null) && receipts.Select(r => r.OperationId).Distinct().Count() == receipts.Count
           && receipts.All(r => r is not null && r.WorkspaceId == id && !string.IsNullOrWhiteSpace(r.OwnerId) && r.OperationId != Guid.Empty
             && r.PreviousRevision > 0 && r.PreviousRevision < long.MaxValue && r.CommittedRevision == r.PreviousRevision + 1
             && r.CommittedRevision <= revision && Hex(r.CommandDigest) && Hex(r.PayloadDigest)
             && (r.AttributeReceipt is null || CharacterCareerAttributeAdvanceRules.IsCoherent(r.AttributeReceipt))
             && (r.AttributeCorrection is null || CharacterCareerAttributeAdvanceRules.IsCoherent(r.AttributeCorrection))
             && CharacterRunContacts.ValidPlan(r.RunContacts)
             && (r.RunContacts is null || r.AttributeReceipt is null && r.AttributeCorrection is null)
             && r.ReceiptDigest == Hash(r with { ReceiptDigest = "" }));
    // Reconstruct only a typed calendar mutation from retained pre/post images. The
    // command digest, complete output and original receipt must all match exactly.
    public static bool IsCalendarSuccessor(WorkspaceStoredDocument before, WorkspaceStoredDocument after,
        string owner, ICharacterSourceDataResolver sources, WorkspaceWizardReceipt receipt)
    {
        if (before.Id != after.Id || before.ContentRevision != receipt.PreviousRevision
            || after.ContentRevision != receipt.CommittedRevision || receipt.OwnerId != owner
            || receipt.AttributeReceipt is not null || receipt.AttributeCorrection is not null) return false;
        var oldCalendar = CareerCalendarEditorProjector.ProjectCalendarState(before.Document.Content);
        var newCalendar = CareerCalendarEditorProjector.ProjectCalendarState(after.Document.Content);
        var actions = new List<WorkspaceWizardAction>();
        foreach (var week in newCalendar.Weeks.Where(w => oldCalendar.Weeks.All(x => x.Identity != w.Identity)))
        {
            actions.Add(new WorkspaceCalendarAdd(oldCalendar.Revision, oldCalendar.SourceAuthorityDigest, week.Identity, week.Year, week.Week));
            actions.Add(new WorkspaceCalendarAdd(oldCalendar.Revision, oldCalendar.SourceAuthorityDigest, week.Identity, 0, 0));
        }
        foreach (var week in oldCalendar.Weeks)
        {
            var next = newCalendar.Weeks.SingleOrDefault(x => x.Identity == week.Identity);
            if (next is null) actions.Add(new WorkspaceCalendarDelete(oldCalendar.Revision, oldCalendar.SourceAuthorityDigest,
                week, week.LogicalRevision, week.SourceRevision, true));
            else if (next != week) actions.Add(new WorkspaceCalendarEdit(oldCalendar.Revision, oldCalendar.SourceAuthorityDigest,
                week, week.LogicalRevision, week.SourceRevision, next.Notes, next.NotesColor));
        }
        foreach (var action in actions)
        {
            var request = new WorkspaceWizardRequest(before.Id, before.ContentRevision, receipt.OperationId, action);
            if (RequestDigest(request) != receipt.CommandDigest) continue;
            // Validate an already committed calendar receipt using its original
            // semantics. The new-edit recovery gate must not invalidate history.
            var proposed = BuildCore(before, request, owner, sources, null, null, out var expectedReceipt,
                null, reconstructCalendarReceipt: true);
            return expectedReceipt == receipt && Hash(proposed.State) == Hash(after.Document.State);
        }
        return false;
    }

    private static bool Hex(string? value) => value is { Length:64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    public static WorkspaceWizardResult Lookup(WorkspaceStoredDocument saved, string owner, WorkspaceWizardRequest request)
    {
        if (WorkspaceDrugDoseLifecycle.IsAction(request.Action))
            return WorkspaceDrugDoseLifecycle.Lookup(saved, new(owner), request);
        var rows = saved.Document.AuxiliaryState.WorkspaceWizardReceipts;
        if (!ValidLedger(saved.Id, saved.ContentRevision, rows)) throw new InvalidDataException("Wizard receipt history is invalid.");
        var prior = rows?.SingleOrDefault(r => r.OperationId == request.OperationId);
        if (prior is null) return new(WorkspaceWizardOutcome.NotFound);
        return saved.CanReplayReceipt(prior.CommittedRevision) && prior.WorkspaceId == request.WorkspaceId
            && prior.PreviousRevision == request.ExpectedContentRevision
            && prior.OwnerId == owner && prior.CommandDigest == RequestDigest(request)
            ? new(WorkspaceWizardOutcome.Replayed, Receipt: prior)
            : new(WorkspaceWizardOutcome.Rejected, Error: "The wizard operation identity was already used for another request.");
    }
    // Uses the existing typed validators and XML adapters. The store supplies
    // retained sources after fresh aggregate admission; this never accepts XML
    // or a calculation delegate from the caller of the workspace capability.
    public static WorkspaceDocument Build(WorkspaceStoredDocument saved, WorkspaceWizardRequest r,
        string owner, ICharacterSourceDataResolver retainedSources, out WorkspaceWizardReceipt receipt)
        => Build(saved, r, owner, retainedSources, null, null, out receipt);

    // These are store-owned metadata adapters, never serialized commands or
    // workspace-capability parameters. The original overload remains compatible
    // for existing actions and refuses alias edits without the metadata adapter.
    public static WorkspaceDocument Build(WorkspaceStoredDocument saved, WorkspaceWizardRequest r,
        string owner, ICharacterSourceDataResolver retainedSources,
        ICharacterMetadataCommands? metadataCommands, ICharacterFileQueries? characterQueries,
        out WorkspaceWizardReceipt receipt, CharacterConditionMonitorSection? currentCondition = null)
        => BuildCore(saved, r, owner, retainedSources, metadataCommands, characterQueries, out receipt,
            currentCondition, reconstructCalendarReceipt: false);

    private static WorkspaceDocument BuildCore(WorkspaceStoredDocument saved, WorkspaceWizardRequest r,
        string owner, ICharacterSourceDataResolver retainedSources,
        ICharacterMetadataCommands? metadataCommands, ICharacterFileQueries? characterQueries,
        out WorkspaceWizardReceipt receipt, CharacterConditionMonitorSection? currentCondition, bool reconstructCalendarReceipt)
    {
        if (!Valid(r) || r.WorkspaceId != saved.Id || r.ExpectedContentRevision != saved.ContentRevision
            || saved.Document.Format != WorkspaceDocumentFormat.NativeXml || saved.Document.RulesetId != "sr5")
            throw new InvalidOperationException("The typed wizard target changed.");
        // Every wizard receipt changes recovery's auxiliary authority. Even a
        // calendar notes edit would strand an admitted interval, including Cancel.
        // Keep the original operation replay path available; refuse new mutations.
        if (!reconstructCalendarReceipt && saved.Document.AuxiliaryState.Sr5NaturalRecovery is { } recovery
            && (!CharacterSr5NaturalRecoveryTransaction.IsValidHistory(saved)
                || CharacterSr5NaturalRecoveryTransaction.Activities(recovery)
                    .Any(a => a.Phase is not (Sr5RecoveryPhase.Completed or Sr5RecoveryPhase.Cancelled))))
            throw new InvalidOperationException("Finish or cancel natural recovery before editing this character. An unresolved recovery roll must be recovered first.");
        if (WorkspaceDrugDoseLifecycle.IsAction(r.Action))
            return WorkspaceDrugDoseLifecycle.Build(saved, r, new(owner), out receipt);
        var xml = saved.Document.Content;
        CharacterCareerAttributeAdvanceReceipt? attributeReceipt = null;
        CharacterCareerAttributeCorrectionPlan? correction = null;
        var runContacts = r.Action is WorkspaceRunContacts selection ? CharacterRunContacts.Review(saved, selection) : null;
        string result = r.Action switch
        {
            WorkspaceDrugDoseApply => throw new InvalidOperationException(WorkspaceDrugDoseReviewProjector.LifecycleReason),
            WorkspaceRunContacts => xml,
            WorkspaceCalendarAdd a => CareerCalendarMutation.Add(xml, new(r.WorkspaceId,r.ExpectedContentRevision,
                a.CalendarRevision,a.SourceAuthorityDigest,a.NewIdentity,a.FirstYear,a.FirstWeek)),
            WorkspaceCalendarEdit a => CareerCalendarMutation.Edit(xml,new(r.WorkspaceId,r.ExpectedContentRevision,
                a.CalendarRevision,a.SourceAuthorityDigest,a.ExpectedWeek,a.LogicalRevision,a.SourceRevision,a.Notes,a.NotesColor)),
            WorkspaceCalendarDelete a => CareerCalendarMutation.Delete(xml,new(r.WorkspaceId,r.ExpectedContentRevision,
                a.CalendarRevision,a.SourceAuthorityDigest,a.ExpectedWeek,a.LogicalRevision,a.SourceRevision,a.Confirmed)),
            WorkspaceEdgeUse a => TableMutation.ApplyCareerEdgeUseEdit(xml,new(r.WorkspaceId,r.ExpectedContentRevision,a.ExpectedState,a.Action)),
            WorkspaceWeaponFire a => TableMutation.ApplyCareerWeaponFire(xml,new(r.WorkspaceId,r.ExpectedContentRevision,
                a.Identity,a.NodeRevision,a.Mode,a.ConfirmedPartial)),
            WorkspaceActiveSkillAdvance a => CareerActiveSkillAdvanceMutation.Apply(xml,new(r.WorkspaceId,r.ExpectedContentRevision,
                a.ExpectedSkill,a.RuleDigest,a.Confirmed,a.ExpenseId,a.ExpenseDateLocal), null, retainedSources),
            WorkspaceKnowledgeSkillAdvance a => CareerKnowledgeSkillAdvanceMutation.Apply(xml,
                new(r.WorkspaceId, r.ExpectedContentRevision, a.ExpectedSkill,
                    a.ExpectedSkill.CharacterRevision, a.ExpectedSkill.LogicalRevision,
                    a.ExpectedSkill.SourceRevision, a.RuleDigest, a.Confirmed, a.ExpenseId, a.ExpenseDateLocal)
                {
                    LearningIntent = a.LearningSourceSkillId is { } source
                        ? new CharacterCareerKnowledgeSkillLearningIntent(a.ExpectedSkill.Identity.SkillId, source)
                            { Name = a.LearningName, Category = a.LearningCategory }
                        : null
                }, null, retainedSources).Xml,
            WorkspaceAttributeAdvance a => Attribute(a),
            WorkspaceAttributeCorrection a => Correct(a),
            WorkspaceAliasEdit a => Alias(a),
            WorkspaceConditionCorrection a => CorrectCondition(a),
            WorkspaceManualKarmaEdit a => ManualKarmaMutation.Apply(xml, a, r.OperationId, retainedSources),
            WorkspaceKarmaExpenseEdit a => CareerKarmaExpenseMutation.Apply(xml, a),
            WorkspaceNuyenExpenseEdit a => CareerNuyenExpenseMutation.Apply(xml, a),
            WorkspaceManualNuyenEdit a => ManualNuyenMutation.Apply(xml, a, r.OperationId, retainedSources),
            _ => throw new InvalidOperationException("Unsupported typed wizard operation.")
        };
        var rows = saved.Document.AuxiliaryState.WorkspaceWizardReceipts ?? [];
        if (!ValidLedger(saved.Id,saved.ContentRevision,rows)
            || rows.Any(p => p.OperationId == r.OperationId) || result == xml && runContacts is null)
            throw new InvalidOperationException("Wizard receipt identity or mutation is invalid.");
        receipt = new(saved.Id,owner,r.OperationId,RequestDigest(r),saved.ContentRevision,saved.ContentRevision + 1,
            Hash(result),attributeReceipt,"",correction) { RunContacts = runContacts?.After };
        receipt = receipt with { ReceiptDigest = Hash(receipt) };
        return saved.Document with { State = saved.Document.State with { Payload = result,
            AuxiliaryState = saved.Document.AuxiliaryState with { WorkspaceWizardReceipts = [..rows,receipt],
                RunContactPlan = runContacts?.After ?? saved.Document.AuxiliaryState.RunContactPlan } } };

        string CorrectCondition(WorkspaceConditionCorrection a)
        {
            var monitor = currentCondition ?? CharacterCurrentConditionMonitorQuery.Project(saved, retainedSources);
            int maximum = a.Physical ? checked(monitor.PhysicalTrack + monitor.PhysicalOverflow) : monitor.StunTrack;
            int filled = a.Physical ? monitor.PhysicalFilled : monitor.StunFilled;
            if (!monitor.Created || !monitor.SourceDerivedEditAvailable || monitor.PhysicalActsAsCore || monitor.StunActsAsMatrix
                || monitor.SourceAuthorityDigest != a.SourceAuthorityDigest || maximum != a.ExpectedMaximum || filled != a.ExpectedFilled)
                throw new InvalidOperationException("The saved condition authority changed.");
            var document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
            string field = a.Physical ? "physicalcmfilled" : "stuncmfilled";
            // Only the explicitly selected counter changes. No cached limits or implicit healing.
            document.Root!.Element(field)!.Value = a.Filled.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return document.ToString(SaveOptions.DisableFormatting);
        }
        string Alias(WorkspaceAliasEdit a)
        {
            if (metadataCommands is null || characterQueries is null)
                throw new InvalidOperationException("The typed alias metadata adapter is unavailable.");
            var character = XDocument.Parse(xml, LoadOptions.PreserveWhitespace).Root;
            // Compare literal text before the metadata serializer can normalize
            // document framing. A no-op must not mint a revision or receipt.
            if (character is null || (character.Element("alias")?.Value ?? "") == a.Alias)
                throw new InvalidOperationException("The alias is unchanged.");
            var updated = metadataCommands.UpdateMetadata(new(new(xml), new(null, a.Alias, null)));
            if (!characterQueries.Validate(updated.UpdatedDocument).IsValid)
                throw new InvalidOperationException("The alias would leave invalid character metadata.");
            return updated.UpdatedDocument.Content;
        }
        string Correct(WorkspaceAttributeCorrection a)
        {
            var applied = CareerAttributeAdvanceMutation.Correct(xml,new(r.WorkspaceId,r.ExpectedContentRevision,
                a.OriginalReceipt,a.ReceiptDigest,a.Confirmed,a.CorrectionId,a.Reason),null,retainedSources);
            correction = applied.Correction; return applied.Xml;
        }
        string Attribute(WorkspaceAttributeAdvance a)
        {
            var applied = CareerAttributeAdvanceMutation.Apply(xml,new(r.WorkspaceId,r.ExpectedContentRevision,
                a.ExpectedAttribute,a.LogicalRevision,a.SourceRevision,a.RuleDigest,a.Confirmed,a.ExpenseId,a.ExpenseDateLocal),null,retainedSources);
            attributeReceipt = applied.Receipt; return applied.Xml;
        }
    }
}
