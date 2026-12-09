using System.Security.Cryptography;
using System.Text;

namespace Chummer.Tests;

// Pins the original XML inputs, not an installed application or a private export.
// See TestData/AppliedAmend9967/README.md for provenance and digest framing.
internal static class AppliedAmendFixtureData
{
    internal static string FixtureRoot => RequireFixture(
        Environment.GetEnvironmentVariable("CHUMMER_AMEND9967_FIXTURE")
        ?? Path.Combine(FindSourceRoot(), "Chummer.Tests", "TestData", "AppliedAmend9967"));

    internal static string BaseSourcesRoot => RequireBaseSources(
        Environment.GetEnvironmentVariable("CHUMMER_AMEND9976_BASE_SOURCES")
        ?? Path.Combine(FindSourceRoot(), "Chummer"));

    internal static string RequireFixture(string root) => RequirePinnedXml(root,
        ["baseline/customdata", "amended/customdata", "initialize/data"], 15,
        "e3542d18d94341f94c9ad9bd880e648308b8d1a15267c359255d3bde0863e304",
        "CHUMMER_AMEND9967_FIXTURE");

    internal static string RequireBaseSources(string root) => RequirePinnedXml(root,
        ["data", "lang"], 56,
        "1fc34f3c67c86301365564584a9481db166c5f87acbc08f1b96bb6a0ef41a09b",
        "CHUMMER_AMEND9976_BASE_SOURCES");

    private static string FindSourceRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "Chummer.Tests", "Chummer.Tests.csproj")))
                    return directory.FullName;
        throw new InvalidOperationException(
            "Applied amend regressions require a Chummer6 source checkout or explicit "
            + "CHUMMER_AMEND9967_FIXTURE and CHUMMER_AMEND9976_BASE_SOURCES paths. "
            + "See Chummer.Tests/TestData/AppliedAmend9967/README.md.");
    }

    private static string RequirePinnedXml(string root, string[] trees, int expectedCount,
        string expectedDigest, string variable)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException($"{variable} must name the pinned XML input directory.");
        root = Path.GetFullPath(root);
        var files = new List<string>();
        foreach (string tree in trees)
        {
            string directory = Path.Combine(root, tree.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(directory))
                throw new InvalidOperationException($"{variable} is missing required directory '{tree}'.");
            files.AddRange(Directory.EnumerateFiles(directory, "*.xml", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/')));
        }
        if (files.Count != expectedCount)
            throw new InvalidOperationException($"{variable} requires exactly {expectedCount} pinned XML files; found {files.Count}.");
        var framed = new StringBuilder();
        foreach (string file in files.OrderBy(file => file, StringComparer.Ordinal))
        {
            using var stream = File.OpenRead(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)));
            framed.Append(file).Append('\0').Append(Convert.ToHexStringLower(SHA256.HashData(stream))).Append('\n');
        }
        string actual = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(framed.ToString())));
        if (!string.Equals(actual, expectedDigest, StringComparison.Ordinal))
            throw new InvalidOperationException($"{variable} XML digest mismatch: expected {expectedDigest}, found {actual}. "
                + "Restore the pinned inputs; do not substitute installed or generated catalogs.");
        return root;
    }
}
