using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class AppliedAmendFixtureDataTests
{
    [TestMethod]
    public void Original_amend_and_complete_base_xml_match_the_frozen_inputs()
    {
        Assert.IsTrue(Directory.Exists(AppliedAmendFixtureData.FixtureRoot));
        Assert.IsTrue(Directory.Exists(AppliedAmendFixtureData.BaseSourcesRoot));
    }

    [DataTestMethod]
    [DataRow("changed")]
    [DataRow("missing")]
    [DataRow("extra")]
    public void Altered_fixture_is_refused_before_any_regression_runs(string alteration)
    {
        string source = AppliedAmendFixtureData.FixtureRoot;
        string root = Path.Combine(Path.GetTempPath(), "chummer-amend-inputs-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (string tree in new[] { "baseline/customdata", "amended/customdata", "initialize/data" })
                foreach (string file in Directory.EnumerateFiles(Path.Combine(source, tree), "*.xml", SearchOption.AllDirectories))
                {
                    string target = Path.Combine(root, Path.GetRelativePath(source, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target);
                }
            string gear = Path.Combine(root, "amended", "customdata", "Second", "amend_gear.xml");
            if (alteration == "changed") File.WriteAllText(gear, File.ReadAllText(gear).Replace(">80<", ">81<", StringComparison.Ordinal));
            else if (alteration == "missing") File.Delete(gear);
            else File.WriteAllText(Path.Combine(root, "baseline", "customdata", "extra.xml"), "<chummer/>");
            Assert.ThrowsExactly<InvalidOperationException>(() => AppliedAmendFixtureData.RequireFixture(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
