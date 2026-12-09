using System.Xml.Linq;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class Chummer5aLiteralAmendFilterTests
{
    [TestMethod]
    public void IdDisjunctionMatchesOnlyExactDirectIdText()
    {
        const string first = "f466b913-5df0-4370-abf0-fad4ab380d19";
        const string second = "b0460fde-7bf8-4e77-b402-6fe7143aa590";
        Assert.IsTrue(Chummer5aLiteralAmendFilter.TryParse($"id = '{first}' or id = '{second}'", out var filter));
        Assert.IsTrue(filter!.Matches(new XElement("quality", new XElement("id", second))));
        Assert.IsFalse(filter.Matches(new XElement("quality", new XElement("nested", new XElement("id", first)))));
        Assert.IsFalse(filter.Matches(new XElement("quality", new XElement("id", first.ToUpperInvariant()))));
    }

    [TestMethod]
    public void ExactTextCanSelectTheNamedSkill()
    {
        Assert.IsTrue(Chummer5aLiteralAmendFilter.TryParse(". = 'Magician'", out var filter));
        Assert.IsTrue(filter!.Matches(new XElement("unlockskills", "Magician")));
        Assert.IsFalse(filter.Matches(new XElement("unlockskills", "magician")));
        Assert.IsFalse(filter.Matches(new XElement("unlockskills", "Sorcery")));
    }

    [TestMethod]
    public void UnsupportedAndOversizedFiltersHaveNoInterpretation()
    {
        foreach (var expression in new[] { "name = 'Magician'", ". = 'Magician' or . = 'Sorcery'",
            "id = 'unknown'", ". = 'incomplete", ". = '" + new string('x', 129) + "'" })
        {
            Assert.IsFalse(Chummer5aLiteralAmendFilter.TryParse(expression, out var filter));
            Assert.IsNull(filter);
        }
    }
}
