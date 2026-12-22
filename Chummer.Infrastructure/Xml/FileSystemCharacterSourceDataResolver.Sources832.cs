using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using D = Chummer.Application.Characters.CharacterCreationSourceOperationDisposition;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        private static void ExecuteMetatypeGraph832(XElement row, CharacterCreationPrerequisiteDraft executed,
            CharacterCreationRuleSourceScopeInvocation invocation, SourceScopeLedger ledger, XElement? parent = null)
        {
            var heritage = executed.HeritageSelection!;
            // Caller has already matched the full selected source node digest.
            if (invocation.CompiledMovement832 is { } movement && movement == heritage.Movement)
            {
                foreach (var (field, rate) in new[] { ("walk", movement.Walk), ("run", movement.Run), ("sprint", movement.Sprint) })
                {
                    string value = string.Join('/', rate.Ground.ToString(CultureInfo.InvariantCulture),
                        rate.Swim.ToString(CultureInfo.InvariantCulture), rate.Fly.ToString(CultureInfo.InvariantCulture));
                    var source = !row.Elements(field).Any() && parent is not null ? parent : row;
                    Scalar718(ledger, source, field, value, "CompileSelectedGraph-movement", movement);
                }
            }
            // An empty effect container has no selected gameplay instruction.
            // Nonempty content needs the separate exact racial proof below.
            if (row.Elements("bonus").ToArray() is [var bonus] && !bonus.HasAttributes
                && !bonus.HasElements && !HasDirectScopeText(bonus) && !bonus.Nodes().OfType<XProcessingInstruction>().Any())
                ledger.Node(bonus, D.Structural, "empty-selected-metatype-bonus");
            ExecuteRacialDeclaration832(row, executed, invocation, ledger);
        }

        private static void ExecuteRacialDeclaration832(XElement row, CharacterCreationPrerequisiteDraft executed,
            CharacterCreationRuleSourceScopeInvocation invocation, SourceScopeLedger ledger)
        {
            var heritage = executed.HeritageSelection!;
            if (invocation.CompiledRacialDeclaration718 is not { } proof
                || proof != CharacterCreationFinalizationDigest.Compute(new
                {
                    executed.DraftDigest, Heritage = heritage, invocation.GraphDigest
                })
                || RawSource718(row) != heritage.MetatypeSourceNodeDigest
                || row.Element("id")?.Value != (heritage.MetavariantSourceId ?? heritage.MetatypeSourceId)
                || row.Element("name")?.Value != (heritage.MetavariantName ?? heritage.MetatypeName)) return;

            // Match the declaration on this exact selected node. Child grants
            // never borrow the parent's qualities or bonuses. No unknown XML is
            // covered merely because the catalogue produced a projection.
            var qualityNodes = row.Elements().Where(node => node.Name.LocalName == "qualities").ToArray();
            var bonusNodes = row.Elements().Where(node => node.Name.LocalName == "bonus").ToArray();
            var sources = heritage.RacialQualitySources ?? [];
            if (qualityNodes.Length > 1 || bonusNodes.Length > 1
                || sources.Any(source => !CharacterCreationTalentQualitySourceRules.IsValidSource(source))) return;
            var declarations = new List<(string Name, string Polarity)>();
            if (qualityNodes is [var qualities])
            {
                if (qualities.Name != "qualities" || !ExactRacialContainer832(qualities)
                    || qualities.Elements().Any(node => node.Name != "positive" && node.Name != "negative")
                    || qualities.Elements().GroupBy(node => node.Name).Any(group => group.Count() != 1)) return;
                foreach (var polarity in qualities.Elements())
                {
                    if (!ExactRacialContainer832(polarity)) return;
                    foreach (var quality in polarity.Elements())
                    {
                        if (quality.Name != "quality" || quality.HasAttributes
                            || quality.Nodes().ToArray() is not [XText text] || text.GetType() != typeof(XText)
                            || string.IsNullOrWhiteSpace(text.Value) || text.Value != text.Value.Trim()) return;
                        declarations.Add((text.Value, polarity.Name.LocalName));
                    }
                }
            }
            if (declarations.Count != sources.Count || declarations.Distinct().Count() != declarations.Count) return;
            for (int index = 0; index < sources.Count; index++)
            {
                var source = sources[index];
                if (source.Reference != declarations[index].Name || source.Name != declarations[index].Name
                    || source.ForcedSelection != string.Empty
                    || !string.Equals(XElement.Parse(source.CanonicalSourceXml).Element("category")?.Value,
                        declarations[index].Polarity, StringComparison.OrdinalIgnoreCase)) return;
            }

            CharacterCreationMetatypeBaseBonuses? parsed = null;
            if (bonusNodes is [var bonus])
            {
                if (bonus.Name != "bonus" || !ExactRacialContainer832(bonus)
                    || bonus.Elements().GroupBy(node => node.Name).Any(group => group.Count() != 1)) return;
                int armor = 0, reach = 0, lifestyle = 0;
                foreach (var effect in bonus.Elements())
                {
                    if (effect.Nodes().ToArray() is not [XText text] || text.GetType() != typeof(XText)
                        || !int.TryParse(text.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
                        || value < 0 || text.Value != value.ToString(CultureInfo.InvariantCulture)) return;
                    if (effect.Name == "armor")
                    {
                        if (effect.Attributes().ToArray() is not [var group] || group.Name != "group" || group.Value != "0") return;
                        armor = value;
                    }
                    else if (effect.Name == "reach" && !effect.HasAttributes) reach = value;
                    else if (effect.Name == "lifestylecost" && !effect.HasAttributes) lifestyle = value;
                    else return;
                }
                if (bonus.HasElements) parsed = new(armor, reach, lifestyle);
            }
            if (parsed != heritage.BaseBonuses) return;

            var result = new { Operation = "CompileSelectedGraph-racial-declaration", executed.DraftDigest,
                heritage.SelectionId, heritage.MetatypeSourceNodeDigest, MaterializedGraphProof = proof };
            if (qualityNodes is [var consumedQualities]) ledger.Tree(consumedQualities, D.Compiled, result);
            if (bonusNodes is [var consumedBonus] && consumedBonus.HasElements) ledger.Tree(consumedBonus, D.Compiled, result);
        }

        private static bool ExactRacialContainer832(XElement node)
            => !node.HasAttributes && node.Nodes().All(child => child is XElement
                || child is XText text && text.GetType() == typeof(XText) && string.IsNullOrWhiteSpace(text.Value));

        private bool TryResolveLifestyleSupportingAuthority832(CharacterCreationRuleSourceScopeInvocation invocation,
            CharacterCreationLifestylesAuthority source, out CharacterCreationLifestylesAuthority effective)
        {
            effective = source;
            if (invocation.LifestyleAuthority718 is not { } actual
                || !CharacterCreationLifestylesRules.IsValidAuthority(source)
                || !CharacterCreationLifestylesRules.IsValidAuthority(actual)
                || source.SettingsProfileId != actual.SettingsProfileId
                || source.ProfileDigest != actual.ProfileDigest || source.SourceDigest != actual.SourceDigest)
                return false;
            if (invocation.CreationDraft718?.HeritageSelection?.BaseBonuses is not { LifestyleCostPercent: not 0 })
                return source.MetatypeCostPercent == actual.MetatypeCostPercent;

            // Completion adds pending heritage before it is saved to the character.
            // Reconstruct that layer from retained sources and the exact private
            // profile invocation; the requested lifestyle authority is not a source.
            if (!invocation.SourceExecution832 || source.MetatypeCostPercent != 0m
                || invocation.CreationDraft718 is not { } draft
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId, string.Empty, out var profile)
                || profile is null
                || !invocation.HasCurrentProfileInvocation3212(_settingsProfileId, _rawProfileInputsDigest,
                    CharacterCreationFinalizationDigest.Compute(profile.ToString(SaveOptions.DisableFormatting)),
                    _rawCharacterXmlDigest)
                || !TryResolveCreationPrerequisiteAuthority(out var prerequisite)
                || prerequisite.SettingsProfileId != source.SettingsProfileId
                || prerequisite.RawProfileInputsDigest != source.ProfileDigest
                || !CharacterCreationPrerequisiteService.TryExecuteSourceSelection718(prerequisite, draft, out var executed)
                || executed?.HeritageSelection?.BaseBonuses is not { } bonuses
                || bonuses.LifestyleCostPercent is <= 0 or > 100
                || actual.MetatypeCostPercent != bonuses.LifestyleCostPercent
                || _sourceInputs.HasSourceDrift) return false;

            decimal percent = bonuses.LifestyleCostPercent;
            var candidate = source with
            {
                MetatypeCostPercent = percent,
                GmPolicyDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    PreviousPolicyDigest = source.GmPolicyDigest, MetatypeCostPercent = percent
                }),
                RuntimeDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    PreviousRuntimeDigest = source.RuntimeDigest,
                    MetatypeCostLayer = "unconditional-global-racial-after-split-before-outings-v1"
                }),
                AuthorityDigest = string.Empty
            };
            effective = candidate with { AuthorityDigest = CharacterCreationLifestylesRules.ComputeAuthorityDigest(candidate) };
            return CharacterCreationLifestylesRules.IsValidAuthority(effective) && !_sourceInputs.HasSourceDrift;
        }

        private void ExecuteLifestyleSupporting832(XElement root, CharacterCreationLifestylesAuthority authority,
            IReadOnlyList<CharacterCreationLifestyleProjection> projections, SourceScopeLedger ledger)
        {
            // Execute the canonical calculator using retained sources plus any
            // authenticated pending heritage. Both paid and fallback configurations
            // must reproduce the actual projections before negative selection proof.
            foreach (var projection in projections)
                if (!CharacterCreationLifestylesRules.TryProject(projection.Configuration, authority, out var replay, out _)
                    || CharacterCreationFinalizationDigest.Compute(replay) != CharacterCreationFinalizationDigest.Compute(projection))
                    return;
            var options = projections.Select(p => authority.LifestyleOptions.Single(o =>
                o.OptionId == p.Configuration.BaseLifestyleOptionId)).DistinctBy(o => o.OptionId).ToArray();
            ConsumeAspects832(root, "comforts", "comfort", options, projections, ledger,
                o => o.BaseComforts, o => o.MaximumComforts);
            ConsumeAspects832(root, "neighborhoods", "neighborhood", options, projections, ledger,
                o => o.BaseArea, o => o.MaximumArea);
            ConsumeAspects832(root, "securities", "security", options, projections, ledger,
                o => o.BaseSecurity, o => o.MaximumSecurity);

            // Include both explicit choices and source-provided built-ins. Never
            // declare a freegrid's quality inactive just because it wasn't bought.
            var qualityOptions = projections.SelectMany(p => p.Configuration.Qualities).Select(q => q.OptionId)
                .Concat(options.SelectMany(o => o.BuiltInQualities).Select(q => q.QualityOptionId))
                .ToHashSet(StringComparer.Ordinal);
            if (qualityOptions.Any(id => authority.QualityOptions.Count(o => o.OptionId == id) != 1)) return;
            var selectedQualityIds = authority.QualityOptions.Where(o => qualityOptions.Contains(o.OptionId))
                .Select(o => o.SourceId.ToString("D")).ToHashSet(StringComparer.Ordinal);
            if (root.Element("qualities") is { } qualities
                && qualities.Elements().All(row => row.Name == "quality")
                && Container718(ledger, qualities, "completed-lifestyle-quality-selection"))
            {
                var rows = qualities.Elements().ToArray();
                var identities = new List<string>();
                foreach (var row in rows)
                {
                    if (!TryScopeRowIdentity(row, new("qualities", "quality", true), out var id)) return;
                    identities.Add(id);
                }
                if (identities.Distinct(StringComparer.Ordinal).Count() != identities.Count
                    || !selectedQualityIds.IsSubsetOf(identities)) return;
                for (int i = 0; i < rows.Length; i++)
                    if (!selectedQualityIds.Contains(identities[i]))
                        ledger.Tree(rows[i], D.NotSelected, new { Operation = "completed-lifestyle-quality-selection",
                            Candidate = identities[i], Selected = selectedQualityIds.Order(StringComparer.Ordinal).ToArray(),
                            Projections = projections.Select(p => p.LifestyleDigest).ToArray() });
            }

            ExecuteLifestyleAccounting1000(root, authority, projections, ledger);
            ExecuteLifestyleLocations1008(root, authority, projections, ledger);
            ExecuteLifestylePrompts1008(root, authority, projections, ledger);
        }

        private static void ConsumeAspects832(XElement root, string containerName, string entryName,
            IReadOnlyList<CharacterCreationLifestyleCatalogOption> options,
            IReadOnlyList<CharacterCreationLifestyleProjection> projections, SourceScopeLedger ledger,
            Func<CharacterCreationLifestyleCatalogOption, int> minimum,
            Func<CharacterCreationLifestyleCatalogOption, int> maximum)
        {
            if (root.Element(containerName) is not { } container
                || container.Elements().Any(row => row.Name != entryName)) return;
            var rows = container.Elements().ToArray();
            if (!UniqueNamedRows832(rows) || !Container718(ledger, container, "BuildLifestyleElement-aspect-selection")) return;
            foreach (var row in rows)
            {
                string name = row.Element("name")!.Value.Trim();
                var selected = options.Where(o => o.Name == name).ToArray();
                if (selected.Length == 0)
                {
                    ledger.Tree(row, D.NotSelected, new { Operation = "completed-lifestyle-aspect-selection",
                        Projections = projections.Select(p => p.LifestyleDigest).ToArray() });
                    continue;
                }
                if (selected is not [var option] || !Container718(ledger, row, "BuildLifestyleElement-aspect")) continue;
                object result = new { Operation = "BuildLifestyleElement-and-TryProject-aspect-bounds", option.OptionId,
                    Minimum = minimum(option), Maximum = maximum(option),
                    Projections = projections.Where(p => p.Configuration.BaseLifestyleOptionId == option.OptionId).ToArray() };
                Scalar718(ledger, row, "name", option.Name, "lifestyle-aspect-source-selection", result);
                Scalar718(ledger, row, "minimum", minimum(option), "BuildLifestyleElement-base-aspect", result);
                Scalar718(ledger, row, "limit", maximum(option), "TryProject-and-BuildLifestyleElement-aspect-limit", result);
            }
        }

        private static bool UniqueNamedRows832(IReadOnlyList<XElement> rows)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
                if (row.HasAttributes || HasDirectScopeText(row) || row.Elements("name").ToArray() is not [var name]
                    || name.HasAttributes || name.HasElements || string.IsNullOrWhiteSpace(name.Value)
                    || !names.Add(name.Value.Trim())) return false;
            return true;
        }
    }
}
