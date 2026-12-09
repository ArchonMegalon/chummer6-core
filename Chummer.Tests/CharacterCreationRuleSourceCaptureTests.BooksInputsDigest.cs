using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationRuleSourceCaptureTests
{
    // Independent source-platform serializations, including preserved indentation
    // and lawful U+2028 text. XML newline handling must not treat it as a newline.
    private const string WindowsBooks = "<books>\r\n  <book>SR5</book>\r\n\t\u2028<book>SG</book>\r\n</books>";
    private const string UnixBooks = "<books>\n  <book>SR5</book>\n\t\u2028<book>SG</book>\n</books>";
    // SHA-256 of the default JSON string wire, calculated independently of Core:
    // quoted strings, escaped CR/LF/tab, and \u003C / \u003E / \u2028 escapes.
    private const string WindowsBooksDigest = "sha256:e1a8b985d16887ba521d33da814f9a84253d3af6469693bf62af6482e7bbdc95";
    private const string UnixBooksDigest = "sha256:8e34b6961c8b24a29093e2f6192e3abcff4b98f03a8705c682070ab9492509aa";

    [TestMethod]
    [DataRow("\\", WindowsBooks, WindowsBooksDigest)]
    [DataRow("/", UnixBooks, UnixBooksDigest)]
    public void Portable_books_policy_replays_source_platform_xml_without_normalizing_unicode(
        string sourceSeparator, string sourceBooks, string expectedBooksDigest)
    {
        using var fixture = new Fixture();
        string settings = fixture.Data("settings.xml");
        File.WriteAllText(settings, File.ReadAllText(settings).Replace(
            "<books><book>SR5</book></books>", sourceBooks, StringComparison.Ordinal));

        bool nativeWindows = Path.DirectorySeparatorChar == '\\';
        string nativeBooks = nativeWindows ? WindowsBooks : UnixBooks;
        string nativeDigest = nativeWindows ? WindowsBooksDigest : UnixBooksDigest;
        Assert.AreEqual(nativeBooks, XElement.Parse(sourceBooks, LoadOptions.PreserveWhitespace)
            .ToString(SaveOptions.DisableFormatting));
        Assert.AreEqual(expectedBooksDigest, CharacterCreationFinalizationDigest.Compute(sourceBooks));
        Assert.AreNotEqual(expectedBooksDigest, CharacterCreationFinalizationDigest.Compute(
            sourceBooks.ReplaceLineEndings(sourceSeparator == "\\" ? "\r\n" : "\n")));

        var resolver = fixture.Resolver();
        var live = resolver.TryCreateContext(fixture.Character);
        Assert.IsNotNull(live);
        Assert.IsTrue(live.TryResolveCreationEffectivePolicy(out var nativePolicy));
        Assert.IsNotNull(nativePolicy);
        // Fresh archives describe their actual producing host, even when profile
        // bytes originated on the other platform.
        Assert.AreEqual(nativeDigest, nativePolicy.BooksInputsDigest);
        Assert.IsTrue(resolver.TryCaptureRuleSources(fixture.Character, out var capture));
        Assert.IsNotNull(capture);
        var portable = RetainedCharacterRuleSourceInputs.Import(
            capture.ExportPrivateInputs(), capture.IntegrityDigest).ToPortable();
        var decoded = Decode654(portable.Export());
        Assert.AreEqual(Path.DirectorySeparatorChar, decoded.Separator);

        // Model the independent sender's policy using only the fixed expected
        // books digest; the remaining synthetic profile/source inputs are identical.
        string senderPolicy = CharacterCreationEffectivePolicyContext.ComputeDigest(
            nativePolicy with { BooksInputsDigest = expectedBooksDigest });
        var sender = decoded with { Separator = sourceSeparator[0], Policy = senderPolicy };
        byte[] archive = sender.Build(portable: true).Export();
        Directory.Delete(fixture.Root, recursive: true);

        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            archive, Digest(archive), out var restored), "The receiver must replay the sender's books XML serialization.");
        Assert.IsNotNull(restored);
        Assert.AreEqual(senderPolicy, restored.EffectivePolicyDigest);
        CollectionAssert.AreEqual(archive, restored.ExportPrivateInputs());
        var replay = restored.CreateReplayResolver().TryCreateContext(fixture.Character);
        Assert.IsNotNull(replay);
        Assert.IsTrue(replay.TryResolveCreationEffectivePolicy(out var replayPolicy));
        Assert.IsNotNull(replayPolicy);
        Assert.AreEqual(expectedBooksDigest, replayPolicy.BooksInputsDigest);

        // A self-consistent archive integrity digest cannot authorize a false
        // books receipt. Existing Portable654 tests cover the other closure rules.
        string wrongPolicy = CharacterCreationEffectivePolicyContext.ComputeDigest(nativePolicy with
        {
            BooksInputsDigest = sourceSeparator == "\\" ? UnixBooksDigest : WindowsBooksDigest
        });
        byte[] wrongArchive = (sender with { Policy = wrongPolicy }).Build(portable: true).Export();
        Assert.IsFalse(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(
            wrongArchive, Digest(wrongArchive), out _));
    }
}
