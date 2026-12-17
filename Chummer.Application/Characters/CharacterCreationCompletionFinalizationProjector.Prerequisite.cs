using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;
using static Chummer.Application.Characters.CharacterCreationFinalizationProjector;

namespace Chummer.Application.Characters;

public static partial class CharacterCreationCompletionFinalizationProjector
{
    // Preview and finalization must present the same confirmed selection to the
    // private priority-grant/source evaluator. These are compiled facts, not a
    // replacement for its fresh source replay or permission to change the draft.
    internal static void CompilePrerequisiteSelection(XElement root, CharacterCreationPrerequisiteDraft prerequisite,
        bool selectedEffectsV1 = false, string? ruleSourceExecutionSchema = null)
    {
        var heritage = prerequisite.HeritageSelection!;
        // Full V1 replay still compiles Priority, but shares the historical
        // effects proof's absence of identity aliases that were never saved.
        CharacterCreationHeritageGraph832.ApplyIdentity(root, heritage,
            preserveMissingAliases: selectedEffectsV1
                || ruleSourceExecutionSchema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1);
        if (selectedEffectsV1)
        {
            SetDirect(root, "buildmethod", prerequisite.BuildMethod);
            return;
        }
        SetDirect(root, "metatypebp", heritage.KarmaCost.ToString(CultureInfo.InvariantCulture));
        SetDirect(root, "buildmethod", prerequisite.BuildMethod);
        foreach (var assignment in prerequisite.Assignments.OrderBy(value => value.Order))
        {
            string field = assignment.CategoryId switch
            {
                CharacterCreationPriorityCategoryIds.Heritage => "prioritymetatype",
                CharacterCreationPriorityCategoryIds.Talent => "priorityspecial",
                CharacterCreationPriorityCategoryIds.Attributes => "priorityattributes",
                CharacterCreationPriorityCategoryIds.Skills => "priorityskills",
                CharacterCreationPriorityCategoryIds.Resources => "priorityresources",
                _ => throw new InvalidDataException("Unknown Priority category.")
            };
            SetDirect(root, field, string.Create(CultureInfo.InvariantCulture, $"{assignment.Rank},{assignment.SumToTenValue}"));
        }
        SetDirect(root, "prioritytalent", prerequisite.TalentSelection!.Value);
        SetDirect(root, "sumtoten", prerequisite.SumToTenTarget.GetValueOrDefault().ToString(CultureInfo.InvariantCulture));
    }
}
