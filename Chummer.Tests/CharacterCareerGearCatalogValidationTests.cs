using System.Reflection;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCareerGearCatalogValidationTests
{
    private static readonly Guid SourceId = Guid.Parse("785e7b5d-b7a5-413f-9113-b833f098be97");
    private const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Settings = "<settings><multiplyrestrictedcost>True</multiplyrestrictedcost>"
        + "<restrictedcostmultiplier>2</restrictedcostmultiplier><multiplyforbiddencost>False</multiplyforbiddencost>"
        + "<nuyenformat>#,0.00</nuyenformat></settings>";

    [TestMethod]
    public void Catalog_binds_every_selection_to_one_workspace_and_rejects_auxiliary_drift()
    {
        var extra = new Dictionary<string, System.Text.Json.JsonElement>();
        var document = new WorkspaceDocument(new WorkspaceDocumentState("sr5", 1, "workspace",
            "<character><created>True</created><nuyen>1000</nuyen><gears/><expenses/></character>")
        {
            AuxiliaryState = new() { ExtensionData = extra }
        });
        var saved = new WorkspaceStoredDocument(new("catalog-validation"), document, 1, 1, DateTimeOffset.UnixEpoch);
        string digest = CharacterCareerGearPurchaseTransaction.Hash("catalog-fixture");
        Guid secondId = Guid.Parse("96bfda25-960d-493d-970e-33a90ecb3653");
        CharacterCareerGearPurchaseSource[] sources =
        [
            new(SourceId, "Catalog probe", "SR5", Source("100", "0"), digest, digest, digest),
            new(secondId, "Catalog probe 2", "SR5", Source("200", "0")
                .Replace(SourceId.ToString(), secondId.ToString()).Replace("Catalog probe", "Catalog probe 2"),
                digest, digest, digest)
        ];
        var read = typeof(CharacterCareerGearPurchaseTransaction)
            .GetMethod("TryReadCatalog", BindingFlags.Static | BindingFlags.NonPublic)!;
        string original = document.AuxiliaryStateDigest;
        var resolver = new GearCatalogResolver(sources);
        object?[] args = [OwnerScope.LocalSingleUser, saved, resolver, digest, null, null, CancellationToken.None];
        Assert.IsTrue((bool)read.Invoke(null, args)!, args[5] as string);
        Assert.AreEqual(2, resolver.Reads);
        var catalog = (CharacterCareerGearPurchaseCatalog)args[4]!;
        Assert.AreEqual(original, catalog.Snapshot.AuxiliaryStateDigest);
        Assert.AreEqual(2, catalog.Rows.Count);
        foreach (var row in catalog.Rows)
        {
            Assert.IsTrue(row.Supported);
            Assert.IsNotNull(row.Selection);
            Assert.AreEqual(row.SourceId, row.Selection!.SourceId);
            Assert.AreEqual(original, row.Selection.Binding.AuxiliaryStateDigest);
        }

        // The resolver returns identical sources. Only the auxiliary state changes under the catalog.
        var changing = new GearCatalogResolver(sources, () => extra["other"] = System.Text.Json.JsonSerializer.SerializeToElement(1));
        args[2] = changing;
        Assert.IsFalse((bool)read.Invoke(null, args)!);
        Assert.AreEqual(2, changing.Reads);
        Assert.AreNotEqual(original, document.AuxiliaryStateDigest);
        Assert.IsNull(args[4]);
        Assert.AreEqual("gear_source_changed", args[5]);
    }

    [TestMethod]
    public void Closing_catalog_during_owner_check_stops_before_opening_the_workspace_lock()
    {
        var root = Directory.CreateTempSubdirectory("gear-catalog-cancel-");
        try
        {
            var store = new FileWorkspaceStore(root.FullName);
            var created = store.CreateWorkspaceDocument(new WorkspaceDocument(
                "<character><created>True</created><nuyen>1000</nuyen></character>", "sr5"));
            Assert.IsTrue(created.Success, created.Error);
            var id = created.Entry!.Value.Id;
            string path = Directory.GetFiles(root.FullName, id.Value + ".json", SearchOption.AllDirectories).Single();
            byte[] original = File.ReadAllBytes(path);
            // No other reader uses this private fixture. A new lock file witnesses a
            // lock attempt even when a later cancellation check returns the same error.
            File.Delete(path + ".lock");
            using var cancel = new CancellationTokenSource();
            var owners = new CatalogOwners(cancel);
            var service = new WorkspaceCharacterCareerGearPurchaseService(store, new GearCatalogResolver([]), owners);
            var query = new CharacterCareerGearPurchaseCatalogQuery(id, 1);
            var canceled = Assert.ThrowsExactly<OperationCanceledException>(() =>
                service.QueryCatalog(owners.Current, query, cancel.Token));
            Assert.AreEqual(cancel.Token, canceled.CancellationToken);
            Assert.IsFalse(File.Exists(path + ".lock"));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));

            // The identical workspace must actually reach the lock without cancellation.
            service.QueryCatalog(owners.Current, query, CancellationToken.None);
            Assert.IsTrue(File.Exists(path + ".lock"));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class CatalogOwners(CancellationTokenSource cancel) : IOwnerContextLeaseAccessor
    {
        private readonly OwnerContextStamp _stamp = new(OwnerScope.LocalSingleUser, "catalog-test", 1);
        private int _captures;
        public OwnerScope Current => OwnerScope.LocalSingleUser;
        public OwnerContextStamp Capture()
        {
            // The service captures before and after acquiring the lease. The
            // store's owner check follows its initial cancellation check.
            if (++_captures == 3) cancel.Cancel();
            return _stamp;
        }

        public bool TryAcquire(OwnerContextStamp expected,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IOwnerContextLease? lease)
        {
            lease = expected == _stamp ? new Lease(_stamp) : null;
            return lease is not null;
        }

        private sealed class Lease(OwnerContextStamp stamp) : IOwnerContextLease
        {
            public OwnerContextStamp Stamp => stamp;
            public void Dispose() { }
        }
    }

    [TestMethod]
    public void Leaving_the_gear_catalog_stops_before_a_second_source_read()
        => AssertCanceledCatalog(available: true);

    [TestMethod]
    public void A_canceled_catalog_is_not_reported_as_missing_when_the_resolver_returns_false()
        => AssertCanceledCatalog(available: false);

    [TestMethod]
    public void A_canceled_catalog_is_not_reported_as_unavailable_when_the_resolver_throws()
        => AssertCanceledCatalog(available: false, throwOnRead: true);

    private static void AssertCanceledCatalog(bool available, bool throwOnRead = false)
    {
        using var cancel = new CancellationTokenSource();
        var document = new WorkspaceDocument("<character><created>True</created><nuyen>1000</nuyen></character>", "sr5");
        var saved = new WorkspaceStoredDocument(new("catalog-cancel"), document, 1, 1, DateTimeOffset.UnixEpoch);
        string digest = CharacterCareerGearPurchaseTransaction.Hash("catalog-cancel");
        CharacterCareerGearPurchaseSource source = new(SourceId, "Catalog probe", "SR5",
            Source("100", "0"), digest, digest, digest);
        var resolver = new GearCatalogResolver([source], onFirstRead: () =>
        {
            cancel.Cancel();
            if (throwOnRead) throw new IOException("Catalog closed");
        }, available: available);
        var read = typeof(CharacterCareerGearPurchaseTransaction)
            .GetMethod("TryReadCatalog", BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[] args = [OwnerScope.LocalSingleUser, saved, resolver, digest, null, null, cancel.Token];
        try
        {
            read.Invoke(null, args);
            Assert.Fail("A canceled catalog query must stop.");
        }
        catch (TargetInvocationException exception) when (exception.InnerException is OperationCanceledException canceled)
        {
            Assert.AreEqual(cancel.Token, canceled.CancellationToken);
        }
        Assert.AreEqual(1, resolver.Reads);
        Assert.IsNull(args[4]);
    }

    [TestMethod]
    public void Ammunition_witnesses_are_reused_only_for_the_same_admitted_weapon_catalog()
    {
        var proof = WeaponCatalog();
        var context = new WeaponCatalogResolver(proof) { Loadout = proof.Authority };
        var source = RegularAmmo(proof.Authority.ProfileDigest);
        var projection = new CharacterCreationLegacySourceProjector.CareerAmmunitionCatalog();
        var first = projection.Bind(source, context);
        var next = projection.Bind(source, context);
        Assert.IsNotNull(first.Ammunition);
        Assert.AreEqual("Light Pistols", first.Ammunition!.CategoryWitnesses.Single().Category);
        Assert.AreSame(first.Ammunition.CategoryWitnesses, next.Ammunition!.CategoryWitnesses);
        Assert.AreEqual(2, context.Observations);
        Assert.AreEqual(CharacterCreationLegacySourceProjector.CareerAmmunitionDigest(
                CharacterCreationLegacySourceProjector.BindCareerAmmunitionSource(source, context)),
            CharacterCreationLegacySourceProjector.CareerAmmunitionDigest(first));

        Assert.IsNull(projection.Bind(first with { ProfileDigest = CharacterCreationLoadoutRules.Compute("other") },
            context).Ammunition);
        Assert.IsNull(projection.Bind(first with { SourceXml = first.SourceXml.Replace(">gun<", ">invalid<") },
            context).Ammunition);
        context.Current = null;
        Assert.IsNull(projection.Bind(first, context).Ammunition);
        context.Current = WeaponCatalog();
        var replacement = projection.Bind(first, context);
        Assert.AreEqual(proof.Authority.AuthorityDigest, replacement.Ammunition!.WeaponAuthorityDigest);
        Assert.AreNotSame(first.Ammunition.CategoryWitnesses, replacement.Ammunition.CategoryWitnesses);
    }

    [TestMethod]
    public void Ranged_recheck_observes_owned_catalog_every_time_and_refuses_drift_without_fallback()
    {
        var first = WeaponCatalog();
        var context = new WeaponCatalogResolver(first) { Loadout = first.Authority };
        Assert.IsTrue(CharacterSheetOwnerGraph.HasCurrentRangedLoadout(context, first.Evaluation));
        context.Current = WeaponCatalog();
        Assert.IsTrue(CharacterSheetOwnerGraph.HasCurrentRangedLoadout(context, first.Evaluation));
        context.Current = WeaponCatalog("changed-input");
        Assert.IsFalse(CharacterSheetOwnerGraph.HasCurrentRangedLoadout(context, first.Evaluation));
        context.Current = null;
        Assert.IsFalse(CharacterSheetOwnerGraph.HasCurrentRangedLoadout(context, first.Evaluation));
        Assert.AreEqual(4, context.Observations);
        Assert.AreEqual(0, context.LoadoutReads);
    }

    [TestMethod]
    public void Ranged_recheck_recomputes_public_authority_even_when_the_advertised_digest_is_unchanged()
    {
        var first = WeaponCatalog();
        var rows = first.Authority.Options.ToArray();
        var context = new GearCatalogResolver([]) { Loadout = first.Authority with { Options = rows } };
        Assert.IsTrue(CharacterSheetOwnerGraph.HasCurrentRangedLoadout(context, first.Evaluation));
        rows[0] = rows[0] with { UnitCost = rows[0].UnitCost + 1m };
        Assert.IsFalse(CharacterSheetOwnerGraph.HasCurrentRangedLoadout(context, first.Evaluation));
        Assert.AreEqual(2, context.LoadoutReads);
    }

    [TestMethod]
    public void Public_loadout_lists_are_checked_again_even_when_the_resolver_reuses_the_authority()
    {
        var proof = WeaponCatalog();
        var rows = proof.Authority.Options.ToArray();
        var context = new GearCatalogResolver([]) { Loadout = proof.Authority with { Options = rows } };
        var projection = new CharacterCreationLegacySourceProjector.CareerAmmunitionCatalog();
        var first = projection.Bind(RegularAmmo(proof.Authority.ProfileDigest), context);
        Assert.IsNotNull(first.Ammunition);
        rows[0] = rows[0] with { Category = "different" };
        Assert.IsNull(projection.Bind(first, context).Ammunition);
    }

    [TestMethod]
    public void Gear_catalog_reobserves_each_ammunition_row_and_rejects_lost_weapon_authority()
    {
        var proof = WeaponCatalog();
        var source = RegularAmmo(proof.Authority.ProfileDigest);
        Guid second = Guid.Parse("96bfda25-960d-493d-970e-33a90ecb3653");
        var context = new WeaponCatalogResolver(proof,
            [source, source with { SourceId = second, SourceXml = source.SourceXml.Replace(SourceId.ToString(), second.ToString()) }]);
        var document = new WorkspaceDocument("<character><created>True</created><nuyen>1000</nuyen></character>", "sr5");
        var saved = new WorkspaceStoredDocument(new("catalog-ammunition"), document, 1, 1, DateTimeOffset.UnixEpoch);
        var digest = CharacterCareerGearPurchaseTransaction.Hash("catalog-ammunition");
        Assert.IsTrue(CharacterCareerGearPurchaseTransaction.TryReadCatalog(OwnerScope.LocalSingleUser,
            saved, context, digest, out var catalog, out var error, CancellationToken.None), error);
        Assert.AreEqual(4, context.Observations);
        Assert.AreEqual(2, catalog!.Rows.Count);
        Assert.IsTrue(catalog.Rows.All(row => row.Supported));

        context.RefuseAfter = 6; // Allow both initial rows, then refuse the second source observation.
        Assert.IsFalse(CharacterCareerGearPurchaseTransaction.TryReadCatalog(OwnerScope.LocalSingleUser,
            saved, context, digest, out catalog, out error, CancellationToken.None));
        Assert.AreEqual("gear_source_changed", error);
        Assert.IsNull(catalog);
        Assert.AreEqual(8, context.Observations);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<!-- <ammoforweapontype>gun</ammoforweapontype> -->")]
    [DataRow("<notes><![CDATA[<ammoforweapontype>gun</ammoforweapontype>]]></notes>")]
    [DataRow("<ammoforweapontype>")]
    [DataRow("<x:ammoforweapontype xmlns:x='urn:probe'>gun</x:ammoforweapontype>")]
    [DataRow("<ammoforweapontype xmlns='urn:probe'>gun</ammoforweapontype>")]
    [DataRow("<Ammoforweapontype>gun</Ammoforweapontype>")]
    [DataRow("<ammoforweapontypeExtra>gun</ammoforweapontypeExtra>")]
    [DataRow("<ammoforweapontype/>")]
    [DataRow("<ammoforweapontype unsupported='true'>gun</ammoforweapontype>")]
    public void Ordinary_or_deceptive_gear_discards_supplied_ammunition_on_both_binding_paths(string fragment)
    {
        AssertAmmunitionWitnessDiscarded(Source("100", "1").Replace("</gear>", fragment + "</gear>"));
    }

    [TestMethod]
    public void Absent_invalid_or_unbounded_xml_discards_supplied_ammunition_on_both_binding_paths()
    {
        string ammunition = RegularAmmo("unused").SourceXml.Replace("Ammo: Regular Ammo", "Catalog probe");
        foreach (string? xml in new string?[] { null, string.Empty, " ", "<gear>",
            "<!DOCTYPE gear [<!ENTITY ammo 'gun'>]>" + ammunition.Replace(">gun<", ">&ammo;<"),
            ammunition + new string(' ', CharacterCreationGearRules.MaximumSourceNodeLength) })
            AssertAmmunitionWitnessDiscarded(xml);
    }

    private static void AssertAmmunitionWitnessDiscarded(string? xml)
    {
        var proof = WeaponCatalog();
        var context = new WeaponCatalogResolver(proof) { Loadout = proof.Authority };
        var input = new CharacterCareerGearPurchaseSource(SourceId, "Catalog probe", "SR5", xml!,
            proof.Authority.ProfileDigest, proof.Authority.ProfileDigest, proof.Authority.ProfileDigest)
        {
            Ammunition = new(proof.Authority.AuthorityDigest, proof.Authority.Options)
        };
        var expected = input with { Ammunition = null };
        var projection = new CharacterCreationLegacySourceProjector.CareerAmmunitionCatalog();
        // Supply the witness again on verification, as an untrusted resolver can.
        for (int observation = 0; observation < 2; observation++)
        {
            Assert.AreEqual(expected, CharacterCreationLegacySourceProjector.BindCareerAmmunitionSource(input, context));
            Assert.AreEqual(expected, projection.Bind(input, context));
        }
        Assert.IsNotNull(input.Ammunition);
        Assert.AreEqual(0, context.LoadoutReads);
        Assert.AreEqual(0, context.Observations);
    }

    [TestMethod]
    [DataRow("<ammoforweapontype>gun</ammoforweapontype>")]
    [DataRow("<ammoforweapontype \n>gun</ammoforweapontype>")]
    [DataRow("<ammoforweapontype>g&#117;n</ammoforweapontype>")]
    public void Valid_ammunition_is_rebound_on_both_binding_paths(string metadata)
    {
        var proof = WeaponCatalog();
        var context = new WeaponCatalogResolver(proof) { Loadout = proof.Authority };
        var input = RegularAmmo(proof.Authority.ProfileDigest);
        input = input with
        {
            SourceXml = input.SourceXml.Replace("<ammoforweapontype>gun</ammoforweapontype>", metadata),
            Ammunition = new("untrusted", [])
        };
        var projection = new CharacterCreationLegacySourceProjector.CareerAmmunitionCatalog();
        for (int observation = 0; observation < 2; observation++)
        {
            var standalone = CharacterCreationLegacySourceProjector.BindCareerAmmunitionSource(input, context);
            var catalog = projection.Bind(input, context);
            Assert.IsNotNull(standalone.Ammunition);
            Assert.IsNotNull(catalog.Ammunition);
            Assert.AreEqual(proof.Authority.AuthorityDigest, standalone.Ammunition!.WeaponAuthorityDigest);
            Assert.AreEqual("Light Pistols", standalone.Ammunition.CategoryWitnesses.Single().Category);
            Assert.AreEqual(CharacterCreationLegacySourceProjector.CareerAmmunitionDigest(standalone),
                CharacterCreationLegacySourceProjector.CareerAmmunitionDigest(catalog));
        }
        Assert.AreEqual(2, context.LoadoutReads);
        Assert.AreEqual(2, context.Observations);
    }

    private static CharacterCareerGearPurchaseSource RegularAmmo(string digest)
        => new(SourceId, "Ammo: Regular Ammo", "SR5",
            $"<gear><id>{SourceId}</id><name>Ammo: Regular Ammo</name><category>Ammunition</category>"
            + "<rating>0</rating><source>SR5</source><page>434</page><avail>2R</avail><cost>20</cost>"
            + "<costfor>10</costfor><ammoforweapontype>gun</ammoforweapontype></gear>", digest, digest, digest);

    private static CharacterCreationLoadoutSourceProjector.ValidatedCatalog WeaponCatalog(string source = "catalog-weapon")
    {
        string digest = CharacterCreationLoadoutRules.Compute(source);
        var template = new CharacterCreationLoadoutAuthority(CharacterCreationLoadoutSchemas.AuthorityV1,
            "sr5", "fixture-profile", 12, 128, 20, [], ["weapons.xml"], [], true,
            digest, digest, digest, digest, string.Empty);
        var weapon = XElement.Parse("""
            <weapon><id>676660a2-3320-4b4a-acaf-f645f2ba6cd7</id><name>Colt America L36</name>
            <category>Light Pistols</category><type>Ranged</type><conceal>-2</conceal><accuracy>7</accuracy>
            <reach>0</reach><damage>7P</damage><ap>-</ap><mode>SA</mode><rc>0</rc><ammo>11(c)</ammo>
            <avail>4R</avail><cost>320</cost><source>SR5</source><page>425</page></weapon>
            """);
        var category = new XElement("category", new XAttribute("type", "gun"), "Light Pistols");
        Assert.IsTrue(CharacterCreationLoadoutSourceProjector.TryCreateValidatedAuthority(template,
            [(CharacterCreationLoadoutKinds.Weapon, weapon, category, true)], out _, out var catalog));
        return catalog!;
    }

    private sealed class WeaponCatalogResolver(CharacterCreationLoadoutSourceProjector.ValidatedCatalog proof,
        IReadOnlyList<CharacterCareerGearPurchaseSource>? rows = null) : GearCatalogResolver(rows ?? []), IRangedLoadoutSource
    {
        public CharacterCreationLoadoutSourceProjector.ValidatedCatalog? Current { get; set; } = proof;
        public int Observations { get; private set; }
        public int RefuseAfter { get; set; } = int.MaxValue;
        public CharacterCreationLoadoutSourceProjector.ValidatedCatalog? ResolveRangedCatalog()
            => ++Observations > RefuseAfter ? null : Current;
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<!-- <gears> -->")]
    [DataRow("<gearsExtra/>")]
    [DataRow("<x:gears xmlns:x='urn:probe'/>")]
    [DataRow("<gears>")]
    public void Ordinary_or_invalid_gear_cannot_retain_supplied_included_authority(string fragment)
    {
        var owner = new PackageResolver();
        var input = owner.Item(fragment);
        var bound = CharacterCreationLegacySourceProjector.BindCareerIncludedSource(input, owner);
        Assert.AreEqual(input with { Included = null }, bound);
        Assert.AreEqual(0, owner.RootReads);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Career_package_binds_actual_child_and_rechecks_owner_even_for_identical_xml(bool changeOnRecheck)
    {
        var owner = new PackageResolver { ChangeOnRecheck = changeOnRecheck };
        var input = owner.Item("<gears startcollapsed='true'><usegear><name>Spare</name>"
            + "<category>Tools</category></usegear></gears>");
        var bound = CharacterCreationLegacySourceProjector.BindCareerIncludedSource(input, owner);
        Assert.AreEqual(2, owner.RootReads);
        if (changeOnRecheck)
        {
            Assert.IsNull(bound.Included);
            return;
        }
        Assert.IsNotNull(bound.Included);
        Assert.AreEqual(owner.ChildId, bound.Included.Sources.Single().SourceId);
    }

    private sealed class PackageResolver() : GearCatalogResolver([]), ICharacterSheetOwnerSourceContext
    {
        private readonly string _digest = CharacterCreationLoadoutRules.Compute("included-gear");
        private CharacterSheetOwnerSource? _root;
        public Guid ChildId { get; } = Guid.Parse("27638cfc-72b6-4115-8f65-76fd60ed0bc3");
        public int RootReads { get; private set; }
        public bool ChangeOnRecheck { get; init; }

        public CharacterCareerGearPurchaseSource Item(string fragment)
        {
            var xml = Source("100", "1").Replace("<rating>6", "<rating>0")
                .Replace("</gear>", fragment + "</gear>");
            _root = new("Gear", SourceId, "Catalog probe", "SR5", xml, _digest, _digest, _digest, _digest);
            return new(SourceId, _root.Name, "SR5", xml, _digest, _digest, _digest)
            {
                Included = new([], _digest)
            };
        }

        private CharacterSheetOwnerSource Child => new("Gear", ChildId, "Spare", "SR5",
            Source("10", "1").Replace(SourceId.ToString(), ChildId.ToString()).Replace("Catalog probe", "Spare"),
            _digest, _digest, _digest, _digest);

        public bool TryResolveSheetOwnerSource(string kind, Guid sourceId, out CharacterSheetOwnerSource? source)
        {
            source = sourceId == ChildId ? Child : null;
            if (sourceId == SourceId && _root is not null)
            {
                RootReads++;
                source = ChangeOnRecheck && RootReads > 1
                    ? _root with { PolicyDigest = CharacterCreationLoadoutRules.Compute("changed") }
                    : _root;
            }
            return kind == "Gear" && source is not null;
        }

        public bool TryResolveSheetNamedSource(string kind, string identity, out CharacterSheetOwnerSource? source)
        {
            source = Child;
            return kind == "Gear" && identity == source.Name;
        }

        public bool TryResolveSheetWareGrade(string kind, string name, out CharacterSheetOwnerSource? source)
            => throw new NotSupportedException();
    }

    private class GearCatalogResolver(IReadOnlyList<CharacterCareerGearPurchaseSource> sources,
        Action? onSecondRead = null, Action? onFirstRead = null, bool available = true) : ICharacterSourceDataResolver, ICharacterSourceDataContext
    {
        public int Reads { get; private set; }

        public ICharacterSourceDataContext TryCreateContext(string characterXml) => this;

        public bool TryResolveCareerSettingsProfile(out string settingsXml, out string authorityState)
        {
            settingsXml = Settings;
            authorityState = "catalog-test";
            return true;
        }

        public bool TryResolveCareerGearPurchaseCatalog(out IReadOnlyList<CharacterCareerGearPurchaseSource> result)
        {
            if (++Reads == 1) onFirstRead?.Invoke();
            else if (Reads == 2) onSecondRead?.Invoke();
            result = sources;
            return available;
        }

        public CharacterCreationLoadoutAuthority? Loadout { get; init; }
        public int LoadoutReads { get; private set; }

        public bool TryResolveCreationLoadoutAuthority(out CharacterCreationLoadoutAuthority authority)
        {
            LoadoutReads++;
            authority = Loadout ?? CharacterCreationLoadoutAuthority.Unavailable;
            return Loadout is not null;
        }

        public bool TryResolveCyberwareGradeDeviceRating(string gradeName, string improvementSource, out int deviceRating)
            => throw new NotSupportedException();

        public bool TryResolveVehicleModBonuses(string sourceId, string name, out CharacterVehicleModSourceBonuses bonuses)
            => throw new NotSupportedException();
    }

    [TestMethod]
    [DataRow("same")]
    [DataRow("price")]
    [DataRow("book")]
    [DataRow("catalog")]
    [DataRow("profile")]
    [DataRow("custom")]
    public void Scalar_catalog_rechecks_fresh_source_values_before_returning_a_binding(string change)
    {
        var saved = new WorkspaceStoredDocument(new("catalog-fresh"),
            new WorkspaceDocument("<character><created>True</created><nuyen>1000</nuyen></character>", "sr5"),
            1, 1, DateTimeOffset.UnixEpoch);
        var type = typeof(CharacterCareerGearPurchaseTransaction);
        string original = CharacterCareerGearPurchaseTransaction.Hash("catalog-original");
        string other = CharacterCareerGearPurchaseTransaction.Hash("catalog-other");
        var item = new CharacterCareerGearPurchaseSource(SourceId, "Catalog probe", "SR5",
            Source("100", "0"), original, original, original);
        CharacterCareerGearPurchaseSource[] rows = [item];
        var resolver = new GearCatalogResolver(rows, onSecondRead: () => rows[0] = change switch
        {
            "same" => item with { SourceXml = new string(item.SourceXml.AsSpan()) },
            "price" => item with { SourceXml = Source("200", "0") },
            "book" => item with { SourceBook = "RF" },
            "catalog" => item with { CatalogDigest = other },
            "profile" => item with { ProfileDigest = other },
            "custom" => item with { CustomDataDigest = other },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        });
        var read = type.GetMethod("TryReadCatalog", BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[] args = [OwnerScope.LocalSingleUser, saved, resolver, original, null, null, CancellationToken.None];
        bool success = (bool)read.Invoke(null, args)!;
        Assert.AreEqual(2, resolver.Reads);
        Assert.AreNotSame(item, rows[0]);
        if (change == "same")
        {
            Assert.IsTrue(success, args[5] as string);
            var catalog = (CharacterCareerGearPurchaseCatalog)args[4]!;
            var digest = type.GetMethod("RuleDigest", BindingFlags.NonPublic | BindingFlags.Static)!;
            Assert.AreEqual((string)digest.Invoke(null, [item, Settings, "catalog-test"])!,
                catalog.Rows.Single().Selection!.Binding.RuleStateDigest);
        }
        else
        {
            Assert.IsFalse(success);
            Assert.IsNull(args[4]);
            Assert.AreEqual("gear_source_changed", args[5]);
        }
    }

    [TestMethod]
    public void Catalog_rule_bytes_match_the_single_purchase_for_every_row_and_settings_snapshot()
    {
        var transaction = typeof(CharacterCareerGearPurchaseTransaction);
        var writerType = transaction.GetNestedType("CatalogRuleWriter", BindingFlags.NonPublic)!;
        var emit = writerType.GetMethod("Digest", Internal)!;
        var single = transaction.GetMethod("RuleDigest", BindingFlags.NonPublic | BindingFlags.Static)!;
        var source = new CharacterCareerGearPurchaseSource(SourceId, "A \u0000 \"雪\" & €", "SR5",
            Source("Rating * 100", "6R"), "catalog", "profile", "custom");
        var choices = new List<CharacterCareerGearPurchaseAutosoftChoiceSource>();
        var software = source with
        {
            Autosoft = new(CharacterCareerGearPurchaseAutosoftKind.Model, "catalog", "profile", "custom", "policy", choices, [])
        };
        foreach (string settings in new[] { Settings, "<x>\t+/&'\"🛠\n</x>", Settings + new string(' ', 8192) })
        {
            string authority = "id/\\\"<a>:\r\n" + settings;
            using var writer = (IDisposable)Activator.CreateInstance(writerType, Internal | BindingFlags.Public,
                null, [settings, authority], null)!;
            string Digest(CharacterCareerGearPurchaseSource row)
            {
                string expected = (string)single.Invoke(null, [row, settings, authority])!;
                string actual = (string)emit.Invoke(writer, [row])!;
                Assert.AreEqual(expected, actual);
                return actual;
            }
            string first = Digest(source);
            string before = Digest(software);
            choices.Add(new(SourceId, "Edition " + choices.Count, "SR5", "Model", "digest"));
            Assert.AreNotEqual(before, Digest(software));
            Assert.AreEqual(first, Digest(source));
        }
    }

    [TestMethod]
    public void Gear_catalog_keeps_legality_and_settings_specific_to_each_query()
    {
        var projector = typeof(CharacterCreationLegacySourceProjector);
        var pricingType = projector.GetNestedType("CareerGearPricePolicyEvaluation", BindingFlags.NonPublic)!;
        var describe = projector.GetMethod("DescribeCareerGearCatalogRow", BindingFlags.NonPublic | BindingFlags.Static)!;
        var single = projector.GetMethod("DescribeCareerGearPurchaseSource", BindingFlags.NonPublic | BindingFlags.Static)!;
        var binding = new CharacterCareerGearPurchaseBinding("owner", new("catalog-validation"), 1,
            "source", "auxiliary", "rules", "runtime");
        var invalidRestricted = Settings.Replace("<restrictedcostmultiplier>2", "<restrictedcostmultiplier>bad");
        foreach (string settings in new[] { Settings, invalidRestricted, "<settings>", Settings })
        {
            var pricing = Activator.CreateInstance(pricingType, Internal, null, [settings], null)!;
            foreach (string availability in new[] { "6R", "12F", "0" })
            {
                var source = new CharacterCareerGearPurchaseSource(SourceId, "Catalog probe", "SR5",
                    Source("Rating * 100", availability), "source", "profile", "custom");
                var row = (CharacterCareerGearPurchaseCatalogRow)describe.Invoke(null, [source, pricing, binding])!;
                var standalone = single.Invoke(null, [source, settings, binding]);
                Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(standalone), System.Text.Json.JsonSerializer.Serialize(row));
                bool allowed = settings == Settings || (settings == invalidRestricted && availability != "6R");
                Assert.AreEqual(allowed, row.Supported, availability);
                Assert.AreEqual(allowed ? binding : null, row.Selection?.Binding);
                Assert.AreEqual(6, row.Ratings!.Values.Count);
                foreach (var rating in row.Ratings.Values)
                {
                    if (allowed)
                        Assert.AreEqual(0, rating.Blockers.Count);
                    else
                        CollectionAssert.AreEqual(new[] { "gear_price_policy_unresolved" }, rating.Blockers.ToArray());
                }
            }
        }
    }

    [TestMethod]
    public void Scalar_catalog_admission_preserves_each_rating_and_purchase_blocker()
    {
        const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
        var projector = typeof(CharacterCreationLegacySourceProjector);
        var describe = projector.GetMethod("DescribeCareerGearPurchaseSource", Static)!;
        var purchase = projector.GetMethod("TryBuildCareerPurchasedGear", Static)!;
        var binding = new CharacterCareerGearPurchaseBinding("owner", new("catalog-validation"), 1,
            "source", "auxiliary", "rules", "runtime");
        foreach (var (name, category, cost, availability, increment) in new[]
        {
            ("Catalog probe", "Tools", "Rating * 100", "Rating * 2R", 1m),
            ("Nuyen", "Currency", "1", "0", 0.001m),
            ("Credits", "Currency", "1", "0", 0.01m),
            ("Catalog probe", "Tools", "0", "0", 1m),
            ("Catalog probe", "Tools", "Rating / 0", "12F", 1m),
            ("Catalog probe", "Tools", "79228162514264337593543950335", "1R", 1m),
            ("Catalog probe", "Tools", "Rating * 100", "2147483648", 1m)
        })
        {
            string settings = Settings.Replace("#,0.00", "#,0.000");
            var source = new CharacterCareerGearPurchaseSource(SourceId, name, "SR5",
                Source(cost, availability).Replace("Catalog probe", name).Replace("Tools", category),
                "source", "profile", "custom");
            var row = (CharacterCareerGearPurchaseCatalogRow)describe.Invoke(null, [source, settings, binding])!;
            if (category == "Currency")
            {
                Assert.IsTrue(row.Supported, name);
                Assert.AreEqual(increment, row.Quantity!.Increment, name);
            }
            CollectionAssert.AreEqual(Enumerable.Range(1, 6).ToArray(),
                row.Ratings!.Values.Select(entry => entry.Value).ToArray());
            foreach (var entry in row.Ratings.Values)
            {
                var request = Request(entry.Value) with { Quantity = increment };
                object?[] args = [source, request, settings, SourceId, null, null, null, null, null, null];
                bool admitted = (bool)purchase.Invoke(null, args)!;
                string[] expected = admitted ? [] : [(string)args[9]!];
                CollectionAssert.AreEqual(expected, entry.Blockers.ToArray(),
                    $"{cost}, {availability}, rating {entry.Value}");
            }
        }
    }

    [TestMethod]
    public void Catalog_validation_matches_purchase_kernel_for_ratings_prices_and_source_rejections()
    {
        foreach (string cost in new[] { "Rating * 100", "100", "-1", "Rating / 0", "79228162514264337593543950335 * Rating" })
        foreach (string avail in new[] { "Rating * 2R", "12F", "0", "2147483648", "0.5" })
        foreach (int rating in new[] { 0, 1, 3, 6, 7 })
            Compare(Source(cost, avail), Request(rating), Settings);

        string valid = Source("Rating * 100", "Rating * 2R");
        foreach (string invalid in new[]
        {
            valid.Replace("<cost>", "<cost unsupported='true'>"),
            valid.Replace("</gear>", "<bonus><unknown /></bonus></gear>"),
            valid.Replace("<rating>6</rating>", "<rating>6</rating><rating>7</rating>"),
            valid.Replace("<page>1</page>", ""),
            valid.Replace("Catalog probe", "Changed name"),
            valid.Replace(SourceId.ToString(), Guid.Empty.ToString()),
            valid.Replace("Catalog probe", "Bad&#x0;name"),
            "<!DOCTYPE gear [<!ENTITY x 'probe'>]>" + valid
        })
            Assert.IsFalse(Compare(invalid, Request(1), Settings));

        Assert.IsTrue(Compare(valid, Request(1), Settings));
        Assert.IsFalse(Compare(valid, Request(1), "<settings>"));
        Assert.IsTrue(Compare(valid.Replace("2R", "2F"), Request(1), Settings));
        Assert.IsFalse(Compare(valid, Request(1), Settings.Replace("<restrictedcostmultiplier>2", "<restrictedcostmultiplier>bad")));
    }

    [TestMethod]
    public void Catalog_validation_keeps_request_checks_and_does_not_change_purchase_payloads()
    {
        string source = Source("Rating * 100", "Rating * 2R");
        var request = Request(3);
        Assert.IsTrue(Compare(source, request, Settings));
        foreach (var invalid in new[]
        {
            request with { SourceId = Guid.Empty }, request with { ParentGearId = SourceId },
            request with { StackTargetId = SourceId }, request with { BlackMarketDiscount = true },
            request with { MarkupPercent = 1001m }, request with { Quantity = 0m },
            request with { Quantity = 0.5m }
        })
            Assert.IsFalse(Compare(source, invalid, Settings));
        Assert.IsTrue(Compare(source.Replace("Rating * 100", "Rating * 200"), request, Settings));
        Assert.IsTrue(Compare(source, request, Settings));
    }

    [TestMethod]
    public void Retained_focus_and_ammunition_match_each_original_per_rating_projection()
    {
        var projector = typeof(CharacterCreationLegacySourceProjector);
        var policyType = projector.GetNestedType("CareerGearPricePolicyEvaluation", BindingFlags.NonPublic)!;
        var original = policyType.GetMethod("TryBuildPurchasedGearFromSource", Internal)!;
        foreach (string cost in new[] { "Rating * 100", "100 / (3 - Rating)", "-1", "79228162514264337593543950335 * Rating" })
        foreach (string avail in new[] { "Rating * 2R", "12F", "2147483648", "Rating / 2" })
        foreach (bool focus in new[] { false, true })
        {
            var source = XElement.Parse(Source(cost, avail));
            string kind = focus ? "RetainedCareerFocus6511" : "RetainedCareerAmmunition";
            var retainedType = projector.GetNestedType(kind, BindingFlags.NonPublic)!;
            object retained;
            if (focus)
            {
                var withBonus = new XElement(source);
                withBonus.Add(new XElement("bonus"));
                retained = Activator.CreateInstance(retainedType, Internal, null, [withBonus], null)!;
            }
            else retained = Activator.CreateInstance(retainedType, Internal, null,
                [source, new HashSet<string> { "Pistols" }, "loadout"], null)!;
            var policy = Activator.CreateInstance(policyType, Internal, null, [Settings], null)!;
            bool expected = true;
            for (int rating = 1; rating <= 6; rating++)
            {
                object?[] values = [source, Request(rating), SourceId, null, null, null, null, null, null];
                if (!(bool)original.Invoke(policy, values)!) { expected = false; break; }
            }
            var validate = retainedType.GetMethods(Internal).Single(method => method.Name == "ValidateCatalog"
                && method.GetParameters()[1].ParameterType == policyType);
            Assert.AreEqual(expected, (bool)validate.Invoke(retained, [Request(0), policy])!, kind + " " + source);
        }
    }

    private static string Source(string cost, string avail) => $"<gear><id>{SourceId}</id>"
        + $"<name>Catalog probe</name><category>Tools</category><rating>6</rating><cost>{cost}</cost>"
        + $"<avail>{avail}</avail><source>SR5</source><page>1</page></gear>";
    private static CharacterCareerGearPurchaseRequest Request(int rating)
        => new(new("catalog-validation"), Guid.Empty, SourceId, rating, 1m, DateTime.UnixEpoch);

    private static bool Compare(string xml, CharacterCareerGearPurchaseRequest request, string settings)
    {
        var projector = typeof(CharacterCreationLegacySourceProjector);
        var rowType = projector.GetNestedType("CareerGearRowEvaluation", BindingFlags.NonPublic)!;
        var policyType = projector.GetNestedType("CareerGearPricePolicyEvaluation", BindingFlags.NonPublic)!;
        var source = new CharacterCareerGearPurchaseSource(SourceId, "Catalog probe", "SR5", xml, "source", "profile", "custom");
        var row = Activator.CreateInstance(rowType, Internal, null, [source], null)!;
        var policy = Activator.CreateInstance(policyType, Internal, null, [settings], null)!;
        var build = policyType.GetMethods(Internal).Single(method => method.Name == "TryBuildPurchasedGear"
            && method.GetParameters()[0].ParameterType == rowType);
        object?[] before = [row, request, SourceId, null, null, null, null, null, null];
        bool expected = (bool)build.Invoke(policy, before)!;
        bool actual = (bool)policyType.GetMethod("ValidateCatalogRating", Internal)!.Invoke(policy, [row, request])!;
        Assert.AreEqual(expected, actual, xml);
        object?[] after = [row, request, SourceId, null, null, null, null, null, null];
        Assert.AreEqual(expected, (bool)build.Invoke(policy, after)!);
        CollectionAssert.AreEqual(before.Skip(3).ToArray(), after.Skip(3).ToArray());
        return actual;
    }
}
