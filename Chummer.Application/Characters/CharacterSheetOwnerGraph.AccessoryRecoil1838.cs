using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private sealed record AccessoryRecoil1838(Owner Owner, Guid WeaponId, int Value, int Group, bool Deployable);
    private readonly List<AccessoryRecoil1838> accessoryRecoil1838 = [];
    private bool? restrictAccessoryRecoil1838;

    private void BindAccessoryRecoil1838(Owner owner, HashSet<string> allowed)
    {
        foreach (var row in new[] { owner.Source, owner.Saved })
            foreach (var field in row.Elements().Where(e => e.Name.LocalName.StartsWith("rc", StringComparison.Ordinal)))
                Need(field.Name.LocalName is "rc" or "rcgroup" or "rcdeployable",
                    "accessory-recoil-modifier-unconsumed", owner.Path + "/" + field.Name.LocalName);
        int value = RecoilInteger1838(owner.Source, "rc", emptyIsZero: true);
        int group = RecoilInteger1838(owner.Source, "rcgroup");
        bool deployable = Flag(owner.Source, "rcdeployable", false);
        // Native Save retains these source values, not an operator-selected
        // deployed state. Missing legacy copies inherit the verified source.
        foreach (string field in new[] { "rc", "rcgroup", "rcdeployable" })
        {
            if (Node(owner.Saved, field) is null) continue;
            bool matches = field == "rcdeployable"
                ? Flag(owner.Saved, field) == deployable
                : RecoilInteger1838(owner.Saved, field, emptyIsZero: field == "rc")
                    == (field == "rc" ? value : group);
            Need(matches, "accessory-recoil-saved-source-mismatch", owner.Path + "/" + field);
        }

        // Neither the old inert alias nor an invented saved deployment switch
        // can authorize an effect. Only equipped selection is persisted here.
        foreach (string field in new[] { "recoil", "deployed", "usedeployable" })
            Need(Node(owner.Source, field) is null && Node(owner.Saved, field) is null,
                "accessory-recoil-modifier-unconsumed", owner.Path + "/" + field);

        var weapon = owners.SingleOrDefault(o => o.Kind == "Weapon"
            && ReferenceEquals(o.Saved, owner.Saved.Parent?.Parent));
        Need(weapon is not null, "accessory-recoil-weapon-owner-missing", owner.Path);
        if (restrictAccessoryRecoil1838 is null)
        {
            Need(context.TryResolveCareerSettingsProfile(out string settings, out var state),
                "accessory-recoil-settings-unavailable", owner.Path);
            // The profile explicitly owns this rule; an unknown setting cannot
            // silently become unrestricted or restricted compensation.
            restrictAccessoryRecoil1838 = Flag(Parse(settings), "restrictrecoil");
            sourceEvidence.Add(CharacterCreationFinalizationDigest.Compute(settings));
            checks.Add(() => context.TryResolveCareerSettingsProfile(out var final, out var finalState)
                && final == settings && finalState == state);
        }
        accessoryRecoil1838.Add(new(owner, weapon!.Id, value, group, deployable));
        allowed.UnionWith(["rc", "rcgroup", "rcdeployable"]);
    }

    private static int RecoilInteger1838(XElement row, string field, bool emptyIsZero = false)
    {
        string text = Text(row, field, "0");
        if (emptyIsZero && text.Length == 0) return 0;
        Need(int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value),
            "accessory-recoil-value-unconsumed", field);
        return value;
    }

    private void AddAccessoryRecoilValues1838(List<CharacterRuleEffectValue> result)
    {
        foreach (var weaponRows in accessoryRecoil1838.GroupBy(row => row.WeaponId).OrderBy(g => g.Key))
        {
            var weapon = owners.Single(o => o.Id == weaponRows.Key);
            int Sum(bool deployable)
            {
                var active = weaponRows.Where(row => row.Owner.Enabled && row.Deployable == deployable).ToArray();
                // Native TotalRC groups fixed and deployable accessories
                // separately. Group zero stacks; other groups contribute max.
                return restrictAccessoryRecoil1838 == true
                    ? checked(active.Where(row => row.Group == 0).Sum(row => row.Value)
                        + active.Where(row => row.Group != 0).GroupBy(row => row.Group).Sum(g => g.Max(row => row.Value)))
                    : active.Sum(row => row.Value);
            }
            int fixedValue = Sum(false), withDeployables = checked(fixedValue + Sum(true));
            string id = weapon.Id.ToString("D"), name = Text(weapon.Source, "name");
            // Alternative accessory subtotals, never additive rows or complete
            // weapon RC: base weapon, STR, ammunition and other modifiers are
            // outside this projection. No deployment state is guessed.
            result.Add(CharacterRuleEffectValues2912.Number(id, name, CharacterRuleEffectMetric.Modifier,
                fixedValue, "accessory-recoil-compensation-without-deployables"));
            result.Add(CharacterRuleEffectValues2912.Number(id, name, CharacterRuleEffectMetric.Modifier,
                withDeployables, "accessory-recoil-compensation-with-deployables"));
        }
    }
}
