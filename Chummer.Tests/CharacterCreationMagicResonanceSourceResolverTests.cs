#nullable enable annotations

using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Reflection;
using System.Xml.Linq;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationMagicResonanceSourceResolverTests
{
    private const string StandardPrioritySettingsId = "223a11ff-80e0-428b-89a9-6ef1c243b8b6";

    [TestMethod]
    [DataRow("Perception", "page", "134", true)]
    [DataRow("Assensing", "source", "SG", false)]
    public void Magic6239_named_adept_skills_rebind_custom_bytes_and_refuse_stale_operations(
        string skillName, string field, string value, bool supported)
    {
        WithMagic6239Sources(root =>
        {
            XElement[] skills = XDocument.Load(Path.Combine(root, "data", "skills.xml"))
                .Root!.Element("skills")!.Elements("skill")
                .Where(row => row.Element("name")!.Value is "Perception" or "Assensing").ToArray();
            Assert.AreEqual(2, skills.Length);
            string directory = Path.Combine(root, "customdata", "Magic6239");
            Directory.CreateDirectory(directory);
            // Selected legacy skill amendments are intentionally blocked. Keep that
            // selection empty and supply both complete rows through a global pack.
            string amendsRoot = Path.Combine(root, "Amends");
            string packRoot = Path.Combine(amendsRoot, "Magic6239");
            Directory.CreateDirectory(Path.Combine(packRoot, "data"));
            File.WriteAllText(Path.Combine(packRoot, "manifest.json"),
                "{\"id\":\"Magic6239\",\"priority\":100,\"enabled\":true,\"mode\":\"merge-catalog\"}");
            string path = Path.Combine(packRoot, "data", "skills.magic6239.xml");
            new XDocument(new XElement("chummer", new XElement("skills", skills.Select(row => new XElement(row)))))
                .Save(path);
            string settingsPath = Path.Combine(root, "data", "settings.xml");
            var settings = XDocument.Load(settingsPath);
            var profile = settings.Descendants("setting").Single(row => row.Element("id")?.Value == StandardPrioritySettingsId);
            profile.Elements("customdatadirectorynames").Remove();
            profile.Add(new XElement("customdatadirectorynames", new XElement("customdatadirectoryname",
                new XElement("directoryname", "Magic6239"), new XElement("enabled", "True"), new XElement("order", 0))));
            settings.Save(settingsPath);

            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, amendsRoot));
            string character = $"<character><settings>{StandardPrioritySettingsId}</settings>"
                + "<customdatadirectorynames><directoryname>Magic6239</directoryname></customdatadirectorynames></character>";
            ICharacterSourceDataContext originalContext;
            CharacterCreationEffectivePolicyContext beforePolicy;
            CharacterCreationMagicResonanceAuthority before;
            using (var reads = resolver.CreateValidatedReadScope())
            using (var operation = reads.CreateOperationScope())
            {
                originalContext = operation.TryCreateContext(character)!;
                Assert.IsNotNull(originalContext);
                beforePolicy = AssertMagic6239EligiblePolicy(originalContext);
                Assert.IsTrue(originalContext.TryResolveCreationMagicResonanceAuthority(out before));
                AssertMagic6239NamedSkills(before, skills);
            }

            byte[] originalBytes = File.ReadAllBytes(path);
            DateTime modifiedAt = File.GetLastWriteTimeUtc(path);
            var changed = XDocument.Load(path);
            changed.Root!.Element("skills")!.Elements("skill")
                .Single(row => row.Element("name")!.Value == skillName).SetElementValue(field, value);
            changed.Save(path);
            File.SetLastWriteTimeUtc(path, modifiedAt);
            Assert.IsFalse(originalContext.TryResolveCreationMagicResonanceAuthority(out var stale) && stale.IsAuthoritative,
                "A cached magic query must refuse changed named-skill source bytes.");

            using (var reads = resolver.CreateValidatedReadScope())
            using (var operation = reads.CreateOperationScope())
            {
                var context = operation.TryCreateContext(character)!;
                Assert.IsNotNull(context);
                Assert.AreNotSame(originalContext, context);
                var afterPolicy = AssertMagic6239EligiblePolicy(context);
                Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var after));
                Assert.IsTrue(after.IsAuthoritative, string.Join(",", after.Blockers));
                Assert.AreEqual(before.CustomDataInputsDigest, after.CustomDataInputsDigest,
                    "The selected-custom digest covers metatypes, not the global skill fragment.");
                Assert.AreNotEqual(beforePolicy.Sources.Single(source => source.SourceId == "skills").ContentDigest,
                    afterPolicy.Sources.Single(source => source.SourceId == "skills").ContentDigest,
                    "The effective skills source must bind the changed global fragment bytes.");
                Assert.AreNotEqual(before.AuthorityDigest, after.AuthorityDigest);
                if (supported)
                    AssertMagic6239NamedSkills(after, changed.Root.Element("skills")!.Elements("skill").ToArray());
                else
                {
                    var power = after.AdeptPowers.Single(row => row.Name == "Enhanced Perception");
                    Assert.IsFalse(power.IsEnabled, "An excluded skill source cannot authorize a named adept effect.");
                    CollectionAssert.Contains(power.Blockers.ToArray(), CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
                    Assert.AreEqual(0, power.AdeptSkillSourceXml?.Count ?? 0, "A failed second binding cannot retain partial skill evidence.");
                    Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(power, 1, out _));
                }
            }

            File.WriteAllBytes(path, originalBytes);
            File.SetLastWriteTimeUtc(path, modifiedAt);
            Assert.IsFalse(originalContext.TryResolveCreationMagicResonanceAuthority(out var revived) && revived.IsAuthoritative,
                "Restoring A must not revive the source context that observed B.");
            using (var reads = resolver.CreateValidatedReadScope())
            using (var operation = reads.CreateOperationScope())
            {
                var context = operation.TryCreateContext(character)!;
                Assert.IsNotNull(context);
                Assert.AreNotSame(originalContext, context);
                var restoredPolicy = AssertMagic6239EligiblePolicy(context);
                Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var restored));
                AssertMagic6239NamedSkills(restored, skills);
                Assert.AreEqual(before.CustomDataInputsDigest, restored.CustomDataInputsDigest);
                Assert.AreEqual(beforePolicy.Sources.Single(source => source.SourceId == "skills").ContentDigest,
                    restoredPolicy.Sources.Single(source => source.SourceId == "skills").ContentDigest);
                Assert.AreEqual(before.AuthorityDigest, restored.AuthorityDigest);
            }
        });
    }

    [TestMethod]
    public void Magic6239_stock_named_adept_skills_reject_read_ABA_after_a_successful_operation()
    {
        WithMagic6239Sources(root =>
        {
            string path = Path.Combine(root, "data", "skills.xml");
            byte[] originalBytes = File.ReadAllBytes(path);
            DateTime modifiedAt = File.GetLastWriteTimeUtc(path);
            var skills = XDocument.Load(path);
            XElement[] expected = skills.Root!.Element("skills")!.Elements("skill")
                .Where(row => row.Element("name")!.Value is "Perception" or "Assensing")
                .Select(row => new XElement(row)).ToArray();
            skills.Root.Element("skills")!.Elements("skill")
                .Single(row => row.Element("name")!.Value == "Perception").SetElementValue("page", "134");
            using var buffer = new MemoryStream();
            skills.Save(buffer);
            byte[] intermediateBytes = buffer.ToArray();
            CollectionAssert.AreNotEqual(originalBytes, intermediateBytes);
            // A separately created replacement makes the restored file identity differ
            // without relying on timestamp resolution or sleeps between the writes.
            string restoredPath = Path.Combine(root, "restored-skills.xml");
            File.WriteAllBytes(restoredPath, originalBytes);
            string triggerPath = Path.Combine(root, "data", "powers.xml");
            bool armed = false, changed = false;
            int skillReads = 0;
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null), file =>
            {
                if (file == path) skillReads++;
                if (file != triggerPath || !armed || changed) return;
                changed = true;
                File.WriteAllBytes(path, intermediateBytes);
                File.Move(restoredPath, path, overwrite: true);
                File.SetLastWriteTimeUtc(path, modifiedAt);
            });
            string character = $"<character><settings>{StandardPrioritySettingsId}</settings></character>";
            CharacterCreationMagicResonanceAuthority before;
            using (var reads = resolver.CreateValidatedReadScope())
            using (var operation = reads.CreateOperationScope())
            {
                var context = operation.TryCreateContext(character)!;
                Assert.IsNotNull(context);
                AssertMagic6239EligiblePolicy(context);
                Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out before));
                AssertMagic6239NamedSkills(before, expected);
            }
            int firstReads = skillReads;
            Assert.IsTrue(firstReads > 0);

            using (var reads = resolver.CreateValidatedReadScope())
            using (var operation = reads.CreateOperationScope())
            {
                var context = operation.TryCreateContext(character)!;
                Assert.IsNotNull(context);
                Assert.IsFalse(changed, "The ABA must occur after a usable context has been created.");
                // Context creation already observes skills.xml. Mutate it during a
                // later magic-source read so projection admission must detect the ABA.
                armed = true;
                Assert.IsFalse(context.TryResolveCreationMagicResonanceAuthority(out var stale) && stale.IsAuthoritative,
                    "An ABA during projection must not return authoritative magic, including cached catalog rows.");
                Assert.IsTrue(changed, "The public magic projection must trigger the stock-skill ABA.");
                armed = false;
                Assert.IsFalse(context.TryResolveCreationMagicResonanceAuthority(out var revived) && revived.IsAuthoritative,
                    "Restored stock bytes must not revive the context that observed an ABA.");
                Assert.ThrowsExactly<IOException>(() => operation.Dispose(),
                    "The operation's exit fence must also reject the observed ABA.");
            }
            Assert.IsTrue(changed, "The later operation must reobserve stock skill bytes rather than reuse an earlier projection.");
            Assert.IsTrue(skillReads > firstReads);
            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(path));
            Assert.AreEqual(modifiedAt, File.GetLastWriteTimeUtc(path));

            armed = false;
            int driftedReads = skillReads;
            using (var reads = resolver.CreateValidatedReadScope())
            using (var operation = reads.CreateOperationScope())
            {
                var context = operation.TryCreateContext(character)!;
                Assert.IsNotNull(context);
                Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var restored));
                AssertMagic6239NamedSkills(restored, expected);
                Assert.AreEqual(before.AuthorityDigest, restored.AuthorityDigest);
            }
            Assert.IsTrue(skillReads > driftedReads, "A fresh operation must own its restored skill observations.");
        });
    }

    [TestMethod]
    public void Magic6239_eligible_policy_digest_is_reused_by_two_projected_skills_and_cannot_revive_after_drift()
    {
        WithMagic6239Sources(root =>
        {
            string path = Path.Combine(root, "data", "skills.xml");
            byte[] originalBytes = File.ReadAllBytes(path);
            DateTime modifiedAt = File.GetLastWriteTimeUtc(path);
            var skills = XDocument.Load(path);
            XElement[] expected = skills.Root!.Element("skills")!.Elements("skill")
                .Where(row => row.Element("name")!.Value is "Perception" or "Assensing").ToArray();
            XElement power = XDocument.Load(Path.Combine(root, "data", "powers.xml"))
                .Root!.Element("powers")!.Elements("power").Single(row => row.Element("name")!.Value == "Enhanced Perception");
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            using var reads = resolver.CreateValidatedReadScope();
            using var operation = reads.CreateOperationScope();
            var context = operation.TryCreateContext($"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
            Assert.IsNotNull(context);
            var policy = AssertMagic6239EligiblePolicy(context);

            // Observe this private instance only; leave production callbacks and
            // ambient state untouched. Enter the same synchronous source scope as Project.
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var inputsField = context.GetType().GetField("_sourceInputs", instance)!;
            Assert.IsNotNull(inputsField);
            object inputs = inputsField.GetValue(context)!;
            var enter = inputs.GetType().GetMethod("Enter", Type.EmptyTypes)!;
            Assert.IsNotNull(enter);
            using (var sourceScope = (IDisposable)enter.Invoke(inputs, null)!)
            {
                var digestType = context.GetType().GetNestedType("MagicProjectionPolicyDigest", BindingFlags.NonPublic)!;
                Assert.IsNotNull(digestType);
                using var projection = (IDisposable)Activator.CreateInstance(digestType, new object[] { context })!;
                var digestField = digestType.GetField("_digest", instance)!;
                var resolveMethod = digestType.GetMethod("ResolveAdeptSkillSource", instance)!;
                var admitMethod = digestType.GetMethod("TryResolve", instance)!;
                Assert.IsNotNull(digestField);
                Assert.IsNotNull(resolveMethod);
                Assert.IsNotNull(admitMethod);
                var resolve = resolveMethod.CreateDelegate<Func<string, string?>>(projection);
                Assert.IsNull(digestField.GetValue(projection), "The projection starts without a reusable digest.");
                string? firstDigest = null;
                var boundNames = new List<string>();
                string? Bind(string name)
                {
                    string? source = resolve(name);
                    Assert.IsNotNull(source, name);
                    var digest = (string?)digestField.GetValue(projection);
                    Assert.IsNotNull(digest, "A successful binding must populate the eligible digest, not only use the cold path.");
                    Assert.AreEqual(policy.PolicyDigest, digest);
                    if (firstDigest is null) firstDigest = digest;
                    else Assert.AreSame(firstDigest, digest, "The next bound skill must reuse the same digest instance.");
                    boundNames.Add(name);
                    return source;
                }

                var blockers = new List<string>();
                var projected = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog(
                    [power], CharacterCreationMagicResonanceKinds.AdeptPower,
                    policy.Sources.Single(source => source.SourceId == "powers").ContentDigest!,
                    policy.EnabledSourcebooks, blockers, Bind).Single();
                Assert.AreEqual(0, blockers.Count);
                CollectionAssert.AreEquivalent(new[] { "Perception", "Assensing" }, boundNames.ToArray(),
                    "One Enhanced Perception projection must perform both named-skill bindings.");
                AssertMagic6239NamedPower(projected, expected);

                void AssertRefused()
                {
                    object?[] arguments = [context, null];
                    Assert.IsFalse((bool)admitMethod.Invoke(projection, arguments)!);
                    Assert.AreEqual(string.Empty, arguments[1]);
                    Assert.IsNull(digestField.GetValue(projection), "Failed admission must clear the populated digest.");
                    Assert.IsNull(resolve("Perception"));
                    Assert.IsNull(resolve("Assensing"));
                }

                skills.Root.Element("skills")!.Elements("skill")
                    .Single(row => row.Element("name")!.Value == "Perception").SetElementValue("page", "134");
                skills.Save(path);
                File.SetLastWriteTimeUtc(path, modifiedAt);
                CollectionAssert.AreNotEqual(originalBytes, File.ReadAllBytes(path));
                AssertRefused();

                File.WriteAllBytes(path, originalBytes);
                File.SetLastWriteTimeUtc(path, modifiedAt);
                AssertRefused();
                Assert.IsFalse(context.TryResolveCreationMagicResonanceAuthority(out var revived) && revived.IsAuthoritative);
            }
            Assert.ThrowsExactly<IOException>(() => operation.Dispose(),
                "Restoring source bytes cannot readmit the drifted operation at its exit fence.");
        });
    }

    private static CharacterCreationEffectivePolicyContext AssertMagic6239EligiblePolicy(ICharacterSourceDataContext context)
    {
        Assert.IsTrue(context.TryResolveCreationEffectivePolicy(out var policy));
        Assert.IsNotNull(policy);
        Assert.IsNotNull(policy.BooksInputsDigest);
        CollectionAssert.AreEquivalent(CharacterCreationEffectivePolicyContext.RulesScopes.ToArray(),
            policy.Sources.Where(source => source.Kind == CharacterCreationPolicySourceKind.Rules)
                .Select(source => source.SourceId).ToArray());
        Assert.IsTrue(policy.Sources.All(source => source.ContentDigest is not null),
            "All rules and selected custom sources must be present for reusable policy evidence.");
        var limits = policy.Settings.Where(row => row.Domain == CharacterCreationPolicyDomain.SkillLimits).ToArray();
        Assert.AreEqual(3, limits.Length);
        Assert.IsTrue(limits.All(row => row.Disposition == CharacterCreationPolicyDisposition.Effective
            && row.Consumer == CharacterCreationPolicyConsumer.StandardPrioritySkills && row.IntegerValue.HasValue));
        return policy;
    }

    private static void AssertMagic6239NamedSkills(CharacterCreationMagicResonanceAuthority authority, XElement[] expected)
    {
        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
        Assert.IsTrue(authority.Talents.Any(talent => talent.Kind == CharacterCreationMagicResonanceKinds.Adept && talent.IsEnabled));
        AssertMagic6239NamedPower(authority.AdeptPowers.Single(row => row.Name == "Enhanced Perception"), expected);
    }

    private static void AssertMagic6239NamedPower(CharacterCreationMagicResonanceCatalogOption power, XElement[] expected)
    {
        Assert.IsTrue(power.IsEnabled, string.Join(",", power.Blockers));
        Assert.AreEqual("SR5", power.SourceBook);
        Assert.IsNotNull(power.AdeptSkillSourceXml);
        Assert.AreEqual(2, power.AdeptSkillSourceXml.Count);
        XElement[] bound = power.AdeptSkillSourceXml.Select(xml => XElement.Parse(xml)).ToArray();
        CollectionAssert.AreEquivalent(new[] { "Perception", "Assensing" }, bound.Select(row => row.Element("name")!.Value).ToArray());
        Assert.AreEqual(2, bound.Select(row => row.Element("id")!.Value).Distinct(StringComparer.Ordinal).Count());
        foreach (var source in expected)
            Assert.AreEqual(source.ToString(SaveOptions.DisableFormatting),
                bound.Single(row => row.Element("id")!.Value == source.Element("id")!.Value).ToString(SaveOptions.DisableFormatting));
        Assert.IsTrue(CharacterCreationAdeptPowerSourceRules.TryCompileUndiscountedEffects(
            XElement.Parse(power.CanonicalSourceXml), 1, out var effects, power.AdeptSkillSourceXml));
        CollectionAssert.AreEquivalent(new[] { "Perception", "Assensing" },
            effects.Where(effect => effect.Type == "Skill").Select(effect => effect.Target).ToArray());
        Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(power, 1, out _));
    }

    private static void WithMagic6239Sources(Action<string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), $"chummer-magic6239-source-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "data"));
        try
        {
            foreach (string file in new[] { "settings.xml", "settings-all-sources.xml", "books.xml", "lifemodules.xml" }
                .Concat(CharacterCreationEffectivePolicyContext.RulesScopes.Where(scope => scope != "profile")
                    .Select(scope => scope + ".xml")))
                File.Copy(Path.Combine(FindCoreRoot(), "Chummer", "data", file), Path.Combine(root, "data", file));
            check(root);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void Magic_cached_prerequisite_reuses_only_its_immediate_entry_validation()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext(
            $"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var first));
        Assert.IsTrue(first.IsAuthoritative, string.Join(",", first.Blockers));
        var before = resolver.LastSourceInputSnapshotDiagnostics!;

        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var repeated));
        var after = resolver.LastSourceInputSnapshotDiagnostics!;
        Assert.AreEqual(first.AuthorityDigest, repeated.AuthorityDigest);
        Assert.AreEqual(first.SourceInputsDigest, repeated.SourceInputsDigest);
        Assert.AreEqual(before.PhysicalReadCount, after.PhysicalReadCount);
        Assert.AreEqual(before.ValidationReadCount + before.PhysicalReadsByPath.Count,
            after.ValidationReadCount, "The immediate prerequisite lookup must not reread every input twice.");
        Assert.IsTrue(after.ValidationBytesRead > before.ValidationBytesRead,
            "A new public magic call must still observe live source bytes.");

        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var prerequisite));
        Assert.AreEqual(first.PrerequisiteAuthorityDigest, prerequisite.AuthorityDigest);
        Assert.AreEqual(after.ValidationReadCount + after.PhysicalReadsByPath.Count,
            resolver.LastSourceInputSnapshotDiagnostics!.ValidationReadCount,
            "The entry proof must not escape to a later prerequisite call.");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(31)]
    [DataRow(32)]
    [DataRow(33)]
    [DataRow(65)]
    public void Catalog_fragment_batches_preserve_exact_raw_identity_and_per_row_xml_normalization(int count)
    {
        string[] payloads = [
            "\n  <category>Combat</category>\n",
            "<x> a <b/> b </x>",
            "<x xml:space='preserve'>  <b/>  </x>",
            "<x xml:space='preserve'><y xml:space='default'> <b/> </y></x>",
            "<!-- note --><x><![CDATA[  <raw>\r\n ]]></x><?sample test?>",
            "<x xmlns:p='urn:test'><p:a p:b='&amp;&#13;&#10;&#9;'>𐐷 &lt;&amp;</p:a></x>",
            "<x a='&#13;&#10;&#9;'>a&#13;b</x>",
            "<x> </x><y></y><z/>",
            "<x xmlns='urn:other'><y xmlns=''/></x>",
            "<x>" + new string('a', 5_000) + "</x>",
            "<x>" + new string('a', 100_000) + "</x>"
        ];
        XElement[] rows = Enumerable.Range(0, count).Select(i => XElement.Parse(
            $"<spell><id>{i + 1:x8}-0000-0000-0000-000000000001</id><name>Test {i}</name><source>SR5</source><page>1</page>{payloads[i % payloads.Length]}</spell>",
            LoadOptions.PreserveWhitespace)).ToArray();
        if (count > 1)
        {
            rows[0].SetAttributeValue(XNamespace.Xml + "space", "preserve");
            rows[0].AddFirst(new XText("  "));
            rows[1].Add(new XText("a"), new XText(" "), new XText("b"));
        }
        string[] raw = rows.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray();
        string digest = CharacterCreationMagicResonanceDigest.ComputeUtf8("batch-source");
        var blockers = new List<string>();
        var options = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog(rows, "spell", digest, ["SR5"], blockers);
        Assert.AreEqual(count, options.Length);
        Assert.AreEqual(0, blockers.Count);
        for (int i = 0; i < count; i++)
        {
            string id = rows[i].Element("id")!.Value;
            var option = options.Single(item => item.Identity.SourceId == id);
            string canonical = XElement.Parse(raw[i], LoadOptions.None).ToString(SaveOptions.DisableFormatting);
            Assert.AreEqual(canonical, option.CanonicalSourceXml, id);
            Assert.AreEqual(CharacterCreationMagicResonanceDigest.ComputeUtf8(canonical), option.CanonicalSourceXmlDigest, id);
            Assert.AreEqual(CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest("spell", digest, id, raw[i]), option.SourceNodeDigest, id);
            Assert.AreEqual(raw[i], rows[i].ToString(SaveOptions.DisableFormatting), "Projection mutated its input.");
        }
    }

    [TestMethod]
    public void Catalog_fragment_batches_keep_invalid_duplicate_disabled_and_changed_rows_bound()
    {
        XElement row = XElement.Parse("<spell><id>00000001-0000-0000-0000-000000000001</id><name>Spell</name><source>SR5</source><page>1</page><category>Combat</category></spell>");
        var rows = Enumerable.Range(0, 33).Select(_ => new XElement(row)).ToArray();
        rows[0].Element("name")!.Remove();
        var blockers = new List<string>();
        var options = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog(rows, "spell", "inputs", [], blockers);
        Assert.AreEqual(32, options.Length);
        Assert.IsTrue(blockers.Contains(CharacterCreationMagicResonanceBlockers.AuthorityUnavailable));
        Assert.IsTrue(options.All(option => !option.IsEnabled && option.Blockers.Contains(CharacterCreationMagicResonanceBlockers.OptionDisabled)));
        var original = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog([row], "spell", "inputs", ["SR5"], []).Single();
        row.Element("name")!.Value = "Changed spell";
        var changed = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog([row], "spell", "inputs", ["SR5"], []).Single();
        Assert.AreNotEqual(original.SourceNodeDigest, changed.SourceNodeDigest);
        Assert.AreNotEqual(original.CanonicalSourceXmlDigest, changed.CanonicalSourceXmlDigest);
    }

    [TestMethod]
    [DataRow("Hermetic", "Materialization")]
    [DataRow("Qabbalism", "Possession")]
    [DataRow("Vodou", "Possession")]
    [DataRow("Insect Shaman", "Inhabitation")]
    [DataRow("Egyptian", "Possession")]
    [DataRow("Psionic", "Possession")]
    [DataRow("Santeria", "Possession")]
    [DataRow("Svetoid", "Possession")]
    public void Traditions_preserve_source_spirit_form_in_priority_and_purchase_catalogs(string name, string form)
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{CharacterCreationBootstrapProfiles.PrioritySettingsProfileId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var priority));
        var karma = LoadKarmaMagic(root);
        foreach (var option in new[] { priority.Traditions.Single(item => item.Name == name),
                     karma.Catalogs.Single(slice => slice.Kind == "tradition").Options.Single(item => item.Name == name) })
        {
            Assert.IsTrue(option.IsEnabled, name + ": " + string.Join(",", option.Blockers));
            Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(option, 1, out var projected), name);
            Assert.AreEqual(option.Identity, projected!.Identity);
            Assert.AreEqual(option.CanonicalSourceXmlDigest, projected.CanonicalSourceXmlDigest);
            Assert.AreEqual(form, XElement.Parse(projected.CanonicalSourceXml).Element("spiritform")?.Value ?? "Materialization");
        }
        var restricted = resolver.TryCreateContext($"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
        Assert.IsTrue(restricted.TryResolveCreationMagicResonanceAuthority(out var legacy));
        if (name != "Hermetic")
        {
            var disabled = legacy.Traditions.Single(item => item.Name == name);
            Assert.IsFalse(disabled.IsEnabled, "Spirit-form support must not enable a book excluded by the selected profile.");
            Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(disabled, 1, out _));
        }
    }

    [TestMethod]
    [DataRow("", "Materialization")]
    [DataRow("<spiritform>Materialization</spiritform>", "Materialization")]
    [DataRow("<spiritform>Possession</spiritform>", "Possession")]
    [DataRow("<spiritform>Inhabitation</spiritform>", "Inhabitation")]
    public void Tradition_spirit_form_defaults_only_when_absent(string field, string expected)
    {
        Assert.IsTrue(CharacterTraditionSpiritFormRules.TryRead(XElement.Parse("<tradition>" + field + "</tradition>"), out string actual));
        Assert.AreEqual(expected, actual);
    }

    [TestMethod]
    [DataRow("<spiritform />")]
    [DataRow("<spiritform>Unknown</spiritform>")]
    [DataRow("<spiritform>possession</spiritform>")]
    [DataRow("<spiritform> Possession </spiritform>")]
    [DataRow("<spiritform>Possession</spiritform><spiritform>Materialization</spiritform>")]
    [DataRow("<spiritform extra='true'>Possession</spiritform>")]
    [DataRow("<spiritform><value>Possession</value></spiritform>")]
    [DataRow("<spiritform xmlns='urn:invalid'>Possession</spiritform>")]
    [DataRow("<spiritform>Possession<?invalid value?></spiritform>")]
    [DataRow("<spiritform>Possession<!--uncompiled--></spiritform>")]
    public void Malformed_tradition_spirit_forms_are_disabled_and_cannot_be_projected(string field)
    {
        string root = FindCoreRoot();
        XElement row = XDocument.Load(Path.Combine(root, "Chummer", "data", "traditions.xml"))
            .Root!.Element("traditions")!.Elements("tradition").Single(item => item.Element("name")?.Value == "Hermetic");
        XElement fragment = XElement.Parse("<fragment>" + field + "</fragment>");
        row.Add(fragment.Elements());
        Assert.IsFalse(CharacterTraditionSpiritFormRules.TryRead(row, out string form));
        Assert.AreEqual(string.Empty, form);
        var blockers = new List<string>();
        var option = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog([row], "tradition",
            CharacterCreationMagicResonanceDigest.ComputeUtf8(row.ToString()), ["SR5"], blockers).Single();
        Assert.IsFalse(option.IsEnabled);
        CollectionAssert.Contains(option.Blockers.ToArray(), CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
        Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(option with
            { IsEnabled = true, Blockers = [] }, 1, out _), "Re-enabling an invalid payload must not bypass validation.");
    }

    [TestMethod]
    public void Tradition_spirit_form_support_keeps_prerequisite_bonus_and_empty_drain_blockers()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{CharacterCreationBootstrapProfiles.PrioritySettingsProfileId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var authority));
        foreach (var option in authority.Traditions)
        {
            var row = XElement.Parse(option.CanonicalSourceXml);
            if (row.Element("required") is not null || row.Element("forbidden") is not null
                || row.Element("bonus") is not null || string.IsNullOrWhiteSpace(row.Element("drain")?.Value))
            {
                Assert.IsFalse(option.IsEnabled, option.Name);
                Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(option, 1, out _));
            }
        }
    }

    [TestMethod]
    [DataRow(CharacterCreationBootstrapProfiles.KarmaSettingsProfileId)]
    [DataRow(CharacterCreationBootstrapProfiles.LegacyKarmaSettingsProfileId)]
    public void Karma_magic_catalog_has_real_profile_prices_and_no_priority_talent_authority(string profileId)
    {
        var catalog = LoadKarmaMagic(FindCoreRoot(), profileId);
        string[] enabledBooks = XElement.Parse(catalog.Policy.CanonicalSourceXml)
            .Element("books")!.Elements("book").Select(book => book.Value).ToArray();
        Assert.AreEqual(CharacterCreationKarmaMagicCatalog.SchemaV1, catalog.Schema);
        Assert.AreEqual(profileId, catalog.SettingsProfileId);
        Assert.AreEqual(catalog.Talents.RawProfileInputsDigest, catalog.RawProfileInputsDigest);
        Assert.AreEqual(5, catalog.Policy.KarmaPerSpell);
        Assert.AreEqual(4, catalog.Policy.KarmaPerComplexForm);
        Assert.AreEqual(5, catalog.Policy.PowerPointPolicy.KarmaPerPowerPoint);
        Assert.IsTrue(CharacterCreationKarmaMagicRules.IsValidPolicy(catalog.Policy));
        Assert.AreEqual(CharacterCreationKarmaMagicRules.ComputeCatalogDigest(catalog), catalog.AuthorityDigest);
        CollectionAssert.AreEquivalent(new[] { "tradition", "stream", "adept-power", "spell", "complex-form" },
            catalog.Catalogs.Select(item => item.Kind).ToArray());
        foreach (var slice in catalog.Catalogs)
        {
            Assert.IsTrue(CharacterCreationMagicResonanceDigest.IsCanonical(slice.EffectiveSourceDigest));
            Assert.IsTrue(slice.Options.Any(option => option.IsEnabled), slice.Kind);
            Assert.IsTrue(slice.Options.All(option => option.Identity.Kind == slice.Kind));
            foreach (var option in slice.Options)
            {
                Assert.AreEqual(CharacterCreationMagicResonanceDigest.ComputeUtf8(option.CanonicalSourceXml),
                    option.CanonicalSourceXmlDigest);
                Assert.IsTrue(option.SourceAnchorIds.Count > 0);
                if (!enabledBooks.Contains(option.SourceBook, StringComparer.Ordinal))
                    Assert.IsFalse(option.IsEnabled, option.Name);
            }
        }
        Assert.IsTrue(catalog.Talents.Options.Any(option => option.IsEnabled && option.EnabledAttribute == "MAG"));
        Assert.IsTrue(catalog.Talents.Options.Any(option => option.IsEnabled && option.EnabledAttribute == "RES"));
        var custom = catalog.Catalogs.Single(slice => slice.Kind == "tradition").Options.Single(option => option.Name == "Custom");
        Assert.IsFalse(custom.IsEnabled, "A custom tradition without drain fields cannot be finalized.");
        CollectionAssert.Contains(custom.Blockers.ToArray(), CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
        Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(custom with
            { IsEnabled = true, Blockers = [] }, 1, out _));
        Assert.IsTrue(catalog.Catalogs.SelectMany(slice => slice.Options).Where(option => option.IsEnabled)
            .All(option => CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(option, 1, out _)));
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(
            FindCoreRoot(), FindCoreRoot(), null));
        var priority = resolver.TryCreateContext($"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
        Assert.IsFalse(priority.TryResolveCreationKarmaMagicCatalog(out _));
        var karma = resolver.TryCreateContext($"<character><settings>{catalog.SettingsProfileId}</settings></character>")!;
        Assert.IsFalse(karma.TryResolveCreationMagicResonanceAuthority(out _), "Karma must not impersonate Priority.");
    }

    [TestMethod]
    public void Karma_magic_prices_are_rederived_from_profile_and_never_exchange_purchased_spells_for_power_points()
    {
        var original = LoadKarmaMagic(FindCoreRoot()).Policy;
        foreach (bool exchange in new[] { false, true })
        foreach (int price in new[] { 0, 3, 7 })
        {
            XElement settings = XElement.Parse(original.CanonicalSourceXml);
            settings.Element("priorityspellsasadeptpowers")!.Value = exchange.ToString();
            settings.Element("karmacost")!.Element("karmaspell")!.Value = price.ToString();
            settings.Element("karmacost")!.Element("karmanewcomplexform")!.Value = (price + 1).ToString();
            settings.Element("karmacost")!.Element("karmamysadpp")!.Value = (price + 2).ToString();
            string xml = settings.ToString(SaveOptions.DisableFormatting);
            Assert.IsTrue(CharacterCreationKarmaMagicRules.TryCreatePolicy(original.SettingsProfileId,
                CharacterCreationMagicResonanceDigest.ComputeUtf8(xml), xml, out var policy));
            Assert.IsTrue(CharacterCreationKarmaMagicRules.TryCalculateCost(policy, "mystic-adept", 4, 3, 0, 2,
                out var mystic));
            Assert.AreEqual(3 * price + 2 * (price + 2), mystic!.TotalKarma);
            Assert.AreEqual(0, mystic.MysticPowerPoints!.ExchangedSpellSlots);
            Assert.AreEqual(0, mystic.MysticPowerPoints.SpellBudget);
            Assert.IsTrue(CharacterCreationKarmaMagicRules.TryCalculateCost(policy, "technomancer", 0, 0, 2, 0,
                out var resonance));
            Assert.AreEqual(2 * (price + 1), resonance!.TotalKarma);
            Assert.IsNull(resonance.MysticPowerPoints);
            Assert.AreEqual(policy!.PolicyDigest, resonance.PolicyDigest);
            var forged = policy with { KarmaPerSpell = price + 1, PolicyDigest = string.Empty };
            forged = forged with { PolicyDigest = CharacterCreationKarmaMagicRules.ComputePolicyDigest(forged) };
            Assert.IsFalse(CharacterCreationKarmaMagicRules.IsValidPolicy(forged), "Rehashing a forged price is not authority.");
            Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCalculateCost(forged, "magician", 4, 1, 0, 0, out _));
        }
    }

    [TestMethod]
    public void Karma_magic_policy_rejects_missing_duplicate_negative_nested_foreign_and_overflowing_costs()
    {
        var original = LoadKarmaMagic(FindCoreRoot()).Policy;
        Action<XElement>[] malformed =
        [
            root => root.Element("karmacost")!.Element("karmaspell")!.Remove(),
            root => root.Element("karmacost")!.Add(new XElement("karmaspell", "0")),
            root => root.Element("karmacost")!.Element("karmanewcomplexform")!.Value = "-1",
            root => root.Element("karmacost")!.Element("karmaspell")!.Value = "1.5",
            root => root.Element("karmacost")!.Element("karmaspell")!.Value = "2147483648",
            root => root.Element("karmacost")!.Element("karmaspell")!.Add(new XElement("value", "1")),
            root => root.Element("karmacost")!.Element("karmaspell")!.Add(new XAttribute("override", "true")),
            root => root.Add(new XElement(root.Element("karmacost")!)),
            root => root.Element("buildmethod")!.Value = "Priority",
            root => root.Add(new XElement("buildmethod", "Karma")),
            root => root.Element("ignorecomplexformlimit")!.Remove(),
            root => root.Element("ignorecomplexformlimit")!.Value = "unknown",
            root => root.Element("id")!.Value = Guid.NewGuid().ToString("D")
        ];
        foreach (var change in malformed)
        {
            XElement root = XElement.Parse(original.CanonicalSourceXml);
            change(root);
            Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCreatePolicy(original.SettingsProfileId,
                original.SettingsInputsDigest, root.ToString(SaveOptions.DisableFormatting), out _));
        }
        Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCreatePolicy(original.SettingsProfileId,
            original.SettingsInputsDigest, "<!DOCTYPE setting [<!ENTITY x '1'>]>" + original.CanonicalSourceXml, out _));
        Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCalculateCost(original, "mystic-adept", 2, 0, 0, 3, out _));
        Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCalculateCost(original, "adept", 2, 0, 0, 1, out _));
        Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCalculateCost(original, "magician", 2, -1, 0, 0, out _));
        Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCalculateCost(original, "technomancer", 0, 0, -1, 0, out _));
        Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCalculateCost(original, "magician", 2, int.MaxValue, 0, 0, out _));
        Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCalculateCost(original, "unknown", 2, 0, 0, 0, out _));
        XElement split = XElement.Parse(original.CanonicalSourceXml);
        split.Element("mysadeptsecondmagattribute")!.Value = "True";
        Assert.IsTrue(CharacterCreationKarmaMagicRules.TryCreatePolicy(original.SettingsProfileId,
            original.SettingsInputsDigest, split.ToString(SaveOptions.DisableFormatting), out var splitPolicy));
        Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCalculateCost(splitPolicy, "mystic-adept", 4, 0, 0, 0, out _));
    }

    [TestMethod]
    public void Karma_magic_catalog_detects_source_and_profile_drift_and_retains_disabled_rows()
    {
        string root = Path.Combine(Path.GetTempPath(), $"chummer-karma-magic-source-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "data"));
        try
        {
            foreach (string file in new[] { "settings.xml", "settings-all-sources.xml", "priorities.xml", "metatypes.xml", "qualities.xml",
                "traditions.xml", "streams.xml", "powers.xml", "spells.xml", "complexforms.xml" })
                File.Copy(Path.Combine(FindCoreRoot(), "Chummer", "data", file), Path.Combine(root, "data", file));
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            string character = $"<character><settings>{CharacterCreationBootstrapProfiles.KarmaSettingsProfileId}</settings></character>";
            var context = resolver.TryCreateContext(character)!;
            Assert.IsTrue(context.TryResolveCreationKarmaMagicCatalog(out var original));
            string spellPath = Path.Combine(root, "data", "spells.xml");
            var spells = XDocument.Load(spellPath);
            var first = spells.Descendants("spell").First();
            string id = first.Element("id")!.Value;
            first.Add(new XElement("required", new XElement("quality", "Unresolved requirement")));
            spells.Save(spellPath);
            Assert.IsFalse(context.TryResolveCreationKarmaMagicCatalog(out _), "A captured context must reject later bytes.");
            var changed = LoadKarmaMagic(root);
            Assert.AreNotEqual(original!.AuthorityDigest, changed.AuthorityDigest);
            var disabled = changed.Catalogs.Single(slice => slice.Kind == "spell").Options.Single(item => item.Identity.SourceId == id);
            Assert.IsFalse(disabled.IsEnabled);
            CollectionAssert.Contains(disabled.Blockers.ToArray(), CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
            var beforeProfileChange = resolver.TryCreateContext(character)!;
            Assert.IsTrue(beforeProfileChange.TryResolveCreationKarmaMagicCatalog(out _));
            string settingsPath = Path.Combine(root, "data", CharacterCreationBootstrapProfiles.SettingsSourceFile(changed.SettingsProfileId));
            var settings = XDocument.Load(settingsPath);
            settings.Descendants("setting").Single(item => item.Element("id")?.Value == changed.SettingsProfileId)
                .Element("karmacost")!.Element("karmaspell")!.Value = "9";
            settings.Save(settingsPath);
            Assert.IsFalse(beforeProfileChange.TryResolveCreationKarmaMagicCatalog(out _));
            var repriced = LoadKarmaMagic(root);
            Assert.AreEqual(9, repriced.Policy.KarmaPerSpell);
            Assert.AreNotEqual(changed.RawProfileInputsDigest, repriced.RawProfileInputsDigest);
            Assert.AreNotEqual(changed.AuthorityDigest, repriced.AuthorityDigest);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static CharacterCreationKarmaMagicCatalog LoadKarmaMagic(string root,
        string profileId = CharacterCreationBootstrapProfiles.KarmaSettingsProfileId)
    {
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{profileId}</settings></character>");
        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationKarmaMagicCatalog(out var catalog));
        Assert.IsNotNull(catalog);
        return catalog;
    }

    [TestMethod]
    public void Mystic_power_point_policy_uses_profile_cost_exchange_and_current_magic_without_fallback_prices()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var authority));
        var original = authority.MysticAdeptPowerPointPolicy!;
        Assert.IsNotNull(original);
        Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.IsValidPolicy(original));
        Assert.AreEqual(5, original.KarmaPerPowerPoint);
        CollectionAssert.IsSubsetOf(original.SourceAnchorIds.ToArray(), authority.SourceAnchorIds.ToArray());
        foreach (bool exchange in new[] { false, true })
        foreach (int price in new[] { 0, 3, 7 })
        {
            XElement settings = XElement.Parse(original.CanonicalSourceXml);
            settings.Element("priorityspellsasadeptpowers")!.Value = exchange.ToString();
            settings.Element("karmacost")!.Element("karmamysadpp")!.Value = price.ToString();
            string xml = settings.ToString(SaveOptions.DisableFormatting);
            Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(original.SettingsProfileId,
                CharacterCreationMagicResonanceDigest.ComputeUtf8(xml), xml, out var policy));
            Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(policy, "mystic-adept", 6, 2, 4, out var quote));
            Assert.AreEqual(exchange ? 2 : 0, quote!.ExchangedSpellSlots);
            Assert.AreEqual(exchange ? 0 : 2, quote.SpellBudget);
            Assert.AreEqual((exchange ? 2 : 4) * price, quote.KarmaCost);
            Assert.AreEqual(6, quote.MaximumPowerPoints);
            foreach (int invalid in new[] { -1, 7, int.MaxValue })
                Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(policy, "mystic-adept", 6, 2, invalid, out _));
            Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(policy, "adept", 6, 2, 1, out _));
            Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(policy, "magician", 6, 2, 1, out _));
            var forged = policy! with { KarmaPerPowerPoint = price + 1, PolicyDigest = string.Empty };
            forged = forged with { PolicyDigest = CharacterCreationMysticAdeptPowerPointRules.ComputePolicyDigest(forged) };
            Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.IsValidPolicy(forged));
        }
        foreach (string replacement in new[] { "-1", "bad", "1.5", "2147483648" })
        {
            XElement settings = XElement.Parse(original.CanonicalSourceXml);
            settings.Element("karmacost")!.Element("karmamysadpp")!.Value = replacement;
            Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(original.SettingsProfileId,
                original.SettingsInputsDigest, settings.ToString(SaveOptions.DisableFormatting), out _));
        }
        XElement split = XElement.Parse(original.CanonicalSourceXml);
        split.Element("mysadeptsecondmagattribute")!.Value = "True";
        Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(original.SettingsProfileId,
            original.SettingsInputsDigest, split.ToString(SaveOptions.DisableFormatting), out var splitPolicy));
        Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(splitPolicy, "mystic-adept", 6, 2, 0, out _),
            "Separate MAGAdept must not be misrepresented as zero ordinary purchased PP.");
        Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(null, "mystic-adept", 6, 2, 1, out _));
        Action<XElement>[] malformedSettings =
        [
            settings => settings.Add(new XElement("priorityspellsasadeptpowers", "False")),
            settings => settings.Element("mysadeptsecondmagattribute")!.Remove(),
            settings => settings.Element("priorityspellsasadeptpowers")!.Add(new XAttribute("override", "true")),
            settings => settings.Element("karmacost")!.Add(new XElement("karmamysadpp", "0")),
            settings => settings.Add(new XElement(settings.Element("karmacost")!)),
            settings => settings.Element("karmacost")!.Element("karmamysadpp")!.Add(new XElement("value", "0"))
        ];
        foreach (var change in malformedSettings)
        {
            XElement settings = XElement.Parse(original.CanonicalSourceXml);
            change(settings);
            Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(original.SettingsProfileId,
                original.SettingsInputsDigest, settings.ToString(SaveOptions.DisableFormatting), out _));
        }
        XElement overflow = XElement.Parse(original.CanonicalSourceXml);
        overflow.Element("karmacost")!.Element("karmamysadpp")!.Value = "2147483647";
        Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(original.SettingsProfileId,
            original.SettingsInputsDigest, overflow.ToString(SaveOptions.DisableFormatting), out var expensive));
        Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(expensive, "mystic-adept", 6, 2, 2, out _));
        overflow.Element("karmacost")!.Element("karmamysadpp")!.Value = "  +7  ";
        Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(original.SettingsProfileId,
            original.SettingsInputsDigest, overflow.ToString(SaveOptions.DisableFormatting), out var padded));
        Assert.AreEqual(7, padded!.KarmaPerPowerPoint);
    }

    [TestMethod]
    [DataRow(StandardPrioritySettingsId, false)]
    [DataRow(StandardPrioritySettingsId, true)]
    [DataRow("3509a807-68ee-4c18-b7d5-b130313b4b77", false)]
    [DataRow("3509a807-68ee-4c18-b7d5-b130313b4b77", true)]
    public void Separate_mystic_magic_profile_enables_supported_attribute_allocation_before_any_pending_draft(
        string profileId, bool exchange)
    {
        WithMagicProfile(profileId, profile =>
        {
            profile.Element("mysadeptsecondmagattribute")!.Value = "True";
            profile.Element("priorityspellsasadeptpowers")!.Value = exchange.ToString();
        }, context =>
        {
            Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var authority));
            Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
            var policy = authority.MysticAdeptPowerPointPolicy!;
            Assert.IsTrue(policy.UsesSeparateMagicAttribute);
            Assert.AreEqual(exchange, policy.PrioritySpellsAsPowerPoints);
            Assert.IsNotNull(authority.Metatypes.Single(item => item.MetatypeName == "Human").SeparateMagicAttribute);
            var mystics = authority.Talents.Where(item => item.Kind == CharacterCreationMagicResonanceKinds.MysticAdept).ToArray();
            Assert.IsTrue(mystics.Length > 0);
            foreach (var talent in mystics)
            {
                Assert.IsTrue(talent.IsEnabled, string.Join(",", talent.Blockers));
                Assert.IsEmpty(talent.Blockers);
                CollectionAssert.IsSubsetOf(policy.SourceAnchorIds.ToArray(), talent.SourceAnchorIds.ToArray());
                // Catalog admission is supported, but PP still require the separate
                // attribute projection. Neither a purchase nor spell exchange applies.
                Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(policy,
                    talent.Kind, talent.Magic, talent.SpellBudget, 0, out _));
                Assert.IsFalse(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(policy,
                    talent.Kind, talent.Magic, talent.SpellBudget, 1, out _, currentMagicAdept: 2));
                Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryEvaluate(policy,
                    talent.Kind, talent.Magic, talent.SpellBudget, 0, out var purchase, currentMagicAdept: 2));
                Assert.IsNull(purchase);
            }
            Assert.IsTrue(authority.Talents.Any(item => item.Kind == CharacterCreationMagicResonanceKinds.Adept && item.IsEnabled),
                "A Mystic-only house rule must not disable ordinary Adepts.");
        });
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("invalid")]
    [DataRow("duplicate")]
    public void Unresolved_separate_mystic_magic_policy_has_an_explicit_blocker_before_any_pending_draft(string problem)
    {
        WithMagicProfile(StandardPrioritySettingsId, profile =>
        {
            var flag = profile.Element("mysadeptsecondmagattribute")!;
            if (problem == "missing") flag.Remove();
            else if (problem == "invalid") flag.Value = "unknown";
            else profile.Add(new XElement(flag));
        }, context =>
        {
            Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var authority));
            Assert.IsFalse(authority.IsAuthoritative);
            Assert.IsNull(authority.MysticAdeptPowerPointPolicy);
            CollectionAssert.Contains(authority.Blockers.ToArray(), CharacterCreationMagicResonanceBlockers.PowerBudgetUnsupported);
        });
    }

    [TestMethod]
    [DataRow("fe7bb0d9-3cd9-4a75-825e-135b95a4f3ef", CharacterCreationBuildMethods.Karma)]
    [DataRow("8a31af6d-7137-4284-872b-7d8087e156c6", CharacterCreationBuildMethods.LifeModules)]
    public void Separate_mystic_magic_does_not_authorize_an_unimplemented_build_method_allocation(
        string profileId, string buildMethod)
    {
        WithMagicProfile(profileId, profile => profile.Element("mysadeptsecondmagattribute")!.Value = "True", context =>
        {
            Assert.IsFalse(context.TryResolveCreationMagicResonanceAuthority(out var authority));
            CollectionAssert.Contains(authority.Blockers.ToArray(), CharacterCreationMagicResonanceBlockers.AuthorityUnavailable);
            CharacterCreationKarmaMagicPolicy policy;
            if (buildMethod == CharacterCreationBuildMethods.Karma)
            {
                Assert.IsTrue(context.TryResolveCreationKarmaMagicCatalog(out var catalog));
                policy = catalog!.Policy;
            }
            else
            {
                Assert.IsTrue(context.TryResolveCreationLifeModuleMagicCatalog(out var catalog));
                policy = catalog!.Policy;
            }
            Assert.IsTrue(policy.PowerPointPolicy.UsesSeparateMagicAttribute);
            Assert.IsFalse(CharacterCreationKarmaMagicRules.TryCalculateCost(policy,
                CharacterCreationMagicResonanceKinds.MysticAdept, 4, 0, 0, 0,
                buildMethod == CharacterCreationBuildMethods.LifeModules, out _),
                "These build methods have no source-admitted MAGAdept allocation to price.");
        });
    }

    private static void WithMagicProfile(string profileId, Action<XElement> amendProfile,
        Action<ICharacterSourceDataContext> check)
    {
        string root = Path.Combine(Path.GetTempPath(), $"chummer-separate-mystic-source-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "data"));
        try
        {
            foreach (string file in new[] { "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml", "qualities.xml",
                "traditions.xml", "streams.xml", "powers.xml", "spells.xml", "complexforms.xml", "gear.xml", "lifemodules.xml" })
                File.Copy(Path.Combine(FindCoreRoot(), "Chummer", "data", file), Path.Combine(root, "data", file));
            string path = Path.Combine(root, "data", "settings.xml");
            XDocument settings = XDocument.Load(path);
            XElement profile = settings.Descendants("setting").Single(item =>
                item.Element("id")?.Value == profileId);
            amendProfile(profile);
            settings.Save(path);
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
            var context = resolver.TryCreateContext($"<character><settings>{profileId}</settings></character>")!;
            Assert.IsNotNull(context);
            check(context);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void Actual_power_ratings_use_magic_and_maxlevels_not_instance_limit_and_keep_way_metadata()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var authority));
        var adrenaline = authority.AdeptPowers.Single(item => item.Name == "Adrenaline Boost");
        Assert.IsTrue(adrenaline.IsEnabled, string.Join(",", adrenaline.Blockers));
        Assert.AreEqual("1", XElement.Parse(adrenaline.CanonicalSourceXml).Element("limit")!.Value);
        Assert.AreEqual(int.MaxValue, adrenaline.MaximumLevels);
        Assert.AreEqual(6, CharacterCreationAdeptPowerSourceRules.EffectiveMaximumLevels(adrenaline, 6));
        Assert.AreEqual(3, CharacterCreationAdeptPowerSourceRules.EffectiveMaximumLevels(adrenaline, 3));
        Assert.AreEqual(0, CharacterCreationAdeptPowerSourceRules.EffectiveMaximumLevels(adrenaline, 0));
        var reflexes = authority.AdeptPowers.Single(item => item.Name == "Improved Reflexes");
        Assert.AreEqual(3, reflexes.MaximumLevels);
        Assert.IsFalse(reflexes.IsEnabled, "Rating cap support must not enable uncompiled bonus/extra-cost semantics.");
        var walk = authority.AdeptPowers.Single(item => item.Name == "Traceless Walk");
        Assert.IsTrue(walk.IsEnabled, string.Join(",", walk.Blockers));
        Assert.AreEqual(1m, walk.PointCost, "Eligibility metadata cannot authorize the 0.5 Way discount.");
        var node = XElement.Parse(walk.CanonicalSourceXml);
        Assert.IsNotNull(node.Element("adeptwayrequires"));
        Assert.IsTrue(CharacterCreationAdeptPowerSourceRules.IsUndiscountedPayloadSupported(node));
        node.Add(new XElement("bonus", new XElement("unknown-effect")));
        Assert.IsFalse(CharacterCreationAdeptPowerSourceRules.IsUndiscountedPayloadSupported(node));
        foreach (string malformed in new[] { "<maxlevels>-1</maxlevels>", "<maxlevels>3</maxlevels><maxlevels>4</maxlevels>",
            "<maxlevel>2</maxlevel><maxlevels>3</maxlevels>", "<levels>invalid</levels>" })
            Assert.IsFalse(CharacterCreationAdeptPowerSourceRules.TryReadMaximumLevels(
                XElement.Parse("<power>" + malformed + "</power>"), out _, out _));
    }

    [TestMethod]
    public void Talent_quality_sources_reject_missing_ambiguous_inactive_and_malformed_rows()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var prerequisite));
        XElement[] metatypes = XDocument.Load(Path.Combine(root, "Chummer", "data", "metatypes.xml"))
            .Root!.Element("metatypes")!.Elements("metatype").ToArray();
        XElement[] qualities = XDocument.Load(Path.Combine(root, "Chummer", "data", "qualities.xml"))
            .Root!.Element("qualities")!.Elements("quality").ToArray();
        XElement original = qualities.Single(item => item.Element("name")?.Value == "Magician");
        string digest = CharacterCreationMagicResonanceDigest.ComputeUtf8("unchanged fixture inputs");
        CharacterCreationMagicResonanceAuthority Project(XElement[] rows, string[] books)
        {
            string qualityDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8(
                new XElement("qualities", rows).ToString(SaveOptions.DisableFormatting));
            return CharacterCreationMagicResonanceAuthorityProjector.Project(metatypes, [], [], [], [], [], rows, [],
                new(prerequisite.SettingsProfileId, prerequisite, digest, digest, digest, digest, digest, digest,
                    digest, qualityDigest, digest, digest, books, ["qualities.xml"], []));
        }
        var control = Project(qualities, ["SR5"]);
        var controlTalent = control.Talents.First(item => item.Kind == "magician");
        Assert.IsTrue(controlTalent.IsEnabled);
        XElement malformed = new(original);
        malformed.Add(new XElement("id", original.Element("id")!.Value));
        foreach (var failure in new[]
        {
            Project(qualities.Where(item => item != original).ToArray(), ["SR5"]),
            Project([.. qualities, new XElement(original)], ["SR5"]),
            Project(qualities.Select(item => item == original ? malformed : item).ToArray(), ["SR5"]),
            Project(qualities, [])
        })
        {
            var talent = failure.Talents.First(item => item.Kind == "magician");
            Assert.IsFalse(talent.IsEnabled);
            Assert.IsNotEmpty(talent.Blockers);
            Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.TryCreate(digest, 1, digest, 1, digest,
                failure, talent, new(null, null, [], [], []), out _, out _));
        }
        XElement amended = new(original);
        amended.Element("bonus")!.Element("enableattribute")!.Element("name")!.Value = "DEP";
        var changed = Project(qualities.Select(item => item == original ? amended : item).ToArray(), ["SR5"]);
        var changedSource = changed.Talents.First(item => item.Kind == "magician").GrantedQualitySources!.Single();
        Assert.AreNotEqual(control.SourceInputsDigest, changed.SourceInputsDigest);
        Assert.AreNotEqual(control.AuthorityDigest, changed.AuthorityDigest);
        Assert.AreNotEqual(controlTalent.GrantedQualitySources!.Single().SourceNodeDigest, changedSource.SourceNodeDigest);
        Assert.AreEqual("DEP", XElement.Parse(changedSource.CanonicalSourceXml).Element("bonus")!.Element("enableattribute")!.Element("name")!.Value,
            "Effective custom semantics must be retained as evidence, never replaced with a hardcoded Magician bonus.");
    }

    [TestMethod]
    public void Talent_quality_reference_validation_preserves_forced_choice_and_rejects_forgery()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var authority));
        var talent = authority.Talents.First(item => item.Kind == "magician");
        var source = talent.GrantedQualitySources!.Single();
        Assert.IsTrue(CharacterCreationTalentQualitySourceRules.IsValidSource(source));
        foreach (var invalid in new[]
        {
            source with { CanonicalSourceXml = null! },
            source with { SourceAnchorIds = null! },
            source with { SourceAnchorIds = ["qualities.xml#quality:invented"] },
            source with { SourceId = Guid.NewGuid().ToString("D") },
            source with { Name = "Adept" },
            source with { SourceBook = "SG" },
            source with { Page = "999" },
            source with { Reference = "Adept" },
            source with { EffectiveSourceDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8("foreign-source") },
            source with { CanonicalSourceXml = source.CanonicalSourceXml.Replace("<page>69</page>", "<page>99</page>", StringComparison.Ordinal) }
        })
            Assert.IsFalse(CharacterCreationTalentQualitySourceRules.IsValidSource(invalid));
        Assert.IsFalse(CharacterCreationTalentQualitySourceRules.MatchesTalent(talent.CanonicalSourceXml, null));
        Assert.IsFalse(CharacterCreationTalentQualitySourceRules.MatchesTalent(talent.CanonicalSourceXml, [null!]));
        Assert.IsFalse(CharacterCreationTalentQualitySourceRules.MatchesTalent(talent.CanonicalSourceXml, []));
        Assert.IsFalse(CharacterCreationTalentQualitySourceRules.MatchesTalent(talent.CanonicalSourceXml, [source, source]));
        string selected = $"<talent><qualities><quality select=\"Sorcery\">{source.SourceId}</quality></qualities></talent>";
        var byId = source with { Reference = source.SourceId, ForcedSelection = "Sorcery" };
        Assert.IsTrue(CharacterCreationTalentQualitySourceRules.MatchesTalent(selected, [byId]));
        Assert.IsFalse(CharacterCreationTalentQualitySourceRules.MatchesTalent(selected, [byId with { ForcedSelection = "Conjuring" }]));
        Assert.IsTrue(CharacterCreationTalentQualitySourceRules.MatchesTalent("<talent />", []));
        foreach (string malformed in new[]
        {
            "<talent><qualities><quality select=\"\">Magician</quality></qualities></talent>",
            "<talent><qualities><quality rating=\"2\">Magician</quality></qualities></talent>",
            "<talent><qualities><quality>Magician</quality><quality>Magician</quality></qualities></talent>",
            "<talent><qualities /><qualities /></talent>",
            "<talent><qualities>Magician</qualities></talent>",
            "<talent xmlns=\"foreign\"><qualities /></talent>",
            "<!DOCTYPE talent [<!ENTITY q 'Magician'>]><talent><qualities><quality>&q;</quality></qualities></talent>"
        })
            Assert.IsFalse(CharacterCreationTalentQualitySourceRules.TryReadReferences(malformed, out _), malformed);
    }

    [TestMethod]
    [DataRow("qualities.xml")]
    [DataRow("gear.xml")]
    [DataRow("settings.xml")]
    [DataRow("priorities.xml")]
    public void Existing_magic_context_rejects_quality_byte_drift_and_fresh_context_rebinds(string changedFile)
    {
        string root = Path.Combine(Path.GetTempPath(), $"chummer-magic-quality-source-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "data"));
        try
        {
            foreach (string file in new[] { "settings.xml", "priorities.xml", "metatypes.xml", "skills.xml", "qualities.xml",
                "traditions.xml", "streams.xml", "powers.xml", "spells.xml", "complexforms.xml", "gear.xml" })
                File.Copy(Path.Combine(FindCoreRoot(), "Chummer", "data", file), Path.Combine(root, "data", file));
            var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
            var resolver = new FileSystemCharacterSourceDataResolver(overlays);
            string character = $"<character><settings>{StandardPrioritySettingsId}</settings></character>";
            var context = resolver.TryCreateContext(character)!;
            Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var before));
            Assert.IsTrue(before.IsAuthoritative, string.Join(",", before.Blockers));
            string path = Path.Combine(root, "data", changedFile);
            DateTime modifiedAt = File.GetLastWriteTimeUtc(path);
            string bytes = File.ReadAllText(path);
            string changed = changedFile == "qualities.xml"
                ? bytes.Replace("<name>MAG</name>", "<name>DEP</name>", StringComparison.Ordinal)
                : changedFile == "settings.xml"
                    ? bytes.Replace("<karmamysadpp>5</karmamysadpp>", "<karmamysadpp>7</karmamysadpp>", StringComparison.Ordinal)
                    : changedFile == "priorities.xml"
                        ? bytes.Replace("<resources>450000</resources>", "<resources>450001</resources>", StringComparison.Ordinal)
                    : bytes.Replace("<firewall>{WIL}</firewall>", "<firewall>{LOG}</firewall>", StringComparison.Ordinal);
            Assert.AreNotEqual(bytes, changed);
            Assert.AreEqual(bytes.Length, changed.Length);
            File.WriteAllText(path, changed);
            File.SetLastWriteTimeUtc(path, modifiedAt);
            bool resolved = context.TryResolveCreationMagicResonanceAuthority(out var stale);
            Assert.IsFalse(resolved && stale.IsAuthoritative, "Same-length, restored-mtime source changes cannot reuse old authority.");
            var fresh = new FileSystemCharacterSourceDataResolver(overlays).TryCreateContext(character)!;
            Assert.IsTrue(fresh.TryResolveCreationMagicResonanceAuthority(out var after));
            Assert.IsTrue(after.IsAuthoritative, string.Join(",", after.Blockers));
            Assert.AreNotEqual(before.SourceInputsDigest, after.SourceInputsDigest);
            Assert.AreNotEqual(before.AuthorityDigest, after.AuthorityDigest);
            if (changedFile == "qualities.xml")
                Assert.AreNotEqual(before.Talents.First(item => item.Kind == "magician").GrantedQualitySources!.Single().SourceNodeDigest,
                    after.Talents.First(item => item.Kind == "magician").GrantedQualitySources!.Single().SourceNodeDigest);
            else if (changedFile == "settings.xml")
            {
                Assert.AreEqual(5, before.MysticAdeptPowerPointPolicy!.KarmaPerPowerPoint);
                Assert.AreEqual(7, after.MysticAdeptPowerPointPolicy!.KarmaPerPowerPoint);
                Assert.AreNotEqual(before.MysticAdeptPowerPointPolicy.PolicyDigest, after.MysticAdeptPowerPointPolicy.PolicyDigest);
            }
            else if (changedFile == "priorities.xml")
                Assert.AreNotEqual(before.PrerequisiteAuthorityDigest, after.PrerequisiteAuthorityDigest);
            else
            {
                var prior = before.Talents.First(item => item.Kind == "technomancer").GrantedQualitySources!.Single().GrantedGearSources!.Single();
                var current = after.Talents.First(item => item.Kind == "technomancer").GrantedQualitySources!.Single().GrantedGearSources!.Single();
                Assert.AreNotEqual(prior.SourceNodeDigest, current.SourceNodeDigest);
                Assert.AreEqual("{LOG}", XElement.Parse(current.CanonicalSourceXml).Element("firewall")!.Value);
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void Talent_gear_source_rejects_missing_duplicate_foreign_and_rehashed_metadata()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var authority));
        var quality = authority.Talents.First(item => item.Kind == "technomancer").GrantedQualitySources!.Single();
        var gear = quality.GrantedGearSources!.Single();
        Assert.AreEqual("Living Persona", gear.Name);
        Assert.AreEqual("Commlinks", gear.Category);
        Assert.AreEqual("251", gear.Page);
        CollectionAssert.IsSubsetOf(gear.SourceAnchorIds.ToArray(), quality.SourceAnchorIds.ToArray(),
            "Nested grant sources must enter the shared quality/Talent/Magic review anchors.");
        Assert.IsTrue(CharacterCreationTalentQualitySourceRules.IsValidSource(quality));
        Assert.IsFalse(CharacterCreationTalentQualitySourceRules.IsValidSource(quality with { GrantedGearSources = null }));
        Assert.IsFalse(CharacterCreationTalentQualitySourceRules.IsValidSource(quality with { GrantedGearSources = [] }));
        Assert.IsFalse(CharacterCreationTalentQualitySourceRules.IsValidSource(quality with { GrantedGearSources = [gear, gear] }));
        foreach (var invalid in new[]
        {
            gear with { CanonicalSourceXml = null! }, gear with { CanonicalSourceXml = new string('x', 262145) },
            gear with { SourceAnchorIds = null! }, gear with { SourceAnchorIds = ["gear.xml#gear:invented"] },
            gear with { SourceId = Guid.NewGuid().ToString("D") }, gear with { Name = "other" },
            gear with { Category = "other" }, gear with { SourceBook = "SG" }, gear with { Page = "999" },
            gear with { EffectiveSourceDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8("foreign") },
            gear with { CanonicalSourceXml = gear.CanonicalSourceXml.Replace("{WIL}", "{LOG}", StringComparison.Ordinal) }
        })
        {
            Assert.IsFalse(CharacterCreationTalentQualitySourceRules.IsValidGearSource(invalid));
            Assert.IsFalse(CharacterCreationTalentQualitySourceRules.IsValidSource(quality with { GrantedGearSources = [invalid] }));
        }
        foreach (string reference in new[]
        {
            "<addgear><name>Living Persona</name></addgear>",
            "<addgear><name>Living Persona</name><category>Commlinks</category><quantity>2</quantity></addgear>",
            "<addgear rating='1'><name>Living Persona</name><category>Commlinks</category></addgear>",
            "<addgear><name>Living Persona</name><category>Commlinks</category>hidden text</addgear>"
        })
            Assert.IsFalse(CharacterCreationTalentQualitySourceRules.TryReadGearReferences(
                "<quality><bonus>" + reference + "</bonus></quality>", out _));
    }

    [TestMethod]
    public void Talent_gear_resolution_requires_one_effective_enabled_book_source()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationPrerequisiteAuthority(out var prerequisite));
        XElement[] qualities = XDocument.Load(Path.Combine(root, "Chummer", "data", "qualities.xml"))
            .Root!.Element("qualities")!.Elements("quality").ToArray();
        XElement original = XDocument.Load(Path.Combine(root, "Chummer", "data", "gear.xml"))
            .Root!.Element("gears")!.Elements("gear").Single(item => item.Element("name")?.Value == "Living Persona");
        string digest = CharacterCreationMagicResonanceDigest.ComputeUtf8("independent-source-fixture");
        CharacterCreationMagicResonanceAuthority Project(params XElement[] rows) =>
            CharacterCreationMagicResonanceAuthorityProjector.Project([], [], [], [], [], [], qualities, rows,
                new(prerequisite.SettingsProfileId, prerequisite, digest, digest, digest, digest, digest, digest,
                    digest, digest, CharacterCreationMagicResonanceDigest.ComputeUtf8(new XElement("gears", rows).ToString(SaveOptions.DisableFormatting)),
                    digest, ["SR5"], ["gear.xml"], []));
        var control = Project(original).Talents.First(item => item.Kind == "technomancer");
        Assert.IsTrue(control.IsEnabled, string.Join(",", control.Blockers));
        XElement inactive = new(original);
        inactive.Element("source")!.Value = "SG";
        XElement malformed = new(original);
        malformed.Add(new XElement("id", original.Element("id")!.Value));
        foreach (var bad in new[] { Project(), Project(original, new XElement(original)), Project(inactive), Project(malformed) })
        {
            var talent = bad.Talents.First(item => item.Kind == "technomancer");
            Assert.IsFalse(talent.IsEnabled);
            Assert.IsNotEmpty(talent.Blockers);
        }
        XElement amended = new(original);
        amended.Element("firewall")!.Value = "{LOG}";
        var changed = Project(amended).Talents.First(item => item.Kind == "technomancer");
        Assert.IsTrue(changed.IsEnabled);
        var oldSource = control.GrantedQualitySources!.Single().GrantedGearSources!.Single();
        var newSource = changed.GrantedQualitySources!.Single().GrantedGearSources!.Single();
        Assert.AreNotEqual(oldSource.SourceNodeDigest, newSource.SourceNodeDigest);
        Assert.AreEqual("{LOG}", XElement.Parse(newSource.CanonicalSourceXml).Element("firewall")!.Value);
    }

    [TestMethod]
    public void Awakened_talents_capture_actual_quality_definitions_not_just_names()
    {
        string root = FindCoreRoot();
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null));
        var context = resolver.TryCreateContext($"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(out var authority));
        XDocument qualities = XDocument.Load(Path.Combine(root, "Chummer", "data", "qualities.xml"));
        foreach (string kind in new[] { "magician", "adept", "mystic-adept", "aspected-magician", "technomancer" })
        {
            var talent = authority.Talents.First(item => item.Kind == kind);
            Assert.IsTrue(talent.IsEnabled, string.Join(",", talent.Blockers));
            Assert.IsNotNull(talent.GrantedQualitySources, kind);
            Assert.HasCount(1, talent.GrantedQualitySources);
            var source = talent.GrantedQualitySources.Single();
            Assert.IsTrue(CharacterCreationTalentQualitySourceRules.MatchesTalent(talent.CanonicalSourceXml, talent.GrantedQualitySources), kind);
            XElement expected = qualities.Root!.Element("qualities")!.Elements("quality")
                .Single(item => item.Element("id")?.Value == source.SourceId);
            Assert.AreEqual(expected.ToString(SaveOptions.DisableFormatting), source.CanonicalSourceXml);
            Assert.IsNotNull(XElement.Parse(source.CanonicalSourceXml).Element("bonus"));
            CollectionAssert.IsSubsetOf(source.SourceAnchorIds.ToArray(), talent.SourceAnchorIds.ToArray());
            CollectionAssert.IsSubsetOf(source.SourceAnchorIds.ToArray(), authority.SourceAnchorIds.ToArray());
        }
    }

    [TestMethod]
    public void Canonical_standard_priority_profile_projects_digest_bound_magic_resonance_authority()
    {
        string root = FindCoreRoot();
        var overlays = new FileSystemContentOverlayCatalogService(root, root, null);
        var resolver = new FileSystemCharacterSourceDataResolver(overlays);
        ICharacterSourceDataContext context = resolver.TryCreateContext(
            $"<character><settings>{StandardPrioritySettingsId}</settings></character>")!;

        Assert.IsNotNull(context);
        Assert.IsTrue(context.TryResolveCreationMagicResonanceAuthority(
            out CharacterCreationMagicResonanceAuthority authority));
        Assert.IsTrue(authority.IsAuthoritative, string.Join(",", authority.Blockers));
        Assert.IsTrue(CharacterCreationMagicResonanceDraftIntegrity.IsValidAuthority(authority), string.Join(";",
            authority.Talents.Where(item => !CharacterCreationMagicResonanceFinalizationRules.HasValidTalentPayload(item)
                || (item.IsEnabled && !CharacterCreationTalentQualitySourceRules.MatchesTalent(item.CanonicalSourceXml, item.GrantedQualitySources)))
                .Select(item => $"talent:{item.Name}")
                .Concat(authority.Traditions.Concat(authority.Streams).Concat(authority.AdeptPowers).Concat(authority.Spells).Concat(authority.ComplexForms)
                    .Where(item => item.MaximumLevels <= 0 || item.PointCost <= 0
                        || !CharacterCreationMagicResonanceFinalizationRules.HasValidOptionPayload(item))
                    .Select(item => $"{item.Identity.Kind}:{item.Name}:enabled={item.IsEnabled}:levels={item.MaximumLevels}:cost={item.PointCost}"))));
        Assert.IsTrue(CharacterCreationMagicResonanceDigest.IsCanonical(authority.AuthorityDigest));
        Assert.IsTrue(CharacterCreationMagicResonanceDigest.IsCanonical(authority.SourceInputsDigest));
        Assert.IsTrue(CharacterCreationMagicResonanceDigest.IsCanonical(authority.CustomDataInputsDigest));
        Assert.IsTrue(CharacterCreationMagicResonanceDigest.IsCanonical(authority.GmPolicyDigest));
        Assert.IsTrue(CharacterCreationMagicResonanceDigest.IsCanonical(authority.RuntimeDigest));

        CharacterCreationMagicResonanceTalentOption magician = authority.Talents.Single(item =>
            item.Rank == "C" && item.Kind == CharacterCreationMagicResonanceKinds.Magician);
        Assert.AreEqual(3, magician.Magic);
        Assert.AreEqual(5, magician.SpellBudget);
        Assert.IsTrue(magician.RequiresTradition);
        Assert.IsTrue(magician.AllowsSpells);
        Assert.IsTrue(magician.IsEnabled, string.Join(",", magician.Blockers));
        Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.HasValidTalentPayload(magician));
        Assert.IsTrue(CharacterCreationMagicResonanceDigest.EqualsFixedTime(
            magician.CanonicalSourceXmlDigest,
            CharacterCreationMagicResonanceDigest.ComputeUtf8(magician.CanonicalSourceXml)));

        CharacterCreationMagicResonanceTalentOption adept = authority.Talents.Single(item =>
            item.Rank == "D" && item.Kind == CharacterCreationMagicResonanceKinds.Adept);
        Assert.AreEqual(2m, adept.AdeptPowerPointBudget);
        Assert.IsTrue(adept.AllowsAdeptPowers);
        Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.HasValidTalentPayload(adept));

        CharacterCreationMagicResonanceCatalogOption acidStream = authority.Spells.Single(item =>
            item.Name == "Acid Stream");
        Assert.IsTrue(acidStream.IsEnabled, string.Join(",", acidStream.Blockers));
        Assert.AreEqual("Combat", acidStream.Category);
        Assert.AreEqual("SR5", acidStream.SourceBook);
        Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.HasValidOptionPayload(acidStream));

        CharacterCreationMagicResonanceCatalogOption selectablePower = authority.AdeptPowers.Single(item =>
            item.Name == "Adrenaline Boost");
        Assert.IsTrue(selectablePower.IsEnabled, string.Join(",", selectablePower.Blockers));
        Assert.AreEqual(0.25m, selectablePower.PointCost);
        Assert.AreEqual(int.MaxValue, selectablePower.MaximumLevels,
            "Source instance limit 1 is not the maximum rating; the effective cap is current MAG.");
        Assert.AreEqual(2, CharacterCreationAdeptPowerSourceRules.EffectiveMaximumLevels(selectablePower, adept.Magic));
        Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.HasValidOptionPayload(selectablePower));

        CharacterCreationMagicResonanceCatalogOption unsupportedPower = authority.AdeptPowers.Single(item =>
            item.Name == "Astral Perception");
        Assert.IsFalse(unsupportedPower.IsEnabled);
        CollectionAssert.Contains(
            unsupportedPower.Blockers.ToList(),
            CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);

        var zeroCost = authority.AdeptPowers.Single(item => item.Name == "Berserker Temper");
        Assert.IsFalse(zeroCost.IsEnabled);
        Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.HasValidOptionPayload(zeroCost));
        Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.HasValidOptionPayload(
            zeroCost with { Blockers = null! }));
        Assert.IsFalse(CharacterCreationMagicResonanceFinalizationRules.HasValidOptionPayload(
            zeroCost with { IsEnabled = true, Blockers = [] }));
        var toxic = authority.Traditions.Single(item => item.Name == "Toxic");
        Assert.AreEqual(Guid.Parse(XElement.Parse(toxic.CanonicalSourceXml).Element("id")!.Value).ToString("D"), toxic.Identity.SourceId);
        Assert.IsTrue(CharacterCreationMagicResonanceFinalizationRules.HasValidOptionPayload(toxic));
    }

    [TestMethod]
    public void Receipt_ledger_rejects_command_tampering_and_binds_every_authority_digest()
    {
        var workspaceId = new Chummer.Contracts.Workspaces.CharacterWorkspaceId(Guid.NewGuid().ToString("D"));
        string digest = CharacterCreationMagicResonanceDigest.ComputeUtf8("bound");
        var receipt = new CharacterCreationMagicResonanceReceipt(
            CharacterCreationMagicResonanceSchemas.ReceiptV1,
            workspaceId,
            PreviousContentRevision: 7,
            ContentRevision: 8,
            SavedRevision: 8,
            DraftRevision: 1,
            DraftDigest: digest,
            PreviewDigest: digest,
            IdempotencyKeyDigest: CharacterCreationMagicResonanceDigest.ComputeUtf8("key"),
            CommandDigest: CharacterCreationMagicResonanceDigest.ComputeUtf8("command"),
            PreviousReceiptDigest: CharacterCreationMagicResonanceDigest.ReceiptLedgerRootDigest,
            AuthorityDigest: digest,
            SourceInputsDigest: digest,
            CustomDataInputsDigest: digest,
            GmPolicyDigest: digest,
            RuntimeDigest: digest,
            TalentKind: CharacterCreationMagicResonanceKinds.Magician,
            AdeptPowerPointsRemaining: 0m,
            SpellsRemaining: 5,
            ComplexFormsRemaining: 0,
            CharacterDocumentChanged: false,
            ReceiptDigest: string.Empty);
        receipt = receipt with
        {
            ReceiptDigest = CharacterCreationMagicResonanceDigest.ComputeReceipt(receipt)
        };

        Assert.IsTrue(CharacterCreationMagicResonanceDraftIntegrity.IsValidReceiptLedger(
            [receipt], workspaceId, persistedContentRevision: 8));
        Assert.IsFalse(CharacterCreationMagicResonanceDraftIntegrity.IsValidReceiptLedger(
            [receipt with { CommandDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8("tampered") }],
            workspaceId,
            persistedContentRevision: 8));
    }

    private static string FindCoreRoot()
    {
        DirectoryInfo? current = new(AppDomain.CurrentDomain.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Chummer", "data", "settings.xml")))
                return current.FullName;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate canonical Chummer/data/settings.xml.");
    }
}
