using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;

internal static class Program
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    const string Character = "<character><name>Source mode concurrency</name><gameedition>SR5</gameedition><metatype>Human</metatype><buildmethod>Priority</buildmethod><created>True</created><settings>223a11ff-80e0-428b-89a9-6ef1c243b8b6</settings><customdatadirectorynames/></character>";
    static int checks, failures;
    static void Check(bool condition, string name)
    {
        if (!condition) { failures++; Console.WriteLine("FAIL " + name); return; }
        checks++;
        Console.WriteLine("PASS " + name);
    }
    static object Field(object value, string name) => value.GetType().GetField(name, Private)!.GetValue(value)!;
    static object? Invoke(object value, string name, params object?[] args) => value.GetType().GetMethod(name, Private)!.Invoke(value, args);
    static bool InventoryMode(object context) => (bool)(context.GetType().GetProperty("_readingSourcebooks800", Private)?.GetValue(context)
        ?? context.GetType().GetField("_readingSourcebooks800", Private)!.GetValue(context))!;

    // The production parent list is consumed after parent admission and before
    // TryResolveInstalledChild1807 enters its inventory region. This test list
    // lets the ordinary reader acquire the actual snapshot lock at that point.
    sealed class Parents(CharacterSheetOwnerSource parent) : IReadOnlyList<CharacterSheetOwnerSource>, IDisposable
    {
        public readonly ManualResetEventSlim AtChild = new(false), Continue = new(false), Resumed = new(false);
        public int Count => 1;
        public CharacterSheetOwnerSource this[int index] => index == 0 ? parent : throw new IndexOutOfRangeException();
        public IEnumerator<CharacterSheetOwnerSource> GetEnumerator()
        {
            yield return parent;
            AtChild.Set();
            if (!Continue.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("parent gate");
            Resumed.Set();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void Dispose() { AtChild.Dispose(); Continue.Dispose(); Resumed.Dispose(); }
    }

    static CharacterSheetOwnerSource Named(ICharacterSheetOwnerSourceContext source, string kind, string name)
    {
        if (!source.TryResolveSheetNamedSource(kind, name, out var result) || result is null)
            throw new Exception("Missing ordinary source " + name);
        return result;
    }
    static CharacterSheetOwnerSource Installed(ICharacterSheetOwnerSourceContext source, IReadOnlyList<CharacterSheetOwnerSource> parents)
    {
        if (!source.TryResolveSheetInstalledSource(parents, "WeaponAccessory", "Folding Stock", out var result) || result is null)
            throw new Exception("Missing installed stock");
        return result;
    }
    static string Targets(object context, string file, string container, string entry)
    {
        object inputs = Field(context, "_sourceInputs");
        using var scope = (IDisposable)inputs.GetType().GetMethod("Enter")!.Invoke(inputs, null)!;
        object?[] args = [file, new[] { container }, entry, null];
        if (!(bool)Invoke(context, "TryEnumerateTargets", args)!) throw new Exception("Missing targets");
        return string.Join("\n", ((XElement[])args[3]!).Select(x => x.ToString(SaveOptions.DisableFormatting)));
    }
    static void Overlap(ICharacterSheetOwnerSourceContext source, CharacterSheetOwnerSource parent, Action ordinary, bool fault = false)
    {
        using var parents = new Parents(parent);
        Exception? error = null;
        bool? modeAfterFailure = null;
        CharacterSheetOwnerSource? installed = null;
        object catalog = Field(source, "_catalog");
        var thread = new Thread(() =>
        {
            try { installed = Installed(source, parents); }
            catch (Exception ex) { error = ex; modeAfterFailure = InventoryMode(source); }
        }) { IsBackground = true };
        object sync = Field(Field(source, "_sourceInputs"), "_sync");
        thread.Start();
        try
        {
            if (!parents.AtChild.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("installed parent admission");
            lock (sync)
            {
                parents.Continue.Set();
                if (!parents.Resumed.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("installed resumed");
                // After Resumed there are no test waits. The first production
                // monitor is the snapshot read inside the inventory region.
                if (!SpinWait.SpinUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0,
                        TimeSpan.FromSeconds(10))) throw new TimeoutException("installed snapshot monitor");
                ordinary(); // This thread owns the monitor; its reads re-enter it.
                // Deliberate internal fault after inventory entry, with no file
                // mutation. This exercises the actual installed try/finally.
                if (fault) source.GetType().GetField("_catalog", Private)!.SetValue(source, null);
            }
        }
        finally
        {
            parents.Continue.Set();
            if (!thread.Join(TimeSpan.FromSeconds(10))) throw new TimeoutException("installed completion");
            source.GetType().GetField("_catalog", Private)!.SetValue(source, catalog);
        }
        if (fault)
        {
            Check(error is NullReferenceException, "injected installed catalog exception reached");
            Check(modeAfterFailure == false, "installed exception restores inventory mode on its flow");
            Check(installed is null, "exception returns no installed receipt");
            return;
        }
        if (error is not null) throw new Exception("Installed read failed", error);
        Check(installed == Installed(source, new[] { parent }), "overlapping installed receipt equals sequential receipt");
    }

    static void Main(string[] args)
    {
        string fixture = Path.Combine(Path.GetTempPath(), "source-mode1851-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(fixture, "data"));
        try
        {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Path.GetFullPath(args[0]), "data"), "*.xml"))
            File.Copy(file, Path.Combine(fixture, "data", Path.GetFileName(file)));
        // A synthetic source-bearing descendant makes the filter observable at
        // the public receipt boundary. It is not a new supported weapon rule.
        string weaponFile = Path.Combine(fixture, "data", "weapons.xml");
        var weapons = XDocument.Load(weaponFile);
        weapons.Root!.Element("weapons")!.Elements().Single(x => x.Element("name")?.Value == "Fichetti Security 600")
            .Add(new XElement("filterprobe1851", new XElement("source", "RG")));
        weapons.Save(weaponFile);
        var live = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(fixture, fixture, null));
        Check(live.TryCaptureSourcebookRuleSources(Character, out var capture) && capture is not null, "capture repository fixture");
        var resolution = capture!.CreateExecutionResolution() ?? throw new Exception("Missing retained execution");
        Check(resolution.EnableCandidateSourcebookSelection(), "enable admitted sourcebook selection");
        using var operation = ((ICharacterSourceDataResolverOperationScopeFactory)resolution.Resolver).CreateOperationScope();
        var context = operation.TryCreateContext(Character) ?? throw new Exception("Missing context");
        Check(ReferenceEquals(context, operation.TryCreateContext(Character)), "same retained SourceDataContext reused");
        var sources = (ICharacterSheetOwnerSourceContext)context;
        var parent = Named(sources, "Weapon", "Fichetti Security 600");
        var stock = Installed(sources, new[] { parent });
        Check(stock.SourceBook == "RG" && parent.SourceBook == "SR5", "legitimate off-book installed child");
        object? retainedKey = Invoke(context, "RetainedSheetSourceKey10809", "Weapon", parent.SourceId.ToString("D"), false);
        Check(retainedKey is not null, "ordinary retained sheet cache is eligible");
        string sequential = Targets(context, "weapons.xml", "accessories", "accessory");
        Check(!parent.SourceXml.Contains("filterprobe1851"), "sequential public receipt filters disabled descendant");
        Check(!sequential.Contains(stock.SourceId.ToString()), "ordinary target list excludes disabled stock");
        Check(context.TryResolveCareerGearPurchaseCatalog(out var purchaseCatalog), "ordinary acquisition catalog available");
        string catalogDigest = CharacterCreationFinalizationDigest.Compute(purchaseCatalog);
        Overlap(sources, parent, () =>
        {
            Check(Targets(context, "weapons.xml", "accessories", "accessory") == sequential,
                "overlapping ordinary target list equals sequential result");
            Check(Named(sources, "Weapon", parent.Name) == parent, "ordinary parent receipt stable during installed read");
            Check(sources.TryResolveSheetOwnerSource("Weapon", parent.SourceId, out var savedOwner) && savedOwner == parent,
                "saved owner source recheck equals sequential receipt");
            Check(Equals(retainedKey, Invoke(context, "RetainedSheetSourceKey10809", "Weapon", parent.SourceId.ToString("D"), false)),
                "ordinary retained sheet cache eligibility unchanged");
            Check(!sources.TryResolveSheetOwnerSource("WeaponAccessory", stock.SourceId, out _), "ordinary disabled stock remains denied");
            Check(context.TryResolveCareerGearPurchaseCatalog(out var overlappingCatalog)
                && CharacterCreationFinalizationDigest.Compute(overlappingCatalog) == catalogDigest, "ordinary acquisition catalog equals sequential result");
            using var nested = ((ICharacterSourceDataResolverOperationScopeFactory)operation).CreateOperationScope();
            Check(ReferenceEquals(context, nested.TryCreateContext(Character)), "supported synchronous nested operation reuses context");
            Check(Named(sources, "Weapon", parent.Name) == parent, "nested ordinary source receipt equals sequential result");
            Check(sources.TryResolveSheetInstalledSource(new[] { parent }, "WeaponAccessory", "Folding Stock", out var second)
                && second == stock, "second installed read equals sequential result");
        });
        Check(Targets(context, "weapons.xml", "accessories", "accessory") == sequential, "ordinary filtering restored after overlap");
        Overlap(sources, parent, () => Check(!InventoryMode(context), "ordinary flow stays out of inventory before peer exception"), fault: true);
        Check(!InventoryMode(context) && Named(sources, "Weapon", parent.Name) == parent, "ordinary receipt unchanged after peer exception");
        Check(Installed(sources, new[] { parent }) == stock, "installed read recovers after exception");
        Check(Targets(context, "weapons.xml", "accessories", "accessory") == sequential, "filtering stable after exception recovery");
        Console.WriteLine("TOTAL " + checks + " passed; " + failures + " failed");
        if (failures != 0) throw new Exception("Sourcebook overlap regressions: " + failures);
        }
        finally { Directory.Delete(fixture, true); }
    }
}
