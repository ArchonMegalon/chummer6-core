using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Api;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public partial class WorkspaceServiceTests
{
    [TestMethod]
    [DataRow("de-DE")]
    [DataRow("de-AT")]
    [DataRow("en-US")]
    public void Saved_sr5_currency_survives_cold_projection_and_first_portable_export(string cultureName)
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo originalUiCulture = CultureInfo.CurrentUICulture;
        string directory = Path.Combine(Path.GetTempPath(), "chummer-sr5-currency-" + Guid.NewGuid().ToString("N"));
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture;
            string xml = PortableRoundTripXml("sr5").Replace("<nuyen>2500</nuyen>",
                "<nuyen>3400.50</nuyen><startingnuyen>3400.50</startingnuyen>", StringComparison.Ordinal);
            var warm = CreatePortableRoundTripService(new FileWorkspaceStore(directory));
            var imported = warm.Import(new(xml, "sr5"));
            var initial = warm.GetWorkspace(imported.Id).Value!;
            Assert.IsTrue(warm.Save(imported.Id, initial.ContentRevision).Success);

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture;
            var cold = CreatePortableRoundTripService(new FileWorkspaceStore(directory));
            var before = cold.GetWorkspace(imported.Id).Value!;
            Assert.AreEqual(xml, before.Document.Content);
            Assert.AreEqual(before.ContentRevision, before.SavedRevision);

            // Export before reading individual projections so no warm projection can mask the single-pass path.
            var exported = cold.Export(imported.Id);
            Assert.IsTrue(exported.Success);
            Assert.IsNotNull(exported.Value);
            var bundle = JsonSerializer.Deserialize<DataExportBundle>(Convert.FromBase64String(exported.Value.ContentBase64))!;
            Assert.AreEqual(3400.50m, bundle.Summary.Nuyen);
            Assert.IsNotNull(bundle.Progress);
            Assert.AreEqual(3400.50m, bundle.Progress.Nuyen);
            Assert.AreEqual(3400.50m, bundle.Progress.StartingNuyen);
            Assert.AreEqual(xml, bundle.NativeWorkspace?.Payload);
            Assert.AreEqual(3400.50m, cold.GetSummary(imported.Id)?.Nuyen);
            Assert.AreEqual(3400.50m, cold.GetProgress(imported.Id)?.Nuyen);

            var downloaded = cold.Download(imported.Id);
            Assert.IsTrue(downloaded.Success);
            Assert.IsNotNull(downloaded.Value);
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(xml), Convert.FromBase64String(downloaded.Value.ContentBase64));
            var reopened = CreatePortableRoundTripService(new FileWorkspaceStore(directory));
            Assert.AreEqual(before, reopened.GetWorkspace(imported.Id).Value,
                "Projection and export must preserve native XML and saved revisions on cold reopen.");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [DataRow("de-DE")]
    [DataRow("de-AT")]
    [DataRow("en-US")]
    public void Portable_export_fallback_summary_reads_persisted_currency_invariantly(string cultureName)
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture;
            var service = new DataExportService(new ThrowingCharacterFileQueries(),
                new XmlCharacterSectionQueries(new CharacterSectionService()));
            var document = new CharacterDocument("<character><karma>12.25</karma><nuyen>3400.50</nuyen></character>");

            DataExportBundle bundle = service.BuildBundle(document);

            Assert.AreEqual(3400.50m, bundle.Summary.Nuyen);
            Assert.AreEqual(12.25m, bundle.Summary.Karma);
            Assert.IsNotNull(bundle.Progress);
            Assert.AreEqual(3400.50m, bundle.Progress.Nuyen);
            Assert.AreEqual(12.25m, bundle.Progress.Karma);
            DataExportBundle invalid = service.BuildBundle(new CharacterDocument("<character><nuyen>3400,50</nuyen></character>"));
            Assert.AreEqual(0m, invalid.Summary.Nuyen,
                "Fallback must not introduce localized or grouped currency conversion.");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }
}
