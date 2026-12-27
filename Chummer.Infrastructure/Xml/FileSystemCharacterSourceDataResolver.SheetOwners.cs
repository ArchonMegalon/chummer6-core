using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Application.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    // Root must compose this partial with the Characters packet. Reuses the same
    // operation-scoped source inputs, enabled books and override/amend resolver.
    private sealed partial class SourceDataContext : ICharacterSheetOwnerSourceContext
    {
        public bool TryResolveSheetOwnerSource(string kind, Guid sourceId, out CharacterSheetOwnerSource? source)
            => TryResolveSheetOwnerSource(kind, sourceId, null, out source);

        private bool TryResolveSheetOwnerSource(string kind, Guid sourceId,
            MagicProjectionPolicyDigest? policyDigest, out CharacterSheetOwnerSource? source)
        {
            using IDisposable scope = _sourceInputs.Enter();
            source = null;
            var key = RetainedSheetSourceKey10809(kind, sourceId.ToString("D"), false);
            if (key is not null && TryReadRetainedSheetSource10809(key, out source)) return true;
            bool resolved = TryResolveSheetOwnerRow7573(kind, sourceId, out var row, out var name, out var book)
                && SheetReceipt(kind, sourceId, name, book, SheetLocation(kind).File, row!, policyDigest, out source);
            if (resolved) RetainSheetSource10809(key, source);
            return resolved;
        }

        // Source admission is an input to anatomy/skills/policy. Only the sheet
        // receipt adds the downstream effective-policy digest to these same inputs.
        private bool TryResolveSheetOwnerRow7573(string kind, Guid sourceId,
            out XElement? row, out string name, out string book)
        {
            row = null;
            name = book = string.Empty;
            var location = SheetLocation(kind);
            if (location.File.Length == 0 || sourceId == Guid.Empty || _sourceInputs.HasSourceDrift) return false;
            var key = kind == "Gear" ? RetainedAmendedGearKey() : null;
            bool ambiguous = false;
            if (key is not null && _retainedAmendedGearOwners.TryGetValue((key, sourceId), out var cached))
            {
                if (RetainedAmendedGearKey() != key) return false;
                row = CopySourceRowWithAncestorScope(cached);
            }
            else if (!TryResolveTarget(location.File, [location.Container], location.Entry,
                sourceId.ToString("D"), "", out row, out ambiguous, inspectIdentity: true,
                sheetMetatypeSource: kind == "Metatype")) return false;
            if (row is null || ambiguous
                || !SheetOwnerIdentity(kind, row, location.Entry, sourceId, out name, out book)
                || !IsEnabledSource(book)) return false;
            if (_sourceInputs.HasSourceDrift) return false;
            RetainAmendedGearOwner(key, sourceId, row);
            return true;
        }

        private static bool SheetOwnerIdentity(string kind, XElement row, string element, Guid id,
            out string name, out string book)
        {
            if (kind != "Gear") return CareerPowerIdentity(row, element, id, out name, out book);
            name = book = "";
            // gear.xsd permits repeated addoncategory scalars, also consumed by
            // CharacterSheetOwnerGraph.ValidateSourceShape. Keep the complete row
            // in the receipt; this is no permission to generate or attach a child.
            if (row.Name != element || row.HasAttributes || id == Guid.Empty
                || row.Elements("addoncategory").Any(e => e.HasAttributes || e.HasElements)
                || row.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1 && g.Key != "addoncategory"))
                return false;
            bool Scalar(string key, out string value)
            {
                var node = row.Element(key);
                value = node?.Value ?? "";
                return node is not null && !node.HasAttributes && !node.HasElements
                    && value.Length > 0 && value == value.Trim();
            }
            return Scalar("id", out var text) && Guid.TryParse(text, out var actual) && actual == id
                && Scalar("name", out name) && Scalar("source", out book);
        }

        private bool SheetMetatypeSourceAvailable(XElement row)
        {
            if (_sourceInputs.Accounting?.HasImportedAiConditionSemantics == true)
                return MatchesSavedAiMetatypeSource(row);
            if (UsesSpriteCatalog5751)
                return CharacterSpriteSource5751.SupportsSource(row)
                    && TryResolveCareerSettingsProfile(out _, out var state) && !string.IsNullOrWhiteSpace(state);
            // An existing owner's source is not a permission to create that owner.
            // Keep live profile/catalog admission and the same strict mechanical
            // shape parser. The sheet compiler separately checks every retained
            // grant, generated parent, suppression link and saved effect.
            if (!TryResolveCreationMetatypeCatalog(out var catalog) || !catalog.IsAuthoritative
                || catalog.Blockers.Count != 0 || !catalog.SourceContext.IsAuthoritative
                || catalog.SourceContext.Blockers.Count != 0
                || catalog.SourceContext.MetatypeKarmaMultiplier is not int multiplier
                || catalog.SourceContext.MinimumInitiativeDiceFallback is not int dice) return false;
            if (_buildMethod == CharacterCreationBuildMethods.LifeModules
                && CharacterCreationMetatypeCatalogProjector.TryProjectCentaurSource10680(row, catalog.SourceContext, out var centaur))
                return catalog.Options.Any(option => option.OptionId == centaur.OptionId && option.IsEnabled && option.Blockers.Count == 0);
            if (_buildMethod == Chummer.Contracts.Characters.CharacterCreationBuildMethods.LifeModules
                && row.Element("id")?.Value == CharacterCreationLifeModulePixie9115.SourceId)
            {
                var selected = catalog.Options.SingleOrDefault(candidate => candidate.OptionId == CharacterCreationLifeModulePixie9115.SourceId);
                return selected is { IsEnabled: true, Blockers.Count: 0 }
                    && CharacterCreationMetatypeCatalogProjector.TryProjectPixie9115(row, catalog.SourceContext,
                        _sourceInputs.CreationSourceExecutionSchema, out var biological)
                    && CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(selected,
                        biological with { CritterPowers9115 = selected.CritterPowers9115 });
            }
            if (_buildMethod == CharacterCreationBuildMethods.LifeModules
                && CharacterCreationMetatypeCatalogProjector.TryProjectSasquatchSource10724(row, catalog.SourceContext, out var sasquatch))
                return catalog.Options.Any(option => option.OptionId == sasquatch.OptionId && option.IsEnabled && option.Blockers.Count == 0);
            return CharacterCreationMetatypeCatalogProjector.TryProjectCurrentOption(row,
                    multiplier, dice, catalog.SourceContext.EnabledSourcebooks, out var option,
                    _sourceInputs.CreationSourceExecutionSchema, careerCondition5497: UsesCareerCondition5497,
                    importedSprite5732: UsesImportedCareerOwnerSemantics5698)
                && option.IsEnabled && option.Blockers.Count == 0;
        }

        // This permits reading only the saved AI owner's source under its retained
        // profile. The sheet reader still validates the selected variant, Depth
        // ranges, improvements, Home identity and sourcebook eligibility.
        private bool MatchesSavedAiMetatypeSource(XElement row)
        {
            if (!CharacterMetatypeIdentity.TryRead(_character, out var name, out var id,
                    out var variantName, out var variantId)
                || id is null || id == Guid.Empty || row.Name != "metatype"
                || !Guid.TryParse(row.Element("id")?.Value, out var parentId) || id != parentId
                || row.Element("name")?.Value != name || !IsEnabledSource(row.Element("source")?.Value ?? ""))
                return false;

            XElement selected = row;
            if (variantId is { } child && child != Guid.Empty)
            {
                var variants = row.Elements("metavariants").SelectMany(container => container.Elements("metavariant"))
                    .Where(option => Guid.TryParse(option.Element("id")?.Value, out var candidate) && candidate == child)
                    .Take(2).ToArray();
                if (variants is not [var variant] || variant.Element("name")?.Value != variantName
                    || !IsEnabledSource(variant.Element("source")?.Value ?? "")) return false;
                selected = variant;
            }
            else if (variantName is not ("" or "None")) return false;
            return selected.Elements("bonus").Elements("enableattribute")
                .Any(grant => grant.Elements("name").ToArray() is [var field] && !field.HasElements && field.Value == "DEP");
        }

        public bool TryResolveSheetNamedSource(string kind, string identity, out CharacterSheetOwnerSource? source)
            => TryResolveSheetNamedSource(kind, identity, null, out source);

        private bool TryResolveSheetNamedSource(string kind, string identity,
            MagicProjectionPolicyDigest? policyDigest, out CharacterSheetOwnerSource? source)
        {
            using IDisposable scope = _sourceInputs.Enter();
            source = null;
            return TryResolveSheetNamedSourceId7573(kind, identity, out var sourceId)
                && TryResolveSheetOwnerSource(kind, sourceId, policyDigest, out source);
        }

        // A retained runner can include the same gear in hundreds of packages.
        // Index only the exact, filtered name-to-id mapping. Every match still
        // goes through the keyed owner, enabled-book and receipt checks above.
        private (SheetSourceKey10809 Key, Dictionary<string, Guid?> Names)? _retainedGearNames;

        // A catalog query runs in a fresh retained resolver after admission.
        // Reuse only pure XML lookups on this context's own immutable inputs.
        // A live evaluation must still admit its full binding on each lookup.
        // Historical replay and trace-producing operations stay on the cold path.
        private SheetSourceKey10809? RetainedAmendedGearKey()
        {
            if (_customDirectories.Count == 0 || _sourceInputs.Accounting is not
                { CurrentSourceSemantics: true, CaptureCurrentGear: false, CapturePurchases: false })
                return null;
            return catalogCurrent1833 is not null || catalogEvaluation1833 is not null
                ? RetainedCatalogKey1833("Gear") : RetainedGearInputsKey();
        }

        private readonly Dictionary<(SheetSourceKey10809 Key, Guid Id), XElement> _retainedAmendedGearOwners = new();
        private long _retainedAmendedGearOwnerBytes;

        private void RetainAmendedGearOwner(SheetSourceKey10809? key, Guid id, XElement row)
        {
            if (key is null || _retainedAmendedGearOwners.Count >= 64
                || _retainedAmendedGearOwners.ContainsKey((key, id)) || RetainedAmendedGearKey() != key) return;
            // Retain only successful canonical identity lookups, never enumeration
            // winners: enumeration deduplicates IDs and cannot prove ambiguity.
            // Preserve ancestor namespace scope without retaining catalog siblings.
            var copy = CopySourceRowWithAncestorScope(row);
            long bytes = 2L * (copy.Ancestors().LastOrDefault() ?? copy).ToString(SaveOptions.DisableFormatting).Length;
            if (bytes > 2 * 1024 * 1024 - _retainedAmendedGearOwnerBytes) return;
            _retainedAmendedGearOwners.Add((key, id), copy);
            _retainedAmendedGearOwnerBytes += bytes;
        }

        private SheetSourceKey10809? GearNameKey()
            => _customDirectories.Count == 0 ? RetainedGearInputsKey() : RetainedAmendedGearKey();

        private SheetSourceKey10809? RetainedGearInputsKey()
        {
            if (!_sourceInputs.HasImmutableRetainedInputs7956
                || Environment.CurrentManagedThreadId != sheetSourceThread10809 || _readingSourcebooks800
                || UsesLegacyQualityKnowledgePolicy6530 || _sourceInputs.StandaloneSettings5691 is not null
                || !_sourceInputs.TryAdmitReuse(_catalog)) return null;
            var semantics = _sourceInputs.Accounting?.SheetSourceSemantics10809 ?? default;
            return new("Gear", string.Empty, false, _sourceInputs.Sourcebooks800,
                semantics.Profile, semantics.Fingerprint);
        }

        private static Dictionary<string, Guid?>? IndexGearNames(XElement[] rows)
        {
            if (rows.Length > 4096) return null;
            var names = new Dictionary<string, Guid?>(rows.Length, StringComparer.Ordinal);
            foreach (var row in rows)
            {
                if (row.Element("name")?.Value is not { Length: > 0 } name) continue;
                if (name.Length > 256) return null;
                // Duplicate names are ambiguous even if both rows have the same
                // id, or one row has no usable id.
                Guid? id = Guid.TryParse(row.Element("id")?.Value, out var parsed) ? parsed : null;
                if (!names.TryAdd(name, id)) names[name] = null;
            }
            return names;
        }

        private bool TryResolveSheetNamedSourceId7573(string kind, string identity, out Guid sourceId)
        {
            sourceId = Guid.Empty;
            var location = SheetLocation(kind);
            if (location.File.Length == 0 || string.IsNullOrWhiteSpace(identity) || _sourceInputs.HasSourceDrift)
                return false;
            bool byId = Guid.TryParse(identity, out var requested);
            var key = kind == "Gear" && !byId ? GearNameKey() : null;
            if (key is not null && _retainedGearNames is { } cached && cached.Key == key)
            {
                if (!cached.Names.TryGetValue(identity, out var id) || !id.HasValue || GearNameKey() != key)
                    return false;
                sourceId = id.Value;
                return true;
            }
            if (!TryEnumerateTargets(location.File, [location.Container], location.Entry, out var rows)) return false;
            if (key is not null && IndexGearNames(rows) is { } names && GearNameKey() == key)
                _retainedGearNames = (key, names);
            var matches = rows.Where(r => byId
                ? Guid.TryParse(r.Element("id")?.Value, out var id) && id == requested
                : r.Element("name")?.Value == identity).ToArray();
            // Callers must re-enter the identity and enabled-book checked row resolver.
            return matches is [var row] && Guid.TryParse(row.Element("id")?.Value, out sourceId)
                && !_sourceInputs.HasSourceDrift;
        }

        public bool TryResolveSheetGrantSource(string kind, string identity, out CharacterSheetOwnerSource? source)
        {
            using IDisposable scope = _sourceInputs.Enter();
            source = null;
            // Native precedence is specific to Pixie's declared racial powers.
            // Generic colliding-name lookup (including Centaur Natural Weapon)
            // retains its refusal; the catalog compiler uses the private path.
            if (kind == "CritterPower" && !Guid.TryParse(identity, out _)
                && _buildMethod == CharacterCreationBuildMethods.LifeModules
                && CharacterMetatypeIdentity.TryRead(_character, out var name, out var metatypeId,
                    out var variantName, out var variantId)
                && name == "Pixie" && metatypeId == Guid.Parse(CharacterCreationLifeModulePixie9115.SourceId)
                && variantName is "" or "None" && (variantId is null || variantId == Guid.Empty))
            {
                if (!TryResolveCreationMetatypeCatalog(out var catalog) || !catalog.IsAuthoritative
                    || catalog.Blockers.Count != 0 || !catalog.SourceContext.IsAuthoritative
                    || catalog.SourceContext.Blockers.Count != 0
                    || CharacterCreationMetatypeSelectionRules.ResolveSaved(catalog, _character, true)
                        is not { IsEnabled: true, Blockers.Count: 0 } selected
                    || !CharacterCreationLifeModulePixie9115.IsPixie(selected)) return false;
                var powers = selected.CritterPowers9115?.Where(power => power.Name == identity).ToArray();
                return powers is [var declared] && Guid.TryParse(declared.SourceId, out var declaredId)
                    && TryResolveSheetOwnerSource(kind, declaredId, out source);
            }
            return TryResolveSheetGrantSourceId9115(kind, identity, out var id)
                && TryResolveSheetOwnerSource(kind, id, out source);
        }

        private bool TryResolveSheetGrantSourceId9115(string kind, string identity, out Guid id,
            bool pixieDeclaration9115 = false)
        {
            id = Guid.Empty;
            if (kind is not ("Quality" or "CritterPower")) return false;
            if (Guid.TryParse(identity, out id)) return id != Guid.Empty;
            var location = SheetLocation(kind);
            if (_sourceInputs.HasSourceDrift) return false;
            XElement[] rows;
            bool inventory = _readingSourcebooks800;
            try
            {
                // Inspect identity before book filtering, then re-enter the
                // normal enabled-source resolver below. Never admit this inventory.
                _readingSourcebooks800 = true;
                if (!TryEnumerateTargets(location.File, [location.Container], location.Entry, out rows)) return false;
            }
            finally { _readingSourcebooks800 = inventory; }
            // Character.Create -> TryGetNodeByNameOrId uses document order. Never
            // skip a disabled first match to obtain a different enabled power.
            var matches = rows.Where(r => r.Element("name")?.Value == identity).ToArray();
            // Legacy custom enumeration currently sorts identities. It cannot
            // establish document-order precedence for a colliding grant name.
            if (matches.Length > 1 && _customDirectories.Count > 0)
            {
                // Sprite and declared Pixie grants use native first-in-document name lookup.
                // Restore base order only when every colliding identity survives
                // unchanged; new/renamed/removed collisions remain ambiguous.
                if (!(UsesSpriteCatalog5751 || pixieDeclaration9115 && kind == "CritterPower"
                        && _buildMethod == CharacterCreationBuildMethods.LifeModules)
                    || !TryLoadCurrentCatalogBaseDocument(location.File, out var original)
                    || original?.Root is null) return false;
                var ordered = original.Root.Elements(location.Container).Elements(location.Entry)
                    .Where(r => r.Element("name")?.Value == identity).ToArray();
                var originalIds = ordered.Select(r => r.Element("id")?.Value).ToArray();
                var effectiveIds = matches.Select(r => r.Element("id")?.Value).ToArray();
                if (originalIds.Any(string.IsNullOrWhiteSpace) || originalIds.Distinct().Count() != originalIds.Length
                    || !originalIds.Order(StringComparer.Ordinal).SequenceEqual(effectiveIds.Order(StringComparer.Ordinal))) return false;
                return Guid.TryParse(originalIds[0], out id) && id != Guid.Empty;
            }
            var row = matches.FirstOrDefault();
            return row is not null && Guid.TryParse(row.Element("id")?.Value, out id) && id != Guid.Empty;
        }

        public bool TryResolveSheetMetavariant(Guid parentId, string identity, out CharacterSheetOwnerSource? source)
        {
            using IDisposable scope = _sourceInputs.Enter();
            source = null;
            if (!TryResolveSheetOwnerSource("Metatype", parentId, out var parent) || parent is null
                || string.IsNullOrWhiteSpace(identity)) return false;
            var xml = XElement.Parse(parent.SourceXml);
            var containers = xml.Elements().Where(e => e.Name.LocalName == "metavariants").ToArray();
            if (containers is not [var container] || container.Name != "metavariants" || container.HasAttributes
                || container.Elements().Any(e => e.Name != "metavariant")) return false;
            bool byId = Guid.TryParse(identity, out var requested);
            var matches = container.Elements().Where(r => byId
                ? Guid.TryParse(r.Element("id")?.Value, out var id) && id == requested
                : r.Element("name")?.Value == identity).ToArray();
            if (matches is not [var row] || !Guid.TryParse(row.Element("id")?.Value, out var variantId)
                || !CareerPowerIdentity(row, "metavariant", variantId, out var name, out var book)
                || !IsEnabledSource(book)) return false;
            // Both the parent receipt and this receipt retain the whole effective
            // input digest. The query binds the pair, including parent lineage.
            return SheetReceipt("Metavariant", variantId, name, book, "metatypes.xml", row, out source);
        }

        public bool TryResolveSheetWareGrade(string kind, string name, out CharacterSheetOwnerSource? source)
        {
            using IDisposable scope = _sourceInputs.Enter();
            source = null;
            if (kind is not ("Cyberware" or "Bioware") || _sourceInputs.HasSourceDrift) return false;
            var key = RetainedSheetSourceKey10809(kind, name, true);
            if (key is not null && TryReadRetainedSheetSource10809(key, out source)) return true;
            string file = SheetLocation(kind).File;
            if (!TryEnumerateTargets(file, ["grades"], "grade", out var rows)) return false;
            var matches = rows.Where(r => r.Element("name")?.Value == name).ToArray();
            if (matches is not [var row] || row.HasAttributes
                || row.Elements().Any(e => e.HasAttributes || e.HasElements || e.Name.Namespace != XNamespace.None)
                || row.Elements().GroupBy(e => e.Name).Any(g => g.Count() != 1)
                || !Guid.TryParse(row.Element("id")?.Value, out var id) || id == Guid.Empty) return false;
            string book = row.Element("source")?.Value ?? "";
            if (book.Length > 0 && !IsEnabledSource(book)) return false;
            bool resolved = SheetReceipt(kind + "Grade", id, name, book, file, row, out source);
            if (resolved) RetainSheetSource10809(key, source);
            return resolved;
        }

        public bool TryResolveSheetSpellCategory(string category, out CharacterSheetOwnerSource? source)
        {
            using IDisposable scope = _sourceInputs.Enter();
            source = null;
            if (string.IsNullOrWhiteSpace(category) || _sourceInputs.HasSourceDrift
                || !TryLoadCurrentCatalogBaseDocument("spells.xml", out var document)
                || document?.Root?.Elements("categories").ToArray() is not [var categories]) return false;
            // Item-only custom/override/amend inputs cannot change the category.
            // Category-level amendments have no supported id/name locator here;
            // refuse them instead of silently reading an unamended base category.
            foreach (var directory in _customDirectories)
            foreach (string path in EnumerateSourceFiles(directory.Path, "*_spells.xml", SearchOption.AllDirectories)
                .Where(path => IsLegacyCustomDataInputFor(path, "spells.xml")))
            {
                string phase = Path.GetFileName(path).StartsWith("amend_", StringComparison.OrdinalIgnoreCase) ? "amend_"
                    : Path.GetFileName(path).StartsWith("override_", StringComparison.OrdinalIgnoreCase) ? "override_" : "custom_";
                if (!TryLoadXml(path, out var fragment) || fragment?.Root is not { } root
                    || !AdmitCurrentFragment(root, phase, [("spells", "spell")], spriteCatalog5751: false)) return false;
            }
            var matches = categories.Elements("category").Where(c => c.Value == category).ToArray();
            if (categories.HasAttributes || matches is not [var row] || row.HasElements
                || row.Attributes().Any(a => a.Name.LocalName is not ("useskill" or "translate" or "alchemicalskill" or "barehandedadeptskill")
                    || a.Name.Namespace != XNamespace.None)) return false;
            return SheetReceipt("SpellCategory", Guid.Empty, category, "", "spells.xml", row, out source);
        }

        private bool SheetReceipt(string kind, Guid id, string name, string book, string file,
            XElement row, out CharacterSheetOwnerSource? source)
            => SheetReceipt(kind, id, name, book, file, row, null, out source);

        private bool SheetReceipt(string kind, Guid id, string name, string book, string file,
            XElement row, MagicProjectionPolicyDigest? policyDigestProvider, out CharacterSheetOwnerSource? source)
        {
            source = null;
            string policyDigest;
            if (!TryComputeEffectiveInputDigest(_catalog, file, out var digest)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, file, out var custom)
                || !(policyDigestProvider is null
                    ? TryResolveRetainedSheetPolicyDigest10816(out policyDigest)
                    : policyDigestProvider.TryResolve(this, out policyDigest))
                || _sourceInputs.HasSourceDrift) return false;
            source = new(kind, id, name, book, row.ToString(SaveOptions.DisableFormatting),
                digest, custom, _rawProfileInputsDigest, policyDigest);
            return true;
        }

        private (string File, string Container, string Entry) SheetLocation(string kind) => kind switch
        {
            "Metatype" => (UsesSpriteCatalog5751 ? "critters.xml" : "metatypes.xml", "metatypes", "metatype"),
            "Skill" => ("skills.xml", "skills", "skill"),
            "CritterPower" => ("critterpowers.xml", "powers", "power"),
            "Quality" => ("qualities.xml", "qualities", "quality"),
            "Power" => ("powers.xml", "powers", "power"),
            "Cyberware" => ("cyberware.xml", "cyberwares", "cyberware"),
            "Bioware" => ("bioware.xml", "biowares", "bioware"),
            "Gear" => ("gear.xml", "gears", "gear"),
            "WeaponAccessory" => ("weapons.xml", "accessories", "accessory"),
            "Weapon" => ("weapons.xml", "weapons", "weapon"),
            "Armor" => ("armor.xml", "armors", "armor"),
            "ArmorMod" => ("armor.xml", "mods", "mod"),
            "Spell" => ("spells.xml", "spells", "spell"),
            "ComplexForm" => ("complexforms.xml", "complexforms", "complexform"),
            "Vehicle" => ("vehicles.xml", "vehicles", "vehicle"),
            "VehicleMod" => ("vehicles.xml", "mods", "mod"),
            "WeaponMount" => ("vehicles.xml", "weaponmounts", "weaponmount"),
            "Lifestyle" => ("lifestyles.xml", "lifestyles", "lifestyle"),
            "LifestyleQuality" => ("lifestyles.xml", "qualities", "quality"),
            _ => ("", "", "")
        };
    }
}
