// Uses the restored MSTest adapter and the locked SDK's Roslyn; no NuGet restore.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Adapter;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Logging;

internal sealed class DiscoverSourceTests : IDiscoveryContext, IRunSettings, IMessageLogger, ITestCaseDiscoverySink
{
    public IRunSettings RunSettings => this;
    // Match VSTest execution, including adapter expansion of each DataRow.
    public string SettingsXml => "<RunSettings><RunConfiguration><TargetFrameworkVersion>.NETCoreApp,Version=v10.0</TargetFrameworkVersion></RunConfiguration></RunSettings>";
    public ISettingsProvider GetSettings(string name) => null;
    private readonly List<TestCase> cases = new();
    private bool error;
    public void SendMessage(TestMessageLevel level, string message)
    {
        Console.Error.WriteLine(level + ": " + message);
        error |= level == TestMessageLevel.Error;
    }
    public void SendTestCase(TestCase test) => cases.Add(test);

    static int Main(string[] args)
    {
        string bin = Path.GetDirectoryName(Path.GetFullPath(args[0]));
        AssemblyLoadContext.Default.Resolving += (context, name) => {
            string path = Path.Combine(bin, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        return Discover(args, bin);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Discover(string[] args, string bin)
    {
        string adapter = Path.Combine(bin, "MSTest.TestAdapter.dll");
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(adapter);
        var type = assembly.GetTypes().Single(t => typeof(ITestDiscoverer).IsAssignableFrom(t) && !t.IsAbstract);
        var capture = new DiscoverSourceTests();
        ((ITestDiscoverer)Activator.CreateInstance(type)).DiscoverTests(
            new[] { Path.GetFullPath(args[0]) }, capture, capture, capture);
        if (capture.error || capture.cases.Count == 0) throw new InvalidOperationException("Adapter discovery failed or was empty");
        var fixtures = new SortedDictionary<string, string[]>();
        var required = new SortedSet<string>();
        var helperFiles = new List<string>();
        var runtimeFixtures = capture.cases.Select(test =>
            test.FullyQualifiedName[..test.FullyQualifiedName.LastIndexOf('.')]).ToHashSet(StringComparer.Ordinal);
        static bool HasAttribute(SyntaxList<AttributeListSyntax> lists, params string[] names) =>
            lists.SelectMany(list => list.Attributes).Any(attribute =>
            {
                string name = attribute.Name.ToString().Split('.').Last();
                return names.Contains(name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^9] : name);
            });
        string Name(ClassDeclarationSyntax c) => string.Join(".",
            c.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString())
                .Concat(c.Ancestors().OfType<ClassDeclarationSyntax>().Reverse().Select(n => n.Identifier.ValueText))
                .Append(c.Identifier.ValueText));
        foreach (string path in JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[2])))
        {
            // Parse class declarations, never infer tests/DataRows from attributes or filenames.
            var syntax = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(args[3], path)));
            var declarations = syntax.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().ToArray();
            string[] declared = declarations.Select(Name).Distinct().OrderBy(name => name).ToArray();
            foreach (var declaration in declarations)
            {
                if (HasAttribute(declaration.AttributeLists, "TestClass") ||
                    declaration.Members.OfType<MethodDeclarationSyntax>().Any(method =>
                        HasAttribute(method.AttributeLists, "TestMethod", "DataTestMethod")))
                    required.Add(Name(declaration));
            }
            if (declared.Any(name => required.Contains(name) || runtimeFixtures.Contains(name)))
                fixtures[path] = declared;
            else
                helperFiles.Add(path);
        }
        File.WriteAllText(args[1], JsonSerializer.Serialize(new {
            assembly = Path.GetFullPath(args[0]),
            assembly_sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(args[0]))).ToLowerInvariant(),
            adapter_sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(adapter))).ToLowerInvariant(),
            fixtures, required_fixtures = required, helper_files = helperFiles,
            cases = capture.cases.Select(t => new { id = t.Id.ToString(), fqn = t.FullyQualifiedName,
                display = t.DisplayName, file = t.CodeFilePath, line = t.LineNumber })
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"{type.FullName}: {capture.cases.Count} discovered cases");
        return 0;
    }
}
