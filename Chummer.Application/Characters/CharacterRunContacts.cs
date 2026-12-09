using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>Pure projection and complete-set replacement. Owner, record, retained rules,
/// atomic publication and retry authority remain with the typed workspace wizard.</summary>
public static class CharacterRunContacts
{
    public const int MaximumSelectedContacts = 1024;

    public static bool ValidIds(IReadOnlyList<Guid>? ids) => ids is { Count: <= MaximumSelectedContacts }
        && ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Count;
    public static bool ValidPlan(CharacterRunContactPlan? plan)
        => plan is null || plan.RewardId != Guid.Empty && ValidIds(plan.ContactIds);
    public static bool ValidState(WorkspaceDocumentAuxiliaryState state)
    {
        var latest = state.WorkspaceWizardReceipts?.Where(receipt => receipt.RunContacts is not null)
            .OrderByDescending(receipt => receipt.CommittedRevision).FirstOrDefault()?.RunContacts;
        return ValidPlan(state.RunContactPlan) && (latest is null ? state.RunContactPlan is null
            : state.RunContactPlan is { } plan && latest.RewardId == plan.RewardId
                && latest.ContactIds is not null && latest.ContactIds.SequenceEqual(plan.ContactIds));
    }
    public static bool ValidAction(WorkspaceRunContacts action)
        => action.RewardId != Guid.Empty && action.ExpectedRewardId != Guid.Empty
            && ValidIds(action.ExpectedContactIds) && ValidIds(action.ContactIds);

    public static CharacterRunContactsSnapshot Read(WorkspaceStoredDocument saved)
    {
        if (saved.Document.Format != WorkspaceDocumentFormat.NativeXml || saved.Document.RulesetId != "sr5"
            || saved.Document.SchemaVersion != 1 || saved.Document.PayloadKind is not ("workspace" or "sr5/chum5-xml")
            || saved.ContentRevision is <= 0 or long.MaxValue || saved.SavedRevision != saved.ContentRevision
            || !ValidState(saved.Document.AuxiliaryState))
            throw new InvalidOperationException("Run contacts require the saved SR5 Career runner.");
        var root = CharacterGearEquipmentCapture.Parse(saved.Document.Content).Root!;
        if (root.Name != "character" || !bool.TryParse(Scalar(root, "created"), out bool created) || !created)
            throw new InvalidOperationException("Run contacts require a created runner.");
        var rows = root.Elements("contacts").SingleOrDefault()?.Elements("contact").ToArray() ?? [];
        if (rows.Length > 100_000) throw new InvalidOperationException("Contact collection is too large.");
        // Never repair legacy identities or guess among duplicates, including a duplicate on an enemy/pet.
        var identified = rows.Select(row => (Row: row, Id: Guid.TryParse(Scalar(row, "guid"), out var id) ? id : Guid.Empty)).ToArray();
        var counts = identified.GroupBy(row => row.Id).ToDictionary(group => group.Key, group => group.Count());
        var contacts = identified.Where(row => row.Id != Guid.Empty && counts[row.Id] == 1
                && Scalar(row.Row, "type") is "" or "Contact")
            .Select(row => new CharacterRunContactOption(row.Id, Scalar(row.Row, "name"), Scalar(row.Row, "role"))).ToList();
        int omitted = rows.Length - contacts.Count;
        var plan = saved.Document.AuxiliaryState.RunContactPlan;
        // Preserve an unavailable selected identity for review/removal; do not silently drop it on reopen.
        if (plan is not null)
        {
            var availableIds = contacts.Select(contact => contact.ContactId).ToHashSet();
            foreach (var id in plan.ContactIds)
                if (!availableIds.Contains(id))
                    contacts.Add(new(id, "Unavailable saved contact", "", false));
        }
        bool completed = plan is not null && saved.Document.AuxiliaryState.CharacterAfterRunRewardReceipts?
            .Any(receipt => receipt.RewardId == plan.RewardId) == true;
        return new(saved.Id, saved.ContentRevision,
            plan is null ? null : plan with { ContactIds = plan.ContactIds.ToArray() }, completed, contacts.ToArray(), omitted);
    }

    public static CharacterRunContactsReview Review(WorkspaceStoredDocument saved, WorkspaceRunContacts action)
    {
        if (!ValidAction(action)) throw new InvalidOperationException("Run contact selection is invalid.");
        var before = Read(saved);
        var expectedIds = action.ExpectedContactIds.ToHashSet();
        if (before.Plan?.RewardId != action.ExpectedRewardId
            || !expectedIds.SetEquals(before.Plan?.ContactIds ?? []))
            throw new InvalidOperationException("The selected run or contacts changed. Reopen the review.");
        if (before.Plan is { } plan && !before.Completed && plan.RewardId != action.RewardId
            || saved.Document.AuxiliaryState.CharacterAfterRunRewardReceipts?.Any(r => r.RewardId == action.RewardId) == true)
            throw new InvalidOperationException("Use the current upcoming run, never a different or completed reward identity.");
        var selectedIds = action.ContactIds.ToHashSet();
        if (before.Plan?.RewardId == action.RewardId && selectedIds.SetEquals(expectedIds))
            throw new InvalidOperationException("The contact selection is unchanged.");
        var byId = before.Contacts.ToDictionary(contact => contact.ContactId);
        if (action.ContactIds.Any(id => !byId.TryGetValue(id, out var contact) || !contact.Available))
            throw new InvalidOperationException("Select only stable IDs of existing contacts of this runner.");
        return new(before, new(action.RewardId, action.ContactIds.ToArray()),
            action.ContactIds.Select(id => byId[id]).ToArray(),
            before.Completed ? [] : action.ExpectedContactIds.Where(id => !selectedIds.Contains(id)).Select(id => byId[id]).ToArray());
    }

    // The logical reward identity already becomes After Run's RunId. A prepared
    // run must consume that identity; an unrelated new reward must not strand it.
    public static bool CanRecordReward(WorkspaceStoredDocument saved, Guid rewardId)
    {
        var plan = saved.Document.AuxiliaryState.RunContactPlan;
        return ValidPlan(plan) && (plan is null || plan.RewardId == rewardId
            || saved.Document.AuxiliaryState.CharacterAfterRunRewardReceipts?.Any(r => r.RewardId == plan.RewardId) == true);
    }

    private static string Scalar(XElement node, string name)
    {
        var element = node.Elements(name).SingleOrDefault();
        if (element is null) return "";
        if (element.HasAttributes || element.HasElements || element.Value.Length > 16_384)
            throw new InvalidOperationException("Contact scalar is ambiguous or too large.");
        return element.Value;
    }
}
