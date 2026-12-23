using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Ready4023 = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow("selector")]
    [DataRow("version")]
    [DataRow("amendment")]
    public void NativeNegative4023_changed_native_inputs_cannot_enter_v4_amendment_execution(string mutation)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"chummer-native-negative4023-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // Copy shipped bytes, including the actual native package. A synthetic
            // amendment or the legacy ReadyContext profile cannot establish this control.
            string coreRoot = Ready4023.FindCoreRoot();
            string sourceRoot = Path.Combine(directory, "source");
            string data = Path.Combine(sourceRoot, "data");
            Directory.CreateDirectory(data);
            foreach (string file in Directory.EnumerateFiles(Path.Combine(coreRoot, "Chummer", "data"), "*.xml"))
                File.Copy(file, Path.Combine(data, Path.GetFileName(file)));
            string package = Path.Combine(sourceRoot, "customdata", NativeSr5CreationProfiles.PackageDirectory);
            Directory.CreateDirectory(package);
            string shippedPackage = Path.Combine(coreRoot, "Chummer", "customdata", NativeSr5CreationProfiles.PackageDirectory);
            foreach (string file in Directory.EnumerateFiles(shippedPackage, "*", SearchOption.AllDirectories))
            {
                string destination = Path.Combine(package, Path.GetRelativePath(shippedPackage, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }

            var resolver = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(sourceRoot, sourceRoot, null));
            var queries = new XmlCharacterFileQueries(new CharacterFileService());
            var store = new FileWorkspaceStore(Path.Combine(directory, "workspaces"));
            var codec = new Sr5WorkspaceCodec(queries,
                new XmlCharacterSectionQueries(new CharacterSectionService(resolver)),
                new XmlCharacterMetadataCommands(new CharacterFileService()));
            var created = new CharacterCreationBootstrapService(store,
                new RulesetWorkspaceCodecResolver([codec]), queries, resolver).Create(new(
                    CharacterCreationBootstrapSchemas.RequestV1,
                    CharacterCreationBootstrapStages.AwaitingFoundationSelection,
                    RulesetDefaults.Sr5, "Native Negative 4023", "Native4023",
                    CharacterCreationBuildMethods.Priority, NativeSr5CreationProfiles.Priority));
            Assert.AreEqual(CharacterCreationBootstrapOutcomes.Success, created.Outcome,
                string.Join(",", created.Blockers));
            var saved = store.Get(created.Value!.WorkspaceId).Value!;
            string before = CharacterCreationFinalizationDigest.Compute(saved);
            string xml = saved.Document.Content;
            var character = XDocument.Parse(xml).Root!;
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, character.Element("settings")!.Value);
            Assert.AreEqual(CharacterCreationBuildMethods.Priority, character.Element("buildmethod")!.Value);
            Assert.AreEqual(NativeSr5CreationProfiles.PackageDirectory,
                character.Element("customdatadirectorynames")!.Elements("directoryname").Single().Value);

            // Establish native source admission without completing drafts or running
            // the full Complete pipeline. Admission alone is not amendment execution.
            Assert.IsTrue(resolver.TryCaptureRuleSources(xml, out var capture));
            Assert.IsNotNull(capture);
            var resolution = capture!.CreateExecutionResolution(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4);
            Assert.IsNotNull(resolution);
            Assert.IsTrue(resolution!.EnablePurchaseSourceExecution());
            Assert.IsTrue(resolution.EnableCompleteSkillCapSourceExecution());
            var retained = resolution.Resolver.TryCreateContext(xml);
            Assert.IsNotNull(retained);
            Assert.IsTrue(retained!.TryResolveCreationEffectivePolicy(out var policy));
            Assert.AreEqual(NativeSr5CreationProfiles.Priority, policy!.SettingsProfileId);
            var amendment = policy.Sources.Single(row => row.Kind == CharacterCreationPolicySourceKind.SelectedAmend);
            Assert.AreEqual("amend", amendment.SourceId);
            Assert.AreEqual(0, amendment.Order);
            Assert.IsTrue(CharacterCreationFinalizationDigest.IsCanonical(amendment.ContentDigest));
            Assert.IsNull(resolution.ExecuteAmendmentAbsence954(), "The selected native amendment is not absence.");

            string settingsPath = Path.Combine(data, NativeSr5CreationProfiles.SettingsFile);
            var settings = XDocument.Load(settingsPath);
            var profile = settings.Root!.Element("settings")!.Elements("setting")
                .Single(row => row.Element("id")!.Value == NativeSr5CreationProfiles.Priority);
            var selector = profile.Element("customdatadirectorynames")!
                .Elements("customdatadirectoryname").Single().Element("directoryname")!;
            Assert.AreEqual(NativeSr5CreationProfiles.PackageSelectionKey, selector.Value);
            if (mutation == "selector")
            {
                // The same installed directory name cannot replace the pinned GUID/version selector.
                selector.Value = NativeSr5CreationProfiles.PackageDirectory;
                settings.Save(settingsPath);
            }
            else if (mutation == "version")
            {
                // Change both declarations, so rejection does not merely depend on
                // a selector pointing at a missing manifest version.
                const string changedVersion = "2.0";
                selector.Value = NativeSr5CreationProfiles.PackageId + ">" + changedVersion;
                settings.Save(settingsPath);
                string manifestPath = Path.Combine(package, "manifest.xml");
                var manifest = XDocument.Load(manifestPath);
                Assert.AreEqual(NativeSr5CreationProfiles.PackageVersion, manifest.Root!.Element("version")!.Value);
                manifest.Root.Element("version")!.Value = changedVersion;
                manifest.Save(manifestPath);
            }
            else
            {
                Assert.AreEqual("amendment", mutation);
                string amendmentPath = Path.Combine(package, "amend_lifestyles.xml");
                var changed = XDocument.Load(amendmentPath);
                var comforts = changed.Root!.Element("qualities")!.Elements("quality").Single()
                    .Element("comfortsmaximum")!;
                Assert.AreEqual("1", comforts.Value);
                comforts.Value = "2";
                changed.Save(amendmentPath);
            }

            // Use a fresh reader: a historical private capture still describes the
            // original shipped bytes and cannot stand in for admission of new inputs.
            var fresh = new FileSystemCharacterSourceDataResolver(
                new FileSystemContentOverlayCatalogService(sourceRoot, sourceRoot, null));
            var v4 = fresh.ForCreationSourceExecution(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4);
            Assert.IsNotNull(v4);
            Assert.IsNull(v4!.TryCreateContext(xml),
                $"Changed native {mutation} must not enter V4 source execution.");
            Assert.IsFalse(fresh.TryCaptureRuleSources(xml, out var rejected),
                $"Changed native {mutation} must not acquire a capture for V4 amendment execution.");
            Assert.IsNull(rejected);
            Assert.AreEqual(before, CharacterCreationFinalizationDigest.Compute(store.Get(saved.Id).Value!));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
