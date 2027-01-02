using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Rulesets;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver : ICharacterSourceDataResolver,
    ICharacterSourceDataResolverOperationScopeFactory, ICharacterCreationRuleSourceCapture
{
    private static readonly AsyncLocal<SourceInputSnapshot?> ActiveSourceInputs = new();

    private static string SourcePathOrderKey(string path) =>
        ActiveSourceInputs.Value?.PathOrderKey(path) ?? path;


    // Only the synchronous Core operation may defer per-method scans to its exit
    // fence. This must not flow with ExecutionContext into asynchronous work.
    [ThreadStatic]
    private static SynchronousOperationScope? _activeSynchronousOperation;

    private sealed partial class SourceInputSnapshot
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, byte[]> _bytes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, XDocument> _documents = new(StringComparer.Ordinal);
        private readonly Dictionary<string, XDocument> _effectiveDocuments = new(StringComparer.Ordinal);
        // Derived only from this snapshot's private immutable trees. Neither rows
        // nor lookup decisions are shared with another source snapshot/admission.
        private readonly Dictionary<XElement, List<(string Entry, string[] Containers, CatalogTargetLookup Lookup)>>
            _targetLookups = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<string> _selectedProfileFiles = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _digests = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FileSnapshot> _files = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _fileExistence = new(StringComparer.Ordinal);
        private readonly Dictionary<DirectoryInventoryKey, DirectoryInventorySnapshot> _directoryInventories = new();
        private readonly HashSet<string> _driftedFiles = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _physicalReads = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _physicalParses = new(StringComparer.Ordinal);
        private readonly Action<string>? _afterSourceBytesRead;
        private readonly bool _useStrongChangeIdentity;
        private readonly RetainedCharacterRuleSourceInputs? _retained;
        public RuleSourceAccounting? Accounting { get; init; }
        public bool Sourcebooks800 { get; init; }
        public string? CreationSourceExecutionSchema { get; init; }
        public string? KarmaQualityPromptSchema { get; set; }
        public CharacterRetainedSettingsFile? StandaloneSettings5691 { get; set; }
        public XDocument? StandaloneSettingsBase5691 { get; set; }
        // Only a fresh live observation adopts the current catalog projection.
        // Request schemas cannot upgrade the semantics of a retained capture.
        public bool NativeFocusGearCatalog1339 => _retained?.NativeFocusGearCatalog1339 ?? true;
        private readonly string? literalFilterProfile;
        public bool UsesLiteralAmendFilters => literalFilterProfile == Chummer5aLegacyImportCompatibility.ProfileV3;
        private bool _captureBounded;
        private long _capturedBytes;
        private readonly long _startedTimestamp = Stopwatch.GetTimestamp();
        private string _catalogFingerprint = string.Empty;
        private int _cacheHits;
        private int _validationReadCount;
        private long _validationBytesRead;
        private int _directoryValidationCount;
        private int _prerequisiteProjectionCount;
        private int _loadoutProjectionCount;
        private int _returnedFullDocumentCopyCount;
        private int _targetLookupBuildCount;
        private long _targetLookupRowVisitCount;

        public SourceInputSnapshot(
            Action<string>? afterSourceBytesRead,
            bool useStrongChangeIdentity,
            bool captureBounded = false,
            RetainedCharacterRuleSourceInputs? retained = null, string? literalFilterProfile = null)
        {
            _afterSourceBytesRead = afterSourceBytesRead;
            _useStrongChangeIdentity = useStrongChangeIdentity;
            _captureBounded = captureBounded || retained is not null;
            this.literalFilterProfile = retained?.CompatibilityProfile ?? literalFilterProfile;
            _retained = retained;
        }

        public string PathOrderKey(string path) => _retained?.PathOrderKey(path) ?? path;

        // Policy receipts include the serialized <books> element. Historical captures
        // used the XML writer's native newline convention, retained by the archive.
        public string BooksPolicyXml(XElement books)
        {
            if (_retained is not { IsPortable: true } inputs ||
                inputs.SourcePathSeparator == Path.DirectorySeparatorChar)
                return books.ToString(SaveOptions.DisableFormatting);

            var buffer = new StringBuilder();
            var settings = new XmlWriterSettings
            {
                OmitXmlDeclaration = true,
                NewLineChars = inputs.SourcePathSeparator == '\\' ? "\r\n" : "\n"
            };
            using (var writer = XmlWriter.Create(buffer, settings))
                books.WriteTo(writer);
            return buffer.ToString();
        }


        // Only the private retained resolver can supply this immutable byte and
        // inventory owner. A digest, public context or live-file snapshot cannot.
        public bool HasImmutableRetainedInputs7956 => _retained is not null;

        public void EnableCaptureBounds()
        {
            lock (_sync)
            {
                _captureBounded = true;
                long total = 0;
                if (_bytes.Count > RetainedCharacterRuleSourceInputs.MaximumFiles
                    || _fileExistence.Count > RetainedCharacterRuleSourceInputs.MaximumObservations
                    || _directoryInventories.Count > RetainedCharacterRuleSourceInputs.MaximumObservations
                    || _directoryInventories.Values.Sum(item => (long)item.Entries.Length)
                        > RetainedCharacterRuleSourceInputs.MaximumObservations)
                    throw RetainedCharacterRuleSourceInputs.Rejected();
                foreach (var (path, bytes) in _bytes)
                    RetainedCharacterRuleSourceInputs.ValidateFile(path, bytes, ref total, literalFilterProfile);
                _capturedBytes = total;
            }
        }

        public RetainedCharacterRuleSourceInputs Export(ContentOverlayCatalog catalog, string characterXml,
            string policyDigest, string profileId, IEnumerable<RetainedCharacterRuleSourceInputs.Selection> selection)
        {
            lock (_sync)
            {
                ObserveCaptureMembers(catalog);
                return new(catalog, characterXml, policyDigest, profileId, selection, _bytes, _fileExistence,
                    _directoryInventories.Select(row => new RetainedCharacterRuleSourceInputs.Inventory(
                        RetainedKey(row.Key), row.Value.Exists, row.Value.Entries)),
                    portable: _retained?.IsPortable == true,
                    sourcePathSeparator: _retained?.SourcePathSeparator, dependencyRecipe1244: DependencyRecipe1244,
                    nativeFocusGearCatalog1339: NativeFocusGearCatalog1339,
                    compatibilityProfile: _retained?.CompatibilityProfile ?? literalFilterProfile,
                    preparingPortableCapture: _retained is null && literalFilterProfile == Chummer5aLegacyImportCompatibility.ProfileV3);
            }
        }

        public void VerifyRetainedInputs(RetainedCharacterRuleSourceInputs expected,
            ContentOverlayCatalog catalog, string characterXml, string policyDigest, string profileId,
            IEnumerable<RetainedCharacterRuleSourceInputs.Selection> selection)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_retained, expected)) throw RetainedCharacterRuleSourceInputs.Rejected();
                ObserveCaptureMembers(catalog);
                // ReadAllBytes detached these buffers from the retained input. Only
                // this private snapshot owns them, and the comparison cannot escape
                // this lock or retain them in a capture/preparation/owner cache.
                expected.VerifyReobservedEncoding(catalog, characterXml, policyDigest, profileId,
                    selection, _bytes, _fileExistence,
                    _directoryInventories.Select(row => new RetainedCharacterRuleSourceInputs.Inventory(
                        RetainedKey(row.Key), row.Value.Exists, row.Value.Entries)),
                    _retained.IsPortable, _retained.SourcePathSeparator, DependencyRecipe1244,
                    NativeFocusGearCatalog1339, _retained.CompatibilityProfile);
            }
        }

        // Called under _sync by both durable export and temporary verification.
        private void ObserveCaptureMembers(ContentOverlayCatalog catalog)
        {
            if (!TryAdmitReuse(catalog)) throw RetainedCharacterRuleSourceInputs.Rejected();
            // A membership observation must not lose a file merely because the original
            // consumer ignored its name. Retain bytes without executing its rule operations.
            foreach (string path in _directoryInventories.Where(row => row.Key.Kind == DirectoryInventoryKind.Files)
                         .SelectMany(row => row.Value.Entries).Distinct(StringComparer.Ordinal).ToArray())
                if (!FileExists(path)) throw RetainedCharacterRuleSourceInputs.Rejected();
        }

        private static RetainedCharacterRuleSourceInputs.InventoryKey RetainedKey(DirectoryInventoryKey key)
            => new(key.Directory, key.SearchPattern, key.SearchOption, key.Kind == DirectoryInventoryKind.Directories);

        private byte[] ReadCaptureBytes(string path)
        {
            try
            {
                if (_bytes.Count >= RetainedCharacterRuleSourceInputs.MaximumFiles)
                    throw RetainedCharacterRuleSourceInputs.Rejected();
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                long length = stream.Length;
                if (length > RetainedCharacterRuleSourceInputs.MaximumFileBytes
                    || IsRuleReferencePath(path) && length > MaximumRuleReferenceBytes
                    || _capturedBytes + length > RetainedCharacterRuleSourceInputs.MaximumTotalBytes)
                    throw RetainedCharacterRuleSourceInputs.Rejected();
                byte[] bytes = new byte[checked((int)length)];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1) throw RetainedCharacterRuleSourceInputs.Rejected();
                RetainedCharacterRuleSourceInputs.ValidateFile(path, bytes, ref _capturedBytes, literalFilterProfile);
                return bytes;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or InvalidOperationException)
            {
                _driftedFiles.Add("private-rule-input-unavailable");
                throw RetainedCharacterRuleSourceInputs.Rejected();
            }
        }

        public IDisposable Enter()
            => Enter(out _);

        public IDisposable Enter(out bool validatedOnEntry)
        {
            validatedOnEntry = false;
            SourceInputSnapshot? previous = ActiveSourceInputs.Value;
            if (!ReferenceEquals(previous, this)
                && _activeSynchronousOperation?.Contains(this) != true)
            {
                lock (_sync)
                {
                    ValidateKnownInputs();
                    validatedOnEntry = true;
                }
            }
            ActiveSourceInputs.Value = this;
            return new Scope(previous);
        }

        public void BindCatalog(ContentOverlayCatalog catalog)
        {
            string fingerprint = ComputeCatalogFingerprint(catalog);
            lock (_sync)
            {
                if (string.IsNullOrEmpty(_catalogFingerprint))
                {
                    _catalogFingerprint = fingerprint;
                    return;
                }

                if (!string.Equals(_catalogFingerprint, fingerprint, StringComparison.Ordinal))
                    _driftedFiles.Add("content-overlay-catalog");
            }
        }

        public bool TryAdmitReuse(ContentOverlayCatalog currentCatalog)
        {
            lock (_sync)
            {
                BindCatalog(currentCatalog);
                // Do not use Enter here: a nested caller may already have this
                // snapshot in AsyncLocal. Reuse admission must never skip the
                // actual byte/identity/membership validation in that case.
                ValidateKnownInputs();
                return _driftedFiles.Count == 0;
            }
        }

        public string CreateCacheKey(string kind, string identity)
        {
            lock (_sync)
            {
                if (string.IsNullOrEmpty(_catalogFingerprint))
                    throw new InvalidOperationException("Source-input catalog is not bound.");
                return $"{_catalogFingerprint}|{kind}|{identity}";
            }
        }

        public byte[] ReadAllBytes(string path)
        {
            string identity = Path.GetFullPath(path);
            lock (_sync)
            {
                if (_bytes.TryGetValue(identity, out byte[]? cached))
                {
                    _cacheHits++;
                    return cached;
                }

                if (_retained is not null)
                {
                    byte[] detached = _retained.ReadAllBytes(identity);
                    if (IsRuleReferencePath(identity) && detached.Length > MaximumRuleReferenceBytes)
                        throw new InvalidDataException("Rule-reference input exceeds the byte limit.");
                    _bytes.Add(identity, detached);
                    return detached;
                }
                FileSnapshot before = CaptureRequiredFileSnapshot(identity);
                byte[] bytes = _captureBounded ? ReadCaptureBytes(identity)
                    : IsRuleReferencePath(identity) ? ReadBoundedRuleReferenceBytes(identity)
                    : File.ReadAllBytes(identity);
                _afterSourceBytesRead?.Invoke(identity);
                FileSnapshot after;
                try
                {
                    after = CaptureRequiredFileSnapshot(identity);
                    if (!HasStableIdentity(before, after)
                        || !ValidateContentBytes(identity, bytes, after))
                    {
                        if (_captureBounded)
                        {
                            _driftedFiles.Add("private-rule-input-changed");
                            throw RetainedCharacterRuleSourceInputs.Rejected();
                        }
                        throw new IOException($"Source input changed while it was captured: {identity}");
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // This input is not yet in _files. Keep an observed failure
                    // sticky so operation reuse cannot admit it after restoration.
                    _driftedFiles.Add(_captureBounded ? "private-rule-input-changed" : identity);
                    throw;
                }
                _bytes.Add(identity, bytes);
                _files.Add(identity, after);
                _physicalReads[identity] = 1;
                return bytes;
            }
        }

        public string[] EnumerateFiles(
            string directory,
            string searchPattern,
            SearchOption searchOption)
        {
            var key = new DirectoryInventoryKey(
                Path.GetFullPath(directory),
                searchPattern,
                searchOption,
                DirectoryInventoryKind.Files);
            lock (_sync)
            {
                if (_directoryInventories.TryGetValue(key, out DirectoryInventorySnapshot? cached)
                    && cached is not null)
                {
                    _cacheHits++;
                    return cached.Entries.ToArray();
                }

                DirectoryInventorySnapshot snapshot = CaptureDirectoryInventory(key);
                _directoryInventories.Add(key, snapshot);
                return snapshot.Entries.ToArray();
            }
        }

        public string[] EnumerateDirectories(
            string directory,
            string searchPattern,
            SearchOption searchOption)
        {
            var key = new DirectoryInventoryKey(
                Path.GetFullPath(directory),
                searchPattern,
                searchOption,
                DirectoryInventoryKind.Directories);
            lock (_sync)
            {
                if (_directoryInventories.TryGetValue(key, out DirectoryInventorySnapshot? cached)
                    && cached is not null)
                {
                    _cacheHits++;
                    return cached.Entries.ToArray();
                }

                DirectoryInventorySnapshot snapshot = CaptureDirectoryInventory(key);
                _directoryInventories.Add(key, snapshot);
                return snapshot.Entries.ToArray();
            }
        }

        public bool FileExists(string path)
        {
            string identity = Path.GetFullPath(path);
            lock (_sync)
            {
                if (_fileExistence.TryGetValue(identity, out bool cached))
                {
                    _cacheHits++;
                    return cached;
                }

                if (_captureBounded && _fileExistence.Count >= RetainedCharacterRuleSourceInputs.MaximumObservations)
                    throw RetainedCharacterRuleSourceInputs.Rejected();
                bool exists = _retained is not null ? _retained.FileExists(identity) : File.Exists(identity);
                if (exists)
                    _ = ReadAllBytes(identity);
                _fileExistence.Add(identity, exists);
                return exists;
            }
        }

        // Old archives replay their recorded observations. A live capture may
        // add the saved-inventory dependency; an archive can only reobserve it
        // when that exact base-file query was already sealed in its inputs.
        public bool CanCaptureSavedCustomDrugInventory(ContentOverlayCatalog catalog)
            => _retained is null || _retained.HasDeclaredFile(Path.Combine(catalog.BaseDataPath, "drugcomponents.xml"));

        public bool DirectoryExists(string directory)
        {
            var key = new DirectoryInventoryKey(
                Path.GetFullPath(directory),
                "*",
                SearchOption.TopDirectoryOnly,
                DirectoryInventoryKind.Directories);
            lock (_sync)
            {
                if (!_directoryInventories.TryGetValue(key, out DirectoryInventorySnapshot? snapshot)
                    || snapshot is null)
                {
                    snapshot = CaptureDirectoryInventory(key);
                    _directoryInventories.Add(key, snapshot);
                }
                else
                {
                    _cacheHits++;
                }
                return snapshot.Exists;
            }
        }

        public bool TryLoadXml(string path, out XDocument? document)
        {
            string identity = Path.GetFullPath(path);
            lock (_sync)
            {
                bool loaded = TryLoadXmlSnapshot(identity, out var snapshot);
                document = loaded ? new XDocument(snapshot!) : null;
                if (loaded) _returnedFullDocumentCopyCount++;
                return loaded;
            }
        }

        // Used only for an unmodified base catalog. Never expose the cached tree
        // or collapse duplicate matches: the authority projector must see and
        // reject ambiguity. Custom data/overlays keep their normal resolver.
        public bool TryLoadQualityReferences(string path, IReadOnlySet<string> references, out XElement[] targets)
        {
            lock (_sync)
            {
                targets = [];
                if (!TryLoadXmlSnapshot(Path.GetFullPath(path), out var snapshot)) return false;
                var ids = references.Where(value => Guid.TryParse(value, out _)).Select(Guid.Parse).ToHashSet();
                targets = (snapshot!.Root!.Element("qualities")?.Elements("quality") ?? [])
                    .Where(row => references.Contains(row.Element("name")?.Value ?? string.Empty)
                        || (Guid.TryParse(row.Element("id")?.Value, out var id) && ids.Contains(id)))
                    .Select(row => new XElement(row)).ToArray();
                return true;
            }
        }

        // Caller holds _sync. This private immutable snapshot never escapes.
        private bool TryLoadXmlSnapshot(string identity, out XDocument? document)
        {
            if (_documents.TryGetValue(identity, out document))
            {
                _cacheHits++;
                return document.Root is not null;
            }
            try
            {
                byte[] bytes = ReadAllBytes(identity);
                if (_retained is not null
                    && _retained.TryReadPreparedXml3275(identity, bytes, out var prepared, out bool parsedBytes))
                {
                    // Only immutable raw input parsing is shared. All merges,
                    // accounting, policy projections and consumers run afresh.
                    _documents.Add(identity, prepared!);
                    if (parsedBytes) _physicalParses[identity] = 1;
                    else _cacheHits++;
                    document = prepared;
                    return true;
                }
                XmlReaderSettings settings = new()
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                using var stream = new MemoryStream(bytes, writable: false);
                using XmlReader reader = XmlReader.Create(stream, settings, identity);
                XDocument parsed = XDocument.Load(reader, LoadOptions.None);
                if (parsed.Root is null)
                {
                    document = null;
                    return false;
                }

                _documents.Add(identity, parsed);
                _physicalParses[identity] = 1;
                document = parsed;
                return true;
            }
            catch (Exception exception) when (exception is IOException
                                              or InvalidDataException
                                              or UnauthorizedAccessException
                                              or XmlException)
            {
                document = null;
                return false;
            }
        }

        public bool TryGetDigest(string key, out string digest)
        {
            lock (_sync)
            {
                if (_digests.TryGetValue(key, out string? cached))
                {
                    _cacheHits++;
                    digest = cached;
                    return true;
                }
            }

            digest = string.Empty;
            return false;
        }

        public bool HasSourceDrift
        {
            get
            {
                lock (_sync)
                {
                    return _driftedFiles.Count > 0;
                }
            }
        }

        // Selected settings are compiled once, before any profile-derived authority is built.
        // Keep the marker in the same per-character snapshot as its source bytes and cache.
        public void SetSelectedProfile(string fileName, XDocument document, string digest)
        {
            lock (_sync)
            {
                SetEffectiveDocument(CreateSourceCacheKey("effective-document", fileName), document);
                _digests[CreateSourceCacheKey("effective-input-digest", fileName)] = digest;
                _selectedProfileFiles.Add(fileName);
            }
        }

        public bool HasSelectedProfile(string fileName)
        {
            lock (_sync) return _selectedProfileFiles.Contains(fileName);
        }

        public bool TryGetEffectiveDocument(string key, out XDocument? document)
        {
            lock (_sync)
            {
                if (_effectiveDocuments.TryGetValue(key, out XDocument? cached))
                {
                    _cacheHits++;
                    document = new XDocument(cached);
                    _returnedFullDocumentCopyCount++;
                    return true;
                }
            }

            document = null;
            return false;
        }

        public void SetEffectiveDocument(string key, XDocument document)
        {
            lock (_sync)
            {
                StoreOwnedEffectiveDocument6236(key, new XDocument(document));
            }
        }

        // Caller holds _sync. Only snapshot-owned trees enter this cache; the
        // public setter above still copies caller-owned mutable documents.
        private void StoreOwnedEffectiveDocument6236(string key, XDocument owned)
        {
            if (_effectiveDocuments.TryGetValue(key, out var previous) && previous.Root is { } oldRoot)
                _targetLookups.Remove(oldRoot);
            _effectiveDocuments[key] = owned;
        }

        public bool TryBuildEffectiveDocument6236(ContentOverlayCatalog catalog, string fileName,
            string cacheKey, out XDocument? document)
        {
            if (_retained is null && !_captureBounded
                && fileName is not ("metatypes.xml" or "priorities.xml" or "skills.xml"))
            {
                // Other live readers keep their existing read/copy path.
                if (!TryBuildEffectiveDocumentCore6236(catalog, fileName,
                        FileSystemCharacterSourceDataResolver.TryLoadXml, out document))
                    return false;
                ActiveSourceInputs.Value?.SetEffectiveDocument(cacheKey, document!);
                return true;
            }

            lock (_sync)
            {
                // The closed builder only reads its inputs; MergeCatalogDocument
                // copies before modifying them. Its result is either our private
                // raw snapshot or a newly owned merge. Keep that ownership here
                // instead of copying raw -> intermediate -> effective cache.
                // Bounded live captures have the same private tree ownership;
                // their byte/identity/inventory fences still run on live inputs.
                bool loaded = TryBuildEffectiveDocumentCore6236(catalog, fileName, LoadSnapshot, out var built);
                if (loaded) StoreOwnedEffectiveDocument6236(cacheKey, built!);
                // Even a failed build can leave an earlier input in its out value.
                // Neither successful nor failed reads may expose a private tree.
                document = built is null ? null : new XDocument(built);
                if (document is not null) _returnedFullDocumentCopyCount++;
                return loaded;
            }

            bool LoadSnapshot(string path, out XDocument? snapshot)
                => TryLoadXmlSnapshot(Path.GetFullPath(path), out snapshot);
        }

        public bool TryGetEffectiveTarget(string key, IReadOnlyList<string> containers,
            string entryName, TargetLocator locator, out XElement? target)
        {
            lock (_sync)
            {
                if (_effectiveDocuments.TryGetValue(key, out XDocument? document)
                    && document.Root is { } root)
                {
                    // The snapshot stays private. Selecting one setting or rule
                    // does not require copying every other row in its catalog.
                    // Copy the selected subtree before returning it, even on
                    // repeated reads; callers may amend their detached result.
                    // Ordinary admission reads (including each skill and its
                    // specializations) use the same private immutable tree as
                    // identity-sensitive reads. Reuse its shape-specific index
                    // instead of scanning the whole catalog for every row.
                    // Find preserves the original first-container/first-row rule;
                    // ambiguity checks remain exclusive to their existing callers.
                    XElement? selected = TargetLookup(root, containers, entryName).Find(locator);
                    target = selected is null ? null : new XElement(selected);
                    _cacheHits++;
                    return true;
                }
            }
            target = null;
            return false;
        }

        // Identity-sensitive consumers need both the selected row and ambiguity
        // across all matching containers. Inspect the same immutable effective
        // tree under its snapshot lock; only independent copies may escape.
        // Preserve inherited namespace scope for exact source receipt serialization.
        public bool TryGetEffectiveIdentityTarget(string key, IReadOnlyList<string> containers,
            string entryName, TargetLocator locator, out XElement? target, out bool ambiguous)
        {
            lock (_sync)
            {
                if (_effectiveDocuments.TryGetValue(key, out XDocument? document)
                    && document.Root is { } root)
                {
                    CatalogTargetLookup lookup = TargetLookup(root, containers, entryName);
                    ambiguous = lookup.Count(locator) > 1;
                    XElement? selected = lookup.Find(locator);
                    target = selected is null ? null : CopySourceRowWithAncestorScope(selected);
                    _cacheHits++;
                    return true;
                }
            }
            target = null;
            ambiguous = false;
            return false;
        }

        // Raw contributors must still be checked even when an overlay has hidden
        // their duplicate IDs. No raw document or mutable collection leaves here.
        public bool TryInspectRawTargetIdentity(string path, IReadOnlyList<string> containers,
            string entryName, TargetLocator locator, out bool ambiguous)
        {
            lock (_sync)
            {
                ambiguous = false;
                if (!TryLoadXmlSnapshot(Path.GetFullPath(path), out var document)
                    || document?.Root is not { } root) return false;
                ambiguous = TargetLookup(root, containers, entryName).Count(locator) > 1;
                return true;
            }
        }

        // Caller holds _sync. Shape identity includes order and repetitions;
        // FindTarget selects only the first container of each requested name,
        // while ambiguity counts include every container and requested occurrence.
        private CatalogTargetLookup TargetLookup(XElement root, IReadOnlyList<string> containers, string entryName)
        {
            if (!_targetLookups.TryGetValue(root, out var shapes))
                _targetLookups.Add(root, shapes = []);
            foreach (var shape in shapes)
                if (string.Equals(shape.Entry, entryName, StringComparison.Ordinal)
                    && shape.Containers.SequenceEqual(containers, StringComparer.Ordinal))
                    return shape.Lookup;
            string[] ownedContainers = containers.ToArray();
            var lookup = new CatalogTargetLookup(root, ownedContainers, entryName);
            shapes.Add((entryName, ownedContainers, lookup));
            _targetLookupBuildCount++;
            _targetLookupRowVisitCount += lookup.RowVisitCount;
            return lookup;
        }

        // Read only from the existing private effective snapshot. Every returned
        // row is a fresh subtree, including repeated container selections.
        public bool TryGetEffectiveTargets1250(string key, IReadOnlyList<string> containers,
            string entryName, out XElement[] targets)
        {
            lock (_sync)
            {
                if (_effectiveDocuments.TryGetValue(key, out XDocument? document)
                    && document.Root is { } root)
                {
                    targets = containers.SelectMany(container => root.Element(container)?.Elements(entryName) ?? [])
                        .Select(row => new XElement(row)).ToArray();
                    _cacheHits++;
                    return true;
                }
            }
            targets = [];
            return false;
        }

        // Selected directories use locator precedence and sorted identity winners,
        // not the document-order projection of TryGetEffectiveTargets1250. Only
        // independent current readers may use these detached copies. No new result
        // cache: selection is local and the existing private identity index never
        // exposes its rows. Cold documents and any relevant file use the old path.
        public bool TryGetUnamendedSelectedCatalogTargets6294(string key, string fileName,
            IReadOnlyList<CustomDirectory> directories, string container, string entryName, out XElement[] targets)
        {
            targets = [];
            lock (_sync)
            {
                if (!_effectiveDocuments.TryGetValue(key, out var document)
                    || document.Root is not { } root) return false;
                foreach (CustomDirectory directory in directories)
                {
                    // Exactly the amendment branch's query, including recursive
                    // inventory observation; do not substitute the broader *.xml.
                    if (EnumerateSourceFiles(directory.Path, $"*_{fileName}", SearchOption.AllDirectories)
                        .Any(path =>
                        {
                            string candidate = Path.GetFileName(path);
                            return candidate.StartsWith("override_", StringComparison.OrdinalIgnoreCase)
                                || candidate.StartsWith("custom_", StringComparison.OrdinalIgnoreCase)
                                || candidate.StartsWith("amend_", StringComparison.OrdinalIgnoreCase);
                        })) return false;
                }

                CatalogTargetLookup lookup = TargetLookup(root, [container], entryName);
                var resolved = new Dictionary<string, XElement>(StringComparer.Ordinal);
                var locators = (root.Element(container)?.Elements(entryName) ?? [])
                    .Select(row => TargetLocator.Create(ReadValue(row, "id"), ReadValue(row, "name")))
                    .Where(locator => locator.SourceId.HasValue || !string.IsNullOrWhiteSpace(locator.Name))
                    .Distinct()
                    .OrderBy(locator => locator.SourceId?.ToString("D") ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(locator => locator.Name, StringComparer.Ordinal);
                foreach (TargetLocator locator in locators)
                {
                    XElement? row = lookup.Find(locator);
                    if (row is null) continue;
                    string identity = Guid.TryParse(ReadValue(row, "id"), out Guid id) && id != Guid.Empty
                        ? $"id:{id:D}" : $"name:{ReadValue(row, "name")}";
                    if (identity == "name:") return false;
                    resolved[identity] = row;
                }
                // Match the independent branch's detached new XElement/Remove
                // serialization, including its treatment of ancestor namespaces.
                targets = resolved.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => new XElement(pair.Value)).ToArray();
                _cacheHits++;
                return true;
            }
        }

        public void SetDigest(string key, string digest)
        {
            lock (_sync)
            {
                _digests[key] = digest;
            }
        }

        public SourceInputSnapshotDiagnostics Diagnostics()
        {
            lock (_sync)
            {
                return new SourceInputSnapshotDiagnostics(
                    _physicalReads.Values.Sum(),
                    _physicalParses.Values.Sum(),
                    _cacheHits,
                    Stopwatch.GetElapsedTime(_startedTimestamp),
                    new Dictionary<string, int>(_physicalReads, StringComparer.Ordinal),
                    new Dictionary<string, int>(_physicalParses, StringComparer.Ordinal),
                    _validationReadCount,
                    _validationBytesRead,
                    _directoryValidationCount,
                    _driftedFiles.Count > 0,
                    _driftedFiles.OrderBy(path => path, StringComparer.Ordinal).ToArray())
                {
                    PrerequisiteProjectionCount = _prerequisiteProjectionCount,
                    LoadoutProjectionCount = _loadoutProjectionCount,
                    ReturnedFullDocumentCopyCount = _returnedFullDocumentCopyCount,
                    TargetLookupBuildCount = _targetLookupBuildCount,
                    TargetLookupRowVisitCount = _targetLookupRowVisitCount
                };
            }
        }

        public void RecordPrerequisiteProjection()
        {
            lock (_sync) { _prerequisiteProjectionCount++; }
        }

        public void RecordLoadoutProjection()
        {
            lock (_sync) { _loadoutProjectionCount++; }
        }

        private void ValidateKnownInputs()
        {
            if (_retained is not null) return; // Immutable bytes; never inspect ambient paths during replay.
            foreach ((string path, FileSnapshot snapshot) in _files)
            {
                try
                {
                    FileSnapshot current = CaptureFileSnapshot(path);
                    // Even statx ctime can repeat for multiple writes within a
                    // filesystem clock tick. Metadata detects obvious drift;
                    // equality is not evidence that cached bytes are unchanged.
                    if (!HasStableIdentity(snapshot, current)
                        || !ValidateContentBytes(path, _bytes[path], current))
                    {
                        _driftedFiles.Add(path);
                    }
                }
                catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException)
                {
                    _driftedFiles.Add(path);
                }
            }

            foreach ((string path, bool existed) in _fileExistence)
            {
                if (!existed && File.Exists(path))
                    _driftedFiles.Add(path);
            }

            foreach ((DirectoryInventoryKey key, DirectoryInventorySnapshot snapshot) in _directoryInventories)
            {
                _directoryValidationCount++;
                try
                {
                    DirectoryInventorySnapshot current = CaptureDirectoryInventory(key);
                    if (snapshot.Exists != current.Exists
                        || !snapshot.Entries.SequenceEqual(current.Entries, StringComparer.Ordinal))
                    {
                        _driftedFiles.Add(key.DriftIdentity);
                    }
                }
                catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException)
                {
                    _driftedFiles.Add(key.DriftIdentity);
                }
            }
        }

        private bool ValidateContentBytes(string path, byte[] expected, FileSnapshot before)
        {
            // The caller just captured and admitted this identity. Carry it
            // across the byte read instead of taking a second pre-read snapshot.
            // This binds the post-read identity to the admitted snapshot too.
            // FileInfo.Length may describe the symlink itself. The bounded
            // stream below checks the actual content length; link/target
            // identities are independently compared before and after reading.
            bool matches = ReadValidationBytes(path, expected);
            FileSnapshot after = CaptureFileSnapshot(path);
            return HasStableIdentity(before, after)
                   && matches;
        }

        private bool ReadValidationBytes(string path, byte[] expected)
        {
            // Reuse parsed snapshots; validation is streaming and bounded to
            // the captured length plus one byte, even if a writer keeps growing
            // the file. The private captured bytes are already retained, so
            // compare every byte directly rather than rehashing the whole input
            // on each admission. Public authority digests remain unchanged.
            // This loop already owns the pooled buffer. Disable FileStream's
            // second buffer, including for the final one-byte EOF probe.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            long total = 0;
            _validationReadCount++;
            try
            {
                while (total <= expected.LongLength)
                {
                    int requested = (int)Math.Min(buffer.Length, expected.LongLength - total + 1);
                    int count = stream.Read(buffer, 0, requested);
                    if (count == 0)
                        break;
                    _validationBytesRead += count;
                    if (count > expected.LongLength - total
                        || !buffer.AsSpan(0, count).SequenceEqual(expected.AsSpan((int)total, count)))
                        return false;
                    total += count;
                }
                return total == expected.LongLength;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        private static string ComputeCatalogFingerprint(ContentOverlayCatalog catalog)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            AppendFramed(hash, Encoding.UTF8.GetBytes(catalog.BaseDataPath));
            AppendFramed(hash, Encoding.UTF8.GetBytes(catalog.BaseLanguagePath));
            for (int index = 0; index < catalog.Overlays.Count; index++)
            {
                ContentOverlayPack pack = catalog.Overlays[index];
                AppendFramed(hash, Encoding.UTF8.GetBytes(index.ToString(CultureInfo.InvariantCulture)));
                AppendFramed(hash, Encoding.UTF8.GetBytes(pack.Id));
                AppendFramed(hash, Encoding.UTF8.GetBytes(pack.Name));
                AppendFramed(hash, Encoding.UTF8.GetBytes(pack.RootPath));
                AppendFramed(hash, Encoding.UTF8.GetBytes(pack.DataPath));
                AppendFramed(hash, Encoding.UTF8.GetBytes(pack.LanguagePath));
                AppendFramed(hash, Encoding.UTF8.GetBytes(pack.Priority.ToString(CultureInfo.InvariantCulture)));
                AppendFramed(hash, Encoding.UTF8.GetBytes(pack.Enabled ? "true" : "false"));
                AppendFramed(hash, Encoding.UTF8.GetBytes(pack.Mode));
                AppendFramed(hash, Encoding.UTF8.GetBytes(pack.Description));
            }
            return "sha256:" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }

        private static bool HasStableIdentity(FileSnapshot before, FileSnapshot after)
        {
            if (before.Length != after.Length
                || before.LastWriteTimeUtcTicks != after.LastWriteTimeUtcTicks
                || before.Attributes != after.Attributes
                || !string.Equals(before.LinkTarget, after.LinkTarget, StringComparison.Ordinal)
                || !string.Equals(before.ResolvedTarget, after.ResolvedTarget, StringComparison.Ordinal))
            {
                return false;
            }

            return !before.ChangeIdentity.Available
                   || !after.ChangeIdentity.Available
                   || before.ChangeIdentity == after.ChangeIdentity;
        }

        private DirectoryInventorySnapshot CaptureDirectoryInventory(DirectoryInventoryKey key)
        {
            if (_retained is not null)
            {
                var inventory = _retained.ReadInventory(RetainedKey(key));
                return new(inventory.Exists, inventory.Entries);
            }
            if (_captureBounded && !_directoryInventories.ContainsKey(key)
                && _directoryInventories.Count >= RetainedCharacterRuleSourceInputs.MaximumObservations)
                throw RetainedCharacterRuleSourceInputs.Rejected();
            bool exists = Directory.Exists(key.Directory);
            if (!exists && key.Kind == DirectoryInventoryKind.Directories)
                return new DirectoryInventorySnapshot(false, []);

            IEnumerable<string> entries = key.Kind == DirectoryInventoryKind.Directories
                ? Directory.EnumerateDirectories(key.Directory, key.SearchPattern, key.SearchOption)
                : key.SearchPattern.StartsWith(SettingsInventory5691, StringComparison.Ordinal)
                    ? EnumerateSettingsFile5691(key.Directory, key.SearchPattern)
                    : Directory.EnumerateFiles(key.Directory, key.SearchPattern, key.SearchOption);
            if (_captureBounded)
            {
                long retained = _directoryInventories.Where(row => row.Key != key).Sum(row => (long)row.Value.Entries.Length);
                int remaining = checked((int)(RetainedCharacterRuleSourceInputs.MaximumObservations - retained));
                string[] bounded = entries.Take(remaining + 1).Select(Path.GetFullPath).ToArray();
                if (bounded.Length > remaining) throw RetainedCharacterRuleSourceInputs.Rejected();
                Array.Sort(bounded, StringComparer.Ordinal);
                return new(exists, bounded);
            }
            return new DirectoryInventorySnapshot(exists,
                entries.Select(Path.GetFullPath).OrderBy(path => path, StringComparer.Ordinal).ToArray());
        }

        private FileSnapshot CaptureFileSnapshot(string path)
        {
            var info = new FileInfo(path);
            info.Refresh();
            if (!info.Exists)
                throw new FileNotFoundException("Source input no longer exists.", path);

            string linkTarget = string.Empty;
            string resolvedTarget = string.Empty;
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                linkTarget = info.LinkTarget ?? string.Empty;
                FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
                resolvedTarget = target is null ? string.Empty : Path.GetFullPath(target.FullName);
            }
            return new FileSnapshot(
                info.Length,
                info.LastWriteTimeUtc.Ticks,
                info.Attributes,
                linkTarget,
                resolvedTarget,
                _useStrongChangeIdentity
                    ? TryCaptureChangeIdentity(path)
                    : FileChangeIdentity.Unavailable);
        }

        private FileSnapshot CaptureRequiredFileSnapshot(string path)
        {
            try { return CaptureFileSnapshot(path); }
            catch (Exception error) when (_captureBounded && error is (IOException or UnauthorizedAccessException))
            {
                _driftedFiles.Add("private-rule-input-unavailable");
                throw RetainedCharacterRuleSourceInputs.Rejected();
            }
        }

        private static FileChangeIdentity TryCaptureChangeIdentity(string path)
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
                return FileChangeIdentity.Unavailable;

            try
            {
                const int atFdcwd = -100;
                const uint statxBasicStats = 0x000007ff;
                const uint statxChangeTime = 0x00000080;
                const uint statxInode = 0x00000100;
                if (NativeMethods.Statx(
                        atFdcwd,
                        path,
                        0,
                        statxBasicStats,
                        out NativeStatx state) != 0
                    || (state.Mask & (statxChangeTime | statxInode))
                    != (statxChangeTime | statxInode))
                {
                    return FileChangeIdentity.Unavailable;
                }

                return new FileChangeIdentity(
                    true,
                    state.Inode,
                    state.DeviceMajor,
                    state.DeviceMinor,
                    state.MountId,
                    state.ChangeTime.Seconds,
                    state.ChangeTime.Nanoseconds);
            }
            catch (Exception exception) when (exception is DllNotFoundException
                                              or EntryPointNotFoundException
                                              or PlatformNotSupportedException)
            {
                return FileChangeIdentity.Unavailable;
            }
        }

        private sealed record FileSnapshot(
            long Length,
            long LastWriteTimeUtcTicks,
            FileAttributes Attributes,
            string LinkTarget,
            string ResolvedTarget,
            FileChangeIdentity ChangeIdentity);

        private readonly record struct FileChangeIdentity(
            bool Available,
            ulong Inode,
            uint DeviceMajor,
            uint DeviceMinor,
            ulong MountId,
            long ChangeTimeSeconds,
            uint ChangeTimeNanoseconds)
        {
            public static FileChangeIdentity Unavailable { get; } = new(
                false, 0, 0, 0, 0, 0, 0);
        }

        private readonly record struct DirectoryInventoryKey(
            string Directory,
            string SearchPattern,
            SearchOption SearchOption,
            DirectoryInventoryKind Kind)
        {
            public string DriftIdentity =>
                $"directory:{Kind}|{Directory}|{SearchPattern}|{SearchOption}";
        }

        private sealed record DirectoryInventorySnapshot(bool Exists, string[] Entries);

        private enum DirectoryInventoryKind
        {
            Files,
            Directories
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeStatxTimestamp
        {
            public long Seconds;
            public uint Nanoseconds;
            private int _reserved;
        }

        [StructLayout(LayoutKind.Explicit, Size = 256)]
        private struct NativeStatx
        {
            [FieldOffset(0)]
            public uint Mask;

            [FieldOffset(32)]
            public ulong Inode;

            [FieldOffset(96)]
            public NativeStatxTimestamp ChangeTime;

            [FieldOffset(136)]
            public uint DeviceMajor;

            [FieldOffset(140)]
            public uint DeviceMinor;

            [FieldOffset(144)]
            public ulong MountId;
        }

        private static class NativeMethods
        {
            [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
            internal static extern int Statx(
                int directoryFileDescriptor,
                string path,
                int flags,
                uint mask,
                out NativeStatx state);
        }

        private sealed class Scope(SourceInputSnapshot? previous) : IDisposable
        {
            private SourceInputSnapshot? _previous = previous;
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;

                SourceInputSnapshot? restore = _previous;
                _previous = null;
                ActiveSourceInputs.Value = restore;
            }
        }
    }

    // A bare subtree copy loses inherited prefix choices when serialized alone.
    // Retain the exact ancestor names and attributes in their original order,
    // without copying catalog siblings or exposing any snapshot-owned nodes.
    internal static XElement CopySourceRowWithAncestorScope(XElement selected)
    {
        var copy = new XElement(selected);
        XElement branch = copy;
        foreach (XElement ancestor in selected.Ancestors())
        {
            var parent = new XElement(ancestor.Name,
                ancestor.Attributes().Select(attribute => new XAttribute(attribute)));
            parent.Add(branch);
            branch = parent;
        }
        return copy;
    }

    internal sealed record SourceInputSnapshotDiagnostics(
        int PhysicalReadCount,
        int PhysicalXmlParseCount,
        int CacheHitCount,
        TimeSpan Elapsed,
        IReadOnlyDictionary<string, int> PhysicalReadsByPath,
        IReadOnlyDictionary<string, int> PhysicalXmlParsesByPath,
        int ValidationReadCount,
        long ValidationBytesRead,
        int DirectoryValidationCount,
        bool SourceDriftDetected,
        IReadOnlyList<string> DriftedPaths)
    {
        public int PrerequisiteProjectionCount { get; init; }
        public int LoadoutProjectionCount { get; init; }
        public int ReturnedFullDocumentCopyCount { get; init; }
        public int TargetLookupBuildCount { get; init; }
        public long TargetLookupRowVisitCount { get; init; }
    }

    private sealed record CustomDirectory(
        string Name,
        string Path,
        Guid? ManifestId,
        LegacyVersion Version,
        bool ManifestValid);

    private readonly record struct OrderedCustomDataKey(
        int DocumentIndex,
        int? Order,
        string Key);

    internal readonly record struct LegacyVersion(IReadOnlyList<int> Parts) : IComparable<LegacyVersion>
    {
        public static LegacyVersion Default { get; } = new([1]);

        public static bool TryParse(string? value, out LegacyVersion version)
        {
            version = Default;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string[] segments = value.Trim().Split('.', StringSplitOptions.None);
            int[] parts = new int[segments.Length];
            for (int index = 0; index < segments.Length; index++)
            {
                if (!int.TryParse(
                        segments[index],
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out parts[index])
                    || parts[index] < 0)
                {
                    return false;
                }
            }

            version = new LegacyVersion(parts);
            return true;
        }

        public int CompareTo(LegacyVersion other)
        {
            int count = Math.Max(Parts.Count, other.Parts.Count);
            for (int index = 0; index < count; index++)
            {
                int left = index < Parts.Count ? Parts[index] : 0;
                int right = index < other.Parts.Count ? other.Parts[index] : 0;
                int comparison = left.CompareTo(right);
                if (comparison != 0)
                {
                    return comparison;
                }
            }

            return 0;
        }
    }

    private readonly string? _creationSourceExecutionSchema;
    private readonly string? _karmaQualityPromptSchema;

    private FileSystemCharacterSourceDataResolver(FileSystemCharacterSourceDataResolver original, string? schema, string? qualityPromptSchema)
        : this(original._overlays, original._afterSourceBytesRead, original._useStrongChangeIdentity)
    {
        _creationSourceExecutionSchema = schema;
        _karmaQualityPromptSchema = qualityPromptSchema;
        _retainedInputs = original._retainedInputs;
        _compiledGraphXml = original._compiledGraphXml;
        _standaloneSettingsExport5691 = original._standaloneSettingsExport5691;
        _ruleSourceAccounting = original._ruleSourceAccounting;
        _sourcebooks800 = original._sourcebooks800;
    }

    public ICharacterSourceDataResolver? ForCreationSourceExecution(string? schema)
    {
        if (schema is not (null or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV1
            or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV2
            or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV3
            or CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)) return null;
        // All historical schemas use the original grammar and cache partition.
        string? admitted = schema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4 ? schema : null;
        return admitted == _creationSourceExecutionSchema ? this : new FileSystemCharacterSourceDataResolver(this, admitted, _karmaQualityPromptSchema);
    }

    // Explicit new-profile capability, not inferred from a quality name, saved Extra, or ambient XML.
    // The common context factory admits both captured declarations before using this clone.
    public FileSystemCharacterSourceDataResolver? ForKarmaQualityPrompts(string? schema)
        => schema is not (null or CharacterCreationKarmaQualityPrompts.SourceSchema) ? null
            : schema == _karmaQualityPromptSchema ? this
            : new FileSystemCharacterSourceDataResolver(this, _creationSourceExecutionSchema, schema);

    private readonly IContentOverlayCatalogService _overlays;
    private readonly Action<string>? _afterSourceBytesRead;
    private readonly bool _useStrongChangeIdentity;
    private SourceInputSnapshot? _lastSourceInputs;
    private readonly RetainedCharacterRuleSourceInputs? _retainedInputs;
    private RuleSourceAccounting? _ruleSourceAccounting;

    private FileSystemCharacterSourceDataResolver(RetainedCharacterRuleSourceInputs inputs)
        : this(new RetainedCatalogService(inputs)) => _retainedInputs = inputs;

    public FileSystemCharacterSourceDataResolver(IContentOverlayCatalogService overlays)
        : this(overlays, null, true)
    {
    }

    internal FileSystemCharacterSourceDataResolver(
        IContentOverlayCatalogService overlays,
        Action<string>? afterSourceBytesRead)
        : this(overlays, afterSourceBytesRead, true)
    {
    }

    internal FileSystemCharacterSourceDataResolver(
        IContentOverlayCatalogService overlays,
        Action<string>? afterSourceBytesRead,
        bool useStrongChangeIdentity)
    {
        _overlays = overlays ?? throw new ArgumentNullException(nameof(overlays));
        _afterSourceBytesRead = afterSourceBytesRead;
        _useStrongChangeIdentity = useStrongChangeIdentity;
    }

    internal SourceInputSnapshotDiagnostics? LastSourceInputSnapshotDiagnostics
        => Volatile.Read(ref _lastSourceInputs)?.Diagnostics();

    public bool TryCaptureRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
    {
        using var reads = CreateValidatedReadScope();
        return CaptureRuleSources(reads, characterXml, out capture);
    }

    private static bool CaptureRuleSources(ValidatedReadScope reads, string characterXml,
        out CharacterCreationRuleSourceCapture? capture, string? bindLegacyImportProfile = null)
    {
        capture = null;
        try
        {
            RetainedCharacterRuleSourceInputs retained;
            // Publication occurs outside this block: Dispose performs the live exit fence,
            // including a fresh catalog read and every input first observed by capture.
            using (var operation = new SynchronousOperationScope(reads))
            {
                if (operation.TryCreateContext(characterXml, captureBounded: true, bindLegacyImportProfile) is not SourceDataContext context)
                    return false;
                reads.ValidateOperationBoundary([context]);
                if (bindLegacyImportProfile is not null && reads.IsCompleteLiveSourceExport11202)
                    context.SourceInputs.ObserveCompleteSourcebookCapture11202();
                if (!context.TryCaptureInputs(characterXml, out var inputs) || inputs is null) return false;
                if (!context.SourceInputs.TrySelectCaptureInputs1266(inputs, out retained)) return false;
                reads.ValidateOperationBoundary([context]);
            }
            if (bindLegacyImportProfile == Chummer5aLegacyImportCompatibility.ProfileV3 && !retained.IsPortable) return false;
            if (bindLegacyImportProfile is not null) retained = retained.BindLegacyImport(bindLegacyImportProfile);
            if (!VerifyRetainedPolicy(retained)) return false;
            capture = new RuleSourceCapture(retained);
            reads.PortableCaptureValidation?.Remember(capture);
            return true;
        }
        catch (Exception error) when (IsCaptureRejection(error)) { return false; }
    }

    /// <summary>Restores a private archive, checking its integrity and recomputing the existing
    /// policy through a fresh retained-only resolver. The digest confers no write authority.</summary>
    public static bool TryRestoreRuleSourceCapture(ReadOnlySpan<byte> privateInputs, string integrityDigest,
        out CharacterCreationRuleSourceCapture? capture)
        => TryRestoreRuleSourceCapture(privateInputs, integrityDigest, null, out capture);

    // One owner/workspace/incarnation-bound recovery owns this preparation.
    // A verified portable archive is a closed byte recipe: cloning its private
    // input template avoids repeating decode/policy/dependency reconstruction,
    // not current character admission or execution. No capture, resolver,
    // accounting, selected XML or execution result is shared between imports.
    internal sealed class PreparedRuleSourceImports : IDisposable
    {
        internal const int MaximumEntries = 6;
        // Template file buffers cannot exceed their encoded archive sizes: at
        // most 32 MiB, plus format/count-bounded metadata and the existing 4 MiB
        // raw XML preparation. Do not retain duplicate encoded archive buffers.
        internal const int MaximumArchiveBytes = 32 * 1024 * 1024;
        private readonly object _sync = new();
        private readonly RetainedCharacterRuleSourceInputs.PreparedXmlScope4505 _xml = new();
        private readonly Dictionary<string, RetainedCharacterRuleSourceInputs> _archives = new(StringComparer.Ordinal);
        private int _archiveBytes;
        private bool _active = true;

        internal bool TryRestore(ReadOnlySpan<byte> bytes, string digest,
            out CharacterCreationRuleSourceCapture? capture)
        {
            capture = null;
            lock (_sync)
            {
                if (!_active || bytes.Length > RetainedCharacterRuleSourceInputs.MaximumArchiveBytes
                    || RetainedCharacterRuleSourceInputs.Digest(bytes) != digest) return false;
                try
                {
                    // Keep the exact native scope's owner/lifetime checks before
                    // and after preparation. A held source operation is not lent
                    // to the clone: its inputs, accounting and contexts stay fresh.
                    var checkNative = RetainedCharacterRuleSourceInputs.CaptureNativePlayInputPreparationCheck();
                    checkNative?.Invoke();
                    if (!_active) return false;
                    // Active observers must still see ordinary replay observations.
                    if (ActiveCurrentCatalogTrace.Value is not null || _compatibilityDiagnostics is not null)
                        return TryRestoreRuleSourceCapture(bytes, digest, _xml, out capture);
                    if (_archives.TryGetValue(digest, out var prepared))
                    {
                        // Deep-copy inputs before constructing ANY exposed object.
                        // Encode that clone once, compare this read exactly, and
                        // re-observe policy/dependencies before taking its bytes.
                        var detached = prepared.DetachForPreparedImport(_xml);
                        // Canonical import established the template's exact encoding.
                        // Compare THIS fresh read with the clone's complete canonical
                        // bytes before exposing it; a digest alone never permits reuse.
                        if (detached.MatchesCanonicalEncoding(bytes))
                        {
                            if (!TryRestoreImportedRuleSourceCapture(detached, out capture)) return false;
                            if (capture is RuleSourceCapture restored && restored.MatchesRestoredPortableExport(bytes, digest))
                            {
                                checkNative?.Invoke();
                                if (!_active) { capture = null; return false; }
                                return true;
                            }
                            capture = null;
                        }
                        // A mismatching template is not evidence about the new
                        // bytes. Keep their complete independent import below.
                    }
                    if (!TryRestoreRuleSourceCapture(bytes, digest, _xml, out capture)) return false;
                    checkNative?.Invoke();
                    if (!_active) { capture = null; return false; }
                    // Closed factory and restored portable witness only. Sourcebook
                    // envelopes, local or diagnostic-bearing archives, and
                    // extensible producers never qualify.
                    if (capture is RuleSourceCapture canonical
                        && canonical.MatchesRestoredPortableExport(bytes, digest)
                        && canonical.CompatibilityDiagnostics.Count == 0
                        && !_archives.ContainsKey(digest)
                        && _archives.Count < MaximumEntries
                        && bytes.Length <= MaximumArchiveBytes - _archiveBytes)
                    {
                        _archives.Add(digest, canonical.DetachPreparedInputs(_xml));
                        _archiveBytes += bytes.Length;
                    }
                    return true;
                }
                catch (Exception error) when (IsCaptureRejection(error))
                {
                    capture = null;
                    return false;
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _active = false;
                foreach (var archive in _archives.Values) archive.RetireOwnedOperationBytes3287();
                _archives.Clear();
                _archiveBytes = 0;
                _xml.Dispose();
            }
        }
    }

    // Only private workspace imports lend a parsing scope. Public/virtual captures
    // cannot supply one; every call still decodes, validates and verifies policy.
    internal static bool TryRestoreRuleSourceCapture(ReadOnlySpan<byte> privateInputs, string integrityDigest,
        RetainedCharacterRuleSourceInputs.PreparedXmlScope4505? preparedXmlScope,
        out CharacterCreationRuleSourceCapture? capture)
    {
        if (privateInputs.StartsWith(SourcebookEnvelope800))
            return RestoreSourcebooks800(privateInputs, integrityDigest, out capture);
        capture = null;
        try
        {
            var retained = RetainedCharacterRuleSourceInputs.Import(privateInputs, integrityDigest, preparedXmlScope,
                retainCanonicalEncoding: true);
            return TryRestoreImportedRuleSourceCapture(retained, out capture);
        }
        catch (Exception error) when (IsCaptureRejection(error)) { return false; }
    }

    // The private portable decoder already owns these fully validated inputs.
    // Every invocation still replays the policy and complete dependency recipe.
    private static bool TryRestoreImportedRuleSourceCapture(RetainedCharacterRuleSourceInputs retained,
        out CharacterCreationRuleSourceCapture? capture)
    {
        capture = null;
        try
        {
            if (!VerifyRetainedPolicy(retained)) return false;
            capture = new RuleSourceCapture(retained, restoredFromArchive: true);
            return true;
        }
        catch (Exception error) when (IsCaptureRejection(error)) { return false; }
    }

    private static bool IsCaptureRejection(Exception error)
        => error is IOException or UnauthorizedAccessException or XmlException or InvalidOperationException
            or ArgumentException or OverflowException;

    // TryCreateContextCore validates and selects the same explicit profile capability
    // from these retained bytes. No capability or source file is taken from the host.
    private static FileSystemCharacterSourceDataResolver CreateRetainedResolver(RetainedCharacterRuleSourceInputs inputs)
        => new(inputs);

    private static bool VerifyRetainedPolicy(RetainedCharacterRuleSourceInputs inputs)
    {
        var resolver = CreateRetainedResolver(inputs);
        using var reads = resolver.CreateValidatedReadScope();
        using var operation = reads.CreateOperationScope();
        if (operation.TryCreateContext(inputs.CharacterXml) is not SourceDataContext context
            || !context.MatchesRetainedSelection(inputs)
            || !context.TryResolveCreationEffectivePolicy(out var policy)
            || policy?.PolicyDigest != inputs.PolicyDigest) return false;
        // Re-observe the complete capture recipe, not just the policy subset. Extra,
        // missing or invented inventories/existence entries cannot enter new archives.
        if (!(inputs.IsPortable || inputs.CompatibilityProfile is not null
            || inputs.DependencyRecipe1244 != RetainedCharacterRuleSourceInputs.LegacyDependencyRecipe1244)) return true;
        return context.TryVerifyRetainedInputs(inputs);
    }

    private sealed partial class RuleSourceCapture : CharacterCreationRuleSourceCapture
    {
        private readonly RetainedCharacterRuleSourceInputs _inputs;
        // This concrete capture owns immutable retained inputs. Preserve their exact
        // bounded encoding once; every caller still receives a detached archive.
        private readonly byte[] _privateInputs;
        private readonly bool _restoredFromArchive;
        public RuleSourceCapture(RetainedCharacterRuleSourceInputs inputs, bool restoredFromArchive = false)
        {
            _inputs = inputs;
            _restoredFromArchive = restoredFromArchive;
            _privateInputs = inputs.TakeOwnedCanonicalEncoding();
            IntegrityDigest = RetainedCharacterRuleSourceInputs.Digest(_privateInputs);
            RequiredPackageSetDigest = inputs.ComputeRequiredPackageSetDigest();
        }
        public override string IntegrityDigest { get; }
        public override string EffectivePolicyDigest => _inputs.PolicyDigest;
        public override byte[] ExportPrivateInputs() => _privateInputs.ToArray();
        internal RetainedCharacterRuleSourceInputs DetachPreparedInputs(RetainedCharacterRuleSourceInputs.PreparedXmlScope4505 prepared)
            => _inputs.DetachForPreparedImport(prepared);
        internal bool HasIntactPrivateInputs()
            => RetainedCharacterRuleSourceInputs.Digest(_privateInputs) == IntegrityDigest;
        internal override string ComputePrivateInputsDigest() => "sha256:" + Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(_privateInputs));
        public override ICharacterSourceDataResolver CreateReplayResolver() => CreateRetainedResolver(_inputs);
        public override bool MatchesOriginalCharacter(string characterXml) => characterXml == _inputs.CharacterXml;
        public override CharacterCreationRuleSourceResolution? CreateExecutionResolution()
            => CanCreateCompatibilityExecution ? new RuleSourceAccounting(_inputs, IntegrityDigest) : null;
        public override CharacterCreationRuleSourceResolution? CreateExecutionResolution(string? schema)
            => !CanCreateCompatibilityExecution ? null
                : schema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                ? new RuleSourceAccounting(_inputs, IntegrityDigest, sourceExecutionSchema: schema)
                : base.CreateExecutionResolution(schema);
        public override string ToString() => nameof(CharacterCreationRuleSourceCapture);
    }

    // Opt-in accounting is local to one retained reconstruction. The ordinary
    // resolver and merger keep their historical behavior and cache identities.
    private sealed partial class RuleSourceAccounting : CharacterCreationRuleSourceResolution
    {
        private readonly RetainedCharacterRuleSourceInputs inputs;
        private readonly string captureDigest;
        private readonly FileSystemCharacterSourceDataResolver resolver;
        private readonly Dictionary<string, ProfileFileAccounting> files = new(StringComparer.Ordinal);
        private int observedTargets;

        internal RuleSourceAccounting(RetainedCharacterRuleSourceInputs inputs, string captureDigest, bool sourcebooks800 = false, string? sourceExecutionSchema = null)
        {
            this.inputs = inputs;
            // Keep the originating capture identity, including any admitted carrier envelope.
            this.captureDigest = captureDigest;
            sourcebookSelection800 = sourcebooks800;
            resolver = new FileSystemCharacterSourceDataResolver(new FileSystemCharacterSourceDataResolver(inputs), sourceExecutionSchema, null);
            resolver._ruleSourceAccounting = this;
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public override ICharacterSourceDataResolver Resolver
        {
            get { currentInterpretationLocked = true; return resolver; }
        }

        internal ProfileFileAccounting BeginFile(string path, string prefix, XElement root)
        {
            // Reconstructing the same immutable profile again replaces its trace;
            // call counts are not semantics and must not affect replay identities.
            int order = files.TryGetValue(path, out var previous) ? previous.Order : files.Count;
            var result = new ProfileFileAccounting(root, prefix, order, Charge, allowLegacyAccounting: !CurrentSourceSemantics)
            { IncludeAdditionalSkillCaps = captureCompleteSkillCaps };
            files[path] = result;
            return result;
        }

        private void Charge(int count)
        {
            observedTargets = checked(observedTargets + Math.Max(1, count));
            if (observedTargets > RetainedCharacterRuleSourceInputs.MaximumObservations)
                throw RetainedCharacterRuleSourceInputs.Rejected();
        }

    }

    private sealed partial class ProfileFileAccounting
    {
        internal sealed record Operation(int Order, string Kind, string Target, string[] Before, string[] After,
            string? BeforeValue = null, string? AfterValue = null);
        private readonly HashSet<XElement> unhandled;
        private readonly List<Operation> operations = [];
        private readonly bool amend;
        private readonly HashSet<XElement> unhandledTextOwners;
        private readonly Action<int> charge;
        internal int Order { get; }
        internal IReadOnlyList<Operation> Operations => operations;
        internal bool Accounted => amend && unhandledTextOwners.Count == 0 && unhandled.Count == 0 && operations.Count > 0;

        internal ProfileFileAccounting(XElement root, string prefix, int order, Action<int> charge,
            bool allowLegacyAccounting = true)
        {
            this.charge = charge;
            Order = order;
            // A versioned interpretation cannot mint an old unversioned cap receipt.
            amend = prefix == "amend_" && allowLegacyAccounting;
            unhandled = root.DescendantsAndSelf().ToHashSet();
            // Handling a structural element does not consume its direct text,
            // even when it has no children. Keep each text owner's provenance.
            unhandledTextOwners = unhandled.Where(node => node.Nodes().OfType<XText>()
                .Any(text => !string.IsNullOrWhiteSpace(text.Value))).ToHashSet();
            if (amend)
            {
                unhandled.Remove(root);
                foreach (var container in root.Elements("settings")) unhandled.Remove(container);
            }
        }

        internal void Selected(XElement entry, bool matches, bool exact)
        {
            if (!amend || !exact) return;
            if (!matches)
            {
                // The existing parser actually evaluated this selector. Unknown
                // content under a proven nonmatching profile cannot affect it.
                foreach (var node in entry.DescendantsAndSelf())
                {
                    unhandled.Remove(node);
                    unhandledTextOwners.Remove(node);
                }
                charge(1);
                operations.Add(new(operations.Count, "selector-no-match", "setting", [NodeDigest(entry)], []));
                return;
            }
            if (ReadOperation(entry) is "" or "RECURSE"
                && entry.Attributes().All(attribute => attribute.Name == "amendoperation")) unhandled.Remove(entry);
            // ID is an actual selector in AmendmentMatchesTarget, and immutable
            // identity is checked after every mutation by ValidateSelection.
            if (entry.Element("id") is { HasElements: false, HasAttributes: false } id
                && Guid.TryParse(id.Value.Trim(), out _))
            {
                unhandled.Remove(id);
                unhandledTextOwners.Remove(id);
            }
        }

        internal int BeginEntry(string prefix, XElement entry, XElement? target)
        {
            charge(1);
            int index = operations.Count;
            operations.Add(new(index, prefix + ReadOperation(entry), "setting",
                target is null ? [] : [NodeDigest(target)], []));
            return index;
        }

        internal void EndEntry(int? index, XElement? target)
        {
            if (index is null) return;
            charge(1);
            operations[index.Value] = operations[index.Value] with { After = target is null ? [] : [NodeDigest(target)] };
        }

        internal IDisposable Observe(XElement parent, XElement amendment, string operation, IReadOnlyList<XElement> candidates)
        {
            charge(candidates.Count);
            int index = operations.Count;
            string target = string.Join('/', parent.AncestorsAndSelf().Reverse().Select(node => node.Name.LocalName))
                + "/" + amendment.Name.LocalName;
            if (target.Length > RetainedCharacterRuleSourceInputs.MaximumTextBytes) throw RetainedCharacterRuleSourceInputs.Rejected();
            var before = candidates.Select(NodeDigest).ToArray();
            string? beforeValue = candidates.Count == 1 ? Scalar(candidates[0]) : null;
            operations.Add(new(index, operation, target, before, [], beforeValue));
            return new Observation(() =>
            {
                var after = parent.Elements(amendment.Name).ToArray();
                charge(after.Length);
                operations[index] = new(index, operation, target, before, after.Select(NodeDigest).ToArray(),
                    beforeValue, after.Length == 1 ? Scalar(after[0]) : null);
                // Exact replacements are routed to the existing skill-cap parser
                // and must match its completed canonical skill scopes.
                if (parent.Name == "setting" && operation == "REPLACE" && candidates.Count == 1 && after.Length == 1
                    && !amendment.HasElements && !after[0].HasElements && !after[0].HasAttributes
                    && amendment.Attributes().All(attribute => attribute.Name == "amendoperation")
                    && ConsumeSkillCap(amendment.Name))
                {
                    unhandled.Remove(amendment);
                    unhandledTextOwners.Remove(amendment);
                }
            });
        }

        private static string NodeDigest(XElement node)
            => CharacterCreationFinalizationDigest.Compute(node.ToString(SaveOptions.DisableFormatting));

        private static string? Scalar(XElement node)
            => !node.HasElements && node.Value.Length <= 64 ? node.Value : null;

        private sealed class Observation(Action complete) : IDisposable
        {
            public void Dispose() => complete();
        }
    }

    private sealed class RetainedCatalogService(RetainedCharacterRuleSourceInputs inputs) : IContentOverlayCatalogService
    {
        public ContentOverlayCatalog GetCatalog() => inputs.Catalog;
        public IReadOnlyList<string> GetDataDirectories() => throw RetainedCharacterRuleSourceInputs.Rejected();
        public IReadOnlyList<string> GetLanguageDirectories() => throw RetainedCharacterRuleSourceInputs.Rejected();
        public string ResolveDataFile(string fileName) => throw RetainedCharacterRuleSourceInputs.Rejected();
    }

    public ICharacterSourceDataResolverOperationScope CreateOperationScope()
    {
        if (_currentEvaluationReads2764 is not { } reads) return new OperationScope(this);
        if (_currentEvaluationThread2764 != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Retained evaluations must remain synchronous.");
        // Each nested operation still re-admits its exact context and checks its
        // exit boundary. Only the retained issuer can install these private reads.
        return reads.CreateOperationScope();
    }

    private sealed class OperationScope(FileSystemCharacterSourceDataResolver resolver)
        : ICharacterSourceDataResolverOperationScope, ICharacterCreationRuleSourceCapture,
          ICharacterCreationRetainedSheetScopeFactory8573, ICharacterSourceDataResolverOperationScopeFactory,
          ICharacterRetainedSettingsExportSource
    {
        private readonly ValidatedReadScope _reads = new(resolver);
        internal ValidatedReadScope CaptureReads => _reads;
        // Explicit synchronous composition only: ordinary callers keep their
        // per-method fences. The nested scope owns the existing entry/exit
        // validation and must finish before this request's reads are disposed.
        public ICharacterSourceDataResolverOperationScope CreateOperationScope()
            => _reads.CreateOperationScope();

        public ICharacterSourceDataResolverOperationScope? CreateRetainedCreationSheetScope8573()
            => _reads.IsRetainedCreationSheetScope8573() ? _reads.CreateOperationScope() : null;

        public ICharacterSourceDataResolver? ForCreationSourceExecution(string? schema)
        {
            var selected = _reads.ForCreationSourceExecution(schema);
            return ReferenceEquals(selected, _reads) ? this : selected;
        }

        public ICharacterSourceDataResolver ForCompleteSourceExport()
            => _reads.ForCompleteSourceExport();

        public bool IsLiveSource => _reads.IsLiveSource;

        public ICharacterSourceDataContext? TryCreateContext(string characterXml) => _reads.TryCreateContext(characterXml);
        public bool TryCaptureRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
            => _reads.TryCaptureRuleSources(characterXml, out capture);
        public bool TryCaptureChummer5aRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture,
            out IReadOnlyList<RulePackResolutionDiagnostic> diagnostics)
            => _reads.TryCaptureChummer5aRuleSources(characterXml, out capture, out diagnostics);
        public bool TryCaptureChummer5aRuleSources(string characterXml, string compatibilityProfile,
            out CharacterCreationRuleSourceCapture? capture, out IReadOnlyList<RulePackResolutionDiagnostic> diagnostics)
            => _reads.TryCaptureChummer5aRuleSources(characterXml, compatibilityProfile, out capture, out diagnostics);

        public bool TryCaptureSourcebookRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
            => _reads.TryCaptureSourcebookRuleSources(characterXml, out capture);
        public bool TryCaptureVehicleCompletionRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
            => _reads.TryCaptureVehicleCompletionRuleSources(characterXml, out capture);
        public void Dispose() => _reads.Dispose();
    }

    /// <summary>
    /// Retains private source parsing/projections for one bounded owner request.
    /// Every context request freshly admits the complete catalog and observed
    /// bytes/membership; drift poisons that entry until disposal. This is not an
    /// owner lease, domain-result cache or authorization, and holds no ambient
    /// source scope across awaits. Callers must reacquire their own authority and
    /// evaluate domain rules on every read. Never share between owners or requests.
    /// </summary>
    public ValidatedReadScope CreateValidatedReadScope() => new(this);

    public sealed partial class ValidatedReadScope : ICharacterSourceDataResolver,
        ICharacterSourceDataResolverOperationScopeFactory, ICharacterCreationRuleSourceCapture,
        ICharacterRetainedSettingsExportSource, IDisposable
    {
        private readonly FileSystemCharacterSourceDataResolver resolver;
        private readonly object _sync = new();
        private readonly Dictionary<(string CharacterXml, bool LiteralFilters), SourceDataContext> _contexts = new();
        private bool _disposed;

        internal ValidatedReadScope(FileSystemCharacterSourceDataResolver resolver) => this.resolver = resolver;

        internal PortableCaptureValidation? PortableCaptureValidation { get; set; }
        internal bool IsCurrentPortableCaptureValidation(PortableCaptureValidation validation)
            => !_disposed && ReferenceEquals(PortableCaptureValidation, validation);

        internal bool IsCompleteLiveSourceExport11202
            => resolver._retainedInputs is null && resolver._standaloneSettingsExport5691;

        internal bool IsRetainedCreationSheetScope8573()
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return resolver._retainedInputs is not null
                    && resolver._ruleSourceAccounting is { CurrentSourceSemantics: false };
            }
        }

        public ICharacterSourceDataResolver? ForCreationSourceExecution(string? schema)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var selected = resolver.ForCreationSourceExecution(schema);
            return ReferenceEquals(selected, resolver) ? this : selected;
        }

        public ICharacterSourceDataResolver ForCompleteSourceExport()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return resolver.ForCompleteSourceExport();
        }

        public bool IsLiveSource
        {
            get { ObjectDisposedException.ThrowIf(_disposed, this); return resolver.IsLiveSource; }
        }

        /// <summary>
        /// Bounds source reuse to one synchronous evaluation on the calling thread.
        /// Each context enters through fresh validation; disposal validates every
        /// admitted context again and throws on drift before the caller can publish
        /// its result. Unused contexts retain their independent source selections.
        /// Never hold this operation across an await.
        /// </summary>
        public ICharacterSourceDataResolverOperationScope CreateOperationScope() => new SynchronousOperationScope(this);

        internal void ValidateOperationBoundary(IEnumerable<ICharacterSourceDataContext> contexts)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                ContentOverlayCatalog catalog = FreezeContentOverlayCatalog(resolver._overlays.GetCatalog());
                ObjectDisposedException.ThrowIf(_disposed, this);
                bool admitted = true;
                foreach (SourceDataContext context in contexts.Cast<SourceDataContext>())
                    admitted &= context.TryAdmitReuse(catalog);
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!admitted)
                    throw new IOException("Source inputs changed during the synchronous operation.");
            }
        }

        public bool TryCaptureRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
            => CaptureRuleSources(this, characterXml, out capture);

        public bool TryCaptureChummer5aRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture,
            out IReadOnlyList<RulePackResolutionDiagnostic> diagnostics)
            => CaptureChummer5aRuleSources(this, characterXml, out capture, out diagnostics,
                resolver._retainedInputs?.CompatibilityProfile ?? Chummer5aLegacyImportCompatibility.ProfileV1);

        public bool TryCaptureChummer5aRuleSources(string characterXml, string compatibilityProfile,
            out CharacterCreationRuleSourceCapture? capture, out IReadOnlyList<RulePackResolutionDiagnostic> diagnostics)
            => CaptureChummer5aRuleSources(this, characterXml, out capture, out diagnostics, compatibilityProfile);

        public bool TryCaptureSourcebookRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
            => CaptureSourcebookRuleSources800(this, characterXml, out capture);
        public bool TryCaptureVehicleCompletionRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
            => CaptureSourcebookRuleSources800(this, characterXml, out capture, includeVehicles: true);

        public ICharacterSourceDataContext? TryCreateContext(string characterXml) => TryCreateContext(characterXml, false);

        internal ICharacterSourceDataContext? TryCreateContext(string characterXml, bool captureBounded, string? compatibilityProfile = null)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (string.IsNullOrWhiteSpace(characterXml))
                    return null;
                try
                {
                    // A previously frozen context cannot observe replacement
                    // catalog roots. Re-read and freeze the complete graph even
                    // when the XML and every previously observed file match.
                    ContentOverlayCatalog catalog = FreezeContentOverlayCatalog(resolver._overlays.GetCatalog());
                    if (captureBounded)
                    {
                        RetainedCharacterRuleSourceInputs.ValidateCatalog(catalog);
                        RetainedCharacterRuleSourceInputs.ValidateCharacter(characterXml);
                    }
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    bool literalFilters = (resolver._retainedInputs?.CompatibilityProfile ?? compatibilityProfile)
                        == Chummer5aLegacyImportCompatibility.ProfileV3;
                    var key = (characterXml, literalFilters);
                    if (_contexts.TryGetValue(key, out SourceDataContext? existing))
                    {
                        // Keep drifted entries poisoned for the rest of this
                        // scope; eviction/recreation would permit ABA revival.
                        if (captureBounded) existing.SourceInputs.EnableCaptureBounds();
                        bool admitted = existing.TryAdmitReuse(catalog);
                        ObjectDisposedException.ThrowIf(_disposed, this);
                        return admitted ? existing : null;
                    }

                    SourceDataContext? created = resolver.TryCreateContextCore(characterXml, catalog, captureBounded,
                        literalFilterProfile: literalFilters ? Chummer5aLegacyImportCompatibility.ProfileV3 : null);
                    // Monitor is reentrant: a catalog/source-read callback can
                    // dispose this scope while this same thread owns the lock.
                    // Never repopulate the map or return success after that.
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    if (created is null || !created.TryAdmitReuse(catalog))
                        return null;
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    _contexts.Add(key, created);
                    return created;
                }
                catch (Exception exception) when (exception is not ObjectDisposedException
                                                  && exception is (IOException
                                                  or UnauthorizedAccessException
                                                  or XmlException
                                                  or InvalidOperationException))
                {
                    // Failed construction is never memoized as a reusable
                    // context. A subsequent request still performs admission.
                    return null;
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _disposed = true;
                DisposeSourcebookVerification5778();
                foreach (SourceDataContext context in _contexts.Values)
                    context.RetireLifestylesAuthoritySnapshot();
                _contexts.Clear();
            }
        }
    }

    private sealed class SynchronousOperationScope : ICharacterSourceDataResolverOperationScope, ICharacterCreationRuleSourceCapture,
        ICharacterCreationRetainedSheetScope8573, ICharacterRetainedSettingsExportSource
    {
        private readonly ValidatedReadScope _reads;
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private readonly Dictionary<SourceInputSnapshot, SourceDataContext> _contexts = new();
        private SynchronousOperationScope? _previous;
        private bool _disposed;

        public SynchronousOperationScope(ValidatedReadScope reads)
        {
            _reads = reads;
            // No source snapshot is admitted until TryCreateContext validates its
            // complete observed inputs. Check the owner lifetime and catalog now;
            // failed entry must not disturb an enclosing ambient operation.
            _reads.ValidateOperationBoundary([]);
            _previous = _activeSynchronousOperation;
            _activeSynchronousOperation = this;
        }

        public ICharacterSourceDataResolver? ForCreationSourceExecution(string? schema)
        {
            VerifyThread();
            ObjectDisposedException.ThrowIf(_disposed, this);
            var selected = _reads.ForCreationSourceExecution(schema);
            return ReferenceEquals(selected, _reads) ? this : selected;
        }

        public ICharacterSourceDataResolver ForCompleteSourceExport()
        {
            VerifyThread();
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _reads.ForCompleteSourceExport();
        }

        public bool IsLiveSource
        {
            get
            {
                VerifyThread();
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _reads.IsLiveSource;
            }
        }

        public bool Contains(SourceInputSnapshot inputs) => !_disposed && _contexts.ContainsKey(inputs);

        public bool IsRetainedCreationSheetScope8573()
        {
            VerifyThread();
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _reads.IsRetainedCreationSheetScope8573();
        }

        public bool TryCaptureChummer5aRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture,
            out IReadOnlyList<RulePackResolutionDiagnostic> diagnostics)
        {
            capture = null;
            diagnostics = [];
            try
            {
                VerifyThread();
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (TryCreateContext(characterXml, captureBounded: true) is null)
                { diagnostics = CaptureDiagnostics(null, []); return false; }
                return _reads.TryCaptureChummer5aRuleSources(characterXml, out capture, out diagnostics);
            }
            catch (Exception error) when (IsCaptureRejection(error))
            { diagnostics = CaptureDiagnostics(null, []); return false; }
        }

        public bool TryCaptureChummer5aRuleSources(string characterXml, string compatibilityProfile,
            out CharacterCreationRuleSourceCapture? capture,
            out IReadOnlyList<RulePackResolutionDiagnostic> diagnostics)
        {
            capture = null;
            diagnostics = [];
            try
            {
                VerifyThread();
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (TryCreateContext(characterXml, captureBounded: true, compatibilityProfile) is null)
                { diagnostics = CaptureDiagnostics(null, []); return false; }
                return _reads.TryCaptureChummer5aRuleSources(characterXml, compatibilityProfile, out capture, out diagnostics);
            }
            catch (Exception error) when (IsCaptureRejection(error))
            { diagnostics = CaptureDiagnostics(null, []); return false; }
        }

        public bool TryCaptureRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
        {
            capture = null;
            try
            {
                VerifyThread();
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (TryCreateContext(characterXml, captureBounded: true) is null) return false;
                return _reads.TryCaptureRuleSources(characterXml, out capture);
            }
            catch (Exception error) when (IsCaptureRejection(error)) { return false; }
        }

        public bool TryCaptureVehicleCompletionRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
        {
            capture = null;
            try
            {
                VerifyThread();
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (TryCreateContext(characterXml, captureBounded: true) is null) return false;
                return _reads.TryCaptureVehicleCompletionRuleSources(characterXml, out capture);
            }
            catch (Exception error) when (IsCaptureRejection(error)) { return false; }
        }

        public bool TryCaptureSourcebookRuleSources(string characterXml, out CharacterCreationRuleSourceCapture? capture)
        {
            capture = null;
            try
            {
                VerifyThread();
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (TryCreateContext(characterXml, captureBounded: true) is null) return false;
                return _reads.TryCaptureSourcebookRuleSources(characterXml, out capture);
            }
            catch (Exception error) when (IsCaptureRejection(error)) { return false; }
        }

        public ICharacterSourceDataContext? TryCreateContext(string characterXml) => TryCreateContext(characterXml, false);

        internal ICharacterSourceDataContext? TryCreateContext(string characterXml, bool captureBounded, string? compatibilityProfile = null)
        {
            VerifyThread();
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Deliberately keep explicit nested reuse admission: callers can have
            // changed sources since their last context request, even on this thread.
            ICharacterSourceDataContext? context = _reads.TryCreateContext(characterXml, captureBounded, compatibilityProfile);
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (context is SourceDataContext source)
                _contexts[source.SourceInputs] = source;
            return context;
        }

        public void Dispose()
        {
            VerifyThread();
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (!ReferenceEquals(_activeSynchronousOperation, this))
                    throw new InvalidOperationException("Source operations must be disposed in nesting order.");
                // Includes inputs first observed during evaluation, and rejects an
                // already-poisoned entry even if the filesystem has returned to A.
                _reads.ValidateOperationBoundary(_contexts.Values);
            }
            finally
            {
                _contexts.Clear();
                _activeSynchronousOperation = _previous;
                _previous = null;
            }
        }

        private void VerifyThread()
        {
            if (Environment.CurrentManagedThreadId != _threadId)
                throw new InvalidOperationException("Source operations must remain on their synchronous calling thread.");
        }
    }

    public ICharacterSourceDataContext? TryCreateContext(string characterXml)
        => TryCreateContextCore(characterXml, null);

    private SourceDataContext? TryCreateContextCore(string characterXml, ContentOverlayCatalog? admittedCatalog,
        bool captureBounded = false, NativeCreationBootstrapSelection? bootstrap = null, string? literalFilterProfile = null)
    {
        if (string.IsNullOrWhiteSpace(characterXml)
            || (_compiledGraphXml is { } compiled
                ? captureBounded || characterXml != compiled
                : _retainedInputs is not null && characterXml != _retainedInputs.CharacterXml))
        {
            return null;
        }

        var sourceInputs = new SourceInputSnapshot(
            _afterSourceBytesRead,
            _useStrongChangeIdentity, captureBounded, _retainedInputs, literalFilterProfile)
            { Accounting = characterXml == _retainedInputs?.CharacterXml || characterXml == _compiledGraphXml
                ? _ruleSourceAccounting : null, Sourcebooks800 = _sourcebooks800, CreationSourceExecutionSchema = _creationSourceExecutionSchema };
        using IDisposable sourceInputScope = sourceInputs.Enter();
        try
        {
            if (captureBounded || _retainedInputs is not null)
                RetainedCharacterRuleSourceInputs.ValidateCharacter(characterXml);
            XDocument characterDocument = XDocument.Parse(characterXml, LoadOptions.None);
            XElement? character = characterDocument.Root;
            if (character is null || !string.Equals(character.Name.LocalName, "character", StringComparison.Ordinal))
            {
                return null;
            }

            ContentOverlayCatalog catalog = admittedCatalog ?? FreezeContentOverlayCatalog(_overlays.GetCatalog());
            if (captureBounded || _retainedInputs is not null) RetainedCharacterRuleSourceInputs.ValidateCatalog(catalog);
            sourceInputs.BindCatalog(catalog);
            string settingsKey = ReadValue(character, "settings");
            string settingsFile = CharacterCreationBootstrapProfiles.SettingsSourceFile(settingsKey);
            XDocument? settingsDocument;
            string settingsInputsDigest;
            XElement settings;
            if (!Guid.TryParse(settingsKey, out _))
            {
                // A filename selects a separate namespace, never a catalog row,
                // display name or native preset. Preserve the original empty GUID.
                if (character.Elements("settings").ToArray() is not [var selectedFile]
                    || selectedFile.HasAttributes || selectedFile.HasElements || selectedFile.Value != settingsKey) return null;
                if (!TryLoadStandaloneSettings5691(sourceInputs, catalog, settingsKey,
                        out settingsDocument, out settingsInputsDigest)) return null;
                settings = settingsDocument!.Root!.Element("settings")!.Element("setting")!;
            }
            else
            {
                if (!TryLoadEffectiveDocument(catalog, settingsFile, out settingsDocument)
                    || settingsDocument?.Root is null
                    || !TryComputeEffectiveInputDigest(catalog, settingsFile, out settingsInputsDigest)) return null;
                XElement[] settingsMatches = settingsDocument.Root.Element("settings")?.Elements("setting")
                    .Where(candidate => string.Equals(ReadValue(candidate, "id"), settingsKey, StringComparison.OrdinalIgnoreCase))
                    .Take(2).ToArray() ?? [];
                if (settingsMatches.Length != 1) return null;
                settings = settingsMatches[0];
            }

            if (!TryResolveProfileDirectories(settings, catalog, out CustomDirectory[] enabledDirectories)
                || !TryValidateNativeCreationPackage(character, settingsKey, settings, enabledDirectories))
            {
                return null;
            }

            if (bootstrap is not null && !bootstrap.TrySeed(characterDocument, settingsKey, enabledDirectories, out characterXml))
                return null;
            string[] savedDirectoryNames = character
                .Element("customdatadirectorynames")?
                .Elements("directoryname")
                .Select(node => node.Value.Trim())
                .Where(value => !string.IsNullOrEmpty(value))
                .ToArray()
                ?? [];
            if (!savedDirectoryNames.SequenceEqual(
                    enabledDirectories.Select(directory => directory.Name),
                    StringComparer.Ordinal))
            {
                return null;
            }

            if (!TryResolveSelectedSettings(sourceInputs, settingsDocument, settingsFile, settingsKey,
                    enabledDirectories, ref settings, ref settingsInputsDigest))
                return null;

            if (!TrySelectKarmaQualityPromptResolver2742(character, settingsKey, settings, out var selectedResolver))
                return null;
            // Keep the existing snapshot, read fences and accounting lifetime. The
            // scoped clone preserves overlays, callbacks, sourcebooks and retained inputs.
            sourceInputs.KarmaQualityPromptSchema = selectedResolver!._karmaQualityPromptSchema;

            string[] enabledSourcebooks = settings
                .Element("books")?
                .Elements("book")
                .Select(node => node.Value.Trim())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
                ?? [];
            ResolveLifeModuleBudgetAuthority(
                settings,
                out string profileBuildMethod,
                out int? profileBuildPoints,
                out string[] lifeModuleBudgetBlockers);
            ResolveCreationPrerequisiteProfileAuthority(
                settings,
                out string prerequisiteBuildMethod,
                out int? creationKarmaTotal,
                out string[] priorityArray,
                out string priorityTable,
                out int? sumToTenTarget,
                out string[] prerequisiteProfileBlockers);
            ResolveCreationResourcesProfileAuthority(
                settings,
                out decimal? creationKarmaToNuyenRate,
                out int? creationMaximumKarmaInvestment,
                out decimal? creationNuyenCarryover,
                out int? creationMaximumAvailability,
                out bool? creationUnrestrictedNuyen,
                out string[] creationResourcesProfileBlockers);
            ResolveCreationAttributeProfileAuthority(
                settings,
                out int? maxNumberMaxAttributesCreate,
                out int? karmaAttribute,
                out bool? alternateMetatypeAttributeKarma,
                out bool? reverseAttributePriorityOrder,
                out string[] attributeProfileBlockers);
            prerequisiteProfileBlockers = prerequisiteProfileBlockers
                .Concat(attributeProfileBlockers)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            ResolveMetatypeProfileAuthority(
                settings,
                out int? metatypeKarmaMultiplier,
                out int? minimumInitiativeDice,
                out bool? droneMods,
                out string[] metatypeProfileBlockers);
            string boundProfileInputsDigest = BindSelectedProfile(settingsInputsDigest, settingsKey);
            if (!TryComputeSelectedCustomDataInputsDigest(
                    enabledDirectories,
                    out string selectedCustomDataInputsDigest))
            {
                return null;
            }
            _ = TryComputeRawBaseFileDigest(
                catalog,
                "metatypes.xml",
                out string rawMetatypesXmlDigest);
            _ = TryComputeEffectiveInputDigest(
                catalog,
                "metatypes.xml",
                out string effectiveMetatypesInputsDigest);
            _ = TryComputeRawBaseFileDigest(
                catalog,
                "priorities.xml",
                out string rawPrioritiesXmlDigest);
            _ = TryComputeEffectiveInputDigest(
                catalog,
                "priorities.xml",
                out string effectivePrioritiesInputsDigest);
            _ = TryComputeSelectedPriorityCustomDataInputsDigest(
                enabledDirectories,
                out string selectedPriorityCustomDataInputsDigest);
            _ = TryComputeRawBaseFileDigest(
                catalog,
                "skills.xml",
                out string rawSkillsXmlDigest);
            _ = TryComputeEffectiveInputDigest(
                catalog,
                "skills.xml",
                out string effectiveSkillsInputsDigest);

            int? maximumNuyenDecimals = TryReadMaximumNuyenDecimals(settings, out int resolvedDecimals)
                ? resolvedDecimals
                : null;
            int? joinGroupKarma = TryReadNonNegativeInt(settings, "karmajoingroup", out int resolvedJoinGroupKarma)
                ? resolvedJoinGroupKarma
                : null;
            int? leaveGroupKarma = TryReadNonNegativeInt(settings, "karmaleavegroup", out int resolvedLeaveGroupKarma)
                ? resolvedLeaveGroupKarma
                : null;
            decimal? workingForPeopleRate = TryReadPositiveDecimal(
                settings,
                "nuyenperbpwftp",
                out decimal resolvedWorkingForPeopleRate)
                ? resolvedWorkingForPeopleRate
                : null;
            decimal? workingForManRate = TryReadPositiveDecimal(
                settings,
                "nuyenperbpwftm",
                out decimal resolvedWorkingForManRate)
                ? resolvedWorkingForManRate
                : null;
            int? essenceDecimals = TryReadDecimalPlaces(
                ReadValue(settings, "essenceformat"),
                out int resolvedEssenceDecimals)
                ? resolvedEssenceDecimals
                : null;
            bool doNotRoundEssenceInternally = ParseBool(ReadValue(settings, "donotroundessenceinternally"));
            string essenceModifierPostExpression = ReadValue(settings, "essencemodifierpostexpression");
            if (string.IsNullOrWhiteSpace(essenceModifierPostExpression))
            {
                essenceModifierPostExpression = "{Modifier}";
            }
            int? karmaActiveSpecialization = TryReadKarmaCost(
                    settings,
                    "karmaspecialization",
                    out int resolvedActiveSpecialization)
                && resolvedActiveSpecialization <= CharacterCareerSkillSpecializationRules.MaximumSettingCost
                    ? resolvedActiveSpecialization
                    : null;
            int? karmaKnowledgeSpecialization = TryReadKarmaCost(
                    settings,
                    "karmaknospecialization",
                    out int resolvedKnowledgeSpecialization)
                && resolvedKnowledgeSpecialization <= CharacterCareerSkillSpecializationRules.MaximumSettingCost
                    ? resolvedKnowledgeSpecialization
                    : null;
            XElement[] breakGroupNodes = settings.Elements("specializationsbreakskillgroups").Take(2).ToArray();
            bool? specializationsBreakSkillGroups = breakGroupNodes.Length == 0
                ? true
                : breakGroupNodes.Length == 1
                    && TryParseStrictBoolElement(breakGroupNodes[0], out bool resolvedBreakGroups)
                        ? resolvedBreakGroups
                        : null;
            string specializationRuleState = string.Join('\0',
                settingsKey,
                karmaActiveSpecialization?.ToString(CultureInfo.InvariantCulture) ?? "invalid",
                karmaKnowledgeSpecialization?.ToString(CultureInfo.InvariantCulture) ?? "invalid",
                specializationsBreakSkillGroups?.ToString(CultureInfo.InvariantCulture) ?? "invalid",
                boundProfileInputsDigest);

            XElement[] awarenessNodes = settings.Elements("usecalculatedpublicawareness").Take(2).ToArray();
            bool? useCalculatedPublicAwareness = awarenessNodes.Length == 1
                && TryParseStrictBoolElement(awarenessNodes[0], out bool resolvedAwareness)
                    ? resolvedAwareness : null;
            string reputationRuleState = string.Join('\0',
                settingsKey,
                useCalculatedPublicAwareness?.ToString(CultureInfo.InvariantCulture) ?? "invalid",
                boundProfileInputsDigest);

            var context = new SourceDataContext(
                catalog,
                _overlays,
                sourceInputs,
                new XElement(character),
                CharacterCreationSkillsDigest.ComputeUtf8(characterXml),
                enabledDirectories,
                enabledSourcebooks,
                settingsKey,
                boundProfileInputsDigest,
                selectedCustomDataInputsDigest,
                rawMetatypesXmlDigest,
                effectiveMetatypesInputsDigest,
                rawPrioritiesXmlDigest,
                effectivePrioritiesInputsDigest,
                selectedPriorityCustomDataInputsDigest,
                rawSkillsXmlDigest,
                effectiveSkillsInputsDigest,
                profileBuildMethod,
                profileBuildPoints,
                lifeModuleBudgetBlockers,
                prerequisiteBuildMethod,
                creationKarmaTotal,
                priorityArray,
                priorityTable,
                sumToTenTarget,
                prerequisiteProfileBlockers,
                creationKarmaToNuyenRate,
                creationMaximumKarmaInvestment,
                creationNuyenCarryover,
                creationMaximumAvailability,
                creationUnrestrictedNuyen,
                creationResourcesProfileBlockers,
                maxNumberMaxAttributesCreate,
                karmaAttribute,
                alternateMetatypeAttributeKarma,
                reverseAttributePriorityOrder,
                metatypeKarmaMultiplier,
                minimumInitiativeDice,
                droneMods,
                metatypeProfileBlockers,
                maximumNuyenDecimals,
                joinGroupKarma,
                leaveGroupKarma,
                workingForPeopleRate,
                workingForManRate,
                essenceDecimals,
                doNotRoundEssenceInternally,
                essenceModifierPostExpression,
                karmaActiveSpecialization,
                karmaKnowledgeSpecialization,
                specializationsBreakSkillGroups,
                specializationRuleState,
                useCalculatedPublicAwareness,
                reputationRuleState);
            Volatile.Write(ref _lastSourceInputs, sourceInputs);
            return context;
        }
        catch (Exception exception) when (exception is IOException
                                          or UnauthorizedAccessException
                                          or XmlException
                                          or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool TryResolveSelectedSettings(
        SourceInputSnapshot inputs, XDocument document, string fileName, string profileId,
        IReadOnlyList<CustomDirectory> directories, ref XElement settings, ref string inputsDigest)
    {
        if (directories.Count == 0) return true; // Preserve the original default-profile digest exactly.
        XElement original = settings;
        XElement? selected = new(settings);
        var retainedFile = inputs.StandaloneSettings5691;
        TargetLocator locator = retainedFile is null ? TargetLocator.Create(profileId, string.Empty)
            : TargetLocator.Create(retainedFile.AuthorProvidedId, retainedFile.AuthorProvidedName);
        // Match against the immutable selection and validate every mutation, including nested
        // operations in one row. A later operation must never repair a redirected identity/graph.
        bool ValidateSelection(XElement? candidate) => candidate is not null
            && candidate.Name == "setting" && !candidate.HasAttributes
            && candidate.Elements("id").Count() == 1
            && !candidate.Element("id")!.HasElements && !candidate.Element("id")!.HasAttributes
            && string.Equals(ReadValue(candidate, "id"), retainedFile?.AuthorProvidedId ?? profileId, StringComparison.OrdinalIgnoreCase)
            && (retainedFile is null || candidate.Elements("name").Count() == 1
                && !candidate.Element("name")!.HasElements && !candidate.Element("name")!.HasAttributes
                && XNode.DeepEquals(original.Element("name"), candidate.Element("name")))
            && XNode.DeepEquals(original.Element("id"), candidate.Element("id"))
            && original.Elements("customdatadirectorynames").Count() <= 1
            && candidate.Elements("customdatadirectorynames").Count() == original.Elements("customdatadirectorynames").Count()
            && XNode.DeepEquals(original.Element("customdatadirectorynames"), candidate.Element("customdatadirectorynames"))
            && !HasAmbiguousAmendmentIdentifiers(candidate)
            && candidate.Descendants().Take(CharacterCreationEffectivePolicyContext.MaximumSettings + 1).Count()
                <= CharacterCreationEffectivePolicyContext.MaximumSettings;
        if (!ValidateSelection(selected)) return false;
        int fileCount = 0;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendFramed(hash, Encoding.UTF8.GetBytes("selected-effective-settings-v1"));
        AppendFramed(hash, Encoding.UTF8.GetBytes(inputsDigest));
        foreach (CustomDirectory directory in directories)
        {
            string[] paths = EnumerateSourceFiles(directory.Path, $"*_{fileName}", SearchOption.AllDirectories)
                .Where(path => IsLegacyCustomDataInputFor(path, fileName))
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ThenBy(path => path, StringComparer.Ordinal).ToArray();
            foreach (string prefix in new[] { "override_", "custom_", "amend_" })
            foreach (string path in paths.Where(path => Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                if (++fileCount > CharacterCreationEffectivePolicyContext.MaximumSources
                    || !TryLoadXml(path, out XDocument? fragment) || fragment?.Root is not { } root
                    || root.Name != "chummer" || root.HasAttributes
                    || root.Elements().Any(node => node.Name != "settings")
                    || root.Elements("settings").Count() != 1
                    || root.Element("settings")!.HasAttributes
                    || root.Element("settings")!.Elements().Any(node => node.Name != "setting")
                    || root.Descendants().Take(CharacterCreationEffectivePolicyContext.MaximumSettings + 1).Count()
                        > CharacterCreationEffectivePolicyContext.MaximumSettings
                    // The shared amendment evaluator supplies value semantics. This bounded profile
                    // lane does not admit XPath or regular expressions, nor silently drop operations.
                    || root.DescendantsAndSelf().Any(node => node.Name.NamespaceName.Length != 0
                        || node.Attributes().Any(attribute => attribute.Name.NamespaceName.Length != 0
                            || attribute.Name.LocalName is not ("amendoperation" or "addifnotfound" or "isidnode")
                            || (attribute.Name.LocalName is "addifnotfound" or "isidnode") && !bool.TryParse(attribute.Value, out _))
                        || ReadOperation(node) is not ("" or "RECURSE" or "REPLACE" or "APPEND" or "ADDNODE" or "REMOVE"))
                    || HasAmbiguousAmendmentIdentifiers(root)
                    || retainedFile is not null && root.Element("settings")!.Elements("setting").Any(row => row.Elements("name").Count() > 1)
                    || root.Element("settings")!.Elements("setting").Count(row => LocatorMatches(row, locator)) > 1)
                    return false;
                if (!TryApplyCustomFile(root, prefix, ["settings"], "setting", locator, ref selected,
                        boundIdentity: original, validateTarget: ValidateSelection,
                        accounting: inputs.Accounting?.BeginFile(path, prefix, root),
                        currentSemantics: inputs.Accounting?.CurrentSourceSemantics == true))
                    return false;
                // Frame exact contributors in application order, including files with no matching row.
                // Only the hash escapes; paths, imported names and values remain inside the resolver.
                AppendFramed(hash, Encoding.UTF8.GetBytes(directory.Name));
                AppendFramed(hash, Encoding.UTF8.GetBytes(directory.ManifestId?.ToString("D") ?? string.Empty));
                AppendFramed(hash, Encoding.UTF8.GetBytes(string.Join('.', directory.Version.Parts)));
                string manifestPath = Path.Combine(directory.Path, "manifest.xml");
                AppendFramed(hash, SourceFileExists(manifestPath) ? ReadSourceBytes(manifestPath) : Array.Empty<byte>());
                AppendFramed(hash, Encoding.UTF8.GetBytes(Path.GetRelativePath(directory.Path, path).Replace('\\', '/')));
                AppendFramed(hash, ReadSourceBytes(path));
            }
        }
        if (fileCount == 0) return true;
        if (!ValidateSelection(selected) || inputs.HasSourceDrift) return false;
        settings = selected!;
        original.ReplaceWith(selected!);
        inputsDigest = "sha256:" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        inputs.SetSelectedProfile(fileName, document, inputsDigest);
        return true;
    }

    private static bool HasAmbiguousAmendmentIdentifiers(XElement root)
    {
        foreach (XElement node in root.DescendantsAndSelf())
        {
            XElement? name = node.Element("name");
            bool nameIsIdentifier = node.Element("id") is null && name is not null
                && (ReadOperation(node) == "REMOVE" || node.Elements().Any(child => child != name));
            foreach (XElement identifier in node.Elements().Where(child => child.Name == "id"
                || nameIsIdentifier && child.Name == "name" || ParseBool(child.Attribute("isidnode")?.Value)))
            {
                if (identifier.HasElements || node.Elements(identifier.Name).Count() != 1)
                    return true;
            }
        }
        return false;
    }

    private static ContentOverlayCatalog FreezeContentOverlayCatalog(ContentOverlayCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return new ContentOverlayCatalog(
            NormalizeCatalogPath(catalog.BaseDataPath),
            NormalizeCatalogPath(catalog.BaseLanguagePath),
            catalog.Overlays
                .Select(pack => pack with
                {
                    RootPath = NormalizeCatalogPath(pack.RootPath),
                    DataPath = NormalizeCatalogPath(pack.DataPath),
                    LanguagePath = NormalizeCatalogPath(pack.LanguagePath)
                })
                .ToArray());
    }

    private static string NormalizeCatalogPath(string path)
        => string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFullPath(path);

    private static bool TryReadMaximumNuyenDecimals(XElement settings, out int decimalPlaces)
    {
        decimalPlaces = 0;
        string format = ReadValue(settings, "nuyenformat").Trim();
        if (string.IsNullOrEmpty(format))
        {
            return false;
        }

        int separator = format.IndexOf('.');
        decimalPlaces = separator < 0 ? 0 : format.Length - separator - 1;
        return decimalPlaces is >= 0 and <= 28;
    }

    private static void ResolveCreationResourcesProfileAuthority(
        XElement settings,
        out decimal? karmaToNuyenRate,
        out int? maximumKarmaInvestment,
        out decimal? nuyenCarryover,
        out int? maximumAvailability,
        out bool? unrestrictedNuyen,
        out string[] blockers)
    {
        var findings = new List<string>();
        string[] expressions = settings.Elements("chargenkarmatonuyenexpression")
            .Take(2)
            .Select(element => element.Value)
            .ToArray();
        string compactExpression = expressions.Length == 1
            ? string.Concat(expressions[0].Where(character => !char.IsWhiteSpace(character)))
            : string.Empty;
        const string expressionPrefix = "{Karma}*";
        const string expressionSuffix = "+{PriorityNuyen}";
        string rateText = compactExpression.StartsWith(expressionPrefix, StringComparison.Ordinal)
                          && compactExpression.EndsWith(expressionSuffix, StringComparison.Ordinal)
            ? compactExpression[expressionPrefix.Length..^expressionSuffix.Length]
            : string.Empty;
        if (decimal.TryParse(
                rateText,
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out decimal parsedRate)
            && parsedRate > 0m)
        {
            karmaToNuyenRate = parsedRate;
        }
        else if (expressions.Length == 0
                 && TryReadPositiveDecimal(
                     settings,
                     "nuyenperbpwftm",
                     out decimal legacyRate))
        {
            // CharacterSettings uses the Working-for-the-Man rate for this exact
            // legacy profile shim when chargenkarmatonuyenexpression is absent.
            karmaToNuyenRate = legacyRate;
        }
        else
        {
            karmaToNuyenRate = null;
            findings.Add(CharacterCreationResourcesBlockers.SettingsSemanticsUnsupported);
        }

        maximumKarmaInvestment = TryReadNonNegativeInt(
            settings,
            "nuyenmaxbp",
            out int parsedMaximum)
            ? parsedMaximum
            : null;
        if (maximumKarmaInvestment is null)
            findings.Add(CharacterCreationResourcesBlockers.SettingsSemanticsUnsupported);

        XElement[] carryoverNodes = settings.Elements("nuyencarryover").Take(2).ToArray();
        if (carryoverNodes.Length == 0)
        {
            // Exact legacy default when the old settings document omits the optional field.
            nuyenCarryover = 5000m;
        }
        else if (carryoverNodes.Length == 1
                 && !carryoverNodes[0].HasAttributes
                 && !carryoverNodes[0].HasElements
                 && decimal.TryParse(
                     carryoverNodes[0].Value,
                     NumberStyles.Number,
                     CultureInfo.InvariantCulture,
                     out decimal parsedCarryover)
                 && parsedCarryover >= 0m)
        {
            nuyenCarryover = parsedCarryover;
        }
        else
        {
            nuyenCarryover = null;
            findings.Add(CharacterCreationResourcesBlockers.SettingsSemanticsUnsupported);
        }

        maximumAvailability = TryReadNonNegativeInt(
            settings,
            "availability",
            out int parsedAvailability)
            ? parsedAvailability
            : null;
        if (maximumAvailability is null)
            findings.Add(CharacterCreationResourcesBlockers.SettingsSemanticsUnsupported);

        XElement[] unrestrictedNodes = settings.Elements("unrestrictednuyen").Take(2).ToArray();
        unrestrictedNuyen = unrestrictedNodes.Length == 0
            ? false
            : unrestrictedNodes.Length == 1
              && TryParseStrictBoolElement(unrestrictedNodes[0], out bool parsedUnrestricted)
                ? parsedUnrestricted
                : null;
        if (unrestrictedNuyen is null || unrestrictedNuyen == true)
            findings.Add(CharacterCreationResourcesBlockers.SettingsSemanticsUnsupported);

        blockers = findings.Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
    }

    private static void ResolveLifeModuleBudgetAuthority(
        XElement settings,
        out string buildMethod,
        out int? buildPoints,
        out string[] blockers)
    {
        var resolvedBlockers = new List<string>();
        string[] buildMethodValues = settings
            .Elements("buildmethod")
            .Select(item => item.Value.Trim())
            .ToArray();
        if (buildMethodValues.Length != 1 || string.IsNullOrWhiteSpace(buildMethodValues[0]))
        {
            buildMethod = string.Empty;
            resolvedBlockers.Add(
                CharacterCreationFoundationBlockers.LifeModuleBudgetProfileBuildMethodInvalid);
        }
        else
        {
            buildMethod = buildMethodValues[0];
            if (!string.Equals(
                    buildMethod,
                    CharacterCreationBuildMethods.LifeModules,
                    StringComparison.OrdinalIgnoreCase))
            {
                resolvedBlockers.Add(
                    CharacterCreationFoundationBlockers.LifeModuleBudgetProfileBuildMethodMismatch);
            }
        }

        string[] buildPointValues = settings
            .Elements("buildpoints")
            .Select(item => item.Value.Trim())
            .ToArray();
        if (buildPointValues.Length == 1
            && int.TryParse(
                buildPointValues[0],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int parsedBuildPoints)
            && parsedBuildPoints >= 0)
        {
            buildPoints = parsedBuildPoints;
        }
        else
        {
            buildPoints = null;
            resolvedBlockers.Add(
                CharacterCreationFoundationBlockers.LifeModuleBudgetProfileBuildPointsInvalid);
        }

        blockers = resolvedBlockers
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
    }

    private static void ResolveCreationPrerequisiteProfileAuthority(
        XElement settings,
        out string buildMethod,
        out int? creationKarmaTotal,
        out string[] priorityArray,
        out string priorityTable,
        out int? sumToTenTarget,
        out string[] blockers)
    {
        var resolvedBlockers = new List<string>();
        string[] buildMethods = settings.Elements("buildmethod").Take(2)
            .Select(element => element.Value.Trim())
            .ToArray();
        if (buildMethods.Length != 1)
        {
            buildMethod = string.Empty;
            resolvedBlockers.Add(CharacterCreationPrerequisiteBlockers.BuildMethodUnsupported);
        }
        else if (string.Equals(
                     buildMethods[0],
                     CharacterCreationBuildMethods.Priority,
                     StringComparison.OrdinalIgnoreCase))
        {
            buildMethod = CharacterCreationBuildMethods.Priority;
        }
        else if (string.Equals(
                     buildMethods[0],
                     CharacterCreationBuildMethods.SumToTen,
                     StringComparison.OrdinalIgnoreCase))
        {
            buildMethod = CharacterCreationBuildMethods.SumToTen;
        }
        else
        {
            buildMethod = buildMethods[0];
            resolvedBlockers.Add(CharacterCreationPrerequisiteBlockers.BuildMethodUnsupported);
        }

        if (TryReadNonNegativeInt(settings, "buildpoints", out int parsedBuildPoints))
        {
            creationKarmaTotal = parsedBuildPoints;
        }
        else
        {
            creationKarmaTotal = null;
            resolvedBlockers.Add(
                CharacterCreationPrerequisiteBlockers.CreationKarmaAuthorityRequired);
        }

        XElement[] priorityArrays = settings.Elements("priorityarray").Take(2).ToArray();
        string rawArray = priorityArrays.Length == 1 ? priorityArrays[0].Value : string.Empty;
        if (priorityArrays.Length == 1 && rawArray.Length == 0)
        {
            // SelectMetatypePriority replaces an explicitly-empty settings value
            // with its A/B/C/D/E list before the controls are populated.
            priorityArray = ["A", "B", "C", "D", "E"];
        }
        else if (priorityArrays.Length != 1
            || !string.Equals(rawArray, rawArray.Trim(), StringComparison.Ordinal)
            || rawArray.Length != CharacterCreationPriorityCategoryIds.Ordered.Count
            || rawArray.Any(character => !char.IsAsciiLetter(character)))
        {
            priorityArray = [];
            resolvedBlockers.Add(CharacterCreationPrerequisiteBlockers.PriorityArrayInvalid);
        }
        else
        {
            priorityArray = rawArray.ToUpperInvariant()
                .Select(character => character.ToString())
                .ToArray();
        }

        XElement[] priorityTables = settings.Elements("prioritytable").Take(2).ToArray();
        priorityTable = priorityTables.Length == 1 ? priorityTables[0].Value : string.Empty;
        if (priorityTables.Length != 1
            || string.IsNullOrWhiteSpace(priorityTable)
            || !string.Equals(priorityTable, priorityTable.Trim(), StringComparison.Ordinal))
        {
            priorityTable = string.Empty;
            resolvedBlockers.Add(CharacterCreationPrerequisiteBlockers.PriorityTableInvalid);
        }

        if (TryReadNonNegativeInt(settings, "sumtoten", out int parsedTarget))
        {
            sumToTenTarget = parsedTarget;
        }
        else
        {
            sumToTenTarget = null;
            resolvedBlockers.Add(CharacterCreationPrerequisiteBlockers.SumToTenTargetInvalid);
        }

        blockers = resolvedBlockers
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
    }

    private static void ResolveCreationAttributeProfileAuthority(
        XElement settings,
        out int? maxNumberMaxAttributesCreate,
        out int? karmaAttribute,
        out bool? alternateMetatypeAttributeKarma,
        out bool? reverseAttributePriorityOrder,
        out string[] blockers)
    {
        var resolvedBlockers = new List<string>();
        maxNumberMaxAttributesCreate = CharacterCreationAttributePolicyAuthority.ResolveMaximumAttributesAtCap(settings);
        if (!maxNumberMaxAttributesCreate.HasValue)
            resolvedBlockers.Add(CharacterCreationPrerequisiteBlockers.AttributeSettingsInvalid);

        alternateMetatypeAttributeKarma = TryReadStrictBool(
            settings,
            "alternatemetatypeattributekarma",
            out bool alternate)
            ? alternate
            : null;
        reverseAttributePriorityOrder = TryReadStrictBool(
            settings,
            "reverseattributepriorityorder",
            out bool reverse)
            ? reverse
            : null;
        if (!alternateMetatypeAttributeKarma.HasValue || !reverseAttributePriorityOrder.HasValue)
            resolvedBlockers.Add(CharacterCreationPrerequisiteBlockers.AttributeSettingsInvalid);

        XElement[] karmaContainers = settings.Elements("karmacost").Take(2).ToArray();
        XElement[] karmaNodes = karmaContainers.Length == 1
            ? karmaContainers[0].Elements("karmaattribute").Take(2).ToArray()
            : [];
        if (karmaContainers.Length == 1
            && !karmaContainers[0].HasAttributes
            && karmaNodes.Length == 1
            && TryParseNonNegativeIntElement(karmaNodes[0], out int parsedKarma)
            && parsedKarma > 0)
        {
            karmaAttribute = parsedKarma;
        }
        else
        {
            karmaAttribute = null;
            resolvedBlockers.Add(CharacterCreationPrerequisiteBlockers.AttributeSettingsInvalid);
        }

        blockers = resolvedBlockers.Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool TryReadStrictBool(XElement parent, string name, out bool value)
    {
        XElement[] matches = parent.Elements(name).Take(2).ToArray();
        value = false;
        return matches.Length == 1 && TryParseStrictBoolElement(matches[0], out value);
    }

    private static bool TryParseStrictBoolElement(XElement element, out bool value)
    {
        value = false;
        return !element.HasAttributes
               && !element.HasElements
               && string.Equals(element.Value, element.Value.Trim(), StringComparison.Ordinal)
               && bool.TryParse(element.Value, out value);
    }

    private static bool TryParseNonNegativeIntElement(XElement element, out int value)
    {
        value = 0;
        return !element.HasAttributes
               && !element.HasElements
               && string.Equals(element.Value, element.Value.Trim(), StringComparison.Ordinal)
               && int.TryParse(
                   element.Value,
                   NumberStyles.Integer,
                   CultureInfo.InvariantCulture,
                   out value)
               && value >= 0;
    }

    private static void ResolveMetatypeProfileAuthority(
        XElement settings,
        out int? metatypeKarmaMultiplier,
        out int? minimumInitiativeDice,
        out bool? droneMods,
        out string[] blockers)
    {
        var resolvedBlockers = new List<string>();
        if (!TryReadSingleBool(settings, "metatypecostskarma", out bool metatypeCostsKarma)
            || !metatypeCostsKarma)
        {
            resolvedBlockers.Add(CharacterCreationMetatypeCatalogBlockers.ProfileKarmaModeInvalid);
        }

        if (TryReadNonNegativeInt(settings, "metatypecostskarmamultiplier", out int multiplier)
            && multiplier is >= 1 and <= 10)
        {
            metatypeKarmaMultiplier = multiplier;
        }
        else
        {
            metatypeKarmaMultiplier = null;
            resolvedBlockers.Add(CharacterCreationMetatypeCatalogBlockers.ProfileKarmaMultiplierInvalid);
        }

        if (TryReadNonNegativeInt(settings, "mininitiativedice", out int initiativeDice)
            && initiativeDice <= 99)
        {
            minimumInitiativeDice = initiativeDice;
        }
        else
        {
            minimumInitiativeDice = null;
            resolvedBlockers.Add(CharacterCreationMetatypeCatalogBlockers.ProfileInitiativeFallbackInvalid);
        }

        if (TryReadSingleBool(settings, "dronemods", out bool resolvedDroneMods))
        {
            droneMods = resolvedDroneMods;
        }
        else
        {
            droneMods = null;
            resolvedBlockers.Add(CharacterCreationMetatypeCatalogBlockers.ProfileDroneModsInvalid);
        }

        string[] buildMethods = settings.Elements("buildmethod").Take(2).Select(item => item.Value.Trim()).ToArray();
        if (buildMethods.Length != 1
            || !CharacterCreationBuildMethods.IsSupported(buildMethods[0]))
        {
            resolvedBlockers.Add(CharacterCreationMetatypeCatalogBlockers.ProfileBuildMethodUnsupported);
        }

        blockers = resolvedBlockers
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool TryReadNonNegativeInt(XElement parent, string elementName, out int value)
    {
        value = 0;
        XElement[] values = parent.Elements(elementName).Take(2).ToArray();
        return values.Length == 1
            && int.TryParse(values[0].Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            && value >= 0;
    }

    private static bool TryReadKarmaCost(XElement settings, string elementName, out int value)
    {
        value = 0;
        XElement[] containers = settings.Elements("karmacost").Take(2).ToArray();
        if (containers.Length != 1 || containers[0].HasAttributes)
        {
            return false;
        }

        XElement[] values = containers[0].Elements(elementName).Take(2).ToArray();
        return values.Length == 1 && TryParseNonNegativeIntElement(values[0], out value);
    }

    private static bool TryReadSingleBool(XElement parent, string elementName, out bool value)
    {
        value = false;
        XElement[] values = parent.Elements(elementName).Take(2).ToArray();
        return values.Length == 1 && bool.TryParse(values[0].Value.Trim(), out value);
    }

    private static bool TryReadPositiveDecimal(XElement parent, string elementName, out decimal value)
    {
        value = 0m;
        XElement[] values = parent.Elements(elementName).Take(2).ToArray();
        return values.Length == 1
            && decimal.TryParse(
                values[0].Value.Trim(),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out value)
            && value > 0m;
    }

    private static bool TryReadDecimalPlaces(string format, out int decimalPlaces)
    {
        decimalPlaces = 0;
        if (string.IsNullOrWhiteSpace(format))
        {
            return false;
        }

        int separator = format.IndexOf('.');
        decimalPlaces = separator < 0 ? 0 : format.Length - separator - 1;
        return decimalPlaces is >= 0 and <= 28;
    }

    private static IReadOnlyList<CustomDirectory> DiscoverCustomDirectories(ContentOverlayCatalog catalog)
    {
        HashSet<string> roots = new(StringComparer.Ordinal);
        AddCustomDataRoot(roots, Path.GetDirectoryName(catalog.BaseDataPath));
        foreach (ContentOverlayPack pack in catalog.Overlays.Where(pack => pack.Enabled))
        {
            AddCustomDataRoot(roots, pack.RootPath);
            AddCustomDataRoot(roots, Path.GetDirectoryName(pack.DataPath));
        }

        List<CustomDirectory> result = [];
        foreach (string root in roots.OrderBy(path => SourcePathOrderKey(path), StringComparer.Ordinal))
        {
            foreach (string directory in EnumerateSourceDirectories(root, "*", SearchOption.TopDirectoryOnly)
                         .OrderBy(path => SourcePathOrderKey(path), StringComparer.Ordinal))
            {
                string name = Path.GetFileName(directory);
                string manifestPath = Path.Combine(directory, "manifest.xml");
                if (!SourceFileExists(manifestPath))
                {
                    result.Add(new CustomDirectory(name, directory, null, LegacyVersion.Default, ManifestValid: true));
                    continue;
                }

                if (!TryLoadXml(manifestPath, out XDocument? manifestDocument)
                    || manifestDocument?.Root is null
                    || !Guid.TryParse(ReadValue(manifestDocument.Root, "guid"), out Guid manifestId)
                    || !LegacyVersion.TryParse(ReadValue(manifestDocument.Root, "version"), out LegacyVersion version))
                {
                    result.Add(new CustomDirectory(name, directory, null, LegacyVersion.Default, ManifestValid: false));
                    continue;
                }

                result.Add(new CustomDirectory(name, directory, manifestId, version, ManifestValid: true));
            }
        }

        return result;
    }

    private static void AddCustomDataRoot(ISet<string> roots, string? parentPath)
    {
        if (string.IsNullOrWhiteSpace(parentPath))
        {
            return;
        }

        roots.Add(Path.GetFullPath(Path.Combine(parentPath, "customdata")));
    }

    private static bool TryResolveProfileDirectories(
        XElement settings,
        ContentOverlayCatalog catalog,
        out CustomDirectory[] directories)
    {
        List<OrderedCustomDataKey> orderedKeys = [];
        int documentIndex = 0;
        foreach (XElement entry in settings
                     .Element("customdatadirectorynames")?
                     .Elements("customdatadirectoryname")
                     ?? [])
        {
            string key = ReadValue(entry, "directoryname");
            if (string.IsNullOrEmpty(key) || !ParseBool(ReadValue(entry, "enabled")))
            {
                documentIndex++;
                continue;
            }

            int? order = int.TryParse(
                ReadValue(entry, "order"),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int parsedOrder)
                ? parsedOrder
                : null;
            orderedKeys.Add(new OrderedCustomDataKey(documentIndex++, order, key));
        }

        // With no enabled key, installed custom directories cannot contribute
        // to this profile. Do not capture every unused manifest into the source
        // snapshot (and then reread them on every authority query). The settings
        // bytes remain live-validated, and saved directory names must still
        // match the resolved empty selection in TryCreateContextCore.
        if (orderedKeys.Count == 0)
        {
            directories = [];
            return true;
        }

        // Even one enabled key requires full discovery: GUID/version selection
        // and duplicate identities can depend on any installed directory.
        // Keep membership, manifest-byte and ABA rejection on that path.
        IReadOnlyList<CustomDirectory> installedDirectories = DiscoverCustomDirectories(catalog);
        OrderedCustomDataKey[] keys = orderedKeys
            .Where(entry => entry.Order.HasValue)
            .OrderBy(entry => entry.Order)
            .ThenBy(entry => entry.DocumentIndex)
            .Concat(orderedKeys
                .Where(entry => !entry.Order.HasValue)
                .OrderBy(entry => entry.DocumentIndex))
            .ToArray();

        List<CustomDirectory> resolved = [];
        HashSet<string> resolvedPaths = new(StringComparer.Ordinal);
        foreach (OrderedCustomDataKey key in keys)
        {
            if (!TryResolveCustomDirectory(key.Key, installedDirectories, out CustomDirectory? directory)
                || directory is null
                || !directory.ManifestValid
                || !resolvedPaths.Add(directory.Path))
            {
                directories = [];
                return false;
            }
            resolved.Add(directory);
        }

        directories = resolved.ToArray();
        return true;
    }

    private static bool TryResolveCustomDirectory(
        string key,
        IReadOnlyList<CustomDirectory> installedDirectories,
        out CustomDirectory? directory)
    {
        directory = null;
        string idText = key;
        LegacyVersion minimumVersion = LegacyVersion.Default;
        int separatorIndex = key.IndexOf('>');
        bool hasVersion = separatorIndex >= 0 && separatorIndex + 1 < key.Length;
        if (hasVersion)
        {
            idText = key[..separatorIndex];
            if (!LegacyVersion.TryParse(key[(separatorIndex + 1)..], out minimumVersion))
            {
                return false;
            }
        }

        IEnumerable<CustomDirectory> candidates;
        if (hasVersion && Guid.TryParse(idText, out Guid manifestId))
        {
            candidates = installedDirectories.Where(candidate =>
                candidate.ManifestId == manifestId
                && candidate.Version.CompareTo(minimumVersion) >= 0);
        }
        else
        {
            candidates = installedDirectories.Where(candidate =>
                string.Equals(candidate.Name, key, StringComparison.OrdinalIgnoreCase));
        }

        CustomDirectory[] matches = candidates
            .OrderByDescending(candidate => candidate.Version)
            .ThenBy(candidate => candidate.Path, StringComparer.Ordinal)
            .ToArray();
        if (matches.Length == 0)
        {
            return false;
        }
        if (matches.Length > 1 && matches[0].Version.CompareTo(matches[1].Version) == 0)
        {
            return false;
        }

        directory = matches[0];
        return true;
    }

    private sealed partial class SourceDataContext : ICharacterLifestyleSourceMode2719, ICharacterSourceDataContext, ICharacterCreationPolicyConsumptionSource, ICharacterCurrentNativeMethodSource1958, ICharacterCareerLifeModuleSource,
        IRetainedCurrentLoadoutSource7956, IRangedLoadoutSource
    {
        private readonly object _prerequisiteProjectionSync = new();
        private PrerequisiteProjectionEntry? _prerequisiteProjection;
        private readonly object _completionProjectionSync = new();
        private const int MaximumLegacySettingIdentityNameLength = 256;
        private readonly Dictionary<int, (string Name, string? Parent, string Digest)> _legacySettingIdentities = new();
        private CharacterCreationMetatypeCatalogAuthority? _creationMetatypeCatalogSnapshot;
        private readonly Dictionary<(int Arms, string Prerequisite), CharacterCreationQualitiesAuthority> _priorityQualitiesSnapshots = new();
        private CharacterCreationMagicResonanceAuthority? _priorityMagicAuthoritySnapshot;
        private CharacterCreationFoundationEffectSources? _foundationEffectSourcesSnapshot;
        private CharacterCreationSkillsCatalog? _creationSkillsCatalogSnapshot;
        private CharacterCreationSkillsAuthority? _creationSkillsAuthoritySnapshot;
        private JsonElement? _lifeModuleQualitiesPolicySnapshot;
        private CharacterCreationGearAuthority? _creationGearAuthoritySnapshot;
        private CharacterCreationLoadoutSourceProjector.ValidatedCatalog? _creationLoadoutAuthoritySnapshot;
        private JsonElement? _creationLifestylesAuthoritySnapshot;
        private (CharacterCurrentRuleEnvironmentConsumers.RetainedEvaluation2764 Evaluation,
            JsonElement Snapshot, CharacterCreationLifestylesAuthority Authority)? _retainedLifestylesAuthoritySnapshot;
        private CharacterCreationLifeModuleMagicCatalog? _lifeModuleMagicCatalogSnapshot;
        private CharacterCreationLifeModuleTalentCatalog? _lifeModuleTalentCatalogSnapshot;
        private readonly ContentOverlayCatalog _catalog;
        private readonly IContentOverlayCatalogService _overlayAuthority;
        private readonly SourceInputSnapshot _sourceInputs;
        private readonly XElement _character;
        private readonly string _rawCharacterXmlDigest;
        private readonly IReadOnlyList<CustomDirectory> _customDirectories;
        private readonly IReadOnlySet<string> _enabledSourcebooks;
        private readonly string _settingsProfileId;
        private string SettingsFile => CharacterCreationBootstrapProfiles.SettingsSourceFile(_settingsProfileId);
        private string SettingsAnchor => CharacterCreationBootstrapProfiles.SettingsSourceAnchor(_settingsProfileId);
        private readonly string _rawProfileInputsDigest;
        private readonly string _selectedCustomDataInputsDigest;
        private readonly string _rawMetatypesXmlDigest;
        private readonly string _effectiveMetatypesInputsDigest;
        private readonly string _rawPrioritiesXmlDigest;
        private readonly string _effectivePrioritiesInputsDigest;
        private readonly string _selectedPriorityCustomDataInputsDigest;
        private readonly string _rawSkillsXmlDigest;
        private readonly string _effectiveSkillsInputsDigest;
        private readonly string _buildMethod;
        private readonly int? _buildPoints;
        private readonly IReadOnlyList<string> _lifeModuleBudgetBlockers;
        private readonly string _prerequisiteBuildMethod;
        private readonly int? _creationKarmaTotal;
        private readonly IReadOnlyList<string> _priorityArray;
        private readonly string _priorityTable;
        private readonly int? _sumToTenTarget;
        private readonly IReadOnlyList<string> _prerequisiteProfileBlockers;
        private readonly decimal? _creationKarmaToNuyenRate;
        private readonly int? _creationMaximumKarmaInvestment;
        private readonly decimal? _creationNuyenCarryover;
        private readonly int? _creationMaximumAvailability;
        private readonly bool? _creationUnrestrictedNuyen;
        private readonly IReadOnlyList<string> _creationResourcesProfileBlockers;
        private readonly int? _maxNumberMaxAttributesCreate;
        private readonly int? _karmaAttribute;
        private readonly bool? _alternateMetatypeAttributeKarma;
        private readonly bool? _reverseAttributePriorityOrder;
        private readonly int? _metatypeKarmaMultiplier;
        private readonly int? _minimumInitiativeDice;
        private readonly bool? _droneMods;
        private readonly IReadOnlyList<string> _metatypeProfileBlockers;
        private readonly int? _maximumNuyenDecimals;
        private readonly int? _joinGroupKarma;
        private readonly int? _leaveGroupKarma;
        private readonly decimal? _workingForPeopleRate;
        private readonly decimal? _workingForManRate;
        private readonly int? _essenceDecimals;
        private readonly bool _doNotRoundEssenceInternally;
        private readonly string _essenceModifierPostExpression;
        private readonly int? _karmaActiveSpecialization;
        private readonly int? _karmaKnowledgeSpecialization;
        private readonly bool? _specializationsBreakSkillGroups;
        private readonly string _specializationRuleState;
        private readonly bool? _useCalculatedPublicAwareness;
        private readonly string _reputationRuleState;

        public SourceDataContext(
            ContentOverlayCatalog catalog,
            IContentOverlayCatalogService overlayAuthority,
            SourceInputSnapshot sourceInputs,
            XElement character,
            string rawCharacterXmlDigest,
            IReadOnlyList<CustomDirectory> customDirectories,
            IReadOnlyList<string> enabledSourcebooks,
            string settingsProfileId,
            string rawProfileInputsDigest,
            string selectedCustomDataInputsDigest,
            string rawMetatypesXmlDigest,
            string effectiveMetatypesInputsDigest,
            string rawPrioritiesXmlDigest,
            string effectivePrioritiesInputsDigest,
            string selectedPriorityCustomDataInputsDigest,
            string rawSkillsXmlDigest,
            string effectiveSkillsInputsDigest,
            string buildMethod,
            int? buildPoints,
            IReadOnlyList<string> lifeModuleBudgetBlockers,
            string prerequisiteBuildMethod,
            int? creationKarmaTotal,
            IReadOnlyList<string> priorityArray,
            string priorityTable,
            int? sumToTenTarget,
            IReadOnlyList<string> prerequisiteProfileBlockers,
            decimal? creationKarmaToNuyenRate,
            int? creationMaximumKarmaInvestment,
            decimal? creationNuyenCarryover,
            int? creationMaximumAvailability,
            bool? creationUnrestrictedNuyen,
            IReadOnlyList<string> creationResourcesProfileBlockers,
            int? maxNumberMaxAttributesCreate,
            int? karmaAttribute,
            bool? alternateMetatypeAttributeKarma,
            bool? reverseAttributePriorityOrder,
            int? metatypeKarmaMultiplier,
            int? minimumInitiativeDice,
            bool? droneMods,
            IReadOnlyList<string> metatypeProfileBlockers,
            int? maximumNuyenDecimals,
            int? joinGroupKarma,
            int? leaveGroupKarma,
            decimal? workingForPeopleRate,
            decimal? workingForManRate,
            int? essenceDecimals,
            bool doNotRoundEssenceInternally,
            string essenceModifierPostExpression,
            int? karmaActiveSpecialization,
            int? karmaKnowledgeSpecialization,
            bool? specializationsBreakSkillGroups,
            string specializationRuleState,
            bool? useCalculatedPublicAwareness,
            string reputationRuleState)
        {
            _catalog = catalog;
            _overlayAuthority = overlayAuthority;
            _sourceInputs = sourceInputs;
            _character = character;
            _rawCharacterXmlDigest = rawCharacterXmlDigest;
            _customDirectories = customDirectories;
            _enabledSourcebooks = enabledSourcebooks.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _settingsProfileId = settingsProfileId;
            _rawProfileInputsDigest = rawProfileInputsDigest;
            _selectedCustomDataInputsDigest = selectedCustomDataInputsDigest;
            _rawMetatypesXmlDigest = rawMetatypesXmlDigest;
            _effectiveMetatypesInputsDigest = effectiveMetatypesInputsDigest;
            _rawPrioritiesXmlDigest = rawPrioritiesXmlDigest;
            _effectivePrioritiesInputsDigest = effectivePrioritiesInputsDigest;
            _selectedPriorityCustomDataInputsDigest = selectedPriorityCustomDataInputsDigest;
            _rawSkillsXmlDigest = rawSkillsXmlDigest;
            _effectiveSkillsInputsDigest = effectiveSkillsInputsDigest;
            _buildMethod = buildMethod;
            _sourceInputs.InitializeCaptureDependencyRecipe2040(buildMethod);
            _buildPoints = buildPoints;
            _lifeModuleBudgetBlockers = lifeModuleBudgetBlockers;
            _prerequisiteBuildMethod = prerequisiteBuildMethod;
            _creationKarmaTotal = creationKarmaTotal;
            _priorityArray = priorityArray;
            _priorityTable = priorityTable;
            _sumToTenTarget = sumToTenTarget;
            _prerequisiteProfileBlockers = prerequisiteProfileBlockers;
            _creationKarmaToNuyenRate = creationKarmaToNuyenRate;
            _creationMaximumKarmaInvestment = creationMaximumKarmaInvestment;
            _creationNuyenCarryover = creationNuyenCarryover;
            _creationMaximumAvailability = creationMaximumAvailability;
            _creationUnrestrictedNuyen = creationUnrestrictedNuyen;
            _creationResourcesProfileBlockers = creationResourcesProfileBlockers;
            _maxNumberMaxAttributesCreate = maxNumberMaxAttributesCreate;
            _karmaAttribute = karmaAttribute;
            _alternateMetatypeAttributeKarma = alternateMetatypeAttributeKarma;
            _reverseAttributePriorityOrder = reverseAttributePriorityOrder;
            _metatypeKarmaMultiplier = metatypeKarmaMultiplier;
            _minimumInitiativeDice = minimumInitiativeDice;
            _droneMods = droneMods;
            _metatypeProfileBlockers = metatypeProfileBlockers;
            _maximumNuyenDecimals = maximumNuyenDecimals;
            _joinGroupKarma = joinGroupKarma;
            _leaveGroupKarma = leaveGroupKarma;
            _workingForPeopleRate = workingForPeopleRate;
            _workingForManRate = workingForManRate;
            _essenceDecimals = essenceDecimals;
            _doNotRoundEssenceInternally = doNotRoundEssenceInternally;
            _essenceModifierPostExpression = essenceModifierPostExpression;
            _karmaActiveSpecialization = karmaActiveSpecialization;
            _karmaKnowledgeSpecialization = karmaKnowledgeSpecialization;
            _specializationsBreakSkillGroups = specializationsBreakSkillGroups;
            _specializationRuleState = specializationRuleState;
            _useCalculatedPublicAwareness = useCalculatedPublicAwareness;
            _reputationRuleState = reputationRuleState;
        }

        public bool TryAdmitReuse(ContentOverlayCatalog currentCatalog)
            => _sourceInputs.TryAdmitReuse(currentCatalog);

        public SourceInputSnapshot SourceInputs => _sourceInputs;

        private IEnumerable<RetainedCharacterRuleSourceInputs.Selection> RetainedSelection()
            => _customDirectories.Select(directory => new RetainedCharacterRuleSourceInputs.Selection(
                directory.Name, directory.Path, directory.ManifestId?.ToString("D") ?? string.Empty,
                string.Join('.', directory.Version.Parts)));

        public bool MatchesRetainedSelection(RetainedCharacterRuleSourceInputs inputs)
            => inputs.MatchesSelection(_settingsProfileId, RetainedSelection());

        public bool TryCaptureInputs(string characterXml, out RetainedCharacterRuleSourceInputs? retained)
        {
            retained = null;
            using IDisposable scope = _sourceInputs.Enter();
            if (!TryObserveCaptureInputs(out var policy) || policy is null) return false;
            retained = _sourceInputs.Export(_catalog, characterXml, policy.PolicyDigest, _settingsProfileId, RetainedSelection());
            return !_sourceInputs.HasSourceDrift;
        }

        public bool TryVerifyRetainedInputs(RetainedCharacterRuleSourceInputs expected)
        {
            using IDisposable scope = _sourceInputs.Enter();
            if (!TryObserveCaptureInputs(out var policy) || policy is null) return false;
            _sourceInputs.VerifyRetainedInputs(expected, _catalog, expected.CharacterXml,
                policy.PolicyDigest, _settingsProfileId, RetainedSelection());
            return !_sourceInputs.HasSourceDrift;
        }

        private bool TryObserveCaptureInputs(out CharacterCreationEffectivePolicyContext? policy)
        {
            policy = null;
            // Initial capture and retained replay must observe the same native inputs.
            if (!CaptureCurrentNativeMethodInputs1958()) return false;
            if (_sourceInputs.HasSourceDrift || !TryResolveCreationEffectivePolicy(out policy) || policy is null)
                return false;

            // Record the exact selected-file queries used by existing target consumers, without
            // executing their amendments. Scope names come from the policy's existing source rows,
            // not a new assertion that any category has an implemented completion consumer.
            string[] fileNames = policy.Sources.Where(source => source.Kind == CharacterCreationPolicySourceKind.Rules)
                .Select(source => source.SourceId == "profile" ? SettingsFile : source.SourceId + ".xml")
                .Distinct(StringComparer.Ordinal).ToArray();
            foreach (CustomDirectory directory in _customDirectories)
            foreach (string fileName in fileNames)
                _ = EnumerateSourceFiles(directory.Path, $"*_{fileName}", SearchOption.AllDirectories);

            if (_character.Elements("drugs").Any(container => container.HasElements)
                && _sourceInputs.CanCaptureSavedCustomDrugInventory(_catalog)
                && !TryResolveCustomDrugCatalog(out _)) return false;

            if (!_sourceInputs.TryAdmitReuse(_catalog)) return false;
            return CaptureDependencyRecipe1244();
        }

        public bool TryResolveMaxNuyenDecimals(out int decimalPlaces)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            decimalPlaces = _maximumNuyenDecimals.GetValueOrDefault();
            return !_sourceInputs.HasSourceDrift && _maximumNuyenDecimals.HasValue;
        }

        public bool TryResolveCreationSourceProfile(
            out CharacterCreationSourceProfileAuthority authority)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            if (_sourceInputs.HasSourceDrift)
            {
                authority = CharacterCreationSourceProfileAuthority.Unavailable;
                return false;
            }
            if (string.IsNullOrWhiteSpace(_settingsProfileId)
                || string.IsNullOrWhiteSpace(_rawProfileInputsDigest))
            {
                authority = CharacterCreationSourceProfileAuthority.Unavailable;
                return false;
            }

            CharacterCreationBootstrapSourceAnchorAuthority? bootstrapAnchors = null;
            if (_customDirectories.Count != 0)
            {
                // Resolve from this snapshot's selected directories and actual Priority
                // inputs, not from anchor strings supplied by a bootstrap caller.
                authority = CharacterCreationSourceProfileAuthority.Unavailable;
                if (!TryComputeSelectedCustomDataInputsDigest(_customDirectories, out string customDigest)
                    || !string.Equals(customDigest, _selectedCustomDataInputsDigest, StringComparison.Ordinal)
                    || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string profileDigest)
                    || !string.Equals(BindSelectedProfile(profileDigest, _settingsProfileId),
                        _rawProfileInputsDigest, StringComparison.Ordinal)) return false;
                CreationPriorityCustomSource[] prioritySources = [];
                if ((_buildMethod is CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen)
                    && !TryResolveCreationPriorityCustomSources(_customDirectories, out prioritySources))
                    return false;
                string[] anchors = CharacterCreationBootstrapProfiles.ExpectedSourceAnchorIds(_buildMethod, _settingsProfileId)
                    .Concat(_customDirectories.Select(directory => $"customdata:{directory.Name}"))
                    .Concat(prioritySources.Select(source => source.SourceAnchorId)).Order(StringComparer.Ordinal).ToArray();
                if (_sourceInputs.HasSourceDrift) return false;
                bootstrapAnchors = new(_settingsProfileId, _buildMethod, _rawProfileInputsDigest,
                    customDigest, Array.AsReadOnly(anchors));
            }

            authority = new CharacterCreationSourceProfileAuthority(
                SettingsProfileId: _settingsProfileId,
                EnabledSourcebooks: _enabledSourcebooks
                    .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                BuildMethod: _buildMethod,
                BuildPoints: _buildPoints,
                LifeModuleBudgetIsExact: _lifeModuleBudgetBlockers.Count == 0
                    && _buildPoints.HasValue,
                BudgetBlockers: _lifeModuleBudgetBlockers,
                RawProfileInputsDigest: _rawProfileInputsDigest,
                SourceAnchorIds: [SettingsAnchor])
            {
                BootstrapSourceAnchors = bootstrapAnchors,
                RetainedSettingsFile = _sourceInputs.StandaloneSettings5691
            };
            return true;
        }

        public bool TryResolveCreationEffectivePolicy(out CharacterCreationEffectivePolicyContext? policy)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            policy = null;
            bool nativeMethod = _buildMethod is CharacterCreationBuildMethods.Karma or CharacterCreationBuildMethods.LifeModules;
            if (_sourceInputs.HasSourceDrift
                || (!nativeMethod && _buildMethod is not (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen))
                || (!Guid.TryParseExact(_settingsProfileId, "D", out _)
                    && (_sourceInputs.StandaloneSettings5691 is not { } standalone
                        || !standalone.IsSelectedBy(_settingsProfileId)
                        || _buildMethod != CharacterCreationBuildMethods.Priority
                        || !bool.TryParse(ReadValue(_character, "created"), out bool created) || !created))
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string profileDigest)
                || BindSelectedProfile(profileDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId, string.Empty, out var settings)
                || settings is null) return false;

            var books = _enabledSourcebooks.Order(StringComparer.Ordinal).ToArray();
            if (books.Length > 256 || books.Any(book => book.Length is < 1 or > 32
                    || book.Any(value => !char.IsAsciiLetterOrDigit(value) && value != '-'))) return false;
            XElement[] bookNodes = settings.Elements("books").Take(2).ToArray();
            string? booksDigest = bookNodes.Length == 1 && bookNodes[0].Elements().All(node =>
                node.Name == "book" && !node.HasElements && !node.HasAttributes)
                ? CharacterCreationFinalizationDigest.Compute(_sourceInputs.BooksPolicyXml(bookNodes[0])) : null;

            List<CharacterCreationPolicySettingCoverage> rows;
            if (nativeMethod)
            {
                // Capture is a source inventory, not a Priority completion/skills claim.
                // The existing V3 native consumers execute these exact authorities later.
                if (!TryResolveNativeCaptureAuthorities1958()) return false;
                rows = [];
            }
            else
            {
                bool hasSkillConsumer = TryResolveCreationSkillGroupLimitForPolicy(out int groupLimit);
                rows = new List<CharacterCreationPolicySettingCoverage>
                {
                    DescribeSkillLimit(settings, CharacterCreationEffectivePolicyContext.ActiveLimit,
                        "maxskillratingcreate", "maxskillrating", hasSkillConsumer),
                    DescribeSkillLimit(settings, CharacterCreationEffectivePolicyContext.KnowledgeLimit,
                        "maxknowledgeskillratingcreate", "maxknowledgeskillrating", hasSkillConsumer),
                    new(CharacterCreationPolicyDomain.SkillLimits, CharacterCreationEffectivePolicyContext.GroupLimit,
                        hasSkillConsumer ? CharacterCreationPolicyDisposition.Effective : CharacterCreationPolicyDisposition.Missing,
                        hasSkillConsumer ? groupLimit : null,
                        hasSkillConsumer ? CharacterCreationPolicyConsumer.StandardPrioritySkills : CharacterCreationPolicyConsumer.None,
                        hasSkillConsumer
                            ? groupLimit == CharacterCreationStandardPrioritySkillsRules.MaximumRatingAtCreation
                                ? CharacterCreationPolicyReason.ExistingConsumerDefault
                                : CharacterCreationPolicyReason.ResolvedAuthority
                            : CharacterCreationPolicyReason.ConsumerUnavailable)
                };
            }

            // Classify every other leaf conservatively. Only identity is exported: arbitrary imported
            // names/values may contain private notes or paths. No retained setting implies execution.
            string[] represented = nativeMethod
                ? ["id", "name", "buildmethod", "books", "customdatadirectorynames"]
                : ["id", "name", "buildmethod", "books", "customdatadirectorynames", "maxskillratingcreate", "maxskillrating", "maxknowledgeskillratingcreate", "maxknowledgeskillrating"];
            int settingOrder = 0;
            foreach (XElement node in settings.Elements().Where(node => node.Name.NamespaceName.Length != 0
                             || !represented.Contains(node.Name.LocalName, StringComparer.Ordinal))
                         .SelectMany(node => node.DescendantsAndSelf().Where(child => !child.HasElements)))
            {
                if (rows.Count >= CharacterCreationEffectivePolicyContext.MaximumSettings) return false;
                string identity = LegacySettingIdentity(settingOrder++, node.Name.ToString(), node.Parent?.Name.ToString());
                rows.Add(new(CharacterCreationPolicyDomain.OtherSettings, "legacy:" + identity,
                    CharacterCreationPolicyDisposition.Unsupported, null, CharacterCreationPolicyConsumer.None,
                    CharacterCreationPolicyReason.UnclassifiedLegacySetting));
            }

            var sources = new List<CharacterCreationPolicySource>();
            foreach (string scope in CharacterCreationEffectivePolicyContext.RulesScopes)
            {
                string? digest = scope == "profile" ? _rawProfileInputsDigest
                    : TryComputeEffectiveInputDigest(_catalog, scope + ".xml", out string resolved) ? resolved : null;
                sources.Add(new(CharacterCreationPolicySourceKind.Rules, sources.Count, scope,
                    CharacterCreationFinalizationDigest.Compute(new { Scope = scope }), digest));
            }
            try
            {
                int order = 0;
                foreach (var pack in _catalog.Overlays.Where(pack => pack.Enabled).OrderBy(pack => pack.Priority)
                             .ThenBy(pack => pack.Id, StringComparer.Ordinal))
                {
                    if (sources.Count >= CharacterCreationEffectivePolicyContext.MaximumSources
                        || string.IsNullOrWhiteSpace(pack.DataPath) || !SourceDirectoryExists(pack.DataPath)) return false;
                    string identity = CharacterCreationFinalizationDigest.Compute(new
                        { pack.Id, pack.Name, pack.Mode, pack.Priority, pack.Enabled, pack.Description });
                    sources.Add(new(CharacterCreationPolicySourceKind.GlobalAmend, order++, "amend", identity,
                        ComputePolicyDirectoryDigest(pack.DataPath, identity, Path.Combine(pack.RootPath, "manifest.json"))));
                }
                order = 0;
                foreach (var directory in _customDirectories)
                {
                    if (sources.Count >= CharacterCreationEffectivePolicyContext.MaximumSources) return false;
                    string identity = CharacterCreationFinalizationDigest.Compute(new
                        { directory.Name, directory.ManifestId, Version = string.Join('.', directory.Version.Parts) });
                    sources.Add(new(CharacterCreationPolicySourceKind.SelectedAmend, order++, "amend", identity,
                        ComputePolicyDirectoryDigest(directory.Path, identity)));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
            if (_sourceInputs.HasSourceDrift) return false;
            var result = new CharacterCreationEffectivePolicyContext(CharacterCreationEffectivePolicyContext.SchemaV1,
                RulesetDefaults.Sr5, _buildMethod, _settingsProfileId, _rawProfileInputsDigest, books, booksDigest,
                sources.ToArray(), CharacterCreationEffectivePolicyContext.DescribeDomains(rows, sources, booksDigest), rows.ToArray(), string.Empty);
            policy = PreserveRetainedKnowledgePolicy6530(
                result with { PolicyDigest = CharacterCreationEffectivePolicyContext.ComputeDigest(result) });
            return true;
        }

        private string LegacySettingIdentity(int order, string name, string? parent)
        {
            // Only the original identity preimage is reusable, never values or admission.
            // Read names afresh at the call site; keep no XML and bound both slots and names.
            // Enter() validates inputs but does not hold a lock throughout policy resolution.
            lock (_completionProjectionSync)
            {
                bool retain = order >= 0 && order < CharacterCreationEffectivePolicyContext.MaximumSettings
                    && name.Length <= MaximumLegacySettingIdentityNameLength
                    && (parent is null || parent.Length <= MaximumLegacySettingIdentityNameLength);
                if (retain && _legacySettingIdentities.TryGetValue(order, out var cached)
                    && string.Equals(cached.Name, name, StringComparison.Ordinal)
                    && string.Equals(cached.Parent, parent, StringComparison.Ordinal))
                    return cached.Digest;

                string digest = CharacterCreationFinalizationDigest.Compute(new
                    { Order = order, Name = name, Parent = parent });
                if (retain) _legacySettingIdentities[order] = (name, parent, digest);
                else _legacySettingIdentities.Remove(order);
                return digest;
            }
        }

        private bool TryResolveNativeCaptureAuthorities1958()
        {
            // Reuse the profile, attribute and funding authorities consumed by V3.
            // Unclassified inventory rows remain unclassified; capture grants no execution.
            if (!TryResolveCreationSourceProfile(out var profile)
                || profile.BuildMethod != _buildMethod || profile.SettingsProfileId != _settingsProfileId
                || profile.RawProfileInputsDigest != _rawProfileInputsDigest
                || profile.SourceAnchorIds.Count == 0 || profile.BuildPoints is not >= 0
                || (_buildMethod == CharacterCreationBuildMethods.Karma
                    ? profile.BudgetBlockers.Any(value => value != CharacterCreationFoundationBlockers.LifeModuleBudgetProfileBuildMethodMismatch)
                    : !profile.LifeModuleBudgetIsExact || profile.BudgetBlockers.Count != 0)
                || !TryResolveCreationAttributePolicy(out var attributes) || attributes is null
                || attributes.BuildMethod != profile.BuildMethod || attributes.SettingsProfileId != profile.SettingsProfileId
                || attributes.RawProfileInputsDigest != profile.RawProfileInputsDigest
                || attributes.AuthorityDigest != CharacterCreationAttributePolicyAuthority.ComputeDigest(attributes))
                return false;
            CharacterCreationKarmaSkillsPolicy? skills;
            bool resolvedSkills = _buildMethod == CharacterCreationBuildMethods.Karma
                ? TryResolveCreationKarmaSkillsPolicy(out skills)
                : TryResolveCreationLifeModuleSkillsPolicy(out skills);
            string skillsSchema = _buildMethod == CharacterCreationBuildMethods.Karma
                ? CharacterCreationKarmaSkillsPolicy.SchemaV1 : CharacterCreationKarmaSkillsPolicy.LifeModulesSchemaV1;
            if (!resolvedSkills || skills is null || skills.Schema != skillsSchema
                || skills.SettingsProfileId != profile.SettingsProfileId
                || skills.RawProfileInputsDigest != profile.RawProfileInputsDigest
                || skills.AuthorityDigest != CharacterCreationKarmaSkillsPolicyAuthority.ComputeDigest(skills))
                return false;
            CharacterCreationKarmaResourcesPolicy? funding;
            bool resolved = _buildMethod == CharacterCreationBuildMethods.Karma
                ? TryResolveCreationKarmaResourcesPolicy(out funding)
                : TryResolveCreationLifeModuleResourcesPolicy(out funding);
            string schema = _buildMethod == CharacterCreationBuildMethods.Karma
                ? CharacterCreationKarmaResourcesPolicy.SchemaV1 : CharacterCreationKarmaResourcesPolicy.LifeModulesSchemaV1;
            return resolved && funding is not null
                && CharacterCreationKarmaResourcesRules.IsValidSpendingPolicy(funding, schema)
                && funding.SettingsProfileId == profile.SettingsProfileId
                && funding.RawProfileInputsDigest == profile.RawProfileInputsDigest
                && !_sourceInputs.HasSourceDrift;
        }

        public bool TryResolveCreationPolicyConsumption(out CharacterCreationEffectivePolicyContext? policy)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            policy = null;
            if (!TryResolveCreationEffectivePolicy(out var inventory) || inventory is null
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId, string.Empty, out var settings)
                || settings is null) return false;
            if (!CharacterCreationSettingsObservation.TryCapture(settings.ToString(SaveOptions.DisableFormatting),
                    inventory.ProfileInputsDigest, CharacterCreationSettingsObservation.SchemaV2,
                    out var observations) || _sourceInputs.HasSourceDrift) return false;
            var result = inventory with { SettingObservations = observations };
            policy = result with { PolicyDigest = CharacterCreationEffectivePolicyContext.ComputeDigest(result) };
            return true;
        }

        private static CharacterCreationPolicySettingCoverage DescribeSkillLimit(XElement settings, string id,
            string creationName, string careerName, bool hasConsumer)
        {
            bool valid = TryReadCreationSkillCap(settings, creationName, careerName, out int cap);
            if (!valid || !CharacterCreationStandardPrioritySkillsRules.IsSupportedCreationRatingLimit(cap))
                return new(CharacterCreationPolicyDomain.SkillLimits, id, CharacterCreationPolicyDisposition.Unsupported,
                    valid ? cap : null, CharacterCreationPolicyConsumer.None, valid
                        ? CharacterCreationPolicyReason.ConfiguredLimitUnsupported : CharacterCreationPolicyReason.InvalidSetting);
            if (!hasConsumer)
                return new(CharacterCreationPolicyDomain.SkillLimits, id, CharacterCreationPolicyDisposition.Missing,
                    null, CharacterCreationPolicyConsumer.None, CharacterCreationPolicyReason.ConsumerUnavailable);
            return new(CharacterCreationPolicyDomain.SkillLimits, id, CharacterCreationPolicyDisposition.Effective, cap,
                CharacterCreationPolicyConsumer.StandardPrioritySkills, settings.Element(creationName) is null && settings.Element(careerName) is null
                    ? CharacterCreationPolicyReason.ExistingConsumerDefault : CharacterCreationPolicyReason.ResolvedAuthority);
        }

        private static string ComputePolicyDirectoryDigest(string directory, string identity, string? manifestPath = null)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            AppendFramed(hash, Encoding.UTF8.GetBytes(identity));
            if (manifestPath is not null && SourceFileExists(manifestPath))
            {
                AppendFramed(hash, Encoding.UTF8.GetBytes("manifest"));
                AppendFramed(hash, ReadSourceBytes(manifestPath));
            }
            // Include all selected XML, even inputs outside the implemented completion subset.
            // Hashing these bytes is expressly not a claim that their operations are supported.
            int count = 0;
            foreach (string path in EnumerateSourceFiles(directory, "*.xml", SearchOption.AllDirectories)
                         .OrderBy(path => SourcePathOrderKey(Path.GetRelativePath(directory, path)), StringComparer.Ordinal))
            {
                if (++count > 4096) throw new IOException("Effective policy source inventory exceeds its bound.");
                AppendFramed(hash, Encoding.UTF8.GetBytes(Path.GetRelativePath(directory, path).Replace('\\', '/')));
                AppendFramed(hash, ReadSourceBytes(path));
            }
            return "sha256:" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }

        public bool TryResolveCreationFoundationEffectSources(
            out CharacterCreationFoundationEffectSources? sources)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            sources = null;
            // Preserve the Creation API's gate for finalized characters. Live
            // Career consumers use the explicit source-only bridge below.
            if (!bool.TryParse(_character.Element("created")?.Value, out bool created)
                || created && _sourceInputs.Accounting?.HasNativeCurrentEnvironmentSemantics1958 != true)
                return false;
            return TryReadFoundationEffectSources(out sources);
        }

        private bool TryReadFoundationEffectSources(out CharacterCreationFoundationEffectSources? sources)
        {
            sources = null;
            if (_sourceInputs.HasSourceDrift
                || _buildMethod != CharacterCreationBuildMethods.LifeModules
                || _character.Elements("buildmethod").Count() != 1
                || _character.Element("buildmethod")?.Value != _buildMethod
                || _character.Elements("created").Count() != 1
                || !bool.TryParse(_character.Element("created")?.Value, out _)
                || _character.Elements("ruleset").Count() > 1
                || (_character.Element("ruleset") is XElement ruleset
                    && ruleset.Value != RulesetDefaults.Sr5)
                || string.IsNullOrWhiteSpace(_settingsProfileId)
                || _enabledSourcebooks.Count == 0
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryComputeEffectiveInputDigest(_catalog, "skills.xml", out string skillsDigest)
                || skillsDigest != _effectiveSkillsInputsDigest)
                return false;

            CharacterCreationFoundationEffectSources? cached;
            lock (_completionProjectionSync) { cached = _foundationEffectSourcesSnapshot; }
            if (cached is not null)
            {
                // Reuse immutable XML and parsed authority for this exact context.
                // Nested Enter calls may already have the snapshot installed,
                // so explicit byte/identity/membership admission is still required.
                if (!_sourceInputs.TryAdmitReuse(_catalog))
                    return false;
                sources = CopyFoundationEffectSources(cached);
                return true;
            }

            if (!TryLoadEffectiveDocument(_catalog, "skills.xml", out XDocument? skills)
                || skills?.Root is null
                || !TryLoadEffectiveDocument(_catalog, "qualities.xml", out XDocument? qualities)
                || qualities?.Root is null
                || !TryLoadEffectiveDocument(_catalog, "qualitylevels.xml", out XDocument? qualityLevels)
                || qualityLevels?.Root is null
                || !_sourceInputs.TryAdmitReuse(_catalog))
                return false;

            var result = new CharacterCreationFoundationEffectSources(
                _settingsProfileId,
                _rawProfileInputsDigest,
                Array.AsReadOnly(_enabledSourcebooks.OrderBy(book => book, StringComparer.Ordinal).ToArray()),
                skills.ToString(SaveOptions.DisableFormatting),
                qualities.ToString(SaveOptions.DisableFormatting),
                qualityLevels.ToString(SaveOptions.DisableFormatting));
            lock (_completionProjectionSync)
            {
                _foundationEffectSourcesSnapshot ??= result;
                sources = CopyFoundationEffectSources(_foundationEffectSourcesSnapshot);
            }
            return true;
        }

        private static CharacterCreationFoundationEffectSources CopyFoundationEffectSources(
            CharacterCreationFoundationEffectSources snapshot) => snapshot.CopyWithDetachedSourcebooks();

        public bool TryResolveCreationAttributePolicy(out CharacterCreationAttributePolicy? policy)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            policy = null;
            if (_sourceInputs.HasSourceDrift || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !CharacterCreationBuildMethods.IsSupported(_buildMethod)
                || !CharacterCreationPrerequisiteAuthorityDigest.IsCanonical(_rawProfileInputsDigest)
                || _karmaAttribute is not > 0 || _maxNumberMaxAttributesCreate is not >= 0
                || _alternateMetatypeAttributeKarma is null || _reverseAttributePriorityOrder is null)
                return false;
            var result = new CharacterCreationAttributePolicy(
                CharacterCreationAttributePolicy.SchemaV1, _settingsProfileId, _buildMethod,
                _karmaAttribute.Value, _maxNumberMaxAttributesCreate.Value,
                _alternateMetatypeAttributeKarma.Value, _reverseAttributePriorityOrder.Value,
                _rawProfileInputsDigest,
                [SettingsAnchor], string.Empty);
            policy = result with
            {
                AuthorityDigest = CharacterCreationAttributePolicyAuthority.ComputeDigest(result)
            };
            return true;
        }

        public bool TryResolveCreationKarmaSkillsPolicy(out CharacterCreationKarmaSkillsPolicy? policy)
            => TryResolveCreationSkillSpendingPolicy(CharacterCreationBuildMethods.Karma,
                CharacterCreationKarmaSkillsPolicy.SchemaV1, out policy);

        public bool TryResolveCreationPrioritySkillKarmaPolicy(out CharacterCreationKarmaSkillsPolicy? policy)
        {
            policy = null;
            return _buildMethod is CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen
                && TryResolveCreationSkillSpendingPolicy(_buildMethod,
                    CharacterCreationKarmaSkillsPolicy.PriorityPurchaseSchemaV1, out policy);
        }

        public bool TryResolveCreationLifeModuleSkillsPolicy(out CharacterCreationKarmaSkillsPolicy? policy)
            => TryResolveCreationSkillSpendingPolicy(CharacterCreationBuildMethods.LifeModules,
                CharacterCreationKarmaSkillsPolicy.LifeModulesSchemaV1, out policy);

        private bool TryResolveCreationSkillSpendingPolicy(string method, string schema,
            out CharacterCreationKarmaSkillsPolicy? policy)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            policy = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod != method
                || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId,
                    string.Empty, out var settings) || settings is null
                || method == CharacterCreationBuildMethods.LifeModules && ReadValue(settings, "buildmethod") != method
                || !TryReadKarmaCost(settings, "karmanewactiveskill", out int newActive)
                || !TryReadKarmaCost(settings, "karmaimproveactiveskill", out int improveActive)
                || !TryReadKarmaCost(settings, "karmanewknowledgeskill", out int newKnowledge)
                || !TryReadKarmaCost(settings, "karmaimproveknowledgeskill", out int improveKnowledge)
                || !TryReadKarmaCost(settings, "karmanewskillgroup", out int newGroup)
                || !TryReadKarmaCost(settings, "karmaimproveskillgroup", out int improveGroup)
                || !TryReadKarmaCost(settings, "karmaspecialization", out int specialization)
                || !TryReadKarmaCost(settings, "karmaknospecialization", out int knowledgeSpecialization)
                || !TryReadCreationSkillCap(settings, "maxskillratingcreate", "maxskillrating", out int activeCap)
                || !TryReadCreationSkillCap(settings, "maxknowledgeskillratingcreate", "maxknowledgeskillrating", out int knowledgeCap)
                || !CharacterCreationSkillGroupPolicyAuthority.TryResolve(settings,
                    out bool useBroken, out bool strict, out bool specBreak)
                || !TryReadOptionalStrictBoolean(settings, "allowpointbuyspecializationsonkarmaskills", false, out bool pointSpecs)
                || !TryReadOptionalStrictBoolean(settings, "compensateskillgroupkarmadifference", false, out bool compensate)
                || !TryReadOptionalStrictBoolean(settings, "allowskillregrouping", true, out bool regroup))
                return false;
            string expression = ReadUniqueScalar(settings, "knowledgepointsexpression", out bool expressionValid);
            if (!expressionValid || string.IsNullOrWhiteSpace(expression) || _sourceInputs.HasSourceDrift)
                return false;
            var result = new CharacterCreationKarmaSkillsPolicy(
                schema, _settingsProfileId, _rawProfileInputsDigest,
                newActive, improveActive, newKnowledge, improveKnowledge, newGroup, improveGroup,
                specialization, knowledgeSpecialization, activeCap, knowledgeCap, expression,
                useBroken, strict, specBreak, pointSpecs, compensate,
                [SettingsAnchor], string.Empty)
                { AllowSkillRegrouping = schema == CharacterCreationKarmaSkillsPolicy.PriorityPurchaseSchemaV1 ? regroup : null };
            policy = result with { AuthorityDigest = CharacterCreationKarmaSkillsPolicyAuthority.ComputeDigest(result) };
            return true;
        }

        public bool TryResolveCreationKarmaResourcesPolicy(out CharacterCreationKarmaResourcesPolicy? policy)
            => TryResolveCreationResourceSpendingPolicy(CharacterCreationBuildMethods.Karma,
                CharacterCreationKarmaResourcesPolicy.SchemaV1, out policy);

        public bool TryResolveCreationLifeModuleResourcesPolicy(out CharacterCreationKarmaResourcesPolicy? policy)
            => TryResolveCreationResourceSpendingPolicy(CharacterCreationBuildMethods.LifeModules,
                CharacterCreationKarmaResourcesPolicy.LifeModulesSchemaV1, out policy);

        private bool TryResolveCreationResourceSpendingPolicy(string method, string schema,
            out CharacterCreationKarmaResourcesPolicy? policy)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            policy = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod != method
                || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId,
                    string.Empty, out var settings) || settings is null
                || method == CharacterCreationBuildMethods.LifeModules && ReadValue(settings, "buildmethod") != method
                || !TryReadOptionalStrictBoolean(settings, "unrestrictednuyen", false, out bool unrestricted))
                return false;
            var maximumNodes = settings.Elements("nuyenmaxbp").Take(2).ToArray();
            decimal maximum = 10; // CharacterSettings' absent-field default, not a UI default.
            if (maximumNodes.Length > 1 || maximumNodes.Length == 1
                && (!ScalarDecimal(maximumNodes[0], out maximum) || maximum < 0)) return false;
            maximum = unrestricted ? int.MaxValue : Math.Min(maximum, int.MaxValue);
            var expressions = settings.Elements("chargenkarmatonuyenexpression").Take(2).ToArray();
            string expression;
            if (expressions.Length == 0)
            {
                var legacy = settings.Elements("nuyenperbpwftm").Take(2).ToArray();
                decimal rate = 2000; // Exact absent-field default used by the legacy shim.
                if (legacy.Length > 1 || legacy.Length == 1
                    && (!ScalarDecimal(legacy[0], out rate) || rate <= 0)) return false;
                expression = "{Karma} * " + rate.ToString(CultureInfo.InvariantCulture) + " + {PriorityNuyen}";
            }
            else
            {
                if (expressions.Length != 1 || expressions[0].HasAttributes || expressions[0].HasElements)
                    return false;
                expression = expressions[0].Value;
                if (!expression.Contains("{PriorityNuyen}", StringComparison.Ordinal))
                    expression = "(" + expression + ") + {PriorityNuyen}"; // CharacterSettings load shim.
            }
            var result = new CharacterCreationKarmaResourcesPolicy(schema,
                _settingsProfileId, _rawProfileInputsDigest, expression, maximum,
                [SettingsAnchor, CharacterCreationResourcesSourceAnchors.LegacyTotal,
                    CharacterCreationResourcesSourceAnchors.LegacyMaximumInvestment], string.Empty);
            result = result with { AuthorityDigest = CharacterCreationKarmaResourcesRules.ComputePolicyDigest(result) };
            if (_sourceInputs.HasSourceDrift || !CharacterCreationKarmaResourcesRules.IsValidSpendingPolicy(result, schema)) return false;
            policy = result;
            return true;

            static bool ScalarDecimal(XElement node, out decimal value)
            {
                value = 0;
                return !node.HasAttributes && !node.HasElements && decimal.TryParse(node.Value,
                    NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign
                        | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
            }
        }

        public bool TryResolveCreationKarmaContactsPolicy(out CharacterCreationKarmaContactsPolicy? policy)
        {
            policy = null;
            return _buildMethod == CharacterCreationBuildMethods.Karma
                && TryResolveCreationContactsPolicy(out policy);
        }

        public bool TryResolveCreationContactsPolicy(out CharacterCreationKarmaContactsPolicy? policy)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            policy = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod is not (CharacterCreationBuildMethods.Karma
                    or CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen
                    or CharacterCreationBuildMethods.LifeModules)
                || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId,
                    string.Empty, out var settings) || settings is null) return false;
            var expressions = settings.Elements("contactpointsexpression").Take(2).ToArray();
            string expression;
            if (expressions.Length == 0)
            {
                // CharacterSettings' legacy load shim, not Android defaults.
                if (!TryReadOptionalStrictBoolean(settings, "usetotalvalueforcontacts", false, out bool total)
                    || !TryReadOptionalStrictBoolean(settings, "freecontactsmultiplierenabled", false, out bool enabled))
                    return false;
                int multiplier = 3;
                if (enabled)
                {
                    var nodes = settings.Elements("freekarmacontactsmultiplier").Take(2).ToArray();
                    if (nodes.Length > 1 || nodes.Length == 1 && !TryParseNonNegativeIntElement(nodes[0], out multiplier))
                        return false;
                }
                expression = (total ? "{CHA}" : "{CHAUnaug}") + " * " + multiplier.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                if (expressions.Length != 1 || expressions[0].HasAttributes || expressions[0].HasElements) return false;
                expression = expressions[0].Value;
            }
            int groupMultiplier = 1; // CharacterSettings._intKarmaContact.
            var costs = settings.Elements("karmacost").Take(2).ToArray();
            if (costs.Length > 1 || costs.Length == 1 && costs[0].HasAttributes) return false;
            var rates = costs.SingleOrDefault()?.Elements("karmacontact").Take(2).ToArray() ?? [];
            if (rates.Length > 1 || rates.Length == 1 && !TryParseNonNegativeIntElement(rates[0], out groupMultiplier)) return false;
            var result = new CharacterCreationKarmaContactsPolicy(CharacterCreationKarmaContactsPolicy.SchemaV1,
                _settingsProfileId, _rawProfileInputsDigest, expression, groupMultiplier,
                [SettingsAnchor,
                    "Chummer/Backend/Character Settings/CharacterSettings.cs#ContactPointsExpression",
                    "Chummer/Backend/Characters/Character.cs#ContactPoints",
                    CharacterCreationContactSourceAnchors.ContactPointCost,
                    CharacterCreationContactSourceAnchors.ContactPointBudget,
                    "Chummer/Backend/Characters/Character.cs#PositiveQualityKarma"], string.Empty);
            result = result with { AuthorityDigest = CharacterCreationKarmaContactsRules.PolicyDigest(result) };
            if (_sourceInputs.HasSourceDrift || !CharacterCreationKarmaContactsRules.IsValidPolicy(result)) return false;
            policy = result;
            return true;
        }

        public bool TryResolveCreationKarmaCarryoverPolicy(out CharacterCreationKarmaCarryoverPolicy? policy)
        {
            policy = null;
            return _buildMethod == CharacterCreationBuildMethods.Karma
                && TryResolveCreationCarryoverPolicy(out policy);
        }

        public bool TryResolveCreationCarryoverPolicy(out CharacterCreationKarmaCarryoverPolicy? policy)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            policy = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod is not (CharacterCreationBuildMethods.Karma
                    or CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen or CharacterCreationBuildMethods.LifeModules)
                || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId,
                    string.Empty, out var settings) || settings is null) return false;

            // CharacterSettings defaults apply only to absent nodes, never to
            // malformed or duplicate values supplied by a custom profile.
            int karma = 7;
            decimal nuyen = 5000m;
            var costs = settings.Elements("karmacost").Take(2).ToArray();
            if (costs.Length > 1 || costs.Length == 1 && costs[0].HasAttributes) return false;
            var karmaNodes = costs.SingleOrDefault()?.Elements("karmacarryover").Take(2).ToArray() ?? [];
            if (karmaNodes.Length > 1 || karmaNodes.Length == 1
                && !TryParseNonNegativeIntElement(karmaNodes[0], out karma)) return false;
            var nuyenNodes = settings.Elements("nuyencarryover").Take(2).ToArray();
            if (nuyenNodes.Length > 1 || nuyenNodes.Length == 1 && (nuyenNodes[0].HasAttributes
                || nuyenNodes[0].HasElements || !decimal.TryParse(nuyenNodes[0].Value,
                    NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign
                        | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out nuyen) || nuyen < 0)) return false;
            var result = new CharacterCreationKarmaCarryoverPolicy(CharacterCreationKarmaCarryoverPolicy.SchemaV1,
                _settingsProfileId, _rawProfileInputsDigest, karma, nuyen,
                [SettingsAnchor, CharacterCreationKarmaFinalizationBudgetRules.CarryoverAnchor], string.Empty);
            result = result with { AuthorityDigest = CharacterCreationKarmaFinalizationBudgetRules.PolicyDigest(result) };
            if (_sourceInputs.HasSourceDrift || !CharacterCreationKarmaFinalizationBudgetRules.IsValidPolicy(result)) return false;
            policy = result;
            return true;
        }

        public bool TryResolveCreationDefaultStartingNuyen(out CharacterCreationStartingNuyenSource? source)
            => TryResolveCreationStartingNuyenCore(null, out source);

        public bool TryResolveCreationKarmaDefaultStartingNuyen(out CharacterCreationStartingNuyenSource? source)
        {
            source = null;
            return _buildMethod == CharacterCreationBuildMethods.Karma
                && TryResolveCreationDefaultStartingNuyen(out source);
        }

        public bool TryResolveCreationKarmaStartingNuyen(Guid lifestyleSourceId, out CharacterCreationStartingNuyenSource? source)
        {
            source = null;
            return _buildMethod == CharacterCreationBuildMethods.Karma
                && TryResolveCreationStartingNuyenCore(lifestyleSourceId, out source);
        }

        public bool TryResolveCreationPriorityStartingNuyen(Guid lifestyleSourceId, out CharacterCreationStartingNuyenSource? source)
        {
            source = null;
            return _buildMethod is CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen
                && TryResolveCreationStartingNuyenCore(lifestyleSourceId, out source);
        }

        public bool TryResolveCreationLifeModuleStartingNuyen(Guid lifestyleSourceId, out CharacterCreationStartingNuyenSource? source)
        {
            source = null;
            return _buildMethod == CharacterCreationBuildMethods.LifeModules
                && TryResolveCreationStartingNuyenCore(lifestyleSourceId, out source);
        }

        private bool TryResolveCreationStartingNuyenCore(Guid? lifestyleSourceId, out CharacterCreationStartingNuyenSource? source)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            source = null;
            var lifestyles = _character.Elements("lifestyles").Take(2).ToArray();
            if (_sourceInputs.HasSourceDrift || lifestyleSourceId == Guid.Empty
                || _buildMethod is not (CharacterCreationBuildMethods.Karma
                    or CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen or CharacterCreationBuildMethods.LifeModules)
                || lifestyles.Length > 1 || lifestyles.Length == 1
                    && (lifestyles[0].HasAttributes || lifestyles[0].HasElements || !string.IsNullOrWhiteSpace(lifestyles[0].Value))
                || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryComputeEffectiveInputDigest(_catalog, "lifestyles.xml", out string sourceDigest)
                || !TryEnumerateTargets("lifestyles.xml", ["lifestyles"], "lifestyle", out var rows)) return false;
            // The default remains the exact free Street fallback. Purchased
            // choices use source identity, never a UI-supplied dice/cash amount.
            // Ambiguous/custom malformed rows fail closed in either mode.
            var candidates = rows.Where(row => lifestyleSourceId is { } id
                ? row.Elements("id").Any(node => Guid.TryParseExact(node.Value.Trim(), "D", out var value) && value == id)
                : row.Elements("name").Any(node => node.Value.Trim() == "Street")).Take(2).ToArray();
            if (candidates.Length != 1) return false;
            var row = candidates[0];
            var costs = row.Elements("cost").Take(2).ToArray();
            if (costs.Length != 1 || costs[0].HasAttributes || costs[0].HasElements
                || !decimal.TryParse(costs[0].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal cost)
                || cost < 0 || lifestyleSourceId is null && cost != 0) return false;
            var projected = CharacterCreationKarmaFinalizationBudgetRules.ProjectStartingCashSource(
                row.ToString(SaveOptions.DisableFormatting), _settingsProfileId, _rawProfileInputsDigest, sourceDigest);
            if (projected is null || !TryIsBookEnabled(projected.SourceBook, out bool enabled) || !enabled
                || _sourceInputs.HasSourceDrift) return false;
            source = projected;
            return true;
        }

        private static bool TryReadCreationSkillCap(XElement settings, string creationName, string careerName,
            out int cap)
            => CharacterCreationStandardPrioritySkillsRules.TryReadCreationRatingLimit(
                settings, creationName, careerName, out cap);

        public bool TryResolveCreationKarmaTalents(out CharacterCreationKarmaTalentCatalog? catalog)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            catalog = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.Karma
                || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out string qualityDigest)
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId,
                    string.Empty, out var settings) || settings is null
                || !TryReadKarmaCost(settings, "karmaquality", out int multiplier)
                || multiplier <= 0
                || !TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out var rows)
                || _character.Element("qualityrestriction") is not null
                // Current V3 reads the talent catalog independently of saved
                // selections. CompileCurrentCareerEffects1960 authenticates every
                // selected quality, talent flag and effect before current use.
                || _character.Element("qualities")?.Elements("quality").Any() == true
                    && !CanReadCurrentCareerTalentCatalog1983(rows))
                return false;
            string profileAnchor = SettingsAnchor;
            var options = new List<CharacterCreationKarmaTalentOption>
            {
                CharacterCreationKarmaTalentAuthority.Mundane(profileAnchor)
            };
            foreach (var row in rows.Where(item => item.Element("onlyprioritygiven") is not null
                && item.Element("bonus")?.Elements("enableattribute").Any() == true))
            {
                var option = CharacterCreationKarmaTalentAuthority.Project(row, multiplier,
                    _enabledSourcebooks.Contains(ReadValue(row, "source")));
                if (option is null) return false;
                options.Add(option);
            }
            if (_sourceInputs.HasSourceDrift || options.GroupBy(option => option.OptionId,
                StringComparer.Ordinal).Any(group => group.Count() != 1)) return false;
            var result = new CharacterCreationKarmaTalentCatalog(
                CharacterCreationKarmaTalentCatalog.SchemaV1, _settingsProfileId, _rawProfileInputsDigest,
                qualityDigest, multiplier, options.OrderBy(option => option.OptionId, StringComparer.Ordinal).ToArray(),
                [profileAnchor, "qualities.xml"], string.Empty);
            catalog = result with { AuthorityDigest = CharacterCreationKarmaTalentAuthority.ComputeDigest(result) };
            return true;
        }

        public bool TryResolveCreationKarmaMagicCatalog(out CharacterCreationKarmaMagicCatalog? catalog)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            catalog = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.Karma
                || !TryResolveCreationKarmaTalents(out var talents) || talents is null
                || !TryResolveMagicPurchaseInputs(out var policy, out string customDigest, out var slices, out var anchors)) return false;
            var result = new CharacterCreationKarmaMagicCatalog(CharacterCreationKarmaMagicCatalog.SchemaV1,
                _settingsProfileId, _rawProfileInputsDigest, customDigest, policy!, talents, slices,
                anchors.Concat(talents.SourceAnchorIds).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), string.Empty);
            catalog = result with { AuthorityDigest = CharacterCreationKarmaMagicRules.ComputeCatalogDigest(result) };
            return true;
        }

        public bool TryResolveCreationLifeModuleMagicCatalog(out CharacterCreationLifeModuleMagicCatalog? catalog)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            catalog = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.LifeModules)
                return false;
            // The source scope validates all previously captured inputs, including
            // settings, custom overlays, talents and every magic catalog. Only the
            // immutable-context projection is reusable, never a purchase or quote.
            CharacterCreationLifeModuleMagicCatalog? cached;
            lock (_completionProjectionSync) { cached = _lifeModuleMagicCatalogSnapshot; }
            if (cached is { } snapshot)
            {
                var detached = CopyLifeModuleMagicCatalog(snapshot);
                if (_sourceInputs.HasSourceDrift) return false;
                catalog = detached;
                return catalog is not null;
            }
            if (!TryResolveCreationLifeModuleTalents(out var talents) || talents is null
                || !TryResolveMagicPurchaseInputs(out var policy, out string customDigest, out var slices, out var anchors)) return false;
            var result = new CharacterCreationLifeModuleMagicCatalog(_settingsProfileId, _rawProfileInputsDigest,
                customDigest, policy!, talents, slices,
                anchors.Concat(talents.SourceAnchorIds).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), string.Empty);
            result = result with { AuthorityDigest = CharacterCreationLifeModuleMagicRules.ComputeCatalogDigest(result) };
            if (_sourceInputs.HasSourceDrift) return false;
            var frozen = CopyLifeModuleMagicCatalog(result);
            lock (_completionProjectionSync) { _lifeModuleMagicCatalogSnapshot = frozen; }
            if (_sourceInputs.HasSourceDrift) return false;
            catalog = result;
            return true;
        }

        private static CharacterCreationLifeModuleMagicCatalog CopyLifeModuleMagicCatalog(
            CharacterCreationLifeModuleMagicCatalog source) => source with
        {
            // Retain immutable strings; detach every mutable container both when
            // storing the private snapshot and when returning a projection.
            Policy = source.Policy with
            {
                SourceAnchorIds = source.Policy.SourceAnchorIds.ToArray(),
                PowerPointPolicy = source.Policy.PowerPointPolicy with
                {
                    SourceAnchorIds = source.Policy.PowerPointPolicy.SourceAnchorIds.ToArray()
                }
            },
            Talents = CopyLifeModuleTalentCatalog(source.Talents),
            Catalogs = source.Catalogs.Select(slice => slice with
            {
                Options = slice.Options.Select(option => option with
                {
                    SourceAnchorIds = option.SourceAnchorIds.ToArray(),
                    Blockers = option.Blockers.ToArray()
                }).ToArray()
            }).ToArray(),
            SourceAnchorIds = source.SourceAnchorIds.ToArray()
        };

        private bool TryResolveMagicPurchaseInputs(out CharacterCreationKarmaMagicPolicy? policy, out string customDigest,
            out IReadOnlyList<CharacterCreationKarmaMagicCatalogSlice> catalogs, out IReadOnlyList<string> anchors)
        {
            policy = null;
            customDigest = string.Empty;
            catalogs = [];
            anchors = [];
            if (_buildMethod is not (CharacterCreationBuildMethods.Karma or CharacterCreationBuildMethods.LifeModules)
                || _sourceInputs.HasSourceDrift
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId,
                    string.Empty, out var settings) || settings is null
                || !(_buildMethod == CharacterCreationBuildMethods.Karma
                    ? CharacterCreationKarmaMagicRules.TryCreatePolicy(_settingsProfileId, settingsDigest,
                        settings.ToString(SaveOptions.DisableFormatting), out policy)
                    : CharacterCreationKarmaMagicRules.TryCreateLifeModulePolicy(_settingsProfileId, settingsDigest,
                        settings.ToString(SaveOptions.DisableFormatting), out policy))
                || !TryComputeSelectedCustomDataInputsDigest(_customDirectories, out customDigest)
                || customDigest != _selectedCustomDataInputsDigest) return false;

            (string File, string Container, string Row, string Kind)[] sources =
            [
                ("traditions.xml", "traditions", "tradition", CharacterCreationMagicResonanceKinds.Tradition),
                ("streams.xml", "traditions", "tradition", CharacterCreationMagicResonanceKinds.Stream),
                ("powers.xml", "powers", "power", CharacterCreationMagicResonanceKinds.AdeptPower),
                ("spells.xml", "spells", "spell", CharacterCreationMagicResonanceKinds.Spell),
                ("complexforms.xml", "complexforms", "complexform", CharacterCreationMagicResonanceKinds.ComplexForm)
            ];
            var slices = new List<CharacterCreationKarmaMagicCatalogSlice>();
            var blockers = new List<string>();
            string[] books = _enabledSourcebooks.Order(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var source in sources)
            {
                if (!TryComputeEffectiveInputDigest(_catalog, source.File, out string digest)
                    || !TryEnumerateTargets(source.File, [source.Container], source.Row, out var rows)) return false;
                var options = CharacterCreationMagicResonanceAuthorityProjector.ProjectCatalog(
                    rows, source.Kind, digest, books, blockers, ResolveCreationAdeptSkillSource);
                // A visible choice must be applicable by this purchase lane.
                // Keep incomplete/custom or unsupported rows visible but disabled.
                slices.Add(new(source.Kind, digest, options.Select(option => option.IsEnabled
                    && !CharacterCreationMagicResonanceFinalizationRules.TryProjectOption(option, 1, out _)
                    ? option with { IsEnabled = false, Blockers = [CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported] }
                    : option).ToArray()));
            }
            if (blockers.Count != 0 || _sourceInputs.HasSourceDrift) return false;
            catalogs = slices.ToArray();
            anchors = policy!.SourceAnchorIds.Concat(sources.Select(source => source.File))
                .Concat(_customDirectories.Select(directory => $"customdata:{directory.Name}"))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            return true;
        }

        public bool TryResolveCreationKarmaGrantSources(string metatypeOptionId, string talentOptionId,
            out IReadOnlyList<CharacterCreationTalentQualitySource> metatypeQualities,
            out CharacterCreationTalentQualitySource? talentQuality)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            metatypeQualities = [];
            talentQuality = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.Karma
                || !TryResolveCreationMetatypeCatalog(out var metatypes) || !metatypes.IsAuthoritative
                || metatypes.Options.SingleOrDefault(option => option.OptionId == metatypeOptionId)
                    is not { IsEnabled: true, Blockers.Count: 0 } metatype
                || !TryResolveCreationKarmaTalents(out var talents) || talents is null
                || talents.Options.SingleOrDefault(option => option.OptionId == talentOptionId)
                    is not { IsEnabled: true, Blockers.Count: 0 } talent
                || !CharacterCreationKarmaTalentAuthority.IsCompatible(talent, metatype)
                || !TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out var qualities))
                return false;

            var references = metatype.GrantedQualities.Select(item => (Reference: item.Name, Selection: string.Empty))
                .Concat(talent.OptionId == CharacterCreationKarmaTalentCatalog.MundaneOptionId
                    ? [] : new[] { (Reference: talent.OptionId, Selection: string.Empty) }).ToArray();
            // Only a nested gear grant requires gear.xml. Mundane
            // finalization must not acquire unrelated spell or Priority catalogs.
            bool needsGear = qualities.Any(row => references.Any(reference =>
                    row.Element("name")?.Value == reference.Reference
                    || Guid.TryParse(reference.Reference, out var referenceId)
                        && Guid.TryParse(row.Element("id")?.Value, out var sourceId) && referenceId == sourceId)
                && row.Element("bonus")?.Elements("addgear").Any() == true);
            string gearDigest = string.Empty;
            XElement[] gear = [];
            if (needsGear && (!TryComputeEffectiveInputDigest(_catalog, "gear.xml", out gearDigest)
                || !TryEnumerateTargets("gear.xml", ["gears"], "gear", out gear)))
                return false;
            var blockers = new List<string>();
            var sources = CharacterCreationMagicResonanceAuthorityProjector.ResolveQualityReferences(
                references, qualities, gear, talents.SourceInputsDigest, gearDigest,
                _enabledSourcebooks.Order(StringComparer.Ordinal).ToArray(), blockers);
            if (_sourceInputs.HasSourceDrift || blockers.Count != 0 || sources.Length != references.Length)
                return false;
            for (int index = 0; index < metatype.GrantedQualities.Count; index++)
            {
                // A same-name replacement must not silently invert a racial
                // quality's polarity; the metatype source owns that declaration.
                string? category = XElement.Parse(sources[index].CanonicalSourceXml).Element("category")?.Value;
                if (!string.Equals(category, metatype.GrantedQualities[index].Polarity, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            var selectedTalent = talent.OptionId == CharacterCreationKarmaTalentCatalog.MundaneOptionId
                ? null : sources[^1];
            if (selectedTalent is not null && (selectedTalent.SourceId != talent.OptionId
                || CharacterCreationQualitiesRules.ComputeSourceNodeDigest(talent.SourceNodeXml) != talent.SourceNodeDigest
                || XElement.Parse(talent.SourceNodeXml, LoadOptions.None).ToString(SaveOptions.DisableFormatting)
                    != selectedTalent.CanonicalSourceXml))
                return false;
            metatypeQualities = sources.Take(metatype.GrantedQualities.Count).ToArray();
            talentQuality = selectedTalent;
            return true;
        }

        internal bool CaptureCurrentNativeMethodInputs1958()
        {
            if (_buildMethod != CharacterCreationBuildMethods.LifeModules)
                return !_sourceInputs.HasLifeModuleDependencyRecipe2040;
            // Historical recipes keep their exact created-character skip, including on
            // portable/profile replay. Only a new recipe requires these reads at capture.
            if (!_sourceInputs.HasLifeModuleDependencyRecipe2040
                && bool.TryParse(_character.Element("created")?.Value, out bool created) && created
                && _sourceInputs.Accounting?.HasNativeCurrentEnvironmentSemantics1958 != true) return true;
            // Native Career reconstruction also evaluates the metatype catalog. Its
            // racial quality/power/skill consumers must observe their inputs before
            // the snapshot is sealed. Replaying a retained snapshot still uses only
            // its recorded inputs; this does not grant access to missing live files.
            // Keep the historical recipe's existing read set unchanged.
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            return !_sourceInputs.HasSourceDrift
                && (!_sourceInputs.HasLifeModuleDependencyRecipe2040
                    || TryResolveCreationMetatypeCatalog(out var metatypes) && metatypes.IsAuthoritative)
                && TryReadSelectedLifeModulesDocument2852(out var modules) && modules?.Root is not null
                && TryLoadEffectiveDocument(_catalog, "qualitylevels.xml", out var levels) && levels?.Root is not null
                && !_sourceInputs.HasSourceDrift;
        }

        public bool TryResolveCurrentLifeModulesCatalog(out Chummer.Application.LifeModules.ILifeModulesCatalogService? catalog)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            catalog = null;
            return _sourceInputs.Accounting?.HasNativeCurrentEnvironmentSemantics1958 == true
                && TryReadLifeModulesCatalog(out catalog);
        }

        public bool TryResolveFinalizedLifeModuleSources(out Chummer.Application.LifeModules.ILifeModulesCatalogService? catalog,
            out CharacterCreationFoundationEffectSources? effects)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            catalog = null;
            effects = null;
            // A live Career context records these reads in its existing drift fence.
            // Retained legacy execution cannot acquire native semantics through this bridge.
            if (_sourceInputs.Accounting is not null
                    && !_sourceInputs.Accounting.HasNativeCurrentEnvironmentSemantics1958
                || _character.Elements("created").ToArray() is not [var created]
                || created.HasAttributes || created.HasElements
                || !bool.TryParse(created.Value, out bool finished) || !finished
                || _character.Elements("buildmethod").ToArray() is not [var method]
                || method.HasAttributes || method.HasElements
                || method.Value != CharacterCreationBuildMethods.LifeModules)
                return false;
            return TryReadLifeModulesCatalog(out catalog) && TryReadFoundationEffectSources(out effects);
        }

        private bool TryReadLifeModulesCatalog(out Chummer.Application.LifeModules.ILifeModulesCatalogService? catalog)
        {
            catalog = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.LifeModules
                || !TryReadSelectedLifeModulesDocument2852(out var effective) || effective?.Root is null)
                return false;
            byte[] bytes;
            string path = Path.Combine(_catalog.BaseDataPath, "lifemodules.xml");
            if (SourceFileExists(path) && TryLoadXml(path, out var original) && XNode.DeepEquals(original, effective))
                bytes = _sourceInputs.ReadAllBytes(path);
            else
                bytes = System.Text.Encoding.UTF8.GetBytes(effective.ToString(SaveOptions.DisableFormatting));
            // Same native parser and native authority digest, now over retained bytes.
            // Preserve original bytes when the ordered effective document is unchanged.
            var retained = new XmlLifeModulesCatalogService(bytes.AsMemory());
            _ = retained.GetAuthority();
            if (_sourceInputs.HasSourceDrift) return false;
            catalog = retained;
            return true;
        }

        public bool TryResolveCurrentMetatypeGrantSources(string metatypeOptionId,
            out IReadOnlyList<CharacterCreationTalentQualitySource> metatypeQualities)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            metatypeQualities = [];
            if (_sourceInputs.HasSourceDrift || _sourceInputs.Accounting?.HasNativeCurrentEnvironmentSemantics1958 != true
                || _buildMethod is not (CharacterCreationBuildMethods.Karma or CharacterCreationBuildMethods.LifeModules)
                || !TryResolveCreationMetatypeCatalog(out var metatypes) || !metatypes.IsAuthoritative
                || metatypes.Options.SingleOrDefault(option => option.OptionId == metatypeOptionId)
                    is not { IsEnabled: true, Blockers.Count: 0 } metatype
                || !TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out string qualityDigest)
                || !TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out var qualities))
                return false;
            var references = metatype.GrantedQualities.Select(item => (Reference: item.Name, Selection: string.Empty)).ToArray();
            bool needsGear = qualities.Any(row => references.Any(reference => row.Element("name")?.Value == reference.Reference)
                && row.Element("bonus")?.Elements("addgear").Any() == true);
            string gearDigest = string.Empty;
            XElement[] gear = [];
            if (needsGear && (!TryComputeEffectiveInputDigest(_catalog, "gear.xml", out gearDigest)
                || !TryEnumerateTargets("gear.xml", ["gears"], "gear", out gear))) return false;
            var blockers = new List<string>();
            var sources = CharacterCreationMagicResonanceAuthorityProjector.ResolveQualityReferences(
                references, qualities, gear, qualityDigest, gearDigest,
                _enabledSourcebooks.Order(StringComparer.Ordinal).ToArray(), blockers);
            if (_sourceInputs.HasSourceDrift || blockers.Count != 0 || sources.Length != references.Length
                || sources.Where((source, index) => !string.Equals(
                    XElement.Parse(source.CanonicalSourceXml).Element("category")?.Value,
                    metatype.GrantedQualities[index].Polarity, StringComparison.OrdinalIgnoreCase)).Any()) return false;
            metatypeQualities = sources;
            return true;
        }

        public bool TryResolveCreationLifeModuleMetatypeSources(string metatypeOptionId,
            out IReadOnlyList<CharacterCreationTalentQualitySource> metatypeQualities)
        {
            return TryResolveLifeModuleMetatypeSources8582(metatypeOptionId, null, out metatypeQualities);
        }

        public bool TryResolveCreationLifeModuleMetatypeSources(CharacterCreationMetatypeSelectionIdentity identity,
            out IReadOnlyList<CharacterCreationTalentQualitySource> metatypeQualities)
        {
            metatypeQualities = [];
            return identity is not null && CharacterCreationMetatypeSelectionRules.IsValid(identity)
                && TryResolveLifeModuleMetatypeSources8582(identity.MetavariantOptionId ?? identity.ParentMetatypeOptionId,
                    identity, out metatypeQualities);
        }

        private bool TryResolveLifeModuleMetatypeSources8582(string metatypeOptionId,
            CharacterCreationMetatypeSelectionIdentity? identity,
            out IReadOnlyList<CharacterCreationTalentQualitySource> metatypeQualities)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            metatypeQualities = [];
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.LifeModules
                || !TryResolveCreationMetatypeCatalog(out var metatypes) || !metatypes.IsAuthoritative
                || CharacterCreationMetatypeSelectionRules.Resolve(metatypes, metatypeOptionId, identity)
                    is not { IsEnabled: true, Blockers.Count: 0 } metatype
                || !TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out string qualityDigest)
                || !TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out var qualities))
                return false;
            var references = metatype.GrantedQualities.Select(item => (Reference: item.Name, Selection: string.Empty)).ToArray();
            bool needsGear = qualities.Any(row => references.Any(reference => row.Element("name")?.Value == reference.Reference)
                && row.Element("bonus")?.Elements("addgear").Any() == true);
            string gearDigest = string.Empty;
            XElement[] gear = [];
            if (needsGear && (!TryComputeEffectiveInputDigest(_catalog, "gear.xml", out gearDigest)
                || !TryEnumerateTargets("gear.xml", ["gears"], "gear", out gear))) return false;
            var blockers = new List<string>();
            var sources = CharacterCreationMagicResonanceAuthorityProjector.ResolveQualityReferences(
                references, qualities, gear, qualityDigest, gearDigest,
                _enabledSourcebooks.Order(StringComparer.Ordinal).ToArray(), blockers);
            if (_sourceInputs.HasSourceDrift || blockers.Count != 0 || sources.Length != references.Length
                || sources.Where((source, index) => !string.Equals(
                    XElement.Parse(source.CanonicalSourceXml).Element("category")?.Value,
                    metatype.GrantedQualities[index].Polarity, StringComparison.OrdinalIgnoreCase)).Any()) return false;
            if ((metatype.MetatypeIdentity is not null || CharacterCreationLifeModulePixie9115.IsPixie(metatype))
                && (!CharacterCreationLifeModuleRacialGrants8590.TryProject(metatype, sources, qualityDigest, out _, out var racialEffects)
                    || !TryValidateLifeModuleRacialSkillTargets8590(racialEffects) || !TryValidateNamedRacialSkills9115(racialEffects))) return false;
            metatypeQualities = sources;
            return true;
        }

        public bool TryResolveCreationLifeModuleTalents(out CharacterCreationLifeModuleTalentCatalog? catalog)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            catalog = null;
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.LifeModules)
                return false;
            // Enter revalidates every captured byte, identity and directory,
            // including lazily resolved spell/spirit restrictions. Reuse only
            // this exact context's source projection, never a selected talent
            // or an admitted purchase. No caller owns the retained collections.
            CharacterCreationLifeModuleTalentCatalog? cached;
            lock (_completionProjectionSync) { cached = _lifeModuleTalentCatalogSnapshot; }
            if (cached is { } snapshot)
            {
                var detached = CopyLifeModuleTalentCatalog(snapshot);
                if (_sourceInputs.HasSourceDrift) return false;
                catalog = detached;
                return true;
            }
            if (_sourceInputs.HasSourceDrift || _buildMethod != CharacterCreationBuildMethods.LifeModules
                || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out string qualityDigest)
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId,
                    string.Empty, out var settings) || settings is null
                || ReadValue(settings, "buildmethod") != CharacterCreationBuildMethods.LifeModules
                || !TryReadKarmaCost(settings, "karmaquality", out int multiplier) || multiplier <= 0
                || !TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out var rows)
                || _character.Element("qualityrestriction") is not null
                // The current consumer reconciles the retained module archive,
                // talent/grant owners and saved effects; this is catalog access,
                // not authorization of those selections or of finalization.
                || _character.Element("qualities")?.Elements("quality").Any() == true
                    && !CanReadCurrentCareerTalentCatalog1983(rows))
                return false;
            string profileAnchor = SettingsAnchor;
            var options = new List<CharacterCreationKarmaTalentOption>
            {
                CharacterCreationKarmaTalentAuthority.Mundane(profileAnchor)
            };
            var unlocks = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                { [CharacterCreationKarmaTalentCatalog.MundaneOptionId] = [] };
            foreach (var row in rows.Where(item => item.Element("onlyprioritygiven") is not null
                && item.Element("bonus")?.Elements("enableattribute").Any() == true))
            {
                // Match the quality/gear resolver's normalized node representation;
                // the effective file digest still binds the original source bytes.
                var canonical = XElement.Parse(row.ToString(SaveOptions.DisableFormatting), LoadOptions.None);
                var option = CharacterCreationKarmaTalentAuthority.Project(canonical, multiplier,
                    _enabledSourcebooks.Contains(ReadValue(row, "source")),
                    ResolveTalentRestrictions(canonical, qualityDigest));
                if (option is null) return false;
                if (!CharacterCreationLifeModuleTalentAuthority.TryProjectUnlockChoices(option, out var choices))
                    option = option with { IsEnabled = false,
                        Blockers = option.Blockers.Append(CharacterCreationKarmaTalentCatalog.UnsupportedSource).Distinct(StringComparer.Ordinal).ToArray() };
                unlocks[option.OptionId] = choices;
                options.Add(option);
            }
            if (_sourceInputs.HasSourceDrift || options.GroupBy(option => option.OptionId,
                StringComparer.Ordinal).Any(group => group.Count() != 1)) return false;
            var result = new CharacterCreationLifeModuleTalentCatalog(
                CharacterCreationLifeModuleTalentCatalog.SchemaV1, _settingsProfileId, _rawProfileInputsDigest,
                qualityDigest, multiplier, options.OrderBy(option => option.OptionId, StringComparer.Ordinal).ToArray(), unlocks,
                options.Any(option => option.Restrictions is not null)
                    ? [profileAnchor, "qualities.xml", "spells.xml", "traditions.xml"]
                    : [profileAnchor, "qualities.xml"], string.Empty);
            result = result with { AuthorityDigest = CharacterCreationLifeModuleTalentAuthority.ComputeDigest(result) };
            if (_sourceInputs.HasSourceDrift) return false;
            var frozen = CopyLifeModuleTalentCatalog(result);
            lock (_completionProjectionSync) { _lifeModuleTalentCatalogSnapshot = frozen; }
            if (_sourceInputs.HasSourceDrift) return false;
            catalog = result;
            return true;
        }

        // Only catalog enumeration is permitted here. The current consumer must
        // still reconstruct and compare all selected effects before use. Preserve
        // the empty-quality precondition for every Creation/finalization context.
        private bool CanReadCurrentCareerTalentCatalog1983(IReadOnlyList<XElement> sources)
        {
            if (_sourceInputs.Accounting?.HasNativeCurrentEnvironmentSemantics1958 != true
                || ReadValue(_character, "buildmethod") != _buildMethod
                || ReadValue(_character, "settings") != _settingsProfileId
                || !bool.TryParse(ReadValue(_character, "created"), out bool created) || !created
                || _character.Elements("qualities").ToArray() is not [var qualities]
                || qualities.HasAttributes || qualities.Elements().Any(row => row.Name != "quality")) return false;
            var owners = new HashSet<Guid>();
            XDocument? modules = null;
            foreach (var selected in qualities.Elements())
            {
                if (!Guid.TryParseExact(ReadValue(selected, "guid"), "D", out var owner) || owner == Guid.Empty
                    || !owners.Add(owner) || !Guid.TryParseExact(ReadValue(selected, "sourceid"), "D", out var id)
                    || id == Guid.Empty) return false;
                IEnumerable<XElement> definitions = sources;
                if (ReadValue(selected, "qualitysource") == "LifeModule")
                {
                    if (_buildMethod != CharacterCreationBuildMethods.LifeModules
                        || modules is null && (!TryReadSelectedLifeModulesDocument2852(out modules)
                            || modules?.Root is null)) return false;
                    // Module owners use the native module/version source ID. Their
                    // archived sequence, parent and effects are reconciled by the
                    // current Career compiler, not by a quality catalog lookup.
                    definitions = modules!.Descendants().Where(row => row.Element("id") is not null);
                }
                if (definitions.Count(row => Guid.TryParse(ReadValue(row, "id"), out var sourceId)
                    && sourceId == id && ReadValue(row, "name") == ReadValue(selected, "name")) != 1) return false;
            }
            return !_sourceInputs.HasSourceDrift;
        }

        private static CharacterCreationLifeModuleTalentCatalog CopyLifeModuleTalentCatalog(
            CharacterCreationLifeModuleTalentCatalog source) => source with
        {
            Options = source.Options.Select(option => option with
            {
                SourceAnchorIds = option.SourceAnchorIds.ToArray(),
                Blockers = option.Blockers.ToArray(),
                Restrictions = option.Restrictions is { } restrictions ? restrictions with
                {
                    SpellCategories = restrictions.SpellCategories.ToArray(),
                    SpiritCategories = restrictions.SpiritCategories.ToArray()
                } : null
            }).ToArray(),
            SkillUnlockChoices = source.SkillUnlockChoices.ToDictionary(
                pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value.ToArray(), StringComparer.Ordinal),
            SourceAnchorIds = source.SourceAnchorIds.ToArray()
        };

        private CharacterCreationTalentRestrictionCatalog? ResolveTalentRestrictions(XElement quality, string qualityDigest)
        {
            // Only the paired, explicitly typed prompts can be answered by this catalog.
            // Ordinary talents need not load either extra source file.
            if (quality.Element("bonus")?.Element("limitspellcategory") is not { } spellPrompt
                || quality.Element("bonus")?.Element("limitspiritcategory") is null
                || !string.IsNullOrWhiteSpace(spellPrompt.Value)) return null;
            var blockers = new List<string>();
            var sources = CharacterCreationMagicResonanceAuthorityProjector.ResolveQualityReferences(
                [(Reference: ReadValue(quality, "id"), Selection: string.Empty)], [quality], [], qualityDigest, string.Empty,
                _enabledSourcebooks.Order(StringComparer.Ordinal).ToArray(), blockers);
            if (blockers.Count != 0 || sources.Length != 1
                || !TryComputeEffectiveInputDigest(_catalog, "spells.xml", out string spellsDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "traditions.xml", out string spiritsDigest)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, "traditions.xml", out string customSpiritsDigest)
                // Category-only legacy amendments have no id/name target locator.
                // Do not silently offer an unamended base category as effective truth.
                || !TryHasSelectedCustomDataInputFor(_customDirectories, "spells.xml", out bool customSpells) || customSpells
                || !TryLoadEffectiveDocument(_catalog, "spells.xml", out var spells)
                || spells?.Root?.Elements("categories").ToArray() is not [var categories]
                || !TryEnumerateTargets("traditions.xml", ["spirits"], "spirit", out var spirits)
                || !CharacterCreationTalentRestrictionAuthority.TryProjectCatalog(sources[0], categories, spirits,
                    spellsDigest, CharacterCreationMagicResonanceDigest.Compute(
                        new { Effective = spiritsDigest, Custom = customSpiritsDigest }), out var restrictions)
                || _sourceInputs.HasSourceDrift) return null;
            return restrictions;
        }

        public bool TryResolveCreationLifeModuleTalentSource(string optionId, out CharacterCreationTalentQualitySource? source)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            source = null;
            if (!TryResolveCreationLifeModuleTalents(out var catalog) || catalog is null
                || catalog.Options.SingleOrDefault(option => option.OptionId == optionId)
                    is not { IsEnabled: true, Blockers.Count: 0 } talent) return false;
            if (optionId == CharacterCreationKarmaTalentCatalog.MundaneOptionId) return !_sourceInputs.HasSourceDrift;
            if (!TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out var qualities)) return false;
            bool needsGear = XElement.Parse(talent.SourceNodeXml).Element("bonus")?.Elements("addgear").Any() == true;
            string gearDigest = string.Empty;
            XElement[] gear = [];
            if (needsGear && (!TryComputeEffectiveInputDigest(_catalog, "gear.xml", out gearDigest)
                || !TryEnumerateTargets("gear.xml", ["gears"], "gear", out gear))) return false;
            var blockers = new List<string>();
            var sources = CharacterCreationMagicResonanceAuthorityProjector.ResolveQualityReferences(
                [(Reference: optionId, Selection: string.Empty)], qualities, gear, catalog.SourceInputsDigest, gearDigest,
                _enabledSourcebooks.Order(StringComparer.Ordinal).ToArray(), blockers);
            if (_sourceInputs.HasSourceDrift || blockers.Count != 0 || sources.Length != 1
                || sources[0].CanonicalSourceXml != talent.SourceNodeXml) return false;
            source = sources[0];
            return true;
        }

        public bool TryResolveCreationPrerequisiteAuthority(
            out CharacterCreationPrerequisiteAuthority authority)
            => TryProjectCreationPrerequisiteAuthority3053(UsesCurrentCatalogSemantics, out authority);

        public bool TryResolveHistoricalCreationPrerequisiteAuthority3053(
            out CharacterCreationPrerequisiteAuthority authority)
        {
            authority = CharacterCreationPrerequisiteAuthority.Unavailable;
            // Preserve this context's retained inputs, source execution schema and
            // drift checks. Only the historical racial-option binder differs.
            return UsesCurrentCatalogSemantics
                && TryProjectCreationPrerequisiteAuthority3053(false, out authority);
        }

        private bool TryProjectCreationPrerequisiteAuthority3053(bool currentCatalogSemantics,
            out CharacterCreationPrerequisiteAuthority authority, bool sourceInputsValidatedOnEntry = false)
        {
            if (!TryProjectCreationPrerequisiteAuthorityCore3053(currentCatalogSemantics,
                    out authority, sourceInputsValidatedOnEntry)) return false;
            // Keep the cache's ordinary source projection intact. A historical
            // execution returns its independently matched catalog to every consumer,
            // including Magic and original-character bootstrap reconstruction.
            return _sourceInputs.Accounting is not { } accounting
                || accounting.TryApplyRetainedPrerequisite(ref authority);
        }

        private bool TryProjectCreationPrerequisiteAuthorityCore3053(bool currentCatalogSemantics,
            out CharacterCreationPrerequisiteAuthority authority, bool sourceInputsValidatedOnEntry)
        {
            // A historical provenance read must neither reuse nor overwrite the
            // current projection cache. Ordinary/V1 projection keeps its old cache.
            bool cacheProjection = currentCatalogSemantics == UsesCurrentCatalogSemantics;
            authority = CharacterCreationPrerequisiteAuthority.Unavailable;
            PrerequisiteProjectionEntry? retained;
            lock (_prerequisiteProjectionSync) { retained = _prerequisiteProjection; }
            // The context owns frozen character/profile/catalog inputs. Once its
            // projection is admitted, fresh byte/identity/membership validation
            // is sufficient: do not clone three complete XML trees just to find
            // the same entry again. An explicitly admitted synchronous operation
            // already owns the entry/exit fences, including inputs first read
            // by this projection. Repeated context methods must not rescan all
            // files inside that operation. Explicit TryCreateContext admission
            // remains fresh; ordinary/nested reads outside it still validate.
            if (cacheProjection && retained is not null
                && (sourceInputsValidatedOnEntry || _activeSynchronousOperation?.Contains(_sourceInputs) == true
                    ? !_sourceInputs.HasSourceDrift
                    : _sourceInputs.TryAdmitReuse(_catalog)))
            {
                var detached = CopyPrerequisiteAuthority(retained.Authority);
                if (!_sourceInputs.HasSourceDrift)
                {
                    authority = detached;
                    return true;
                }
            }

            using IDisposable sourceInputScope = _sourceInputs.Enter();
            if (string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(
                    _catalog,
                    SettingsFile,
                    out string currentSettingsInputsDigest)
                || !TryComputeRawBaseFileDigest(
                    _catalog,
                    "priorities.xml",
                    out string currentRawPrioritiesXmlDigest)
                || !TryComputeEffectiveInputDigest(
                    _catalog,
                    "priorities.xml",
                    out string currentEffectivePrioritiesInputsDigest)
                || !TryComputeSelectedPriorityCustomDataInputsDigest(
                    _customDirectories,
                    out string currentPriorityCustomDataInputsDigest)
                || !TryLoadCreationPriorityDocument(
                    _catalog,
                    _customDirectories,
                    out XDocument? document,
                    out bool customDataUnsupported,
                    out string[] customSourceAnchors)
                || document?.Root is null
                || !TryComputeSelectedCustomDataInputsDigest(
                    _customDirectories,
                    out string currentCustomDataInputsDigest)
                || !TryHasSelectedCustomDataInputFor(
                    _customDirectories,
                    "metatypes.xml",
                    out bool hasMetatypeCustomData)
                || !TryComputeRawBaseFileDigest(
                    _catalog,
                    "metatypes.xml",
                    out string currentRawMetatypesXmlDigest)
                || !TryComputeEffectiveInputDigest(
                    _catalog,
                    "metatypes.xml",
                    out string currentEffectiveMetatypesInputsDigest)
                || !TryLoadEffectiveDocument(
                    _catalog,
                    "metatypes.xml",
                    out XDocument? metatypesDocument)
                || metatypesDocument?.Root is null
                || !TryHasEnabledOverlayInput(
                    _catalog,
                    "metatypes.xml",
                    out bool hasMetatypeOverlay)
                || !TryHasSelectedCustomDataInputFor(
                    _customDirectories,
                    "skills.xml",
                    out bool hasSkillCustomData)
                || !TryComputeRawBaseFileDigest(
                    _catalog,
                    "skills.xml",
                    out string currentRawSkillsXmlDigest)
                || !TryComputeEffectiveInputDigest(
                    _catalog,
                    "skills.xml",
                    out string currentEffectiveSkillsInputsDigest)
                || !TryLoadEffectiveDocument(
                    _catalog,
                    "skills.xml",
                    out XDocument? skillsDocument)
                || skillsDocument?.Root is null)
            {
                return false;
            }

            if (!TryProjectCurrentSourceDocument("metatypes.xml", [("metatypes", "metatype")], ref metatypesDocument)
                || !TryProjectCurrentSourceDocument("skills.xml", [("skills", "skill"), ("knowledgeskills", "skill")], ref skillsDocument))
                return false;

            var blockers = new List<string>(_prerequisiteProfileBlockers);
            if (_sourceInputs.HasSourceDrift)
                blockers.Add(CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            if (!string.Equals(
                    BindSelectedProfile(currentSettingsInputsDigest, _settingsProfileId),
                    _rawProfileInputsDigest,
                    StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.SettingsProfileDrift);
            }
            if (string.IsNullOrWhiteSpace(_rawPrioritiesXmlDigest)
                || string.IsNullOrWhiteSpace(_effectivePrioritiesInputsDigest)
                || string.IsNullOrWhiteSpace(_selectedPriorityCustomDataInputsDigest))
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            }
            else if (!string.Equals(
                         currentRawPrioritiesXmlDigest,
                         _rawPrioritiesXmlDigest,
                         StringComparison.Ordinal)
                     || !string.Equals(
                         currentEffectivePrioritiesInputsDigest,
                         _effectivePrioritiesInputsDigest,
                         StringComparison.Ordinal)
                     || !string.Equals(
                         currentPriorityCustomDataInputsDigest,
                         _selectedPriorityCustomDataInputsDigest,
                         StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.PrioritiesSourceDrift);
            }
            if (customDataUnsupported)
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.PriorityCustomDataUnsupported);
            }
            if (string.IsNullOrWhiteSpace(_selectedCustomDataInputsDigest))
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            }
            else if (!string.Equals(
                         currentCustomDataInputsDigest,
                         _selectedCustomDataInputsDigest,
                         StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.CustomDataDrift);
            }
            if (hasMetatypeCustomData && !UsesCurrentCatalogSemantics)
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.MetatypeCustomDataUnsupported);
            }
            if (hasMetatypeOverlay)
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.MetatypeOverlayUnsupported);
            }
            if (!string.Equals(
                    currentRawMetatypesXmlDigest,
                    _rawMetatypesXmlDigest,
                    StringComparison.Ordinal)
                || !string.Equals(
                    currentEffectiveMetatypesInputsDigest,
                    _effectiveMetatypesInputsDigest,
                    StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.MetatypeSourceDrift);
            }
            if (hasSkillCustomData && !UsesCurrentCatalogSemantics)
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.SkillCustomDataUnsupported);
            }
            if (string.IsNullOrWhiteSpace(_rawSkillsXmlDigest)
                || string.IsNullOrWhiteSpace(_effectiveSkillsInputsDigest)
                || !string.Equals(
                    currentRawSkillsXmlDigest,
                    _rawSkillsXmlDigest,
                    StringComparison.Ordinal)
                || !string.Equals(
                    currentEffectiveSkillsInputsDigest,
                    _effectiveSkillsInputsDigest,
                    StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.SkillsSourceDrift);
            }

            var projectionContext = new CharacterCreationPrerequisiteProjectionContext(
                SettingsProfileId: _settingsProfileId,
                BuildMethod: _prerequisiteBuildMethod,
                CreationKarmaTotal: _creationKarmaTotal,
                PriorityArray: _priorityArray,
                PriorityTable: _priorityTable,
                SumToTenTarget: _sumToTenTarget,
                RawProfileInputsDigest: _rawProfileInputsDigest,
                RawPrioritiesXmlDigest: _rawPrioritiesXmlDigest,
                EffectivePrioritiesInputsDigest: _effectivePrioritiesInputsDigest,
                SelectedPriorityCustomDataInputsDigest: _selectedPriorityCustomDataInputsDigest,
                SelectedCustomDataInputsDigest: _selectedCustomDataInputsDigest,
                RawMetatypesXmlDigest: _rawMetatypesXmlDigest,
                EffectiveMetatypesInputsDigest: _effectiveMetatypesInputsDigest,
                RawSkillsXmlDigest: _rawSkillsXmlDigest,
                EffectiveSkillsInputsDigest: _effectiveSkillsInputsDigest,
                EnabledSourcebooks: _enabledSourcebooks
                    .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                MaxNumberMaxAttributesCreate: _maxNumberMaxAttributesCreate,
                KarmaAttribute: _karmaAttribute,
                AlternateMetatypeAttributeKarma: _alternateMetatypeAttributeKarma,
                ReverseAttributePriorityOrder: _reverseAttributePriorityOrder,
                SourceAnchorIds:
                [
                    SettingsAnchor,
                    "priorities.xml",
                    "metatypes.xml",
                    "skills.xml",
                    .. _customDirectories.Select(directory => $"customdata:{directory.Name}"),
                    .. customSourceAnchors
                ],
                Blockers: blockers, SourceExecutionSchema: _sourceInputs.CreationSourceExecutionSchema);

            // Cold or drifted contexts retain the full source/projection path.
            // A concurrent cold reader may have filled the entry in the meantime;
            // compare the complete context before sharing its private projection.
            // Life Modules still has no Priority-editor authority. Its stable
            // method rejection carries a large catalog used by dependent reads;
            // detach and reuse that observation without promoting it to success.
            // Any additional profile/source blocker remains non-cacheable.
            bool reusableMethodRejection = _prerequisiteBuildMethod == CharacterCreationBuildMethods.LifeModules
                && blockers.Count == 1
                && blockers[0] == CharacterCreationPrerequisiteBlockers.BuildMethodUnsupported;
            bool reusableContext = blockers.Count == 0 || reusableMethodRejection;
            if (cacheProjection && reusableContext && !_sourceInputs.HasSourceDrift)
            {
                PrerequisiteProjectionEntry? cached;
                lock (_prerequisiteProjectionSync) { cached = _prerequisiteProjection; }
                if (cached is not null && SamePrerequisiteContext(cached.Context, projectionContext))
                {
                    var detached = CopyPrerequisiteAuthority(cached.Authority);
                    if (!_sourceInputs.HasSourceDrift)
                    {
                        authority = detached;
                        return true;
                    }
                }
            }

            if (_sourceInputs.HasSourceDrift
                && !blockers.Contains(CharacterCreationPrerequisiteBlockers.AuthorityUnavailable))
                blockers.Add(CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            _sourceInputs.RecordPrerequisiteProjection();
            var priorityVariants = new CharacterCreationMetatypeCatalogProjector.PriorityVariantProjection(
                projectionContext.EnabledSourcebooks, projectionContext.SourceExecutionSchema);
            var projected = CharacterCreationPrerequisiteAuthorityProjector.Project(
                document, metatypesDocument, skillsDocument, projectionContext, candidate =>
                    !_sourceInputs.HasSourceDrift
                    && TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out string racialQualityDigest)
                    && TryResolveRacialQualitySources(metatypesDocument, out var racialQualities, priorityVariants)
                        ? currentCatalogSemantics
                            ? BindCurrentCreationRacialOptions1950(candidate, metatypesDocument, racialQualities,
                                racialQualityDigest, projectionContext.EnabledSourcebooks, projectionContext.SourceExecutionSchema, priorityVariants)
                            : CharacterCreationPriorityRacialAuthority.BindOptions(candidate, metatypesDocument,
                                racialQualities, racialQualityDigest, projectionContext.EnabledSourcebooks, projectionContext.SourceExecutionSchema, priorityVariants)
                        : candidate, priorityVariants);
            if ((projected.IsAuthoritative && blockers.Count == 0)
                || (reusableMethodRejection && !projected.IsAuthoritative
                && projected.Blockers.Count == 1
                && projected.Blockers[0] == CharacterCreationPrerequisiteBlockers.BuildMethodUnsupported))
            {
                // The private graph is never returned, even on the first miss.
                var detached = CopyPrerequisiteAuthority(projected);
                if (!_sourceInputs.HasSourceDrift)
                {
                    var entry = new PrerequisiteProjectionEntry(CopyPrerequisiteContext(projectionContext), projected);
                    // No IO, source-snapshot lock, or callback under this lock.
                    // Concurrent misses may independently build equivalent entries.
                    if (cacheProjection)
                        lock (_prerequisiteProjectionSync) { _prerequisiteProjection = entry; }
                    if (!_sourceInputs.HasSourceDrift)
                    {
                        authority = detached;
                        return true;
                    }
                }
            }

            // Preserve the original non-authoritative projection. If a concurrent
            // reader observed drift during projection/copy, include that blocker
            // through the same projector rather than returning the earlier success.
            if (_sourceInputs.HasSourceDrift
                && !blockers.Contains(CharacterCreationPrerequisiteBlockers.AuthorityUnavailable))
            {
                blockers.Add(CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
                _sourceInputs.RecordPrerequisiteProjection();
                projected = CharacterCreationPrerequisiteAuthorityProjector.Project(
                    document, metatypesDocument, skillsDocument, projectionContext);
            }
            authority = projected;
            return true;
        }

        private sealed record PrerequisiteProjectionEntry(
            CharacterCreationPrerequisiteProjectionContext Context,
            CharacterCreationPrerequisiteAuthority Authority);

        private static CharacterCreationPrerequisiteProjectionContext CopyPrerequisiteContext(
            CharacterCreationPrerequisiteProjectionContext source) => source with
        {
            PriorityArray = source.PriorityArray.ToArray(),
            EnabledSourcebooks = source.EnabledSourcebooks.ToArray(),
            SourceAnchorIds = source.SourceAnchorIds.ToArray(),
            Blockers = source.Blockers.ToArray()
        };

        private static bool SamePrerequisiteContext(CharacterCreationPrerequisiteProjectionContext left,
            CharacterCreationPrerequisiteProjectionContext right) =>
            left.PriorityArray.SequenceEqual(right.PriorityArray, StringComparer.Ordinal)
            && left.EnabledSourcebooks.SequenceEqual(right.EnabledSourcebooks, StringComparer.Ordinal)
            && left.SourceAnchorIds.SequenceEqual(right.SourceAnchorIds, StringComparer.Ordinal)
            && left.Blockers.SequenceEqual(right.Blockers, StringComparer.Ordinal)
            // Record equality covers remaining scalars. New mutable fields must
            // be copied/compared explicitly; record equality alone is insufficient.
            && (left with
            {
                PriorityArray = right.PriorityArray,
                EnabledSourcebooks = right.EnabledSourcebooks,
                SourceAnchorIds = right.SourceAnchorIds,
                Blockers = right.Blockers
            }) == right;

        private static CharacterCreationPrerequisiteAuthority CopyPrerequisiteAuthority(
            CharacterCreationPrerequisiteAuthority source) => source with
        {
            PriorityArray = source.PriorityArray.ToArray(),
            RankWeights = source.RankWeights.Select(rank => rank with
                { SourceAnchorIds = rank.SourceAnchorIds.ToArray() }).ToArray(),
            Options = source.Options.Select(option => option with
            {
                SourceAnchorIds = option.SourceAnchorIds.ToArray(),
                HeritageOptions = option.HeritageOptions.Select(heritage => heritage with
                {
                    Attributes = heritage.Attributes.ToArray(),
                    Blockers = heritage.Blockers.ToArray(),
                    SourceAnchorIds = heritage.SourceAnchorIds.ToArray(),
                    RacialGrantMetatype = heritage.RacialGrantMetatype is { } racialMetatype
                        ? CopyMetatypeOption8582(racialMetatype) : null,
                    RacialQualitySources = heritage.RacialQualitySources?.Select(quality => quality with
                    {
                        SourceAnchorIds = quality.SourceAnchorIds.ToArray(),
                        GrantedGearSources = quality.GrantedGearSources?.Select(gear => gear with
                            { SourceAnchorIds = gear.SourceAnchorIds.ToArray() }).ToArray()
                    }).ToArray()
                }).ToArray(),
                TalentOptions = option.TalentOptions.Select(talent => talent with
                {
                    GrantedQualities = talent.GrantedQualities.ToArray(),
                    Blockers = talent.Blockers.ToArray(),
                    SourceAnchorIds = talent.SourceAnchorIds.ToArray(),
                    ActiveSkillGrant = talent.ActiveSkillGrant is { } active ? active with
                    {
                        Options = active.Options.Select(choice => choice with
                        {
                            SourceAnchorIds = choice.SourceAnchorIds.ToArray(),
                            Blockers = choice.Blockers.ToArray()
                        }).ToArray(),
                        Blockers = active.Blockers.ToArray(),
                        SourceAnchorIds = active.SourceAnchorIds.ToArray(),
                        SpecificSkillChoiceNames = active.SpecificSkillChoiceNames.ToArray()
                    } : null,
                    SkillGroupGrant = talent.SkillGroupGrant is { } group ? group with
                    {
                        Options = group.Options.Select(choice => choice with
                        {
                            MemberSkillSourceIds = choice.MemberSkillSourceIds.ToArray(),
                            SourceAnchorIds = choice.SourceAnchorIds.ToArray()
                        }).ToArray(),
                        Blockers = group.Blockers.ToArray(),
                        SourceAnchorIds = group.SourceAnchorIds.ToArray(),
                        RequestedGroupNames = group.RequestedGroupNames.ToArray()
                    } : null
                }).ToArray()
            }).ToArray(),
            SourceAnchorIds = source.SourceAnchorIds.ToArray(),
            Blockers = source.Blockers.ToArray()
        };

        public bool TryResolveCreationResourcesAuthority(
            out CharacterCreationResourcesAuthority authority)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            authority = CharacterCreationResourcesAuthority.Unavailable;
            if (!TryResolveCreationPrerequisiteAuthority(
                    out CharacterCreationPrerequisiteAuthority prerequisite)
                || _creationKarmaToNuyenRate is not decimal rate
                || _creationMaximumKarmaInvestment is not int maximumInvestment
                || _creationNuyenCarryover is not decimal carryover
                || _creationMaximumAvailability is not int maximumAvailability
                || _creationUnrestrictedNuyen is not bool unrestricted)
            {
                return false;
            }

            var blockers = new List<string>(_creationResourcesProfileBlockers);
            blockers.AddRange(prerequisite.Blockers);
            if (!prerequisite.IsAuthoritative)
                blockers.Add(CharacterCreationResourcesBlockers.AuthorityUnavailable);
            if (prerequisite.BuildMethod is not (CharacterCreationBuildMethods.Priority
                or CharacterCreationBuildMethods.SumToTen))
                blockers.Add(CharacterCreationResourcesBlockers.BuildMethodUnsupported);
            if (unrestricted)
                blockers.Add(CharacterCreationResourcesBlockers.SettingsSemanticsUnsupported);

            CharacterCreationPriorityOptionProjection[] projected = prerequisite.Options
                .Where(option => string.Equals(
                    option.CategoryId,
                    CharacterCreationPriorityCategoryIds.Resources,
                    StringComparison.Ordinal))
                .OrderBy(option => option.Rank, StringComparer.Ordinal)
                .ToArray();
            var resourceOptions = new List<CharacterCreationResourcePriorityOption>();
            foreach (CharacterCreationPriorityOptionProjection option in projected)
            {
                if (option.BaseResourceNuyen is not decimal baseNuyen || baseNuyen < 0m)
                {
                    blockers.Add(CharacterCreationResourcesBlockers.AuthorityUnavailable);
                    continue;
                }
                var candidate = new CharacterCreationResourcePriorityOption(
                    option.SourceId,
                    option.Rank,
                    baseNuyen,
                    option.SourceNodeDigest,
                    option.SourceAnchorIds
                        .Concat([CharacterCreationResourcesSourceAnchors.PriorityCatalog])
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(anchor => anchor, StringComparer.Ordinal)
                        .ToArray(),
                    OptionDigest: string.Empty);
                resourceOptions.Add(candidate with
                {
                    OptionDigest = CharacterCreationResourcesRules.ComputePriorityOptionDigest(candidate)
                });
            }
            if (resourceOptions.Count != prerequisite.PriorityArray.Distinct(StringComparer.Ordinal).Count())
                blockers.Add(CharacterCreationResourcesBlockers.AuthorityUnavailable);

            string sourceDigest = CharacterCreationResourcesRules.Compute(new
            {
                prerequisite.RawPrioritiesXmlDigest,
                prerequisite.EffectivePrioritiesInputsDigest,
                prerequisite.SelectedPriorityCustomDataInputsDigest,
                Options = resourceOptions
            });
            string rulesDigest = CharacterCreationResourcesRules.Compute(new
            {
                CharacterCreationResourcesSchemas.RulesV1,
                Rate = rate,
                MaximumInvestment = maximumInvestment,
                Carryover = carryover,
                MaximumAvailability = maximumAvailability,
                Unrestricted = unrestricted
            });
            string runtimeDigest = CharacterCreationResourcesRules.ComputeUtf8(
                CharacterCreationResourcesSchemas.RuntimeV1);
            string[] normalized = blockers.Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            string[] anchors = prerequisite.SourceAnchorIds
                .Concat(CharacterCreationResourcesSourceAnchors.All)
                .Concat([$"{SettingsAnchor}:chargenkarmatonuyenexpression",
                    $"{SettingsAnchor}:nuyenperbpwftm",
                    $"{SettingsAnchor}:nuyenmaxbp",
                    $"{SettingsAnchor}:availability"])
                .Distinct(StringComparer.Ordinal)
                .OrderBy(anchor => anchor, StringComparer.Ordinal)
                .ToArray();
            var candidateAuthority = new CharacterCreationResourcesAuthority(
                CharacterCreationResourcesSchemas.AuthorityV1,
                "sr5",
                _settingsProfileId,
                prerequisite.BuildMethod,
                rate,
                maximumInvestment,
                carryover,
                maximumAvailability,
                unrestricted,
                resourceOptions,
                anchors,
                normalized,
                IsAuthoritative: normalized.Length == 0,
                SourceDigest: sourceDigest,
                ProfileDigest: prerequisite.RawProfileInputsDigest,
                RulesDigest: rulesDigest,
                RuntimeDigest: runtimeDigest,
                AuthorityDigest: string.Empty);
            authority = candidateAuthority with
            {
                AuthorityDigest = CharacterCreationResourcesRules.ComputeAuthorityDigest(
                    candidateAuthority)
            };
            return true;
        }

        public bool TryResolveCreationGearAuthority(out CharacterCreationGearAuthority authority)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            authority = CharacterCreationGearAuthority.Unavailable;
            if (string.IsNullOrWhiteSpace(_settingsProfileId)
                || _creationMaximumAvailability is not int maximumAvailability
                || maximumAvailability < 0
                || !CharacterCreationBuildMethods.IsSupported(_buildMethod)
                || !TryComputeEffectiveInputDigest(_catalog, "gear.xml", out string sourceDigest)
                || !TryHasSelectedCustomDataInputFor(
                    _customDirectories,
                    "gear.xml",
                    out _))
            {
                return false;
            }

            CharacterCreationGearAuthority? cached;
            lock (_completionProjectionSync) { cached = _creationGearAuthoritySnapshot; }
            if (!_sourceInputs.HasSourceDrift && cached is { } snapshot)
            {
                CharacterCreationGearAuthority detached = CopyGearAuthority(snapshot);
                if (!_sourceInputs.HasSourceDrift)
                {
                    authority = detached;
                    return true;
                }
            }
            // Preserve the existing non-authoritative diagnostic projection on
            // drift. It must not turn into a successful cache hit.
            if (!TryEnumerateTargets("gear.xml", ["gears"], "gear", out XElement[] rows))
                return false;
            var sourceExecution = BeginPurchaseCatalogue("gear", "gears", "gear", rows);
            var includedGearCatalog = new CharacterCreationLegacySourceProjector.IncludedGearCatalog(rows);

            var options = new List<CharacterCreationGearCatalogOption>();
            var identities = new HashSet<Guid>();
            var authorityBlockers = new List<string>();
            if (_sourceInputs.HasSourceDrift)
                authorityBlockers.Add(CharacterCreationGearBlockers.AuthorityUnavailable);
            foreach (XElement row in rows.OrderBy(
                         item => ReadValue(item, "id"),
                         StringComparer.Ordinal))
            {
                if (!Guid.TryParse(ReadValue(row, "id"), out Guid sourceId)
                    || sourceId == Guid.Empty
                    || !identities.Add(sourceId))
                {
                    continue;
                }

                string name = ReadValue(row, "name");
                string category = ReadValue(row, "category");
                string sourceBook = ReadValue(row, "source");
                string page = ReadValue(row, "page");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(category))
                    continue;
                bool sourceEnabled = !string.IsNullOrWhiteSpace(sourceBook)
                    && _enabledSourcebooks.Contains(sourceBook);
                // Match the legacy unrated source bounds. The source projector below
                // still rejects malformed/duplicate scalars and unsupported mechanics.
                bool fixedRating = ReadValue(row, "rating") is "" or "0"
                    && ReadValue(row, "minrating") is "" or "0";
                bool fixedCost = decimal.TryParse(
                    ReadValue(row, "cost"),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out decimal packageCost)
                    && packageCost >= 0m;
                bool fixedPackage = !row.Elements("costfor").Any();
                int packageQuantity = 1;
                if (row.Elements("costfor").Any())
                {
                    fixedPackage = int.TryParse(
                        ReadValue(row, "costfor"),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out packageQuantity)
                        && packageQuantity > 0;
                }

                Match availabilityMatch = Regex.Match(
                    ReadValue(row, "avail"),
                    "^(?<value>[0-9]+)(?<legality>[RF]?)$",
                    RegexOptions.CultureInvariant);
                int availability = 0;
                bool fixedAvailability = availabilityMatch.Success
                    && int.TryParse(
                        availabilityMatch.Groups["value"].Value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out availability)
                    && availability >= 0;
                string legality = availabilityMatch.Groups["legality"].Value switch
                {
                    "R" => CharacterCreationGearLegality.Restricted,
                    "F" => CharacterCreationGearLegality.Forbidden,
                    _ => CharacterCreationGearLegality.Legal
                };
                string sourceNodeXml = row.ToString(SaveOptions.DisableFormatting);
                CharacterCreationFocusSource? focusDefinition = null;
                bool focusSource = _sourceInputs.NativeFocusGearCatalog1339
                    && CharacterCreationFocusSelectionRules.TryReadSource(sourceNodeXml, out focusDefinition);
                if (focusSource)
                {
                    fixedRating = true;
                    fixedCost = CharacterCreationFocusSelectionRules.TryEvaluate(focusDefinition!.CostExpression,
                        focusDefinition.MinimumRating, out packageCost);
                    fixedAvailability = CharacterCreationFocusSelectionRules.TryAvailability(focusDefinition.AvailabilityExpression,
                        focusDefinition.MinimumRating, out availability, out legality);
                }
                IReadOnlyList<CharacterCreationGearIncludedSource>? includedSources = null;
                bool bundledSource = _sourceInputs.Accounting?.UsePrePurchaseInputs != true
                    && row.Element("gears") is not null
                    && includedGearCatalog.TryResolve(sourceNodeXml, out includedSources);
                bool hasUnsupportedSemantics = !focusSource && (row.Element("hide") is not null
                    || row.Element("requireparent") is not null
                    || row.Element("required") is not null
                    || row.Element("forbidden") is not null
                    || row.Element("gears") is not null && !bundledSource
                    || row.Element("bonus") is not null
                    || row.Element("wirelessbonus") is not null
                    || row.Element("weaponbonus") is not null
                    || row.Element("flechetteweaponbonus") is not null
                    || row.Elements().Any(element =>
                        element.Name.LocalName.StartsWith("select", StringComparison.OrdinalIgnoreCase)
                        || element.Name.LocalName.StartsWith("add", StringComparison.OrdinalIgnoreCase))
                    || !(bundledSource || CharacterCreationLegacySourceProjector.IsGearSourceProjectable(sourceNodeXml)));
                bool exact = fixedRating
                    && fixedCost
                    && fixedPackage
                    && fixedAvailability
                    && !hasUnsupportedSemantics
                    && !string.IsNullOrWhiteSpace(name)
                    && !string.IsNullOrWhiteSpace(category)
                    && !string.IsNullOrWhiteSpace(page);
                var optionBlockers = new List<string>();
                if (!sourceEnabled)
                    optionBlockers.Add(CharacterCreationGearBlockers.SourceDisabled);
                if (fixedAvailability && availability > maximumAvailability)
                    optionBlockers.Add(CharacterCreationGearBlockers.AvailabilityExceeded);
                if (!exact)
                    optionBlockers.Add(CharacterCreationGearBlockers.UnsupportedSemantics);
                string[] normalizedOptionBlockers = optionBlockers
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(item => item, StringComparer.Ordinal)
                    .ToArray();
                string optionId = $"gear:{sourceId:D}";
                string anchor = $"gear.xml#gear:{sourceId:D}";
                string nodeDigest = CharacterCreationGearRules.ComputeSourceNodeDigest(sourceNodeXml);
                var candidate = new CharacterCreationGearCatalogOption(
                    optionId,
                    sourceId,
                    name,
                    category,
                    fixedCost ? packageCost : 0m,
                    fixedPackage ? packageQuantity : 1,
                    fixedAvailability ? availability : 0,
                    legality,
                    sourceBook,
                    page,
                    IsSelectable: normalizedOptionBlockers.Length == 0,
                    PricingIsExact: fixedCost && fixedPackage && fixedRating,
                    AvailabilityIsExact: fixedAvailability,
                    Blockers: normalizedOptionBlockers,
                    SourceAnchorIds: new[] { anchor }.Concat((bundledSource ? includedSources : null)
                        ?.Select(child => $"gear.xml#gear:{child.SourceId:D}") ?? []).ToArray(),
                    SourceNodeXml: sourceNodeXml,
                    SourceNodeDigest: nodeDigest,
                    OptionDigest: string.Empty) { FocusSource = focusDefinition, IncludedSources = bundledSource ? includedSources : null };
                var projectedOption = candidate with
                {
                    OptionDigest = CharacterCreationGearRules.ComputeOptionDigest(candidate)
                };
                options.Add(projectedOption);
                sourceExecution?.Gear(row, sourceEnabled, projectedOption);
            }

            if (options.Count == 0 || options.All(option => !option.IsSelectable))
                authorityBlockers.Add(CharacterCreationGearBlockers.AuthorityUnavailable);
            string[] normalized = authorityBlockers
                .Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            string rulesDigest = CharacterCreationGearRules.ComputeCatalogRulesDigest(maximumAvailability,
                includesStockComponents: _sourceInputs.Accounting?.UsePrePurchaseInputs != true);
            string runtimeDigest = CharacterCreationGearRules.Compute(new
            {
                CharacterCreationGearSchemas.RuntimeV1,
                StableOptionIdentity = true,
                DraftOnlyUntilFinalization = true,
                AtomicAuxiliaryStateCas = true,
                CharacterXmlBytePreservation = true,
                CanonicalLegacyGearFinalization = true
            });
            var candidateAuthority = new CharacterCreationGearAuthority(
                CharacterCreationGearSchemas.AuthorityV1,
                "sr5",
                _settingsProfileId,
                maximumAvailability,
                4096,
                1_000_000,
                options,
                [
                    CharacterCreationGearSourceAnchors.Catalog,
                    $"{SettingsAnchor}:availability"
                ],
                normalized,
                IsAuthoritative: normalized.Length == 0,
                SourceDigest: sourceDigest,
                ProfileDigest: _rawProfileInputsDigest,
                RulesDigest: rulesDigest,
                RuntimeDigest: runtimeDigest,
                AuthorityDigest: string.Empty);
            authority = candidateAuthority with
            {
                AuthorityDigest = CharacterCreationGearRules.ComputeAuthorityDigest(candidateAuthority)
            };
            sourceExecution?.Finish(authority);
            if (authority.IsAuthoritative && !_sourceInputs.HasSourceDrift)
            {
                CharacterCreationGearAuthority frozen = CopyGearAuthority(authority);
                lock (_completionProjectionSync) { _creationGearAuthoritySnapshot = frozen; }
            }
            return true;
        }

        public bool TryResolveCreationLoadoutLegalityPolicy(out CharacterCreationLoadoutLegalityPolicy? policy)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            policy = null;
            if (_sourceInputs.HasSourceDrift || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !CharacterCreationBuildMethods.IsSupported(_buildMethod)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId, string.Empty, out XElement? profile)
                || profile is null
                || !TryReadStrictBool(profile, "multiplyrestrictedcost", out bool restricted)
                || !TryReadStrictBool(profile, "multiplyforbiddencost", out bool forbidden)
                || _sourceInputs.HasSourceDrift) return false;
            var candidate = new CharacterCreationLoadoutLegalityPolicy(_settingsProfileId, _rawProfileInputsDigest,
                restricted, forbidden, string.Empty);
            if (restricted || forbidden)
            {
                // Career rates do not participate in Creation. Require the actual
                // source lifecycle before emitting the new applicability evidence.
                if (_character.Elements("created").ToArray() is not [var lifecycle]
                    || lifecycle.HasAttributes || lifecycle.HasElements
                    || !bool.TryParse(lifecycle.Value, out bool created) || created) return false;
                candidate = candidate with { Lifecycle = new(false, _rawCharacterXmlDigest) };
            }
            policy = candidate with { PolicyDigest = CharacterCreationLoadoutLegalityPolicy.ComputeDigest(candidate) };
            return true;
        }

        public bool TryResolveCreationLoadoutAuthority(out CharacterCreationLoadoutAuthority authority)
            => TryResolveCreationLoadoutAuthority7956(out authority, LoadoutRead.Detached, out _);

        CharacterCreationLoadoutSourceProjector.ValidatedCatalog? IRangedLoadoutSource.ResolveRangedCatalog()
            => TryResolveCreationLoadoutAuthority7956(out _, LoadoutRead.Ranged, out var catalog) ? catalog : null;

        bool IRetainedCurrentLoadoutSource7956.TryResolveRetainedLoadoutAuthority7956(
            out CharacterCreationLoadoutAuthority authority)
        {
            authority = CharacterCreationLoadoutAuthority.Unavailable;
            return _sourceInputs.HasImmutableRetainedInputs7956
                && TryResolveCreationLoadoutAuthority7956(out authority, LoadoutRead.Retained, out _);
        }

        private enum LoadoutRead { Detached, Retained, Ranged }

        private bool TryResolveCreationLoadoutAuthority7956(out CharacterCreationLoadoutAuthority authority, LoadoutRead read,
            out CharacterCreationLoadoutSourceProjector.ValidatedCatalog? catalog)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            catalog = null;
            authority = CharacterCreationLoadoutAuthority.Unavailable;
            // Keep a fresh query and its source-scope/drift fences on every call.
            // Successful projection already admitted ALL settings, ordered custom
            // inputs and category scopes below. In a private retained snapshot
            // these bytes/inventories cannot change, nor can this context's frozen
            // catalog, character, selection or profile-derived fields. Repeating
            // those pure admission calculations adds no source observation.
            // Detached/live readers retain the original admission and copy path.
            // The internal caller still verifies its mutable current binding
            // before and after this query;
            // this shortcut issues no evaluation, owner or publication authority.
            if (read is LoadoutRead.Retained or LoadoutRead.Ranged
                && _sourceInputs.HasImmutableRetainedInputs7956)
            {
                CharacterCreationLoadoutSourceProjector.ValidatedCatalog? retained;
                lock (_completionProjectionSync) { retained = _creationLoadoutAuthoritySnapshot; }
                if (_sourceInputs.HasSourceDrift) return false;
                if (retained is not null)
                {
                    // Every nested collection was privately copied and wrapped
                    // read-only on storage. No caller can mutate this graph.
                    authority = retained.Authority;
                    catalog = retained;
                    return true;
                }
            }
            if (_sourceInputs.HasSourceDrift || string.IsNullOrWhiteSpace(_settingsProfileId)
                || _creationMaximumAvailability is not int maximumAvailability || maximumAvailability < 0
                || !CharacterCreationBuildMethods.IsSupported(_buildMethod)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId, string.Empty, out XElement? profile)
                || profile is null
                || !TryReadStrictBool(profile, "multiplyrestrictedcost", out bool multiplyRestricted)
                || !TryReadStrictBool(profile, "multiplyforbiddencost", out bool multiplyForbidden)
                || !TryComputeEffectiveInputDigest(_catalog, "weapons.xml", out string weaponsDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "armor.xml", out string armorDigest)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, "weapons.xml", out string weaponsCustomDigest)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, "armor.xml", out string armorCustomDigest)
                || !TryValidateLoadoutCustomCategoryScope("weapons.xml")
                || !TryValidateLoadoutCustomCategoryScope("armor.xml")) return false;

            // Cold/public-query source admission above remains mandatory. The context is
            // keyed by exact XML; its source snapshot validates bytes and
            // membership on context entry and synchronous operation exit.
            // Reuse only pure catalog projection, never a retained-read result.
            CharacterCreationLoadoutSourceProjector.ValidatedCatalog? cached;
            lock (_completionProjectionSync) { cached = _creationLoadoutAuthoritySnapshot; }
            if (_sourceInputs.HasSourceDrift) return false;
            if (cached is { } snapshot)
            {
                var selected = read == LoadoutRead.Detached ? CopyLoadoutAuthority(snapshot.Authority) : snapshot.Authority;
                if (_sourceInputs.HasSourceDrift) return false;
                authority = selected;
                catalog = snapshot;
                return true;
            }

            _sourceInputs.RecordLoadoutProjection();
            if (!TryEnumerateTargets("weapons.xml", ["weapons"], "weapon", out XElement[] weaponRows)
                || !TryEnumerateTargets("armor.xml", ["armors"], "armor", out XElement[] armorRows)
                || !TryLoadEffectiveDocument(_catalog, "weapons.xml", out XDocument? weapons)
                || !TryLoadEffectiveDocument(_catalog, "armor.xml", out XDocument? armor)
                || weapons?.Root?.Elements("categories").ToArray() is not [var weaponCategories]
                || armor?.Root?.Elements("categories").ToArray() is not [var armorCategories]
                || (long)weaponRows.Length + armorRows.Length > 65_536) return false;

            var legalityPolicy = new CharacterCreationLoadoutLegalityPolicy(_settingsProfileId, _rawProfileInputsDigest,
                multiplyRestricted, multiplyForbidden, string.Empty);
            var sources = new List<(string Kind, XElement Source, XElement? Category, bool SourceEnabled)>();
            foreach (var source in new[]
                     {
                         (Kind: CharacterCreationLoadoutKinds.Weapon, Rows: weaponRows, Categories: weaponCategories),
                         (Kind: CharacterCreationLoadoutKinds.Armor, Rows: armorRows, Categories: armorCategories)
                     })
            {
                var categoriesByName = new Dictionary<string, XElement?>(StringComparer.Ordinal);
                foreach (XElement category in source.Categories.Elements("category"))
                {
                    // Null marks an ambiguous name. Only referenced duplicates reject
                    // the catalog; unreferenced duplicates remain admissible.
                    string name = category.Value;
                    if (!categoriesByName.TryAdd(name, category)) categoriesByName[name] = null;
                }
                foreach (XElement row in source.Rows.OrderBy(item => ReadValue(item, "id"), StringComparer.Ordinal))
                {
                    string categoryName = ReadValue(row, "category");
                    if (categoriesByName.TryGetValue(categoryName, out XElement? category) && category is null) return false;
                    bool enabled = _enabledSourcebooks.Contains(ReadValue(row, "source"));
                    // Creation spends the source base price. R/F multipliers apply
                    // to career purchase expenses, not to this catalog or native cost.
                    sources.Add((source.Kind, row, category, enabled));
                }
            }
            if (_sourceInputs.HasSourceDrift || sources.Count == 0) return false;
            var template = new CharacterCreationLoadoutAuthority(
                CharacterCreationLoadoutSchemas.AuthorityV1, "sr5", _settingsProfileId, maximumAvailability,
                CharacterCreationLoadoutRules.MaximumBasketLines, CharacterCreationLoadoutRules.MaximumQuantityPerLine,
                [],
                ["weapons.xml#weapons", "weapons.xml#categories", "armor.xml#armors", "armor.xml#categories", $"{SettingsAnchor}:availability"],
                [], true,
                CharacterCreationLoadoutRules.Compute(new { weaponsDigest, armorDigest, weaponsCustomDigest, armorCustomDigest }),
                _rawProfileInputsDigest,
                legalityPolicy.ComputeRulesDigest(maximumAvailability),
                CharacterCreationLoadoutRules.Compute(new
                {
                    Schema = CharacterCreationLoadoutSchemas.RuntimeV1, DistinctWeaponArmorGraphs = true,
                    StableInstanceIds = true, NoChildrenPromptsOrImprovements = true,
                    NoAmmoOrLoadedClipClaims = true, AtomicCompletionOnly = true
                }), string.Empty);
            if (!CharacterCreationLoadoutSourceProjector.TryCreateValidatedAuthority(template, sources,
                    out CharacterCreationLoadoutAuthority candidate, out var validated)
                || validated is null || _sourceInputs.HasSourceDrift) return false;
            lock (_completionProjectionSync) { _creationLoadoutAuthoritySnapshot = validated; }
            catalog = validated;
            authority = read == LoadoutRead.Detached ? candidate : validated.Authority;
            return true;
        }

        private static CharacterCreationLoadoutAuthority CopyLoadoutAuthority(
            CharacterCreationLoadoutAuthority source) => source with
        {
            // The sealed DTO graph contains immutable scalars/strings plus
            // these collections. Detach on both storage and return; update
            // this copy if the DTOs gain another mutable member.
            Options = source.Options.Select(option => option with
            {
                Blockers = option.Blockers.ToArray(),
                SourceAnchorIds = option.SourceAnchorIds.ToArray()
            }).ToArray(),
            SourceAnchorIds = source.SourceAnchorIds.ToArray(),
            Blockers = source.Blockers.ToArray()
        };

        private bool TryValidateLoadoutCustomCategoryScope(string fileName)
        {
            // TryEnumerateTargets applies selected legacy custom item rows, whereas
            // TryLoadEffectiveDocument applies only catalog overlays. Category names
            // are scalar text (not the ID/name children supported by the item merger).
            // Until that category merger is supported, reject its entire mutation
            // container, including removals/attribute-only amendments and empty ones.
            // Use the same captured directory inventory and bytes as the source digest;
            // installed but unselected custom data must not affect admission.
            try
            {
                foreach (CustomDirectory directory in _customDirectories)
                {
                    foreach (string path in EnumerateSourceFiles(directory.Path, "*.xml", SearchOption.AllDirectories)
                                 .Where(path => IsLegacyCustomDataInputFor(path, fileName)))
                    {
                        if (!TryLoadXml(path, out XDocument? customDocument)
                            || customDocument?.Root is null
                            || customDocument.Root.Elements().Any(element => element.Name.LocalName == "categories"))
                            return false;
                    }
                }
                return !_sourceInputs.HasSourceDrift;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static CharacterCreationGearAuthority CopyGearAuthority(
            CharacterCreationGearAuthority source) => source with
        {
            // Strings (including the full source XML) are immutable. Detach every
            // collection on both admission and return, without a JSON round trip.
            // Keep this copy in sync if these sealed DTOs gain mutable fields.
            Options = source.Options.Select(option => option with
            {
                Blockers = option.Blockers.ToArray(),
                SourceAnchorIds = option.SourceAnchorIds.ToArray(),
                IncludedSources = option.IncludedSources?.ToArray()
            }).ToArray(),
            SourceAnchorIds = source.SourceAnchorIds.ToArray(),
            Blockers = source.Blockers.ToArray()
        };

        public bool TryResolveVehicleWorkshopCatalog(out CharacterVehicleWorkshopCatalog catalog)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            var retainedKey1833 = RetainedCatalogKey1833("vehicle-workshop");
            if (retainedKey1833 is not null && vehicleCatalog1833 is { } retained1833
                && retained1833.Key == retainedKey1833)
            {
                catalog = retained1833.Catalog;
                _sourceInputs.ObserveVehicleWorkshopInputs2330();
                return true;
            }
            catalog = new CharacterVehicleWorkshopCatalog(
                new CharacterVehicleWorkshopSourceBinding(
                    string.Empty, string.Empty, string.Empty, string.Empty, string.Empty,
                    string.Empty, string.Empty, string.Empty, false, 0m, false, 0m, false),
                [], [], [], string.Empty);
            if (_sourceInputs.HasSourceDrift)
                return false;
            if (!_droneMods.HasValue
                || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(_catalog, "vehicles.xml", out string vehiclesDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "weapons.xml", out string weaponsDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "gear.xml", out string gearDigest)
                || !TryComputeSelectedCustomDataInputsDigestFor(
                    _customDirectories,
                    "vehicles.xml",
                    out string vehicleCustomDigest)
                || !TryComputeSelectedCustomDataInputsDigestFor(
                    _customDirectories,
                    "weapons.xml",
                    out string weaponCustomDigest)
                || !TryComputeSelectedCustomDataInputsDigestFor(
                    _customDirectories,
                    "gear.xml",
                    out string gearCustomDigest)
                || !TryEnumerateTargets("vehicles.xml", ["vehicles"], "vehicle", out XElement[] vehicleRows)
                || !TryEnumerateTargets("gear.xml", ["gears"], "gear", out XElement[] gearRows)
                || !TryEnumerateTargets("vehicles.xml", ["mods"], "mod", out XElement[] modificationRows)
                || !TryEnumerateTargets(
                    "vehicles.xml",
                    ["weaponmounts"],
                    "weaponmount",
                    out XElement[] weaponMountRows)
                || !TryLoadEffectiveDocument(_catalog, SettingsFile, out XDocument? settingsDocument)
                || settingsDocument?.Root is null)
            {
                return false;
            }

            XElement[] profileRows = settingsDocument.Root.Element("settings")?
                .Elements("setting")
                .Where(row => string.Equals(
                    ReadValue(row, "id"),
                    _settingsProfileId,
                    StringComparison.Ordinal))
                .Take(2)
                .ToArray()
                ?? [];
            if (profileRows.Length != 1
                || !TryReadStrictBool(profileRows[0], "multiplyrestrictedcost", out bool multiplyRestricted)
                || !TryReadPositiveDecimal(
                    profileRows[0],
                    "restrictedcostmultiplier",
                    out decimal restrictedMultiplier)
                || !TryReadStrictBool(profileRows[0], "multiplyforbiddencost", out bool multiplyForbidden)
                || !TryReadPositiveDecimal(
                    profileRows[0],
                    "forbiddencostmultiplier",
                    out decimal forbiddenMultiplier))
            {
                return false;
            }

            string overlayDigest = CharacterVehicleWorkshopRules.ComputeCharacterDigest(string.Join(
                '\0',
                "sr5-vehicle-workshop-overlay-binding-v1",
                _selectedCustomDataInputsDigest,
                vehicleCustomDigest,
                weaponCustomDigest,
                gearCustomDigest,
                vehiclesDigest,
                weaponsDigest,
                gearDigest));
            // Bind the entire pure input, including actual effective rows and
            // the private source predicate's complete enabled-book set. Source
            // reads, drift fences and recipe observations still run on every call.
            var projections2354 = captureProjections2354 is { IsCurrent: true } active2354 ? active2354 : null;
            string? projectionKey2354 = projections2354 is null ? null : System.Text.Json.JsonSerializer.Serialize(new
            {
                _settingsProfileId, _rawProfileInputsDigest, vehiclesDigest, weaponsDigest, gearDigest,
                overlayDigest, DroneMods = _droneMods.Value, multiplyRestricted, restrictedMultiplier,
                multiplyForbidden, forbiddenMultiplier,
                EnabledBooks = _enabledSourcebooks.Order(StringComparer.Ordinal).ToArray(),
                Vehicles = vehicleRows.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray(),
                Gear = gearRows.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray(),
                Modifications = modificationRows.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray(),
                Mounts = weaponMountRows.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray()
            });
            bool projected;
            if (projectionKey2354 is not null && projections2354!.TryVehicle(projectionKey2354, out catalog))
                projected = true;
            else
            {
                projected = CharacterVehicleWorkshopCatalogProjector.TryProject(
                _settingsProfileId,
                CharacterVehicleWorkshopRules.ComputeCharacterDigest(string.Join(
                    '\0',
                    "sr5-vehicle-workshop-profile-binding-v1",
                    _rawProfileInputsDigest)),
                CharacterVehicleWorkshopRules.ComputeCharacterDigest(string.Join(
                    '\0',
                    "sr5-vehicle-workshop-vehicles-binding-v1",
                    vehiclesDigest)),
                CharacterVehicleWorkshopRules.ComputeCharacterDigest(string.Join(
                    '\0',
                    "sr5-vehicle-workshop-weapons-binding-v1",
                    weaponsDigest)),
                CharacterVehicleWorkshopRules.ComputeCharacterDigest(string.Join(
                    '\0',
                    "sr5-vehicle-workshop-gear-binding-v1",
                    gearDigest)),
                overlayDigest,
                _droneMods.Value,
                multiplyRestricted,
                restrictedMultiplier,
                multiplyForbidden,
                forbiddenMultiplier,
                vehicleRows,
                gearRows,
                modificationRows,
                weaponMountRows,
                IsEnabledSource,
                out catalog);
                if (projected && projectionKey2354 is not null)
                {
                    catalog = FreezeVehicleCatalog1833(catalog);
                    projections2354!.RememberVehicle(projectionKey2354, catalog);
                }
            }
            if (projected)
            {
                _sourceInputs.ObserveVehicleWorkshopInputs2330();
                if (retainedKey1833 is not null && retainedKey1833 == RetainedCatalogKey1833("vehicle-workshop"))
                {
                    catalog = FreezeVehicleCatalog1833(catalog);
                    vehicleCatalog1833 = (retainedKey1833, catalog);
                }
            }
            return projected;
        }

        public bool TryResolveCustomDrugCatalog(out CharacterCustomDrugCatalogAuthority authority)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            authority = CharacterCustomDrugCatalogAuthority.Unavailable;
            if (_sourceInputs.HasSourceDrift)
                return false;
            if (string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(_catalog, "drugcomponents.xml", out _)
                || !TryEnumerateTargets(
                    "drugcomponents.xml",
                    ["grades"],
                    "grade",
                    out XElement[] gradeRows)
                || !TryEnumerateTargets(
                    "drugcomponents.xml",
                    ["drugcomponents"],
                    "drugcomponent",
                    out XElement[] componentRows)
                || !TryHasSelectedCustomDataInputFor(
                    _customDirectories,
                    "drugcomponents.xml",
                    out _))
            {
                return false;
            }

            var policy = new CharacterCustomDrugCalculationPolicy(
                MultiplyComponentCostByLevel: false,
                ApplyGradeCostMultiplier: false,
                ApplyGradeAddictionThresholdModifier: false,
                MaximumComponents: 32,
                MaximumQuantity: 1_000_000m,
                QuantityDecimalPlaces: 2);
            string rulesDigest = CharacterCustomDrugRules.ComputeRulesDigest(policy);
            var grades = new List<CharacterCustomDrugGrade>();
            var components = new List<CharacterCustomDrugComponentSource>();
            var gradeIds = new HashSet<Guid>();
            var componentIds = new HashSet<Guid>();

            foreach (XElement row in gradeRows.OrderBy(item => ReadValue(item, "id"), StringComparer.Ordinal))
            {
                if (!Guid.TryParseExact(ReadValue(row, "id"), "D", out Guid id)
                    || id == Guid.Empty
                    || !gradeIds.Add(id))
                    return false;
                string name = ReadValue(row, "name");
                string sourceBook = ReadValue(row, "source");
                if (string.IsNullOrWhiteSpace(name)
                    || name.Length > CharacterCustomDrugRules.MaximumNameLength
                    || name.IndexOfAny(['\0', '\r', '\n']) >= 0
                    || !IsEnabledSource(sourceBook)
                    || !decimal.TryParse(
                        ReadValue(row, "cost"),
                        NumberStyles.Number,
                        CultureInfo.InvariantCulture,
                        out decimal costMultiplier)
                    || costMultiplier < 0m)
                {
                    continue;
                }
                int thresholdModifier = 0;
                string thresholdText = ReadValue(row, "addictionthreshold");
                if (thresholdText.Length != 0
                    && !int.TryParse(
                        thresholdText,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out thresholdModifier))
                {
                    return false;
                }
                string nodeDigest = CharacterCustomDrugRules.ComputeCharacterDigest(
                    row.ToString(SaveOptions.DisableFormatting));
                grades.Add(new CharacterCustomDrugGrade(
                    new CharacterCustomDrugGradeId(id),
                    name,
                    costMultiplier,
                    thresholdModifier,
                    sourceBook,
                    nodeDigest,
                    [$"drugcomponents.xml#grade:{id:D}"]));
            }

            foreach (XElement row in componentRows.OrderBy(item => ReadValue(item, "id"), StringComparer.Ordinal))
            {
                if (!Guid.TryParseExact(ReadValue(row, "id"), "D", out Guid id)
                    || id == Guid.Empty
                    || !componentIds.Add(id))
                    return false;
                string name = ReadValue(row, "name");
                string sourceBook = ReadValue(row, "source");
                string page = ReadValue(row, "page");
                if (!IsEnabledSource(sourceBook))
                    continue;
                CharacterCustomDrugComponentCategory? category = ReadValue(row, "category") switch
                {
                    "Foundation" => CharacterCustomDrugComponentCategory.Foundation,
                    "Block" => CharacterCustomDrugComponentCategory.Block,
                    "Enhancer" => CharacterCustomDrugComponentCategory.Enhancer,
                    _ => null
                };
                if (category is null
                    || string.IsNullOrWhiteSpace(name)
                    || name.Length > CharacterCustomDrugRules.MaximumNameLength
                    || name.IndexOfAny(['\0', '\r', '\n']) >= 0
                    || string.IsNullOrWhiteSpace(sourceBook)
                    || string.IsNullOrWhiteSpace(page)
                    || !decimal.TryParse(
                        ReadValue(row, "cost"),
                        NumberStyles.Number,
                        CultureInfo.InvariantCulture,
                        out decimal cost)
                    || cost < 0m
                    || !TryReadDrugOptionalNonNegativeInt(row, "rating", defaultValue: 0, out int rating)
                    || !TryReadDrugOptionalNonNegativeInt(row, "threshold", defaultValue: 0, out int threshold)
                    || !TryReadDrugOptionalNonNegativeInt(row, "limit", defaultValue: 1, out int limit)
                    || !TryReadDrugAvailability(
                        ReadValue(row, "availability"),
                        out int availability,
                        out CharacterCustomDrugLegality legality)
                    || !TryProjectDrugEffects(row, out CharacterCustomDrugEffectLevel[] effects))
                {
                    return false;
                }
                string nodeDigest = CharacterCustomDrugRules.ComputeCharacterDigest(
                    row.ToString(SaveOptions.DisableFormatting));
                components.Add(new CharacterCustomDrugComponentSource(
                    new CharacterCustomDrugComponentId(id),
                    name,
                    category.Value,
                    limit,
                    availability,
                    legality,
                    cost,
                    rating,
                    threshold,
                    sourceBook,
                    page,
                    nodeDigest,
                    [$"drugcomponents.xml#drugcomponent:{id:D}"],
                    effects));
            }

            if (grades.Count == 0
                || components.Count == 0
                || components.All(item => item.Category != CharacterCustomDrugComponentCategory.Foundation))
            {
                return false;
            }
            CharacterCustomDrugGrade[] orderedGrades = grades.OrderBy(item => item.Id.Value).ToArray();
            CharacterCustomDrugComponentSource[] orderedComponents = components.OrderBy(item => item.Id.Value).ToArray();
            string catalogDigest = CharacterCustomDrugRules.ComputeCatalogDigest(
                "sr5",
                _settingsProfileId,
                rulesDigest,
                orderedGrades,
                orderedComponents);
            var candidate = new CharacterCustomDrugCatalogAuthority(
                Exact: true,
                Blockers: [],
                RulesetId: "sr5",
                _settingsProfileId,
                catalogDigest,
                rulesDigest,
                policy,
                orderedGrades,
                orderedComponents);
            if (!CharacterCustomDrugRules.IsValidCatalogAuthority(candidate))
                return false;
            authority = candidate;
            return true;
        }

        public bool TryResolveCreationSkillsCatalog(out CharacterCreationSkillsCatalog? catalog)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            catalog = null;
            if (_sourceInputs.HasSourceDrift || string.IsNullOrWhiteSpace(_settingsProfileId)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != _rawProfileInputsDigest
                || !TryComputeEffectiveInputDigest(_catalog, "skills.xml", out string skillsDigest)
                || skillsDigest != _effectiveSkillsInputsDigest
                || !TryComputeEffectiveInputDigest(_catalog, "weapons.xml", out string weaponsDigest)
                || !TryHasSelectedCustomDataInputFor(_customDirectories, "skills.xml", out bool customSkills)
                || customSkills)
                return false;
            // Enter has revalidated bytes, file identities and directory membership.
            // Reuse only this context's successful projection, never an admitted
            // purchase or a caller-owned DTO. The private copy owns every nested
            // collection; cache hits do not reparse the complete catalog JSON.
            CharacterCreationSkillsCatalog? cached;
            lock (_completionProjectionSync) { cached = _creationSkillsCatalogSnapshot; }
            if (cached is { } snapshot)
            {
                var detached = CopySkillsCatalog(snapshot);
                if (_sourceInputs.HasSourceDrift) return false;
                catalog = detached;
                return catalog is not null;
            }
            if (!TryEnumerateTargets("skills.xml", ["skills"], "skill", out var activeRows)
                || !TryEnumerateTargets("skills.xml", ["knowledgeskills"], "skill", out var knowledgeRows))
                return false;
            // Reuse the strict source projection, not Priority caps, budgets or
            // talent grants. Custom skills still need the shared overlay semantics.
            var blockers = new List<string>();
            var active = ProjectSkills(activeRows, CharacterCreationSkillKinds.Active, blockers);
            var knowledge = ProjectSkills(knowledgeRows, CharacterCreationSkillKinds.Knowledge, blockers);
            var activeSourceIds = active.Select(skill => skill.SourceSkillId).ToHashSet(StringComparer.Ordinal);
            var result = new CharacterCreationSkillsCatalog(CharacterCreationSkillsCatalog.SchemaV1,
                _settingsProfileId, _rawProfileInputsDigest, skillsDigest, weaponsDigest,
                active, knowledge, ProjectSkillGroups(active),
                [SettingsAnchor, "skills.xml", "weapons.xml"], string.Empty)
            {
                ActiveSkillSourceOrder = activeRows.Select(row => ReadValue(row, "id").ToLowerInvariant())
                    .Where(activeSourceIds.Contains).ToArray()
            };
            result = result with { CatalogDigest = CharacterCreationSkillsCatalogAuthority.ComputeDigest(result) };
            if (blockers.Count != 0 || _sourceInputs.HasSourceDrift
                || !CharacterCreationSkillsCatalogAuthority.IsValid(result)) return false;
            var frozen = CopySkillsCatalog(result);
            // No IO, source-snapshot lock, or callback under the projection lock.
            // Concurrent cold calls may build equivalent private snapshots.
            lock (_completionProjectionSync) { _creationSkillsCatalogSnapshot = frozen; }
            if (_sourceInputs.HasSourceDrift) return false;
            catalog = result;
            return true;
        }

        private static CharacterCreationSkillsCatalog CopySkillsCatalog(CharacterCreationSkillsCatalog source)
        {
            static CharacterCreationSkillCatalogEntry CopySkill(CharacterCreationSkillCatalogEntry skill) => skill with
            {
                // Specialization records contain strings only and are immutable;
                // their list, the skill rows and all anchor/member lists are not.
                Specializations = skill.Specializations.ToArray(),
                SourceAnchorIds = skill.SourceAnchorIds.ToArray()
            };
            return source with
            {
                ActiveSkills = source.ActiveSkills.Select(CopySkill).ToArray(),
                KnowledgeSkills = source.KnowledgeSkills.Select(CopySkill).ToArray(),
                SkillGroups = source.SkillGroups.Select(group => group with
                {
                    MemberSkillSourceIds = group.MemberSkillSourceIds.ToArray(),
                    SourceAnchorIds = group.SourceAnchorIds.ToArray()
                }).ToArray(),
                SourceAnchorIds = source.SourceAnchorIds.ToArray(),
                ActiveSkillSourceOrder = source.ActiveSkillSourceOrder.ToArray()
            };
        }

        private CharacterCreationSkillGroupCatalogEntry[] ProjectSkillGroups(
            IReadOnlyList<CharacterCreationSkillCatalogEntry> active) => active
            .Where(skill => !string.IsNullOrWhiteSpace(skill.SkillGroup))
            .GroupBy(skill => skill.SkillGroup!, StringComparer.Ordinal)
            .Select(group =>
            {
                string[] members = group.Select(skill => skill.SourceSkillId)
                    .OrderBy(id => id, StringComparer.Ordinal).ToArray();
                string digest = CharacterCreationSkillsDigest.Compute(new
                {
                    Schema = "chummer.sr5.creation-skill-group-source.v1",
                    Name = group.Key,
                    MemberSkillSourceIds = members,
                    EffectiveSkillsInputsDigest = _effectiveSkillsInputsDigest
                });
                return new CharacterCreationSkillGroupCatalogEntry(digest, group.Key, members,
                    digest, [$"skills.xml#skillgroup:{group.Key}"]);
            })
            .OrderBy(group => group.Name, StringComparer.Ordinal)
            .ThenBy(group => group.GroupId, StringComparer.Ordinal).ToArray();

        // Policy consumes only these scalars. Keep the full resolver's admission
        // and projection, but do not detach its cached catalog just to discard it.
        // No cached reference escapes through this private scalar-only reader.
        private bool TryResolveCreationSkillGroupLimitForPolicy(out int groupLimit)
        {
            bool available = TryResolveCreationSkillsAuthorityCore(out var skills, detachCachedAuthority: false)
                && skills.IsAuthoritative;
            groupLimit = available ? skills.MaxSkillGroupRatingCreate : default;
            return available;
        }

        public bool TryResolveCreationSkillsAuthority(
            out CharacterCreationSkillsAuthority authority)
            => TryResolveCreationSkillsAuthorityCore(out authority, detachCachedAuthority: true);

        private bool TryResolveCreationSkillsAuthorityCore(
            out CharacterCreationSkillsAuthority authority, bool detachCachedAuthority)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            authority = CharacterCreationSkillsAuthority.Unavailable;
            var blockers = new List<string>();
            if (_sourceInputs.HasSourceDrift)
                blockers.Add(CharacterCreationSkillsBlockers.SkillsSourceDrift);
            if (string.IsNullOrWhiteSpace(_settingsProfileId)
                || !CharacterCreationSkillsDigest.IsCanonical(_effectiveSkillsInputsDigest)
                || !CharacterCreationSkillsDigest.IsCanonical(_rawProfileInputsDigest)
                || !CharacterCreationSkillsDigest.IsCanonical(_rawCharacterXmlDigest)
                || !TryComputeEffectiveInputDigest(
                    _catalog,
                    "skills.xml",
                    out string currentSkillsInputsDigest)
                || !TryComputeEffectiveInputDigest(
                    _catalog,
                    SettingsFile,
                    out string currentSettingsInputsDigest)
                || !TryResolveTarget(
                    SettingsFile,
                    ["settings"],
                    "setting",
                    _settingsProfileId,
                    string.Empty,
                    out XElement? settings)
                || settings is null)
            {
                return false;
            }

            if (!string.Equals(
                    currentSkillsInputsDigest,
                    _effectiveSkillsInputsDigest,
                    StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationSkillsBlockers.SkillsSourceDrift);
            }
            // Both point allocation and optional Karma consume these resolved limits.
            // SR5 groups share the active-skill cap; career clamping and missing-field
            // defaults retain CharacterSettings semantics, while invalid fields fail closed.
            bool activeCapValid = TryReadCreationSkillCap(settings,
                "maxskillratingcreate", "maxskillrating", out int activeCap);
            bool knowledgeCapValid = TryReadCreationSkillCap(settings,
                "maxknowledgeskillratingcreate", "maxknowledgeskillrating", out int knowledgeCap);
            if (!activeCapValid || !knowledgeCapValid
                || !CharacterCreationStandardPrioritySkillsRules.IsSupportedCreationRatingLimit(activeCap)
                || !CharacterCreationStandardPrioritySkillsRules.IsSupportedCreationRatingLimit(knowledgeCap))
                blockers.Add(CharacterCreationEffectivePolicyContext.SkillLimitsUnsupported);
            if (!string.Equals(
                    BindSelectedProfile(currentSettingsInputsDigest, _settingsProfileId),
                    _rawProfileInputsDigest,
                    StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationSkillsBlockers.SkillsSourceDrift);
            }
            if (!TryHasSelectedCustomDataInputFor(
                    _customDirectories,
                    "skills.xml",
                    out bool hasSkillCustomData)
                || hasSkillCustomData && !UsesCurrentCatalogSemantics)
            {
                // Legacy prerequisite authority still rejects custom Skills rows. Keep
                // this projection aligned until the same overlay compiler owns both paths.
                blockers.Add(CharacterCreationSkillsBlockers.SkillsSourceDrift);
            }

            // Enter revalidates the actual bytes and membership of every input
            // observed by this context, including weapon-derived specializations.
            // Reuse only the base projection for this exact character XML; the
            // service still binds Talent access and checks drafts on every load.
            CharacterCreationSkillsAuthority? cached;
            lock (_completionProjectionSync) { cached = _creationSkillsAuthoritySnapshot; }
            if (!UsesLegacyQualityKnowledgePolicy6530
                && blockers.Count == 0 && !_sourceInputs.HasSourceDrift && cached is { } snapshot)
            {
                var resolved = detachCachedAuthority ? CopySkillsAuthority(snapshot) : snapshot;
                if (!_sourceInputs.HasSourceDrift)
                {
                    authority = resolved;
                    return true;
                }
            }
            if (!TryEnumerateTargets("skills.xml", ["skills"], "skill", out XElement[] activeRows)
                || !TryEnumerateTargets("skills.xml", ["knowledgeskills"], "skill", out XElement[] knowledgeRows))
                return false;

            var sourceExecution = BeginSkillCatalogue(activeRows, knowledgeRows);
            string knowledgeExpression = ReadUniqueScalar(
                settings,
                "knowledgepointsexpression",
                out bool expressionValid);
            bool groupPolicyValid = CharacterCreationSkillGroupPolicyAuthority.TryResolve(settings,
                out bool usePointsOnBrokenGroups, out bool strictGroups, out bool specializationsBreakGroups);
            if (!expressionValid
                || string.IsNullOrWhiteSpace(knowledgeExpression)
                || knowledgeExpression.Length > 2048
                || !groupPolicyValid)
            {
                blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
            }

            CharacterCreationSkillCatalogEntry[] active = ProjectSkills(
                activeRows,
                CharacterCreationSkillKinds.Active,
                blockers, sourceExecution);
            CharacterCreationSkillCatalogEntry[] knowledge = ProjectSkills(
                knowledgeRows,
                CharacterCreationSkillKinds.Knowledge,
                blockers, sourceExecution);
            CharacterCreationKnowledgePointContribution[] knowledgeContributions =
                ProjectKnowledgePointContributions(blockers);
            if (active.Length == 0 || knowledge.Length == 0)
                blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
            if (active.Concat(knowledge)
                .Select(skill => string.Concat(skill.Kind, "\0", skill.Name))
                .Distinct(StringComparer.Ordinal).Count() != active.Length + knowledge.Length)
            {
                blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
            }

            CharacterCreationSkillGroupCatalogEntry[] groups = ProjectSkillGroups(active);
            if (groups.Any(group => group.MemberSkillSourceIds.Count < 2)
                || groups.Select(group => group.GroupId)
                    .Distinct(StringComparer.Ordinal).Count() != groups.Length)
            {
                blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
            }

            string runtimeDigest = CharacterCreationStandardPrioritySkillsRules.ComputeRuntimeDigest(
                usePointsOnBrokenGroups,
                strictGroups,
                specializationsBreakGroups,
                activeCap,
                knowledgeCap);
            string[] orderedBlockers = blockers.Distinct(StringComparer.Ordinal)
                .OrderBy(blocker => blocker, StringComparer.Ordinal)
                .ToArray();
            var projected = new CharacterCreationSkillsAuthority(
                Schema: CharacterCreationSkillsSchemas.AuthorityV1,
                SettingsProfileId: _settingsProfileId,
                EffectiveSkillsInputsDigest: _effectiveSkillsInputsDigest,
                RawProfileInputsDigest: _rawProfileInputsDigest,
                KnowledgePointsExpression: knowledgeExpression,
                MaxActiveSkillRatingCreate: activeCap,
                MaxKnowledgeSkillRatingCreate: knowledgeCap,
                MaxSkillGroupRatingCreate: activeCap,
                BaseNativeLanguageLimit: CharacterCreationStandardPrioritySkillsRules.BaseNativeLanguageCount,
                UsePointsOnBrokenGroups: usePointsOnBrokenGroups,
                StrictSkillGroupsInCreateMode: strictGroups,
                SpecializationsBreakSkillGroups: specializationsBreakGroups,
                ActiveSkills: active,
                KnowledgeSkills: knowledge,
                SkillGroups: groups,
                KnowledgePointContributions: knowledgeContributions,
                SourceAnchorIds: knowledgeContributions.Length == 0
                    ?
                    [
                        "priorities.xml#category:Skills",
                        SettingsAnchor,
                        "skills.xml"
                    ]
                    :
                    [
                        "character.xml#improvements",
                        "priorities.xml#category:Skills",
                        SettingsAnchor,
                        "skills.xml"
                    ],
                Blockers: orderedBlockers,
                IsAuthoritative: orderedBlockers.Length == 0,
                RuntimeDigest: runtimeDigest,
                AuthorityDigest: string.Empty);
            authority = projected with
            {
                AuthorityDigest = CharacterCreationSkillsDigest.Compute(
                    projected with { AuthorityDigest = string.Empty })
            };
            sourceExecution?.Finish(authority);
            // This sole refusal is emitted by ProjectKnowledgePointContributions
            // from the private character XML (including its saved owner shapes).
            // Every catalog, specialization and settings check completed without
            // a blocker. Other refusals/failed reads must still be recomputed.
            // Retain the entire result, including its false authority and blocker;
            // the existing entry guards and observed-input validation still run.
            bool completedKnowledgeRefusal = orderedBlockers is
                [CharacterCreationSkillsBlockers.KnowledgeContributionAuthorityUnsupported];
            if (!UsesLegacyQualityKnowledgePolicy6530
                && (authority.IsAuthoritative || completedKnowledgeRefusal) && !_sourceInputs.HasSourceDrift)
            {
                var frozen = CopySkillsAuthority(authority);
                lock (_completionProjectionSync) { _creationSkillsAuthoritySnapshot = frozen; }
            }
            return true;
        }

        private static CharacterCreationSkillsAuthority CopySkillsAuthority(CharacterCreationSkillsAuthority source)
        {
            // Only the resolver's unbound base authority enters this cache;
            // caller-specific TalentAccess is never stored or admitted here.
            static CharacterCreationSkillCatalogEntry CopySkill(CharacterCreationSkillCatalogEntry skill) => skill with
            {
                Specializations = skill.Specializations.ToArray(),
                SourceAnchorIds = skill.SourceAnchorIds.ToArray()
            };
            return source with
            {
                ActiveSkills = source.ActiveSkills.Select(CopySkill).ToArray(),
                KnowledgeSkills = source.KnowledgeSkills.Select(CopySkill).ToArray(),
                SkillGroups = source.SkillGroups.Select(group => group with
                {
                    MemberSkillSourceIds = group.MemberSkillSourceIds.ToArray(),
                    SourceAnchorIds = group.SourceAnchorIds.ToArray()
                }).ToArray(),
                KnowledgePointContributions = source.KnowledgePointContributions.Select(contribution => contribution with
                {
                    SourceAnchorIds = contribution.SourceAnchorIds.ToArray()
                }).ToArray(),
                SourceAnchorIds = source.SourceAnchorIds.ToArray(),
                Blockers = source.Blockers.ToArray()
            };
        }

        private static bool TryResolveQualityCostPolicy(
            XElement settings, out CharacterCreationQualityCostPolicy policy)
        {
            policy = CharacterCreationQualityCostPolicy.Default;
            XElement[] costs = settings.Elements("karmacost").Take(2).ToArray();
            if (costs.Length > 1 || costs.Length == 1 && costs[0].HasAttributes)
                return false;
            XElement[] multipliers = costs.Length == 0 ? []
                : costs[0].Elements("karmaquality").Take(2).ToArray();
            int multiplier = 1; // CharacterSettings' legacy default, only when absent.
            if (multipliers.Length > 1 || multipliers.Length == 1
                && !TryParseNonNegativeIntElement(multipliers[0], out multiplier))
                return false;
            if (!TryReadOptionalStrictBoolean(settings, "exceedpositivequalitiescostdoubled",
                    false, out bool doublePositive)
                || !TryReadOptionalStrictBoolean(settings, "exceednegativequalitiesnobonus",
                    false, out bool capNegative)
                || !TryReadOptionalStrictBoolean(settings, "exceednegativequalitieslimit",
                    false, out bool legacyCapNegative))
                return false;
            // The old spelling is a fallback only; an explicit current value wins.
            if (!settings.Elements("exceednegativequalitiesnobonus").Any())
                capNegative = legacyCapNegative;
            policy = new(multiplier, doublePositive, capNegative);
            return true;
        }

        public bool TryResolveCreationQualitiesAuthority(
            out CharacterCreationQualitiesAuthority authority)
        {
            authority = CharacterCreationQualitiesAuthority.Unavailable;
            return (_buildMethod is (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen)
                    || _sourceInputs.Accounting?.HasNativeCurrentEnvironmentSemantics1958 == true
                        && _buildMethod is (CharacterCreationBuildMethods.Karma or CharacterCreationBuildMethods.LifeModules))
                && TryResolveCreationQualitySources(out authority);
        }

        public bool TryResolveCreationQualitiesAuthority(CharacterCreationPrerequisiteDraft prerequisite,
            out CharacterCreationQualitiesAuthority authority)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            authority = CharacterCreationQualitiesAuthority.Unavailable;
            if (_buildMethod is not (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen))
                return false;
            // Until talent selection, historical drafts use the unbound quality catalogue.
            if (prerequisite?.TalentSelection is null)
                return TryResolveCreationQualitySources(out authority);
            int? armCount = HasUnmodifiedCreationArms(prerequisite) ? 2 : null;
            return TryResolveCreationQualitySources(out authority, armCount, prerequisite: prerequisite);
        }

        private bool HasUnmodifiedCreationArms(CharacterCreationPrerequisiteDraft prerequisite,
            bool allowHistoricalAuthority = false)
        {
            // Character.LimbCount("arm") starts at two, then applies AddLimb.
            // This bounded lane proves the *absence* of additional contributors;
            // it never guesses anatomy for variants, unresolved grants or ware.
            // Source-bound racial grants may use the existing no-improvement
            // projection: Low-Light Vision does not change the number of arms.
            if (prerequisite is null || prerequisite.BuildMethod != _buildMethod
                || prerequisite.SettingsProfileId != _settingsProfileId
                || prerequisite.HeritageSelection is not { MetavariantSourceId: null } heritage
                || !CharacterCreationFinalizationProjector.IsMundaneTalent(prerequisite)
                || prerequisite.TalentSelection!.GrantedQualities is not { Count: 0 }
                || new[] { "qualities", "improvements", "cyberwares", "biowares", "gears", "powers" }
                    .Any(name => _character.Elements(name).Any(node => node.HasAttributes || node.HasElements
                        || !string.IsNullOrWhiteSpace(node.Value)))
                || !TryResolveCreationPrerequisiteAuthority(out var current) || !current.IsAuthoritative
                || current.Blockers.Count != 0
                || current.AuthorityDigest != prerequisite.AuthorityDigest
                    && !(allowHistoricalAuthority && CharacterCreationPriorityAuthorityCompatibility
                        .MatchesLegacyPendingDraftAuthority(prerequisite, current))
                || current.Options.Where(option => option.SourceId == heritage.PrioritySourceId)
                    .SelectMany(option => option.HeritageOptions).Count(option =>
                    option.IsEnabled && option.Blockers.Count == 0 && option.SelectionId == heritage.SelectionId
                    && option.MetatypeSourceId == heritage.MetatypeSourceId && option.MetavariantSourceId is null
                    && option.MetatypeSourceNodeDigest == heritage.MetatypeSourceNodeDigest
                    && CharacterCreationMagicResonanceDigest.Compute(option.RacialQualitySources)
                        == CharacterCreationMagicResonanceDigest.Compute(heritage.RacialQualitySources)) != 1
                || current.Options.Where(option => option.SourceId == prerequisite.TalentSelection.PrioritySourceId)
                    .SelectMany(option => option.TalentOptions).Count(option => option.IsEnabled
                        && option.Blockers.Count == 0 && option.SelectionId == prerequisite.TalentSelection.SelectionId
                        && option.PriorityChildNodeDigest == prerequisite.TalentSelection.PriorityChildNodeDigest
                        && option.Value == prerequisite.TalentSelection.Value && option.GrantedQualities.Count == 0
                        && option.Magic is null && option.Resonance is null && option.Depth is null) != 1
                || !TryResolveTarget("metatypes.xml", ["metatypes"], "metatype", heritage.MetatypeSourceId,
                    string.Empty, out var metatype) || metatype is null
                || metatype.Elements("bonus").Any(node => node.HasAttributes || node.HasElements
                    || !string.IsNullOrWhiteSpace(node.Value))
                || _sourceInputs.HasSourceDrift)
                return false;
            return !metatype.Elements("qualities").Any(node => node.HasAttributes || node.HasElements
                       || !string.IsNullOrWhiteSpace(node.Value))
                || CharacterCreationPriorityRacialQualities.TryProject(
                    heritage.RacialQualitySources, current.AuthorityDigest, out _);
        }

        public bool TryResolveCreationKarmaQualities(out CharacterCreationKarmaQualitiesCatalog? catalog)
        {
            catalog = null;
            if (_buildMethod != CharacterCreationBuildMethods.Karma
                || !TryResolveCreationQualitySources(out var source) || !source.IsAuthoritative) return false;
            return TryProjectKarmaQualitiesCatalog2742(source, out catalog);
        }

        private bool TryProjectKarmaQualitiesCatalog2742(CharacterCreationQualitiesAuthority source,
            out CharacterCreationKarmaQualitiesCatalog? catalog)
        {
            source = CharacterCreationKarmaQualitiesRules.AdmitSkillCostPurchases(source);
            var policy = new CharacterCreationKarmaQualitiesPolicy(CharacterCreationKarmaQualitiesPolicy.SchemaV1,
                source.SettingsProfileId, source.ProfileDigest, source.SourceDigest, source.QualityKarmaLimit,
                source.MayExceedPositiveQualityLimit, source.MayExceedNegativeQualityLimit, source.MetagenicLimit,
                source.CostPolicy ?? CharacterCreationQualityCostPolicy.Default, source.SourceAnchorIds, string.Empty);
            policy = policy with { AuthorityDigest = CharacterCreationKarmaQualitiesRules.PolicyDigest(policy) };
            // The purchase evaluator and its catalog must agree. In particular,
            // legacy empty grant-only markers are never ordinary Karma purchases.
            var options = source.Options.Select(option =>
            {
                if (!option.IsSelectable || CharacterCreationKarmaQualitiesRules.IsExactPurchase(option)) return option;
                var unavailable = option with { IsSelectable = false, EligibilityIsExact = false,
                    DisableReasonKey = CharacterCreationQualitiesBlockers.EligibilityUnresolved, OptionDigest = string.Empty };
                return unavailable with { OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(unavailable) };
            }).ToArray();
            var result = new CharacterCreationKarmaQualitiesCatalog(CharacterCreationKarmaQualitiesCatalog.SchemaV1,
                policy, options, string.Empty);
            catalog = result with { CatalogDigest = CharacterCreationKarmaQualitiesRules.CatalogDigest(result) };
            if (_sourceInputs.KarmaQualityPromptSchema == CharacterCreationKarmaQualityPrompts.SourceSchema)
                catalog = CharacterCreationKarmaQualityPrompts.AdmitCatalog(catalog);
            return CharacterCreationKarmaQualitiesRules.IsValidCatalog(catalog);
        }

        public bool TryResolveCreationLifeModuleQualitiesPolicy(out CharacterCreationKarmaQualitiesPolicy? policy)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            policy = null;
            if (_buildMethod != CharacterCreationBuildMethods.LifeModules || _sourceInputs.HasSourceDrift) return false;
            JsonElement? cached;
            lock (_completionProjectionSync) { cached = _lifeModuleQualitiesPolicySnapshot; }
            if (cached is { } snapshot)
            {
                var detached = snapshot.Deserialize<CharacterCreationKarmaQualitiesPolicy>();
                if (_sourceInputs.HasSourceDrift) return false;
                policy = detached;
                return policy is not null;
            }
            if (!TryResolveCreationQualitySources(out var source) || !source.IsAuthoritative) return false;
            var result = new CharacterCreationKarmaQualitiesPolicy(CharacterCreationKarmaQualitiesPolicy.LifeModulesSchemaV1,
                source.SettingsProfileId, source.ProfileDigest, source.SourceDigest, source.QualityKarmaLimit,
                source.MayExceedPositiveQualityLimit, source.MayExceedNegativeQualityLimit, source.MetagenicLimit,
                source.CostPolicy ?? CharacterCreationQualityCostPolicy.Default, source.SourceAnchorIds, string.Empty);
            result = result with { AuthorityDigest = CharacterCreationKarmaQualitiesRules.PolicyDigest(result) };
            var frozen = JsonSerializer.SerializeToElement(result);
            lock (_completionProjectionSync) { _lifeModuleQualitiesPolicySnapshot = frozen; }
            if (_sourceInputs.HasSourceDrift) return false;
            policy = result;
            return true;
        }

        // Shared source parsing only. Each public entry retains its own build-method
        // guard and contract; this never creates a Priority prerequisite for Karma.
        private bool TryResolveCreationQualitySources(out CharacterCreationQualitiesAuthority authority, int? armCount = null,
            bool sourceAvailabilityOnly2742 = false, CharacterCreationPrerequisiteDraft? prerequisite = null,
            bool pre1008 = false)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            authority = CharacterCreationQualitiesAuthority.Unavailable;
            if (sourceAvailabilityOnly2742 && !HasKarmaQualityPrompts2742
                || string.IsNullOrWhiteSpace(_settingsProfileId)
                || _buildMethod is not (CharacterCreationBuildMethods.Priority
                    or CharacterCreationBuildMethods.SumToTen or CharacterCreationBuildMethods.Karma or CharacterCreationBuildMethods.LifeModules)
                || !TryComputeEffectiveInputDigest(
                    _catalog,
                    "qualities.xml",
                    out string sourceDigest)
                || !TryComputeEffectiveInputDigest(
                    _catalog,
                    SettingsFile,
                    out string settingsInputsDigest)
                || !TryResolveTarget(
                    SettingsFile,
                    ["settings"],
                    "setting",
                    _settingsProfileId,
                    string.Empty,
                    out XElement? settings)
                || settings is null
                || !TryReadNonNegativeInt(settings, "qualitykarmalimit", out int qualityKarmaLimit)
                || !TryReadSingleBool(settings, "exceedpositivequalities", out bool exceedPositive)
                || !TryReadSingleBool(settings, "exceednegativequalities", out bool exceedNegative)
                || !TryResolveQualityCostPolicy(settings, out var costPolicy))
            {
                return false;
            }

            // The context fixes character/profile/overlay identity. Enter above
            // still revalidates every captured byte and poisons reuse on drift.
            // Anatomy is an additional input: an unresolved arm count must never
            // inherit the catalog admitted for a proven two-arm prerequisite.
            bool mayReuse = !pre1008
                && _buildMethod is CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen;
            var anatomyKey = (armCount ?? -1, prerequisite is null ? string.Empty : CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(prerequisite));
            CharacterCreationQualitiesAuthority? cached = null;
            if (mayReuse)
                lock (_completionProjectionSync) { _priorityQualitiesSnapshots.TryGetValue(anatomyKey, out cached); }
            if (!_sourceInputs.HasSourceDrift && cached is { } snapshot)
            {
                var detached = CopyQualitiesAuthority(snapshot);
                if (!_sourceInputs.HasSourceDrift)
                {
                    authority = detached;
                    return true;
                }
            }
            // Retain the ordinary diagnostic projection when reuse is not admitted.
            if (!TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out XElement[] rows))
                return false;
            var sourceExecution = BeginPurchaseCatalogue("qualities", "qualities", "quality", rows);
            var ownedPrerequisites = ResolveOwnedQualityPrerequisites(prerequisite);

            string metagenicLimitText = ReadValue(_character, "metageniclimit");
            int metagenicLimit = 0;
            bool metagenicLimitExact = string.IsNullOrWhiteSpace(metagenicLimitText)
                || int.TryParse(
                    metagenicLimitText,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out metagenicLimit) && metagenicLimit >= 0;
            if (!metagenicLimitExact)
                return false;

            var blockers = new List<string>();
            if (_sourceInputs.HasSourceDrift)
                blockers.Add(CharacterCreationQualitiesBlockers.AuthorityUnavailable);
            if (!string.Equals(
                    BindSelectedProfile(settingsInputsDigest, _settingsProfileId),
                    _rawProfileInputsDigest,
                    StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationQualitiesBlockers.AuthorityUnavailable);
            }
            if (!TryHasSelectedCustomDataInputFor(
                    _customDirectories,
                    "qualities.xml",
                    out bool hasQualityCustomData))
            {
                return false;
            }
            if (hasQualityCustomData)
            {
                // The overlay loader proves source ordering, but creation-quality effect and
                // requirement parity for arbitrary custom rows is not complete yet.
                blockers.Add(CharacterCreationQualitiesBlockers.AuthorityUnavailable);
            }
            if (!sourceAvailabilityOnly2742 && _character.Element("qualities")?.Elements("quality").Any() == true)
            {
                // Existing/granted instances need a separate origin-aware projection; an
                // empty grant list would undercount both limits, so this path fails closed.
                blockers.Add(CharacterCreationQualitiesBlockers.AuthorityUnavailable);
            }
            if (_character.Element("qualityrestriction") is not null)
            {
                // Metatype-specific allowlists are character authority, not a UI filter.
                // Keep the catalog closed until that graph is projected by stable source id.
                blockers.Add(CharacterCreationQualitiesBlockers.AuthorityUnavailable);
            }

            var options = new List<CharacterCreationQualityCatalogOption>();
            // One private writer for this synchronous projection. Fragment
            // conformance ends each row's namespace/xml:space scope; source
            // bytes and digests stay identical to standalone XElement.ToString.
            // Do not share it with cached authorities or another operation.
            using var sourceText = new StringWriter(CultureInfo.InvariantCulture);
            using var sourceWriter = XmlWriter.Create(sourceText, new XmlWriterSettings
            {
                OmitXmlDeclaration = true,
                Indent = false,
                ConformanceLevel = ConformanceLevel.Fragment
            });
            foreach (XElement row in rows.OrderBy(
                         static item => ReadValue(item, "id"),
                         StringComparer.Ordinal))
            {
                if (!Guid.TryParse(ReadValue(row, "id"), out Guid sourceId)
                    || sourceId == Guid.Empty)
                    continue;
                string name = ReadValue(row, "name");
                string category = ReadValue(row, "category");
                string karmaText = ReadValue(row, "karma");
                bool hasVariableCost = karmaText.StartsWith("Variable(", StringComparison.Ordinal);
                int baseKarma = 0;
                if (string.IsNullOrWhiteSpace(name)
                    || category is not ("Positive" or "Negative")
                    || !hasVariableCost && !int.TryParse(
                        karmaText,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out baseKarma))
                    continue;

                CharacterCreationQualityType type = category == "Positive"
                    ? CharacterCreationQualityType.Positive
                    : CharacterCreationQualityType.Negative;
                if (type == CharacterCreationQualityType.Positive && baseKarma < 0
                    || type == CharacterCreationQualityType.Negative && baseKarma > 0)
                    continue;
                string sourceBook = ReadValue(row, "source");
                bool sourceEnabled = !string.IsNullOrWhiteSpace(sourceBook)
                    && _enabledSourcebooks.Contains(sourceBook);
                bool implemented = !row.Elements("implemented").Any()
                    || ParseBool(ReadValue(row, "implemented"));
                bool careerOnly = ParseBool(ReadValue(row, "careeronly"));
                bool onlyPriorityGiven = ParseBool(ReadValue(row, "onlyprioritygiven"));
                bool noLevels = row.Element("nolevels") is not null;
                int maximumRating = 1;
                string limit = ReadValue(row, "limit");
                bool hasVariableRatingLimit = false;
                if (!noLevels
                    && !string.IsNullOrWhiteSpace(limit)
                    && !string.Equals(limit, "False", StringComparison.OrdinalIgnoreCase))
                {
                    if (limit == "{arm} - 1" && armCount is >= 2 and <= 101)
                        maximumRating = armCount.Value - 1;
                    else if (!int.TryParse(
                            limit,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out maximumRating)
                        || maximumRating <= 0
                        || maximumRating > 100)
                    {
                        maximumRating = 1;
                        hasVariableRatingLimit = true;
                    }
                }
                bool hasRequirementGraph = row.Elements("required").Any()
                    || row.Elements("forbidden").Any();
                var ownedPrerequisite = hasRequirementGraph
                    ? ownedPrerequisites.FirstOrDefault(fact => CharacterCreationOwnedQualityPrerequisites.Evaluate(row,
                        (kind, reference) => kind == fact.Kind && CharacterCreationOwnedQualityPrerequisites.Matches(
                            reference, fact.SourceId, fact.Name) ? true : null) == true) : null;
                // Only the complete Priority/Sum-to-Ten selection evaluator and final
                // graph consumer implement this absence gate. Other creation routes
                // retain their existing unsupported result, including legacy catalogues.
                bool forbiddenSelectionGate = prerequisite is not null && !sourceAvailabilityOnly2742
                    && _buildMethod is (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen)
                    && CharacterCreationForbiddenQualities.TryRead(row, out _);
                bool requirementExact = !hasRequirementGraph || ownedPrerequisite is not null || forbiddenSelectionGate;
                bool hasCostDiscount = row.Elements("costdiscount").Any();
                bool hasFollowUpPrompt = row.Descendants().Any(element =>
                    element.Name.LocalName.StartsWith("select", StringComparison.OrdinalIgnoreCase));
                row.WriteTo(sourceWriter);
                sourceWriter.Flush();
                string sourceNodeXml = sourceText.ToString();
                sourceText.GetStringBuilder().Clear();
                bool effectsProjectable =
                    CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(sourceNodeXml, armCount, _sourceInputs.CreationSourceExecutionSchema)
                    && (!pre1008 || !HasPost1008QualityRecoveryEffects(row));
                // A legacy comparison can only affect non-null schema metadata.
                // Resolve it once per source row, before expanding its ratings.
                string? optionSourceExecutionSchema = effectsProjectable
                    && _sourceInputs.CreationSourceExecutionSchema is { } executionSchema
                    && !CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(sourceNodeXml, armCount)
                        ? executionSchema : null;
                bool selectable = sourceEnabled
                    && implemented
                    && !careerOnly
                    && !onlyPriorityGiven
                    && requirementExact
                    && !hasCostDiscount
                    && !hasFollowUpPrompt
                    && !hasVariableCost
                    && !hasVariableRatingLimit
                    && effectsProjectable;
                string? disabledReason = selectable
                    ? null
                    : !sourceEnabled
                        ? "creation-qualities-source-disabled"
                        : !implemented
                            ? "creation-qualities-unimplemented"
                            : careerOnly
                                ? "creation-qualities-career-only"
                                : onlyPriorityGiven
                                    ? "creation-qualities-grant-only"
                                    : !requirementExact
                                        ? "creation-qualities-requirement-projection-pending"
                                        : hasCostDiscount
                                            ? "creation-qualities-cost-discount-projection-pending"
                                        : hasFollowUpPrompt
                                            ? "creation-qualities-followup-projection-pending"
                                            : hasVariableCost
                                                ? "creation-qualities-variable-cost-projection-pending"
                                                : hasVariableRatingLimit
                                                    ? "creation-qualities-rating-limit-projection-pending"
                                                    : CharacterCreationQualitiesBlockers.EffectsNotProjectable;
                bool metagenic = ParseBool(ReadValue(row, "metagenic"))
                    || ParseBool(ReadValue(row, "metagenetic"));
                bool contributesToLimit = !row.Elements("contributetolimit").Any()
                    || ParseBool(ReadValue(row, "contributetolimit"));
                bool contributesToKarma = !row.Elements("contributetobp").Any()
                    || ParseBool(ReadValue(row, "contributetobp"));
                string anchor = $"qualities.xml#quality:{sourceId:D}";
                string sourceNodeDigest = CharacterCreationQualitiesRules.ComputeSourceNodeDigest(
                    sourceNodeXml);
                for (int rating = 1; rating <= maximumRating; rating++)
                {
                    int cost;
                    try { cost = checked(baseKarma * rating); }
                    catch (OverflowException) { break; }
                    var option = new CharacterCreationQualityCatalogOption(
                        OptionId: $"quality:{sourceId:D}:rating:{rating}",
                        SourceId: sourceId,
                        SelectionKey: sourceId.ToString("D"),
                        Name: name,
                        Type: type,
                        Rating: rating,
                        KarmaCost: cost,
                        MaximumSelections: 1,
                        IsMetagenic: metagenic,
                        CountsAgainstQualityLimit: contributesToLimit,
                        CountsAgainstKarma: contributesToKarma,
                        IsFreeOrGranted: false,
                        IsSelectable: selectable,
                        EligibilityIsExact: requirementExact
                            && !hasCostDiscount
                            && !hasFollowUpPrompt
                            && !hasVariableCost
                            && !hasVariableRatingLimit
                            && effectsProjectable,
                        DisableReasonKey: disabledReason,
                        FollowUpChoiceId: null,
                        FollowUpChoiceLabel: null,
                        SourceAnchorIds: [anchor],
                        SourceNodeXml: sourceNodeXml,
                        SourceNodeDigest: sourceNodeDigest,
                        OptionDigest: string.Empty)
                    {
                        ResolvedArmCount = limit == "{arm} - 1" && !hasVariableRatingLimit && !noLevels
                            ? armCount : null,
                        OwnedPrerequisite = ownedPrerequisite,
                        SourceExecutionSchema = optionSourceExecutionSchema
                    };
                    var projectedOption = option with
                    {
                        OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(option)
                    };
                    options.Add(projectedOption);
                    sourceExecution?.Quality(row, sourceEnabled, projectedOption);
                }
            }

            // The trace records the actual parser decisions, including skipped rows.
            sourceExecution?.FinishQualities(options, _sourceInputs.HasSourceDrift || blockers.Count != 0);
            if (options.Count == 0)
                blockers.Add(CharacterCreationQualitiesBlockers.AuthorityUnavailable);
            string gmPolicyDigest = CharacterCreationSkillsDigest.Compute(new
            {
                Schema = "chummer.sr5.priority-creation-qualities-gm-policy.v1",
                QualityKarmaLimit = qualityKarmaLimit,
                MayExceedPositive = exceedPositive,
                MayExceedNegative = exceedNegative,
                MetagenicLimit = metagenicLimit
            });
            string runtimeDigest = CharacterCreationSkillsDigest.Compute(new
            {
                Schema = "chummer.sr5.priority-creation-qualities-runtime.v1",
                SourceSelectionByStableOptionId = true,
                RequirementAndFollowUpChoicesFailClosed = true,
                NoCharacterWriteBeforeFinalization = true,
                FullLegacySourceNodeCaptured = true,
                SourceNodeDigestBoundToSelection = true,
                SupportedLegacyEffects = new[]
                {
                    "ambidextrous:v1",
                    "friendsinhighplaces:v1",
                    "erased:v1",
                    "overclocker:v1"
                }
            });
            // Preserve the exact existing source authority when the profile still
            // means multiplier one/no excess rules. Non-default rules are explicit
            // and invalidate stale previews; do not silently reprice a saved draft.
            if (costPolicy != CharacterCreationQualityCostPolicy.Default)
            {
                gmPolicyDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    Schema = "chummer.sr5.creation-qualities-gm-policy.v2",
                    PreviousPolicyDigest = gmPolicyDigest,
                    CostPolicy = costPolicy
                });
                runtimeDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    Schema = "chummer.sr5.creation-qualities-runtime.v2",
                    PreviousRuntimeDigest = runtimeDigest,
                    QualityCostArithmetic = "profile-multiplier-and-excess-v1"
                });
            }
            if (armCount is int resolvedArms)
                runtimeDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    Schema = "chummer.sr5.creation-qualities-anatomy.v1",
                    PreviousRuntimeDigest = runtimeDigest,
                    ResolvedArmCount = resolvedArms,
                    RatingExpression = "{arm} - 1"
                });
            var candidate = new CharacterCreationQualitiesAuthority(
                CharacterCreationQualitiesSchemas.AuthorityV1,
                "sr5",
                _settingsProfileId,
                qualityKarmaLimit,
                exceedPositive,
                exceedNegative,
                metagenicLimit,
                options,
                GrantedQualities: [],
                SourceAnchorIds:
                [
                    "qualities.xml",
                    SettingsAnchor
                ],
                Blockers: blockers.Distinct(StringComparer.Ordinal)
                    .OrderBy(static item => item, StringComparer.Ordinal)
                    .ToArray(),
                IsAuthoritative: blockers.Count == 0,
                SourceDigest: sourceDigest,
                ProfileDigest: _rawProfileInputsDigest,
                GmPolicyDigest: gmPolicyDigest,
                RuntimeDigest: runtimeDigest,
                AuthorityDigest: string.Empty)
            {
                CostPolicy = costPolicy == CharacterCreationQualityCostPolicy.Default ? null : costPolicy
            };
            authority = candidate with
            {
                AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(candidate)
            };
            if (mayReuse && authority.IsAuthoritative && !_sourceInputs.HasSourceDrift)
            {
                var frozen = CopyQualitiesAuthority(authority);
                lock (_completionProjectionSync) { _priorityQualitiesSnapshots[anatomyKey] = frozen; }
            }
            return true;
        }

        private static CharacterCreationQualitiesAuthority CopyQualitiesAuthority(
            CharacterCreationQualitiesAuthority source) => source with
        {
            Options = source.Options.Select(option => option with
            {
                SourceAnchorIds = option.SourceAnchorIds.ToArray()
            }).ToArray(),
            GrantedQualities = source.GrantedQualities.Select(grant => grant with
            {
                SourceAnchorIds = grant.SourceAnchorIds.ToArray()
            }).ToArray(),
            SourceAnchorIds = source.SourceAnchorIds.ToArray(),
            Blockers = source.Blockers.ToArray()
        };

        public bool TryResolveCreationLifestylesAuthority(out CharacterCreationLifestylesAuthority authority)
            => _sourceInputs.Accounting is { UsePrePurchaseInputs: true, CurrentSourceSemantics: false }
                ? TryResolveCreationLifestylesPre1008Authority(out authority)
                : TryResolveLifestylesAuthority2719(null, out authority);

        public bool TryResolveLifestylesAuthority(CharacterLifestyleSourceMode mode, out CharacterCreationLifestylesAuthority authority)
        {
            authority = CharacterCreationLifestylesAuthority.Unavailable;
            return HasLifestyleMechanics2684 && (mode is CharacterLifestyleSourceMode.Creation or CharacterLifestyleSourceMode.Career)
                && bool.TryParse(_character.Element("created")?.Value, out bool created)
                && created == (mode == CharacterLifestyleSourceMode.Career)
                && TryResolveLifestylesAuthority2719(mode, out authority)
                && CharacterCreationLifestylesRules.IsValidAuthority(authority)
                && CharacterCreationLifestyleImprovementRules.IsValidPurchasedQualityCosts(authority.PurchasedQualityCosts)
                && CharacterCareerLifestyleMaintenanceProjection.TryValidateSourceEffects2719(_character, this, authority, out _);
        }

        private bool TryResolveLifestylesAuthority2719(CharacterLifestyleSourceMode? sourceMode,
            out CharacterCreationLifestylesAuthority authority)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            authority = CharacterCreationLifestylesAuthority.Unavailable;
            var mechanicsMarkers2684 = _character.Elements(CharacterCreationLifestyleMechanicsRules.CapabilityElement).ToArray();
            if (mechanicsMarkers2684.Length != 0 && (mechanicsMarkers2684 is not [var marker2684]
                || marker2684.HasAttributes || marker2684.HasElements
                || marker2684.Value != CharacterCreationLifestyleMechanicsRules.Capability)) return false;
            if (string.IsNullOrWhiteSpace(_settingsProfileId)
                || (!CharacterCreationBuildMethods.IsSupported(_prerequisiteBuildMethod)
                    && _buildMethod is not (CharacterCreationBuildMethods.Karma or CharacterCreationBuildMethods.LifeModules))
                || !TryComputeEffectiveInputDigest(_catalog, "lifestyles.xml", out string sourceDigest)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || !TryHasSelectedCustomDataInputFor(_customDirectories, "lifestyles.xml", out _))
            {
                return false;
            }

            bool profileMatches = string.Equals(
                BindSelectedProfile(settingsDigest, _settingsProfileId),
                _rawProfileInputsDigest, StringComparison.Ordinal);
            // Admit the actual saved owners against live quality inputs before a
            // cached lifestyle projection can be reused. The ordinary quality
            // catalog intentionally cannot authorize an existing saved graph.
            XElement[] improvements = _character.Elements("improvements")
                .SelectMany(container => container.Elements("improvement")).ToArray();
            // Reading an existing SR5 Career owner is not a new Creation purchase.
            // The retained compiler authenticates the complete source and saved effects.
            bool retainedQualityRead = sourceMode is null
                && _character.Element("gameedition")?.Value == "SR5"
                && bool.TryParse(_character.Element("created")?.Value, out bool retainedCreated) && retainedCreated;
            CharacterCreationLifestyleQualityInstance[] qualityInstances = [];
            string qualityInputsDigest = string.Empty;
            string? qualitySourceBlocker = null;
            CharacterLifestyleRetainedQualityCosts? retainedQualityCosts = null;
            XElement[] retainedQualityEffects = [];
            bool qualitySourcesExact = retainedQualityRead
                ? CharacterCreationLifestyleImprovementRules.TryResolveRetainedQualityCosts(
                    _character, this, out retainedQualityCosts, out retainedQualityEffects)
                : TryResolveSavedLifestyleQualitySources(improvements,
                    out qualityInstances, out qualityInputsDigest, out qualitySourceBlocker, sourceMode);
            if (!qualitySourcesExact && retainedQualityRead)
                qualitySourceBlocker = CharacterCreationLifestylesBlockers.UnsupportedSemantics;
            CharacterLifestyleWareCosts? wareCosts = null;
            XElement[] wareCostEffects = [];
            bool wareSourcesExact = !UsesCurrentCatalogSemantics
                || CharacterCreationLifestyleImprovementRules.TryResolveSourceBackedWareCosts(
                    _character, this, out wareCosts, out wareCostEffects);
            CharacterCreationLifestyleImprovementRules.TryResolveSourceBackedCosts(improvements.Except(wareCostEffects).Except(retainedQualityEffects),
                qualityInstances, 0, out int trustFundLevel, out decimal metatypeCostPercent,
                out var purchasedQualityCosts, out var effectBlockers, sourceMode);
            if (!wareSourcesExact)
                effectBlockers = [.. effectBlockers, "current-ware-lifestyle-cost-unresolved"];
            if (UsesCurrentCatalogSemantics)
            {
                // Imported Critter-tab Sprites select critters.xml through the retained
                // owner-source resolver, not the ordinary Creation metatype catalog.
                // Keep the parsed cost; the owner graph still proves every saved effect.
                decimal currentMetatypeCost = metatypeCostPercent;
                bool currentMetatypeExact = UsesSpriteCatalog5751
                    ? TryResolveImportedCareerMetatype5698(out _, out _)
                    : ReconcileCurrentCreationMetatypeCost1950(metatypeCostPercent, out currentMetatypeCost);
                if (!currentMetatypeExact)
                    effectBlockers = [.. effectBlockers, "current-metatype-lifestyle-cost-unresolved"];
                else metatypeCostPercent = currentMetatypeCost;
            }
            JsonElement? cached;
            lock (_completionProjectionSync) { cached = sourceMode is null ? _creationLifestylesAuthoritySnapshot : null; }
            if (!_sourceInputs.HasSourceDrift && profileMatches && qualitySourcesExact
                && effectBlockers.Length == 0 && cached is { } snapshot)
            {
                var selected = ReadLifestylesAuthoritySnapshot(snapshot);
                if (!_sourceInputs.HasSourceDrift && selected is not null)
                {
                    authority = selected;
                    return true;
                }
            }
            // The context owns one exact character/settings/source snapshot.
            // Reuse only after live-byte admission above, and return detached
            // collections. Drift still produces the existing blocked projection.
            if (!TryResolveTarget(
                    SettingsFile,
                    ["settings"],
                    "setting",
                    _settingsProfileId,
                    string.Empty,
                    out XElement? settings)
                || settings is null
                || !TryEnumerateTargets(
                    "lifestyles.xml",
                    ["lifestyles"],
                    "lifestyle",
                    out XElement[] lifestyleRows)
                || !TryEnumerateTargets(
                    "lifestyles.xml",
                    ["qualities"],
                    "quality",
                    out XElement[] qualityRows)
                || !TryEnumerateTargets(
                    "lifestyles.xml",
                    ["comforts"],
                    "comfort",
                    out XElement[] comfortRows)
                || !TryEnumerateTargets(
                    "lifestyles.xml",
                    ["neighborhoods"],
                    "neighborhood",
                    out XElement[] areaRows)
                || !TryEnumerateTargets(
                    "lifestyles.xml",
                    ["securities"],
                    "security",
                    out XElement[] securityRows))
            {
                return false;
            }

            var blockers = new List<string>();
            if (_sourceInputs.HasSourceDrift)
                blockers.Add(CharacterCreationLifestylesBlockers.AuthorityUnavailable);
            if (!profileMatches)
            {
                blockers.Add(CharacterCreationLifestylesBlockers.AuthorityUnavailable);
            }

            string? rawFreeGrids = settings.Element("allowfreegrids")?.Value.Trim();
            bool freeGridsFromSetting = ParseBool(rawFreeGrids);
            bool freeGridsFromBook = _enabledSourcebooks.Contains("HT");
            bool freeGridsEnabled = freeGridsFromSetting || freeGridsFromBook;
            var freeGridsActivation = new CharacterCreationFreeGridsActivation(rawFreeGrids, freeGridsFromBook,
                freeGridsFromSetting ? CharacterCreationFreeGridsActivationReason.Setting
                    : freeGridsFromBook ? CharacterCreationFreeGridsActivationReason.Sourcebook
                    : CharacterCreationFreeGridsActivationReason.Disabled,
                CharacterCreationFinalizationDigest.Compute(settings.ToString(SaveOptions.DisableFormatting)), sourceDigest);
            blockers.AddRange(effectBlockers);
            if (!qualitySourcesExact)
                blockers.Add(qualitySourceBlocker ?? CharacterCreationLifestylesBlockers.AuthorityUnavailable);

            bool cataloguesExact1008 = TryResolveLifestyleCatalogues1008(out var locations1008, out var categories1008);
            if (!cataloguesExact1008) blockers.Add(CharacterCreationLifestylesBlockers.UnsupportedSemantics);
            var qualities = new List<CharacterCreationLifestyleQualityCatalogOption>();
            var exactQualityCosts1000 = new HashSet<Guid>();
            // New live manual sources and explicit V6 use the new scalar capability.
            // Historical retained interpretations keep their literal-only projection.
            bool mechanics2684 = HasLifestyleMechanics2684;
            bool stockSemantics2678 = mechanics2684 || (_sourceInputs.Accounting is { } accounting2678 ? accounting2678.HasStockLifestyleSemantics2678
                : freeGridsEnabled || locations1008?.Cities.Count > 0 || categories1008?.Count > 0
                    || lifestyleRows.Any(row => CharacterCurrentRuleEnvironmentConsumers.RequiresStockLifestyleShape2678(row)
                        || !_enabledSourcebooks.Contains(ReadValue(row, "source")))
                    || qualityRows.Any(CharacterCurrentRuleEnvironmentConsumers.RequiresStockLifestyleShape2678));
            foreach (XElement row in qualityRows.OrderBy(
                         item => ReadValue(item, "id"),
                         StringComparer.Ordinal))
            {
                if (!Guid.TryParse(ReadValue(row, "id"), out Guid sourceId)
                    || sourceId == Guid.Empty)
                {
                    continue;
                }
                string name = ReadValue(row, "name");
                string category = ReadValue(row, "category");
                string qualityType = categories1008 is null ? ResolveLifestyleQualityType(category)
                    : categories1008.SingleOrDefault(item => item.Name == category)?.QualityType ?? string.Empty;
                if (qualityType.Length == 0) blockers.Add(CharacterCreationLifestylesBlockers.UnsupportedSemantics);
                string sourceBook = ReadValue(row, "source");
                string page = ReadValue(row, "page");
                bool sourceEnabled = !string.IsNullOrWhiteSpace(sourceBook)
                    && _enabledSourcebooks.Contains(sourceBook);
                bool implemented = !row.Elements("implemented").Any()
                    || ParseBool(ReadValue(row, "implemented"));
                bool careerOnly = ParseBool(ReadValue(row, "careeronly"));
                bool hasRequirements = !mechanics2684 && (row.Elements("required").Any()
                    || row.Elements("forbidden").Any()
                    || stockSemantics2678 && CharacterCurrentRuleEnvironmentConsumers.HasUnrepresentedLifestyleMechanics2678(row));
                CharacterCreationLifestyleQualityMechanics? qualityMechanics2684 = null;
                CharacterCreationLifestyleQualitySelectionSemantics? selectionSemantics1008;
                bool selectionExact1008 = mechanics2684
                    ? CharacterCreationLifestyleSourceMechanics2684.TryCompile(row, this, out qualityMechanics2684, out selectionSemantics1008)
                    : TryReadLifestyleSelection1008(row, out selectionSemantics1008);
                bool hasUnboundedPrompt = row.Descendants().Any(element =>
                    element.Name.LocalName.StartsWith("select", StringComparison.OrdinalIgnoreCase)
                    && !(selectionExact1008 && element.Name == "selecttext" && element.Parent == row.Element("bonus")));
                int lp = 0;
                decimal flatCost = 0m;
                decimal multiplier = 0m;
                decimal baseMultiplier = 0m;
                int area = 0;
                int comforts = 0;
                int security = 0;
                int areaMaximum = 0;
                int comfortsMaximum = 0;
                int securityMaximum = 0;
                bool numericExact = TryReadOptionalInt(row, "lp", out lp);
                numericExact &= stockSemantics2678
                    ? CharacterCurrentRuleEnvironmentConsumers.TryLifestyleScalar2678(ReadValue(row, "cost"), out flatCost)
                    : TryReadOptionalDecimal(row, "cost", out flatCost);
                numericExact &= TryReadOptionalDecimal(row, "multiplier", out multiplier);
                numericExact &= TryReadOptionalDecimal(row, "multiplierbaseonly", out baseMultiplier);
                numericExact &= TryReadOptionalInt(row, "area", out area);
                numericExact &= TryReadOptionalInt(row, "comforts", out comforts);
                numericExact &= TryReadOptionalInt(row, "security", out security);
                numericExact &= TryReadOptionalInt(row, "areamaximum", out areaMaximum);
                numericExact &= TryReadOptionalInt(row, "comfortsmaximum", out comfortsMaximum);
                numericExact &= TryReadOptionalInt(row, "securitymaximum", out securityMaximum);
                bool allowedExact = TryReadLifestyleAllowed1000(row, out var allowedFreeLifestyles);
                if (numericExact && allowedExact && selectionExact1008 && !hasUnboundedPrompt
                    && !hasRequirements && qualityType.Length != 0)
                    exactQualityCosts1000.Add(sourceId);
                bool eligibilityExact = numericExact
                    && selectionExact1008
                    && qualityType.Length != 0
                    && allowedExact
                    && !hasRequirements
                    && !hasUnboundedPrompt
                    && !string.IsNullOrWhiteSpace(page);
                bool selectable = !string.IsNullOrWhiteSpace(name)
                    && !string.IsNullOrWhiteSpace(qualityType)
                    && sourceEnabled
                    && implemented
                    && !careerOnly
                    && eligibilityExact;
                string[] optionBlockers = selectable
                    ? []
                    : !sourceEnabled
                        ? [CharacterCreationLifestylesBlockers.SourceDisabled]
                        : [CharacterCreationLifestylesBlockers.UnsupportedSemantics];
                string optionId = $"lifestyle-quality:{sourceId:D}";
                string anchor = $"lifestyles.xml#quality:{sourceId:D}";
                var candidate = new CharacterCreationLifestyleQualityCatalogOption(
                    optionId,
                    sourceId,
                    name,
                    category,
                    sourceBook,
                    page,
                    qualityType,
                    numericExact ? lp : 0,
                    numericExact ? flatCost : 0m,
                    numericExact ? multiplier : 0m,
                    numericExact ? baseMultiplier : 0m,
                    numericExact ? area : 0,
                    numericExact ? comforts : 0,
                    numericExact ? security : 0,
                    numericExact ? areaMaximum : 0,
                    numericExact ? comfortsMaximum : 0,
                    numericExact ? securityMaximum : 0,
                    allowedFreeLifestyles,
                    selectable,
                    eligibilityExact,
                    optionBlockers,
                    [anchor],
                    string.Empty) { SelectionSemantics = selectionSemantics1008, Mechanics = qualityMechanics2684 };
                qualities.Add(candidate with
                {
                    OptionDigest = CharacterCreationLifestylesRules.ComputeQualityOptionDigest(candidate)
                });
            }

            Dictionary<string, CharacterCreationLifestyleQualityCatalogOption[]> qualitiesByName = qualities
                .GroupBy(option => option.Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            var lifestyles = new List<CharacterCreationLifestyleCatalogOption>();
            foreach (XElement row in lifestyleRows.OrderBy(
                         item => ReadValue(item, "id"),
                         StringComparer.Ordinal))
            {
                if (!Guid.TryParse(ReadValue(row, "id"), out Guid sourceId)
                    || sourceId == Guid.Empty
                    || row.Element("hide") is not null)
                {
                    continue;
                }
                string name = ReadValue(row, "name");
                string sourceBook = ReadValue(row, "source");
                string page = ReadValue(row, "page");
                bool sourceEnabled = !string.IsNullOrWhiteSpace(sourceBook)
                    && _enabledSourcebooks.Contains(sourceBook);
                decimal cost = 0m;
                int dice = 0;
                decimal nuyenMultiplier = 0m;
                int lp = 0;
                decimal costForArea = 0m;
                decimal costForComforts = 0m;
                decimal costForSecurity = 0m;
                bool numericExact = TryReadRequiredNonNegativeDecimal(row, "cost", out cost);
                numericExact &= TryReadRequiredNonNegativeInt(row, "dice", out dice);
                numericExact &= TryReadRequiredNonNegativeDecimal(row, "multiplier", out nuyenMultiplier);
                numericExact &= TryReadOptionalNonNegativeInt(row, "lp", out lp);
                numericExact &= TryReadOptionalNonNegativeDecimal(row, "costforarea", out costForArea);
                numericExact &= TryReadOptionalNonNegativeDecimal(row, "costforcomforts", out costForComforts);
                numericExact &= TryReadOptionalNonNegativeDecimal(row, "costforsecurity", out costForSecurity);
                int baseComfort = 0;
                int maxComfort = 0;
                int baseArea = 0;
                int maxArea = 0;
                int baseSecurity = 0;
                int maxSecurity = 0;
                bool aspectsExact = TryResolveLifestyleAspect(comfortRows, name, out baseComfort, out maxComfort);
                aspectsExact &= TryResolveLifestyleAspect(areaRows, name, out baseArea, out maxArea);
                aspectsExact &= TryResolveLifestyleAspect(securityRows, name, out baseSecurity, out maxSecurity);
                if (!aspectsExact)
                {
                    baseComfort = 0;
                    maxComfort = 0;
                    baseArea = 0;
                    maxArea = 0;
                    baseSecurity = 0;
                    maxSecurity = 0;
                    // Hospital and other fixed standard rows have no advanced aspect rows.
                    aspectsExact = !row.Elements("lp").Any()
                        || ReadValue(row, "lp") == "0";
                }

                var builtIns = new List<CharacterCreationLifestyleBuiltInQuality>();
                bool builtInsExact = true;
                if (freeGridsEnabled)
                {
                    foreach (XElement freeGrid in row.Element("freegrids")?.Elements("freegrid") ?? [])
                    {
                        string qualityName = freeGrid.Value.Trim();
                        string extra = freeGrid.Attribute("select")?.Value.Trim() ?? string.Empty;
                        if (!qualitiesByName.TryGetValue(
                                qualityName,
                                out CharacterCreationLifestyleQualityCatalogOption[]? matches)
                            || matches.Length != 1
                            || !exactQualityCosts1000.Contains(matches[0].SourceId))
                        {
                            builtInsExact = false;
                            continue;
                        }
                        builtIns.Add(new CharacterCreationLifestyleBuiltInQuality(
                            matches[0].OptionId,
                            extra,
                            matches[0].SourceAnchorIds));
                    }
                }

                string increment = ReadValue(row, "increment").ToLowerInvariant() switch
                {
                    "day" => CharacterCreationLifestyleIncrementIds.Day,
                    "week" => CharacterCreationLifestyleIncrementIds.Week,
                    _ => CharacterCreationLifestyleIncrementIds.Month
                };
                bool exact = numericExact
                    && aspectsExact
                    && builtInsExact
                    && !string.IsNullOrWhiteSpace(name)
                    && !string.IsNullOrWhiteSpace(page);
                bool selectable = sourceEnabled && exact;
                string[] optionBlockers = selectable
                    ? []
                    : !sourceEnabled
                        ? [CharacterCreationLifestylesBlockers.SourceDisabled]
                        : [CharacterCreationLifestylesBlockers.UnsupportedSemantics];
                string optionId = $"lifestyle:{sourceId:D}";
                string anchor = $"lifestyles.xml#lifestyle:{sourceId:D}";
                var candidate = new CharacterCreationLifestyleCatalogOption(
                    optionId,
                    sourceId,
                    name,
                    numericExact ? cost : 0m,
                    numericExact ? dice : 0,
                    numericExact ? nuyenMultiplier : 0m,
                    numericExact ? lp : 0,
                    numericExact ? costForArea : 0m,
                    numericExact ? costForComforts : 0m,
                    numericExact ? costForSecurity : 0m,
                    baseArea,
                    maxArea,
                    baseComfort,
                    maxComfort,
                    baseSecurity,
                    maxSecurity,
                    ParseBool(ReadValue(row, "allowbonuslp")),
                    increment,
                    sourceBook,
                    page,
                    builtIns,
                    selectable,
                    exact,
                    optionBlockers,
                    [anchor],
                    string.Empty);
                lifestyles.Add(candidate with
                {
                    OptionDigest = CharacterCreationLifestylesRules.ComputeOptionDigest(candidate)
                });
            }

            if (lifestyles.Count == 0 || !UsesCurrentCatalogSemantics && qualities.Count == 0)
                blockers.Add(CharacterCreationLifestylesBlockers.AuthorityUnavailable);
            string gmPolicyDigest = CharacterCreationSkillsDigest.Compute(new
            {
                Schema = "chummer.sr5.creation-lifestyles-gm-policy.v1",
                _settingsProfileId,
                EnabledBooks = _enabledSourcebooks.OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                FreeGridsEnabled = freeGridsEnabled,
                TrustFundLevel = trustFundLevel
            });
            string runtimeDigest = CharacterCreationSkillsDigest.Compute(new
            {
                CharacterCreationLifestylesSchemas.RuntimeV1,
                StableOptionIdentity = true,
                Chummer5CostLayerOrder = true,
                UnsupportedImprovementPrecedenceFailsClosed = true,
                AtomicCreateEditDelete = true
            });
            if (metatypeCostPercent != 0m)
            {
                gmPolicyDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    PreviousPolicyDigest = gmPolicyDigest,
                    MetatypeCostPercent = metatypeCostPercent
                });
                runtimeDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    PreviousRuntimeDigest = runtimeDigest,
                    MetatypeCostLayer = "unconditional-global-racial-after-split-before-outings-v1"
                });
            }
            string[] lifestyleSourceAnchors = ["lifestyles.xml", SettingsAnchor, "character.xml#improvements"];
            if (!string.IsNullOrEmpty(qualityInputsDigest))
            {
                sourceDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    Lifestyles = sourceDigest,
                    PurchasedQualitySources = qualityInputsDigest
                });
                lifestyleSourceAnchors = lifestyleSourceAnchors
                    .Concat(["qualities.xml", "character.xml#qualities"])
                    .Concat(qualityInstances.SelectMany(instance => instance.Selection.SourceAnchorIds))
                    .Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray();
            }
            if (purchasedQualityCosts is not null)
            {
                gmPolicyDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    PreviousPolicyDigest = gmPolicyDigest,
                    PurchasedQualityCosts = purchasedQualityCosts
                });
                runtimeDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    PreviousRuntimeDigest = runtimeDigest,
                    PurchasedQualityCostLayer = purchasedQualityCosts.Occurrences.Any(effect =>
                        effect.EffectType == CharacterCreationLifestyleCostEffectType.BasicLifestyleCost)
                        ? "unconditional-source-occurrences-min-minus100-standard-only-basic-after-racial-before-outings-v3"
                        : purchasedQualityCosts.Occurrences.Any(effect => effect.Percentage < 0m)
                        ? "unconditional-source-occurrences-min-minus100-after-racial-before-outings-v2"
                        : "unconditional-nonnegative-source-occurrences-after-racial-before-outings-v1"
                });
            }
            if (retainedQualityCosts is not null)
            {
                sourceDigest = CharacterCreationSkillsDigest.Compute(new { Lifestyles = sourceDigest, retainedQualityCosts.SourceGraphDigest });
                gmPolicyDigest = CharacterCreationSkillsDigest.Compute(new { PreviousPolicyDigest = gmPolicyDigest, RetainedQualityCosts = retainedQualityCosts });
                runtimeDigest = CharacterCreationSkillsDigest.Compute(new { PreviousRuntimeDigest = runtimeDigest,
                    RetainedQualityCostLayer = "source-owner-effects-career-read-v1" });
                lifestyleSourceAnchors = lifestyleSourceAnchors.Concat(["qualities.xml", "character.xml#qualities"])
                    .Concat(retainedQualityCosts.Occurrences.Select(effect => "qualities.xml#quality:" + effect.SourceId.ToString("D")))
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            }
            if (wareCosts is not null)
            {
                gmPolicyDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    PreviousPolicyDigest = gmPolicyDigest,
                    WareCosts = wareCosts
                });
                runtimeDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    PreviousRuntimeDigest = runtimeDigest,
                    WareCostLayer = "source-reconciled-ordinary-global-occurrences-after-racial-before-outings-v1"
                });
                lifestyleSourceAnchors = lifestyleSourceAnchors
                    .Concat(wareCosts.Occurrences.Select(effect =>
                        (effect.Kind == "Bioware" ? "bioware.xml#" : "cyberware.xml#") + effect.SourceId.ToString("D")))
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            }
            string[] normalized = blockers.Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            if (sourceMode is not null)
                runtimeDigest = CharacterCreationSkillsDigest.Compute(new { Runtime = runtimeDigest, SourceMode = sourceMode });
            var projected = new CharacterCreationLifestylesAuthority(
                CharacterCreationLifestylesSchemas.AuthorityV1,
                "sr5",
                _settingsProfileId,
                lifestyles,
                qualities,
                trustFundLevel,
                freeGridsEnabled,
                lifestyleSourceAnchors,
                normalized,
                normalized.Length == 0,
                sourceDigest,
                _rawProfileInputsDigest,
                gmPolicyDigest,
                runtimeDigest,
                string.Empty)
            {
                MetatypeCostPercent = metatypeCostPercent,
                PurchasedQualityCosts = purchasedQualityCosts,
                WareCosts = wareCosts,
                RetainedQualityCosts = retainedQualityCosts,
                FreeGridsActivation = freeGridsActivation,
                LocationCatalog = locations1008,
                Categories = categories1008,
                Mechanics = mechanics2684 && TryReadLifestyleCharacterFacts2684(out var characterFacts2684) ? characterFacts2684 : null
            };
            authority = projected with
            {
                AuthorityDigest = CharacterCreationLifestylesRules.ComputeAuthorityDigest(projected)
            };
            if (authority.IsAuthoritative && !_sourceInputs.HasSourceDrift && sourceMode is null)
            {
                JsonElement frozen = JsonSerializer.SerializeToElement(authority);
                lock (_completionProjectionSync) { _creationLifestylesAuthoritySnapshot = frozen; }
            }
            return true;
        }

        internal void RetireLifestylesAuthoritySnapshot()
        {
            lock (_completionProjectionSync) { _retainedLifestylesAuthoritySnapshot = null; }
        }

        private CharacterCreationLifestylesAuthority? ReadLifestylesAuthoritySnapshot(JsonElement snapshot)
        {
            // Only the private synchronous retained evaluation can lend this graph.
            // Every query still performs the source/effect admission and drift checks
            // around this call; callers still verify their current mutable binding.
            // Live readers and readers outside that lifetime keep detached results.
            if (!_sourceInputs.HasImmutableRetainedInputs7956
                || catalogEvaluation1833 is not { } evaluation
                || Environment.CurrentManagedThreadId != sheetSourceThread10809)
                return snapshot.Deserialize<CharacterCreationLifestylesAuthority>();

            lock (_completionProjectionSync)
            {
                if (_retainedLifestylesAuthoritySnapshot is { } cached
                    && ReferenceEquals(cached.Evaluation, evaluation)
                    && cached.Snapshot.Equals(snapshot)) return cached.Authority;
                var detached = snapshot.Deserialize<CharacterCreationLifestylesAuthority>();
                if (detached is null) return null;
                var frozen = FreezeLifestylesAuthority(detached);
                _retainedLifestylesAuthoritySnapshot = (evaluation, snapshot, frozen);
                return frozen;
            }
        }

        private static CharacterCreationLifestylesAuthority FreezeLifestylesAuthority(
            CharacterCreationLifestylesAuthority source) => source with
        {
            LifestyleOptions = Array.AsReadOnly(source.LifestyleOptions.Select(option => option with
            {
                BuiltInQualities = Array.AsReadOnly(option.BuiltInQualities.Select(quality => quality with
                {
                    SourceAnchorIds = Array.AsReadOnly(quality.SourceAnchorIds.ToArray())
                }).ToArray()),
                Blockers = Array.AsReadOnly(option.Blockers.ToArray()),
                SourceAnchorIds = Array.AsReadOnly(option.SourceAnchorIds.ToArray())
            }).ToArray()),
            QualityOptions = Array.AsReadOnly(source.QualityOptions.Select(option => option with
            {
                AllowedFreeLifestyleNames = Array.AsReadOnly(option.AllowedFreeLifestyleNames.ToArray()),
                Blockers = Array.AsReadOnly(option.Blockers.ToArray()),
                SourceAnchorIds = Array.AsReadOnly(option.SourceAnchorIds.ToArray()),
                Mechanics = option.Mechanics is not { } mechanics ? null : mechanics with
                {
                    Required = FreezeLifestylePredicates(mechanics.Required),
                    Forbidden = FreezeLifestylePredicates(mechanics.Forbidden),
                    Prompt = mechanics.Prompt is not { } prompt ? null : prompt with
                    {
                        Choices = Array.AsReadOnly(prompt.Choices.ToArray())
                    }
                }
            }).ToArray()),
            SourceAnchorIds = Array.AsReadOnly(source.SourceAnchorIds.ToArray()),
            Blockers = Array.AsReadOnly(source.Blockers.ToArray()),
            PurchasedQualityCosts = source.PurchasedQualityCosts is not { } purchased ? null : purchased with
            {
                Sources = Array.AsReadOnly(purchased.Sources.Select(selection => selection with
                {
                    SourceAnchorIds = Array.AsReadOnly(selection.SourceAnchorIds.ToArray())
                }).ToArray()),
                Occurrences = Array.AsReadOnly(purchased.Occurrences.Select(occurrence => occurrence with
                {
                    SourceAnchorIds = Array.AsReadOnly(occurrence.SourceAnchorIds.ToArray())
                }).ToArray())
            },
            WareCosts = source.WareCosts is not { } ware ? null : ware with
            {
                Occurrences = Array.AsReadOnly(ware.Occurrences.ToArray())
            },
            RetainedQualityCosts = source.RetainedQualityCosts is not { } retained ? null : retained with
            {
                Occurrences = Array.AsReadOnly(retained.Occurrences.ToArray())
            },
            LocationCatalog = source.LocationCatalog is not { } locations ? null : locations with
            {
                Cities = FreezeLifestyleLocations(locations.Cities)
            },
            Categories = source.Categories is null ? null : Array.AsReadOnly(source.Categories.ToArray()),
            Mechanics = source.Mechanics is not { } facts ? null : facts with
            {
                CharacterQualities = Array.AsReadOnly(facts.CharacterQualities.ToArray())
            }
        };

        private static IReadOnlyList<CharacterCreationLifestylePredicate> FreezeLifestylePredicates(
            IReadOnlyList<CharacterCreationLifestylePredicate> predicates)
            => Array.AsReadOnly(predicates.Select(predicate => predicate with
            {
                Children = FreezeLifestylePredicates(predicate.Children)
            }).ToArray());

        private static IReadOnlyList<CharacterCreationLifestyleLocationNode> FreezeLifestyleLocations(
            IReadOnlyList<CharacterCreationLifestyleLocationNode> locations)
            => Array.AsReadOnly(locations.Select(location => location with
            {
                Children = FreezeLifestyleLocations(location.Children)
            }).ToArray());

        private bool TryResolveSavedLifestyleQualitySources(
            IReadOnlyList<XElement> improvements,
            out CharacterCreationLifestyleQualityInstance[] instances,
            out string inputsDigest,
            out string? blocker, CharacterLifestyleSourceMode? sourceMode = null)
        {
            instances = [];
            inputsDigest = string.Empty;
            blocker = CharacterCreationLifestylesBlockers.UnsupportedSemantics;
            XElement[] saved = _character.Elements("qualities")
                .SelectMany(container => container.Elements("quality")).ToArray();
            bool hasCostHint = saved.Any(quality => HasLifestyleCostSource(quality, sourceMode))
                || improvements.Any(item => ReadValue(item, "improvementsource") == "Quality"
                    && (ReadValue(item, "improvementttype") is "LifestyleCost" or "BasicLifestyleCost"
                    || sourceMode is not null && ReadValue(item, "improvementttype") == "TrustFund"));
            if (saved.Length == 0 && !hasCostHint)
                return true;
            if (saved.Length > 4096)
                return false;

            // A legacy no-cost graph does not require an installed quality
            // catalog. When one is present, inspect live rows too: deleting a
            // saved bonus and its improvement must not hide a source cost.
            if (!TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out string sourceDigest))
            {
                blocker = CharacterCreationLifestylesBlockers.AuthorityUnavailable;
                return !hasCostHint;
            }
            if (!TryHasSelectedCustomDataInputFor(_customDirectories, "qualities.xml", out bool hasCustomInput))
                return false;

            var admitted = new List<CharacterCreationLifestyleQualityInstance>();
            foreach (var group in saved.GroupBy(item =>
                         Guid.TryParse(ReadValue(item, "sourceid"), out Guid id) ? id : Guid.Empty))
            {
                bool savedCost = group.Any(quality => HasLifestyleCostSource(quality, sourceMode));
                if (group.Key == Guid.Empty)
                {
                    if (savedCost) return false;
                    continue;
                }
                bool resolved = TryResolveTarget("qualities.xml", ["qualities"], "quality",
                    group.Key.ToString("D", CultureInfo.InvariantCulture), string.Empty,
                    out XElement? source, out bool ambiguous, inspectIdentity: true);
                if (!resolved || source is null)
                {
                    if (savedCost) return false;
                    continue;
                }
                if (ambiguous) return false;
                if (!savedCost && !HasLifestyleCostSource(source, sourceMode))
                    continue;

                inputsDigest = hasCustomInput
                    ? CharacterCreationSkillsDigest.Compute(new
                    {
                        QualitySources = sourceDigest,
                        SelectedCustomData = _selectedCustomDataInputsDigest
                    })
                    : sourceDigest;
                if (!Guid.TryParse(ReadValue(source, "id"), out Guid sourceId) || sourceId != group.Key
                    || group.Any(item => ReadValue(item, "qualitysource") != "Selected")
                    || sourceMode != CharacterLifestyleSourceMode.Career && ParseBool(ReadValue(source, "careeronly"))
                    || ParseBool(ReadValue(source, "onlyprioritygiven"))
                    || source.Elements("implemented").Any() && !ParseBool(ReadValue(source, "implemented")))
                    return false;
                string book = ReadValue(source, "source");
                if (string.IsNullOrWhiteSpace(book) || !_enabledSourcebooks.Contains(book))
                {
                    blocker = CharacterCreationLifestylesBlockers.SourceDisabled;
                    return false;
                }
                string sourceXml = source.ToString(SaveOptions.DisableFormatting);
                // The downstream source-backed matcher compiles the entire exact
                // selection with the shared saved/completion grammar. Ordinary
                // catalog admission excludes SkillKarma effects even when this
                // same purchased quality also has a supported LifestyleCost.
                // Skill target/policy admission remains the Skill consumer's job.
                if (!int.TryParse(ReadValue(source, "karma"), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out int karma))
                    return false;
                int rating = group.Count();
                int cost;
                try { cost = checked(karma * rating); }
                catch (OverflowException) { return false; }
                string name = ReadValue(source, "name");
                CharacterCreationQualityType type = ReadValue(source, "category") == "Positive"
                    ? CharacterCreationQualityType.Positive : CharacterCreationQualityType.Negative;
                bool metagenic = ParseBool(ReadValue(source, "metagenic"))
                    || ParseBool(ReadValue(source, "metagenetic"));
                bool countsAgainstLimit = !source.Elements("contributetolimit").Any()
                    || ParseBool(ReadValue(source, "contributetolimit"));
                bool countsAgainstKarma = !source.Elements("contributetobp").Any()
                    || ParseBool(ReadValue(source, "contributetobp"));
                string optionId = $"quality:{sourceId:D}:rating:{rating}";
                string[] anchors = [$"qualities.xml#quality:{sourceId:D}"];
                string nodeDigest = CharacterCreationQualitiesRules.ComputeSourceNodeDigest(sourceXml);
                var option = new CharacterCreationQualityCatalogOption(optionId, sourceId,
                    sourceId.ToString("D"), name, type, rating, cost, 1, metagenic,
                    countsAgainstLimit, countsAgainstKarma, false, true, true, null, null, null,
                    anchors, sourceXml, nodeDigest, string.Empty);
                var selection = new CharacterCreationQualitySelection(optionId, sourceId,
                    option.SelectionKey, name, type, rating, cost, metagenic, countsAgainstLimit,
                    countsAgainstKarma, false, null, null, anchors, sourceXml, nodeDigest,
                    CharacterCreationQualitiesRules.ComputeOptionDigest(option));
                int level = 0;
                foreach (XElement quality in group)
                    admitted.Add(new CharacterCreationLifestyleQualityInstance(quality, ++level, selection));
            }

            if (admitted.Count > 0 || hasCostHint)
            {
                if (_character.Elements("qualities").Count() != 1
                    || _character.Elements("improvements").Count() != 1)
                    return false;
                // Even an unrelated native quality cannot alias a cost owner.
                var ownerIds = admitted.Select(instance => ReadValue(instance.Quality, "guid"))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string ownerId in ownerIds)
                    if (!Guid.TryParse(ownerId, out Guid id) || id == Guid.Empty
                        || saved.Count(item => Guid.TryParse(ReadValue(item, "guid"), out Guid other)
                            && other == id) != 1)
                        return false;
            }
            instances = admitted.ToArray();
            blocker = null;
            return true;
        }

        private static bool HasLifestyleCostSource(XElement quality, CharacterLifestyleSourceMode? sourceMode = null) => quality.Descendants()
            .Any(item => string.Equals(item.Name.LocalName, "lifestylecost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Name.LocalName, "basiclifestylecost", StringComparison.OrdinalIgnoreCase)
                    || sourceMode is not null && string.Equals(item.Name.LocalName, "trustfund", StringComparison.OrdinalIgnoreCase));

        private static string ResolveLifestyleQualityType(string category) =>
            category switch
            {
                "Positive" => CharacterCreationLifestyleQualityTypes.Positive,
                "Negative" => CharacterCreationLifestyleQualityTypes.Negative,
                "Contracts" => CharacterCreationLifestyleQualityTypes.Contracts,
                _ when category.StartsWith("Entertainment", StringComparison.Ordinal) =>
                    CharacterCreationLifestyleQualityTypes.Entertainment,
                _ => string.Empty
            };

        private static bool TryReadOptionalInt(XElement row, string name, out int value)
        {
            string text = ReadValue(row, name);
            if (text.Length == 0)
            {
                value = 0;
                return true;
            }
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryReadOptionalDecimal(XElement row, string name, out decimal value)
        {
            string text = ReadValue(row, name);
            if (text.Length == 0)
            {
                value = 0m;
                return true;
            }
            return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryReadRequiredNonNegativeInt(XElement row, string name, out int value) =>
            int.TryParse(
                ReadValue(row, name),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out value)
            && value >= 0;

        private static bool TryReadRequiredNonNegativeDecimal(
            XElement row,
            string name,
            out decimal value) =>
            decimal.TryParse(
                ReadValue(row, name),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out value)
            && value >= 0m;

        private static bool TryReadOptionalNonNegativeInt(XElement row, string name, out int value) =>
            TryReadOptionalInt(row, name, out value) && value >= 0;

        private static bool TryReadOptionalNonNegativeDecimal(
            XElement row,
            string name,
            out decimal value) =>
            TryReadOptionalDecimal(row, name, out value) && value >= 0m;

        private static bool TryResolveLifestyleAspect(
            IReadOnlyList<XElement> rows,
            string name,
            out int minimum,
            out int maximum)
        {
            minimum = 0;
            maximum = 0;
            XElement[] matches = rows.Where(row => string.Equals(
                    ReadValue(row, "name"),
                    name,
                    StringComparison.Ordinal))
                .Take(2)
                .ToArray();
            return matches.Length == 1
                && TryReadRequiredNonNegativeInt(matches[0], "minimum", out minimum)
                && TryReadRequiredNonNegativeInt(matches[0], "limit", out maximum)
                && maximum >= minimum;
        }


        private string? ResolveCreationAdeptSkillSource(string name) =>
            ResolveCreationAdeptSkillSource(name, null);

        private string? ResolveCreationAdeptSkillSource(string name, MagicProjectionPolicyDigest? policyDigest) =>
            TryResolveSheetNamedSource("Skill", name, policyDigest, out var source) && source is not null && source.Name == name
                ? source.SourceXml : null;

        // One synchronous Project call owns this lazy scalar. It never retains a
        // policy, receipt or source row, and disposal revokes an escaped callback.
        private sealed class MagicProjectionPolicyDigest : IDisposable
        {
            private SourceDataContext? _context;
            private SynchronousOperationScope? _operation;
            private readonly int _threadId = Environment.CurrentManagedThreadId;
            private readonly bool _operationOwnsInputs;
            private string? _digest;

            public MagicProjectionPolicyDigest(SourceDataContext context)
            {
                _context = context;
                _operation = _activeSynchronousOperation;
                _operationOwnsInputs = _operation?.Contains(context._sourceInputs) == true;
            }

            private bool HasOwner(SourceDataContext context) => ReferenceEquals(_context, context)
                && Environment.CurrentManagedThreadId == _threadId
                && ReferenceEquals(ActiveSourceInputs.Value, context._sourceInputs)
                && ReferenceEquals(_activeSynchronousOperation, _operation)
                && (_operation?.Contains(context._sourceInputs) == true) == _operationOwnsInputs;

            private bool CanReuse(SourceDataContext context) => HasOwner(context)
                && (_operation is null || _operationOwnsInputs)
                && !context._sourceInputs.HasImmutableRetainedInputs7956
                && context._sourceInputs.Accounting is null
                && !context._readingSourcebooks800 && !context.UsesLegacyQualityKnowledgePolicy6530
                && !context._sourceInputs.UsesLiteralAmendFilters
                && context._sourceInputs.StandaloneSettings5691 is null
                && context._sourceInputs.KarmaQualityPromptSchema is null
                && ActiveCurrentCatalogTrace.Value is null;

            public string? ResolveAdeptSkillSource(string name)
            {
                var context = _context;
                if (context is null || !HasOwner(context))
                {
                    Dispose();
                    return null;
                }
                string? source = context.ResolveCreationAdeptSkillSource(name, this);
                if (HasOwner(context)) return source;
                Dispose();
                return null;
            }

            public bool TryResolve(SourceDataContext context, out string digest)
            {
                digest = string.Empty;
                if (!HasOwner(context))
                {
                    Dispose();
                    return false;
                }
                if (!CanReuse(context))
                {
                    _digest = null;
                    // Retained admission, accounting and temporary/legacy reads
                    // keep their existing path, including every cold obligation.
                    return context.TryResolveRetainedSheetPolicyDigest10816(out digest);
                }

                // Enter can be nested and HasSourceDrift only reads a flag.
                // Admit actual bytes, identities and membership on both sides.
                if (!context._sourceInputs.TryAdmitReuse(context._catalog) || !CanReuse(context))
                {
                    _digest = null;
                    return false;
                }
                bool completed = _digest is not null;
                if (_digest is { } cached)
                    digest = cached;
                else
                {
                    if (!context.TryResolveCreationEffectivePolicy(out var policy) || policy is null)
                        return false;
                    digest = policy.PolicyDigest;
                    // Policy success alone also describes unavailable consumers
                    // and failed source subreads. Those observations stay cold.
                    var limits = policy.Settings
                        .Where(row => row.Domain == CharacterCreationPolicyDomain.SkillLimits).ToArray();
                    completed = policy.BooksInputsDigest is not null
                        && policy.Sources.All(source => source.ContentDigest is not null)
                        && limits.Length == 3 && limits.All(row =>
                            row.Disposition == CharacterCreationPolicyDisposition.Effective
                            && row.Consumer == CharacterCreationPolicyConsumer.StandardPrioritySkills
                            && row.IntegerValue.HasValue);
                }
                if (!context._sourceInputs.TryAdmitReuse(context._catalog) || !CanReuse(context))
                {
                    _digest = null;
                    digest = string.Empty;
                    return false;
                }
                if (completed) _digest = digest;
                return true;
            }

            public void Dispose()
            {
                _digest = null;
                _operation = null;
                _context = null;
            }
        }

        public bool TryResolveCreationMagicResonanceAuthority(
            out CharacterCreationMagicResonanceAuthority authority)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter(out bool validatedOnEntry);
            authority = CharacterCreationMagicResonanceAuthority.Unavailable;
            // Only this immediate private call can reuse the validation just performed
            // by Enter. Nested entry does not grant that proof: it keeps the ordinary
            // prerequisite admission (or the enclosing operation's entry/exit fences).
            if (!TryProjectCreationPrerequisiteAuthority3053(UsesCurrentCatalogSemantics,
                    out CharacterCreationPrerequisiteAuthority prerequisite, validatedOnEntry)
                || prerequisite.BuildMethod is not (CharacterCreationBuildMethods.Priority
                    or CharacterCreationBuildMethods.SumToTen)
                || !string.Equals(prerequisite.PriorityTable, "Standard", StringComparison.Ordinal)
                || !TryComputeEffectiveInputDigest(_catalog, "priorities.xml", out string prioritiesDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "metatypes.xml", out string metatypesDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "traditions.xml", out string traditionsDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "streams.xml", out string streamsDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "powers.xml", out string powersDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "spells.xml", out string spellsDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "complexforms.xml", out string complexFormsDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out string qualitiesDigest)
                || !TryComputeEffectiveInputDigest(_catalog, "gear.xml", out string gearDigest)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string magicSettingsDigest)
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId,
                    string.Empty, out XElement? magicSettings)
                || magicSettings is null
                || !TryComputeSelectedCustomDataInputsDigest(
                    _customDirectories, out string customDataInputsDigest))
            {
                return false;
            }

            CharacterCreationMagicResonanceAuthority? cached;
            lock (_completionProjectionSync) { cached = _priorityMagicAuthoritySnapshot; }
            if (!_sourceInputs.HasSourceDrift && cached is { } snapshot
                && snapshot.PrerequisiteAuthorityDigest == prerequisite.AuthorityDigest)
            {
                var detached = CopyMagicResonanceAuthority(snapshot);
                if (!_sourceInputs.HasSourceDrift)
                {
                    authority = detached;
                    return true;
                }
            }
            if (!TryEnumerateTargets("metatypes.xml", ["metatypes"], "metatype", out XElement[] metatypes)
                || !TryEnumerateTargets("traditions.xml", ["traditions"], "tradition", out XElement[] traditions)
                || !TryEnumerateTargets("streams.xml", ["traditions"], "tradition", out XElement[] streams)
                || !TryEnumerateTargets("powers.xml", ["powers"], "power", out XElement[] powers)
                || !TryEnumerateTargets("spells.xml", ["spells"], "spell", out XElement[] spells)
                || !TryEnumerateTargets("complexforms.xml", ["complexforms"], "complexform", out XElement[] forms)
                || !TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out XElement[] qualities)
                || !TryEnumerateTargets("gear.xml", ["gears"], "gear", out XElement[] grantedGear))
            {
                return false;
            }

            var blockers = new List<string>();
            if (!string.Equals(BindSelectedProfile(magicSettingsDigest, _settingsProfileId),
                    _rawProfileInputsDigest, StringComparison.Ordinal))
                blockers.Add(CharacterCreationMagicResonanceBlockers.SourceDrift);
            if (!CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(_settingsProfileId,
                    magicSettingsDigest, magicSettings.ToString(SaveOptions.DisableFormatting),
                    _sourceInputs.StandaloneSettings5691, out var powerPointPolicy))
                blockers.Add(CharacterCreationMagicResonanceBlockers.PowerBudgetUnsupported);
            if (_sourceInputs.HasSourceDrift)
                blockers.Add(CharacterCreationMagicResonanceBlockers.SourceDrift);
            if (!CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                    prioritiesDigest, _effectivePrioritiesInputsDigest)
                || !CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                    metatypesDigest, _effectiveMetatypesInputsDigest))
            {
                blockers.Add(CharacterCreationMagicResonanceBlockers.SourceDrift);
            }
            if (!CharacterCreationMagicResonanceDigest.EqualsFixedTime(
                    customDataInputsDigest, _selectedCustomDataInputsDigest))
            {
                blockers.Add(CharacterCreationMagicResonanceBlockers.CustomDataDrift);
            }
            if (prerequisite.Blockers.Count != 0 || !prerequisite.IsAuthoritative)
                blockers.Add(CharacterCreationMagicResonanceBlockers.PrerequisiteSourceDrift);

            var projectionContext = new CharacterCreationMagicResonanceProjectionContext(
                _settingsProfileId,
                prerequisite,
                prioritiesDigest,
                metatypesDigest,
                traditionsDigest,
                streamsDigest,
                powersDigest,
                spellsDigest,
                complexFormsDigest,
                qualitiesDigest,
                gearDigest,
                customDataInputsDigest,
                _enabledSourcebooks.OrderBy(item => item, StringComparer.OrdinalIgnoreCase).ToArray(),
                [
                    SettingsAnchor,
                    "priorities.xml#category:Talent",
                    "metatypes.xml",
                    "traditions.xml",
                    "streams.xml",
                    "powers.xml",
                    "spells.xml",
                    "complexforms.xml",
                    "qualities.xml",
                    "gear.xml",
                    .. _customDirectories.Select(directory => $"customdata:{directory.Name}")
                ],
                blockers)
            {
                MysticAdeptPowerPointPolicy = powerPointPolicy,
                PrePurchaseInputs = _sourceInputs.Accounting?.UsePrePurchaseInputs == true
            };
            using (var policyDigest = new MagicProjectionPolicyDigest(this))
            {
                authority = CharacterCreationMagicResonanceAuthorityProjector.Project(
                    metatypes,
                    traditions,
                    streams,
                    powers,
                    spells,
                    forms,
                    qualities,
                    grantedGear,
                    projectionContext with { ResolveAdeptSkillSource = policyDigest.ResolveAdeptSkillSource });
            }
            // A named adept skill can detect a changed source during projection,
            // after global blockers were collected. Discard the whole projection.
            if (_sourceInputs.HasSourceDrift)
            {
                authority = CharacterCreationMagicResonanceAuthority.Unavailable;
                return false;
            }
            if (authority.IsAuthoritative)
            {
                var frozen = CopyMagicResonanceAuthority(authority);
                lock (_completionProjectionSync) { _priorityMagicAuthoritySnapshot = frozen; }
            }
            return true;
        }

        private static CharacterCreationMagicResonanceAuthority CopyMagicResonanceAuthority(
            CharacterCreationMagicResonanceAuthority source)
        {
            static CharacterCreationMagicResonanceCatalogOption[] CopyCatalog(
                IReadOnlyList<CharacterCreationMagicResonanceCatalogOption> options) => options.Select(option => option with
                {
                    SourceAnchorIds = option.SourceAnchorIds.ToArray(),
                    Blockers = option.Blockers.ToArray(),
                    AdeptSkillSourceXml = option.AdeptSkillSourceXml?.ToArray()
                }).ToArray();

            // Keep immutable source text, but detach every mutable collection on
            // cache admission as well as return, including nested talent grants.
            return source with
            {
                Talents = source.Talents.Select(talent => talent with
                {
                    RequiredMetatypeNames = talent.RequiredMetatypeNames.ToArray(),
                    RequiredMetatypeCategories = talent.RequiredMetatypeCategories.ToArray(),
                    ForbiddenMetatypeNames = talent.ForbiddenMetatypeNames.ToArray(),
                    SourceAnchorIds = talent.SourceAnchorIds.ToArray(),
                    Blockers = talent.Blockers.ToArray(),
                    GrantedQualitySources = talent.GrantedQualitySources?.Select(quality => quality with
                    {
                        SourceAnchorIds = quality.SourceAnchorIds.ToArray(),
                        GrantedGearSources = quality.GrantedGearSources?.Select(gear => gear with
                        {
                            SourceAnchorIds = gear.SourceAnchorIds.ToArray()
                        }).ToArray()
                    }).ToArray()
                }).ToArray(),
                Metatypes = source.Metatypes.Select(metatype => metatype with
                {
                    SourceAnchorIds = metatype.SourceAnchorIds.ToArray()
                }).ToArray(),
                Traditions = CopyCatalog(source.Traditions),
                Streams = CopyCatalog(source.Streams),
                AdeptPowers = CopyCatalog(source.AdeptPowers),
                Spells = CopyCatalog(source.Spells),
                ComplexForms = CopyCatalog(source.ComplexForms),
                SourceAnchorIds = source.SourceAnchorIds.ToArray(),
                Blockers = source.Blockers.ToArray(),
                MysticAdeptPowerPointPolicy = source.MysticAdeptPowerPointPolicy is { } policy ? policy with
                {
                    SourceAnchorIds = policy.SourceAnchorIds.ToArray()
                } : null
            };
        }

        /// <summary>
        /// Projects only the exact unconditional FreeKnowledgeSkills subset used by
        /// Chummer5's ValueOf path. Unsupported precedence, custom, conditional, or
        /// fractional rows fail the Skills authority closed instead of being guessed.
        /// Every contribution is bound to the exact raw character XML digest.
        /// </summary>
        private CharacterCreationKnowledgePointContribution[] ProjectKnowledgePointContributions(
            ICollection<string> blockers)
        {
            XElement[] containers = _character.Elements("improvements").Take(2).ToArray();
            if (containers.Length == 0)
                return [];
            if (containers.Length != 1
                || containers[0].HasAttributes
                || containers[0].Elements().Any(element =>
                    element.Name.LocalName != "improvement"))
            {
                blockers.Add(CharacterCreationSkillsBlockers.KnowledgeContributionAuthorityUnsupported);
                return [];
            }

            var projected = new List<CharacterCreationKnowledgePointContribution>();
            int sourceIndex = 0;
            foreach (XElement improvement in containers[0].Elements("improvement"))
            {
                // The seven-field FreeKnowledgeSkills schema is not the native saved
                // martial-effect schema. Classify only the exact supported, owned martial
                // rows as knowledge-neutral; retain the whole character and all other vetoes.
                if (_sourceInputs.HasMartialKnowledgeRecipe2421
                    && IsKnowledgeNeutralMartialImprovement2421(improvement)) continue;
                if (IsKnowledgeNeutralDenialArmor5875(improvement)) continue;
                if (IsKnowledgeNeutralQualityImprovement6530(improvement)) continue;
                if (!HasStrictAllowedShape(improvement, AllowedKnowledgeContributionChildren))
                {
                    blockers.Add(CharacterCreationSkillsBlockers.KnowledgeContributionAuthorityUnsupported);
                    continue;
                }
                XElement[] typeNodes = improvement.Elements("improvementttype").Take(2).ToArray();
                bool mentionsFreeKnowledge = typeNodes.Any(node => string.Equals(
                    node.Value.Trim(),
                    "FreeKnowledgeSkills",
                    StringComparison.Ordinal));
                if (typeNodes.Length != 1
                    || typeNodes[0].HasAttributes
                    || typeNodes[0].HasElements
                    || !string.Equals(typeNodes[0].Value, typeNodes[0].Value.Trim(), StringComparison.Ordinal))
                {
                    if (mentionsFreeKnowledge)
                        blockers.Add(CharacterCreationSkillsBlockers.KnowledgeContributionAuthorityUnsupported);
                    continue;
                }
                if (!string.Equals(typeNodes[0].Value, "FreeKnowledgeSkills", StringComparison.Ordinal))
                    continue;

                if (!TryReadImprovementBoolean(improvement, "enabled", defaultWhenMissing: true, out bool enabled)
                    || !TryReadImprovementBoolean(improvement, "addtorating", defaultWhenMissing: false, out bool addToRating)
                    || !TryReadImprovementBoolean(improvement, "custom", defaultWhenMissing: false, out bool custom)
                    || !TryReadOptionalCanonicalScalar(improvement, "condition", out string condition)
                    || !TryReadOptionalCanonicalScalar(improvement, "unique", out string unique))
                {
                    blockers.Add(CharacterCreationSkillsBlockers.KnowledgeContributionAuthorityUnsupported);
                    continue;
                }
                if (!enabled || addToRating)
                    continue;
                if (custom || condition.Length != 0 || unique.Length != 0)
                {
                    blockers.Add(CharacterCreationSkillsBlockers.KnowledgeContributionAuthorityUnsupported);
                    continue;
                }

                XElement[] values = improvement.Elements("val").Take(2).ToArray();
                if (values.Length != 1
                    || values[0].HasAttributes
                    || values[0].HasElements
                    || !string.Equals(values[0].Value, values[0].Value.Trim(), StringComparison.Ordinal)
                    || !decimal.TryParse(values[0].Value, NumberStyles.Number,
                        CultureInfo.InvariantCulture, out decimal parsed)
                    || parsed < 0
                    || parsed != decimal.Truncate(parsed)
                    || parsed > int.MaxValue)
                {
                    blockers.Add(CharacterCreationSkillsBlockers.KnowledgeContributionAuthorityUnsupported);
                    continue;
                }

                string rawNode = improvement.ToString(SaveOptions.DisableFormatting);
                string nodeDigest = CharacterCreationSkillsDigest.ComputeUtf8(rawNode);
                string contributionId = string.Concat(
                    "free-knowledge:",
                    sourceIndex.ToString(CultureInfo.InvariantCulture),
                    ":",
                    nodeDigest["sha256:".Length..]);
                string[] anchors = [$"character.xml#improvement:{contributionId}"];
                int points = (int)parsed;
                string sourceDigest = CharacterCreationSkillsDigest.Compute(new
                {
                    Schema = "chummer.sr5.creation-knowledge-point-contribution.v1",
                    ContributionId = contributionId,
                    Points = points,
                    SourceCharacterXmlDigest = _rawCharacterXmlDigest,
                    SourceAnchorIds = anchors
                });
                projected.Add(new CharacterCreationKnowledgePointContribution(
                    contributionId,
                    points,
                    _rawCharacterXmlDigest,
                    sourceDigest,
                    anchors));
                sourceIndex++;
            }

            return projected.OrderBy(item => item.ContributionId, StringComparer.Ordinal).ToArray();
        }

        private static bool TryReadImprovementBoolean(
            XElement parent,
            string name,
            bool defaultWhenMissing,
            out bool value)
        {
            XElement[] matches = parent.Elements(name).Take(2).ToArray();
            if (matches.Length == 0)
            {
                value = defaultWhenMissing;
                return true;
            }
            value = false;
            if (matches.Length != 1
                || matches[0].HasAttributes
                || matches[0].HasElements
                || !string.Equals(matches[0].Value, matches[0].Value.Trim(), StringComparison.Ordinal))
                return false;
            return matches[0].Value switch
            {
                "True" or "true" or "1" => (value = true),
                "False" or "false" or "0" => !(value = false),
                _ => false
            };
        }

        private static bool TryReadOptionalCanonicalScalar(
            XElement parent,
            string name,
            out string value)
        {
            XElement[] matches = parent.Elements(name).Take(2).ToArray();
            if (matches.Length == 0)
            {
                value = string.Empty;
                return true;
            }
            value = matches[0].Value;
            return matches.Length == 1
                   && !matches[0].HasAttributes
                   && !matches[0].HasElements
                   && string.Equals(value, value.Trim(), StringComparison.Ordinal);
        }

        private CharacterCreationSkillCatalogEntry[] ProjectSkills(
            IReadOnlyList<XElement> rows,
            string kind,
            ICollection<string> blockers, SkillCatalogueTrace? sourceExecution = null)
        {
            var projected = new List<CharacterCreationSkillCatalogEntry>();
            var identities = new HashSet<string>(StringComparer.Ordinal);
            // Book filtering must not make an ambiguous source GUID unique.
            // A direct row projection cannot choose between competing rows,
            // including a disabled or hidden row with the same identity.
            var sourceIdentities = new HashSet<Guid>();
            bool ambiguousSourceIdentity = false;
            foreach (XElement row in rows)
            {
                if (Guid.TryParse(ReadValue(row, "id"), out Guid sourceIdentity))
                    ambiguousSourceIdentity |= !sourceIdentities.Add(sourceIdentity);
            }
            // Finish the same full pre-scan, including rows after a duplicate.
            if (ambiguousSourceIdentity)
            {
                blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
                return [];
            }
            // These rows already came from TryEnumerateTargets in the current
            // source-input scope. Do not copy/search the complete skills XML
            // again for every row. Weapons are likewise resolved once within
            // this projection, never cached across public calls/source checks.
            XElement[]? weapons = null;
            bool weaponsResolved = false;
            SkillSpecializationWeaponIndex? weaponIndex = null;
            SkillSpecializationWeaponIndex IndexWeapons(XElement[] resolved)
                => weaponIndex ??= new SkillSpecializationWeaponIndex(resolved);
            XElement[]? ResolveWeapons()
            {
                if (!weaponsResolved)
                {
                    weaponsResolved = true;
                    if (TryEnumerateTargets("weapons.xml", ["weapons"], "weapon", out var resolved))
                        weapons = resolved;
                }
                return weapons;
            }
            // XElement.ToString creates an XML writer (and its buffers) for
            // every specialization. Reuse only those buffers within this one
            // projection, not the source bytes, option identities or results.
            using var specializationWriter = new ElementXmlWriter();
            Func<XElement, string> serializeSpecialization = specializationWriter.Serialize;
            using var specializationHash = new SpecializationHashWriter();
            Func<string, string> computeSpecializationHash = specializationHash.Compute;
            foreach (XElement row in rows)
            {
                if (!HasStrictAllowedShape(row, AllowedSkillRowChildren, "specs")
                    || !HasStrictSpecializationShape(row))
                {
                    blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
                    continue;
                }
                bool scalarShapeValid = TryReadRequiredCanonicalScalar(row, "id", out string id);
                scalarShapeValid &= TryReadRequiredCanonicalScalar(row, "name", out string name);
                scalarShapeValid &= TryReadRequiredCanonicalScalar(row, "category", out string category);
                scalarShapeValid &= TryReadRequiredCanonicalScalar(row, "attribute", out string attribute);
                // Chummer5's canonical knowledge-skill rows are core entries and
                // intentionally omit <source>.  Absence therefore means the
                // built-in source, while a present value must still be a single,
                // canonical scalar and is checked against the enabled books.
                scalarShapeValid &= TryReadOptionalCanonicalScalar(
                    row,
                    "source",
                    out string sourceBook);
                scalarShapeValid &= TryReadRequiredStrictBoolean(row, "default", out bool canDefault);
                scalarShapeValid &= TryReadRequiredCanonicalScalarAllowEmpty(
                    row,
                    "skillgroup",
                    out string rawSkillGroup);
                string? skillGroup = rawSkillGroup.Length == 0 ? null : rawSkillGroup;
                bool isExotic = false;
                scalarShapeValid &= TryReadOptionalStrictBoolean(
                    row,
                    "exotic",
                    defaultWhenMissing: false,
                    out isExotic);
                scalarShapeValid &= TryReadOptionalStrictBoolean(
                    row, "hide", defaultWhenMissing: false, out bool hidden);
                scalarShapeValid &= TryReadOptionalStrictBoolean(
                    row, "ignoresourcedisabled", defaultWhenMissing: false, out bool ignoresSourceDisabled);
                scalarShapeValid &= TryReadOptionalStrictBoolean(
                    row, "requiresgroundmovement", defaultWhenMissing: false, out bool requiresGroundMovement);
                scalarShapeValid &= TryReadOptionalStrictBoolean(
                    row, "requiresswimmovement", defaultWhenMissing: false, out bool requiresSwimMovement);
                scalarShapeValid &= TryReadOptionalStrictBoolean(
                    row, "requiresflymovement", defaultWhenMissing: false, out bool requiresFlyMovement);
                if (!string.Equals(kind, CharacterCreationSkillKinds.Active, StringComparison.Ordinal)
                    && (skillGroup is not null || isExotic))
                    scalarShapeValid = false;
                if (isExotic && skillGroup is not null)
                    scalarShapeValid = false;
                if (!scalarShapeValid
                    || !Guid.TryParseExact(id, "D", out Guid parsedId)
                    || parsedId == Guid.Empty
                    || string.IsNullOrWhiteSpace(name)
                    || string.IsNullOrWhiteSpace(category)
                    || string.IsNullOrWhiteSpace(attribute)
                    || !CharacterCreationStandardPrioritySkillsRules.IsSupportedCategory(kind, category)
                    || !CharacterCreationStandardPrioritySkillsRules.IsSupportedAttribute(attribute)
                    || (!ignoresSourceDisabled && !IsEnabledSource(sourceBook))
                    || !identities.Add(parsedId.ToString("D")))
                {
                    if (!string.IsNullOrWhiteSpace(sourceBook)
                        && !ignoresSourceDisabled
                        && !IsEnabledSource(sourceBook))
                    {
                        sourceExecution?.Skip(row, kind, "source-disabled", scalarShapeValid
                            && Guid.TryParseExact(id, "D", out var skippedId) && skippedId != Guid.Empty
                            && CharacterCreationStandardPrioritySkillsRules.IsSupportedCategory(kind, category)
                            && CharacterCreationStandardPrioritySkillsRules.IsSupportedAttribute(attribute));
                        continue;
                    }
                    blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
                    continue;
                }
                if (hidden)
                {
                    sourceExecution?.Skip(row, kind, "hidden", true, IsEnabledSource(sourceBook));
                    continue;
                }

                CharacterCareerSkillKind careerKind = string.Equals(
                    kind,
                    CharacterCreationSkillKinds.Active,
                    StringComparison.Ordinal)
                        ? CharacterCareerSkillKind.Active
                        : CharacterCareerSkillKind.Knowledge;
                if (!TryProjectSkillSpecializationSourceCore(
                        row,
                        parsedId,
                        careerKind,
                        ResolveWeapons,
                        out CharacterCareerSkillSpecializationSource specializationSource,
                        serializeSpecialization,
                        computeSpecializationHash,
                        creationIgnoresSourceDisabled: ignoresSourceDisabled,
                        indexWeapons: IndexWeapons))
                {
                    blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
                    continue;
                }
                // The private producer orders by ordinal name, kind and ordinal
                // identity. Its first option per name is therefore the same
                // winner as regrouping/sorting, already in final catalog order.
                var selectedSpecializations = new List<CharacterCreationSkillSpecializationOption>();
                string? previousSpecializationName = null;
                foreach (CharacterCareerSkillSpecializationOption option in specializationSource.Options)
                {
                    if (selectedSpecializations.Count != 0
                        && string.Equals(previousSpecializationName, option.Name, StringComparison.Ordinal))
                        continue;
                    selectedSpecializations.Add(new CharacterCreationSkillSpecializationOption(
                        option.OptionIdentity,
                        option.Name,
                        option.SourceAnchor));
                    previousSpecializationName = option.Name;
                }
                CharacterCreationSkillSpecializationOption[] specializations = selectedSpecializations.ToArray();
                if (specializations.Select(option => option.Name)
                    .Distinct(StringComparer.Ordinal).Count() != specializations.Length)
                {
                    blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
                    continue;
                }
                string sourceSkillId = parsedId.ToString("D");
                string[] sourceAnchors = [$"skills.xml#skill:{parsedId:D}"];
                bool canBeNativeLanguage =
                    CharacterCreationStandardPrioritySkillsRules.CanBeNativeLanguage(kind, category);
                projected.Add(new CharacterCreationSkillCatalogEntry(
                    SourceSkillId: sourceSkillId,
                    Kind: kind,
                    Name: name,
                    Category: category,
                    DefaultAttribute: attribute,
                    SkillGroup: skillGroup,
                    IsExotic: isExotic,
                    SourceNodeDigest: CharacterCreationStandardPrioritySkillsRules.ComputeCatalogProjectionDigest(
                        _effectiveSkillsInputsDigest,
                        sourceSkillId,
                        kind,
                        name,
                        category,
                        attribute,
                        skillGroup,
                        isExotic,
                        specializations,
                        sourceAnchors,
                        canDefault,
                        ignoresSourceDisabled,
                        requiresGroundMovement,
                        requiresSwimMovement,
                        requiresFlyMovement,
                        canBeNativeLanguage),
                    Specializations: specializations,
                    SourceAnchorIds: sourceAnchors)
                {
                    CanDefault = canDefault,
                    IgnoresSourceDisabled = ignoresSourceDisabled,
                    RequiresGroundMovement = requiresGroundMovement,
                    RequiresSwimMovement = requiresSwimMovement,
                    RequiresFlyMovement = requiresFlyMovement,
                    CanBeNativeLanguage = canBeNativeLanguage
                });
                sourceExecution?.Project(row, kind, IsEnabledSource(sourceBook), projected[^1]);
            }

            CharacterCreationSkillCatalogEntry[] ordered = projected
                .OrderBy(skill => skill.Name, StringComparer.Ordinal)
                .ThenBy(skill => skill.SourceSkillId, StringComparer.Ordinal)
                .ToArray();
            if (ordered.Select(skill => skill.SourceSkillId)
                    .Distinct(StringComparer.Ordinal).Count() != ordered.Length
                || ordered.Select(skill => skill.Name)
                    .Distinct(StringComparer.Ordinal).Count() != ordered.Length)
            {
                blockers.Add(CharacterCreationSkillsBlockers.AuthorityUnavailable);
            }
            return ordered;
        }

        private static bool TryReadRequiredCanonicalScalar(
            XElement parent,
            string name,
            out string value)
        {
            XElement[] matches = parent.Elements(name).Take(2).ToArray();
            value = matches.Length == 1 ? matches[0].Value : string.Empty;
            return matches.Length == 1
                   && !matches[0].HasAttributes
                   && !matches[0].HasElements
                   && value.Length != 0
                   && string.Equals(value, value.Trim(), StringComparison.Ordinal);
        }

        private static bool TryReadRequiredCanonicalScalarAllowEmpty(
            XElement parent,
            string name,
            out string value)
        {
            XElement[] matches = parent.Elements(name).Take(2).ToArray();
            value = matches.Length == 1 ? matches[0].Value : string.Empty;
            return matches.Length == 1
                   && !matches[0].HasAttributes
                   && !matches[0].HasElements
                   && string.Equals(value, value.Trim(), StringComparison.Ordinal);
        }

        private static bool TryReadOptionalStrictBoolean(
            XElement parent,
            string name,
            bool defaultWhenMissing,
            out bool value)
        {
            XElement[] matches = parent.Elements(name).Take(2).ToArray();
            if (matches.Length == 0)
            {
                value = defaultWhenMissing;
                return true;
            }
            value = false;
            return matches.Length == 1
                   && TryParseStrictBoolElement(matches[0], out value);
        }

        private static bool TryReadRequiredStrictBoolean(
            XElement parent,
            string name,
            out bool value)
        {
            XElement[] matches = parent.Elements(name).Take(2).ToArray();
            value = false;
            return matches.Length == 1
                   && TryParseStrictBoolElement(matches[0], out value);
        }

        private static readonly IReadOnlySet<string> AllowedSkillRowChildren =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "id", "name", "hide", "ignoresourcedisabled", "attribute", "category",
                "default", "exotic", "skillgroup", "requiresgroundmovement",
                "requiresswimmovement", "requiresflymovement", "specs", "source", "page"
            };

        private static readonly IReadOnlySet<string> AllowedKnowledgeContributionChildren =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "improvementttype", "val", "addtorating", "enabled", "custom", "condition",
                "unique"
            };

        private static bool HasStrictAllowedShape(
            XElement element,
            IReadOnlySet<string> allowedChildren,
            params string[] structuredChildren)
        {
            if (element.HasAttributes)
                return false;
            var structured = structuredChildren.ToHashSet(StringComparer.Ordinal);
            XElement[] children = element.Elements().ToArray();
            if (children.Any(child => !allowedChildren.Contains(child.Name.LocalName))
                || children.GroupBy(child => child.Name.LocalName, StringComparer.Ordinal)
                    .Any(group => group.Count() != 1))
                return false;
            return children.Where(child => !structured.Contains(child.Name.LocalName)).All(child =>
                !child.HasAttributes
                && !child.HasElements
                && string.Equals(child.Value, child.Value.Trim(), StringComparison.Ordinal));
        }

        private static bool HasStrictSpecializationShape(XElement row)
        {
            XElement[] containers = row.Elements("specs").Take(2).ToArray();
            if (containers.Length != 1 || containers[0].HasAttributes)
                return false;
            XElement[] entries = containers[0].Elements().ToArray();
            return entries.All(entry => entry.Name.LocalName == "spec"
                                        && !entry.HasAttributes
                                        && !entry.HasElements
                                        && !string.IsNullOrWhiteSpace(entry.Value));
        }

        private static string ReadUniqueScalar(
            XElement parent,
            string name,
            out bool valid)
        {
            XElement[] matches = parent.Elements(name).Take(2).ToArray();
            valid = matches.Length == 1
                    && !matches[0].HasAttributes
                    && !matches[0].HasElements
                    && string.Equals(matches[0].Value, matches[0].Value.Trim(), StringComparison.Ordinal);
            return valid ? matches[0].Value : string.Empty;
        }

        private static bool ReadUniqueBoolean(
            XElement parent,
            string name,
            bool defaultWhenMissing,
            out bool valid)
        {
            XElement[] matches = parent.Elements(name).Take(2).ToArray();
            if (matches.Length == 0)
            {
                valid = true;
                return defaultWhenMissing;
            }
            bool value = false;
            valid = matches.Length == 1
                    && TryParseStrictBoolElement(matches[0], out value);
            return valid && value;
        }

        public bool TryResolveCreationMetatypeCatalog(
            out CharacterCreationMetatypeCatalogAuthority authority)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            authority = CharacterCreationMetatypeCatalogAuthority.Unavailable;
            if (string.IsNullOrWhiteSpace(_settingsProfileId)
                || string.IsNullOrWhiteSpace(_rawProfileInputsDigest)
                || string.IsNullOrWhiteSpace(_selectedCustomDataInputsDigest)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string currentSettingsInputsDigest)
                || !TryComputeSelectedCustomDataInputsDigest(
                    _customDirectories,
                    out string currentCustomDataInputsDigest)
                || !TryHasSelectedCustomDataInputFor(
                    _customDirectories,
                    "metatypes.xml",
                    out bool hasMetatypeCustomData)
                || !TryComputeRawBaseFileDigest(
                    _catalog,
                    "metatypes.xml",
                    out string currentRawMetatypesXmlDigest)
                || !TryComputeEffectiveInputDigest(
                    _catalog,
                    "metatypes.xml",
                    out string currentEffectiveMetatypesInputsDigest)
                || !TryHasEnabledOverlayInput(
                    _catalog,
                    "metatypes.xml",
                    out bool hasMetatypeOverlay))
            {
                return false;
            }

            var blockers = new List<string>(_metatypeProfileBlockers);
            if (_sourceInputs.HasSourceDrift)
                blockers.Add(CharacterCreationMetatypeCatalogBlockers.AuthorityUnavailable);
            if (string.IsNullOrWhiteSpace(_rawMetatypesXmlDigest)
                || string.IsNullOrWhiteSpace(_effectiveMetatypesInputsDigest))
            {
                blockers.Add(CharacterCreationMetatypeCatalogBlockers.AuthorityUnavailable);
            }
            else if (!string.Equals(
                         currentRawMetatypesXmlDigest,
                         _rawMetatypesXmlDigest,
                         StringComparison.Ordinal)
                     || !string.Equals(
                         currentEffectiveMetatypesInputsDigest,
                         _effectiveMetatypesInputsDigest,
                         StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationMetatypeCatalogBlockers.MetatypesSourceDrift);
            }
            if (!CharacterCreationBuildMethods.IsSupported(_buildMethod))
            {
                blockers.Add(CharacterCreationMetatypeCatalogBlockers.ProfileUnsupported);
            }
            if (!string.Equals(
                    BindSelectedProfile(currentSettingsInputsDigest, _settingsProfileId),
                    _rawProfileInputsDigest,
                    StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationMetatypeCatalogBlockers.ProfileSettingsDrift);
            }
            if (!string.Equals(
                    currentCustomDataInputsDigest,
                    _selectedCustomDataInputsDigest,
                    StringComparison.Ordinal))
            {
                blockers.Add(CharacterCreationMetatypeCatalogBlockers.CustomDataDrift);
            }
            // A selected directory can amend settings without changing metatypes.
            // Keep actual metatype custom data unsupported, as in the prerequisite authority.
            if (hasMetatypeCustomData && !UsesCurrentCatalogSemantics)
            {
                blockers.Add(CharacterCreationMetatypeCatalogBlockers.CustomDataUnsupported);
            }
            if (hasMetatypeOverlay)
            {
                blockers.Add(CharacterCreationMetatypeCatalogBlockers.OverlayUnsupported);
            }

            string[] orderedBlockers = blockers
                .Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            string[] enabledSourcebooks = _enabledSourcebooks
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            string authorityDigest = ComputeMetatypeAuthorityDigest(
                _rawMetatypesXmlDigest,
                _effectiveMetatypesInputsDigest,
                _rawProfileInputsDigest,
                _selectedCustomDataInputsDigest,
                _settingsProfileId,
                _metatypeKarmaMultiplier,
                _minimumInitiativeDice,
                _droneMods,
                enabledSourcebooks);
            var sourceContext = new CharacterCreationMetatypeSourceContextAuthority(
                SettingsProfileId: _settingsProfileId,
                RawMetatypesXmlDigest: _rawMetatypesXmlDigest,
                EffectiveMetatypesInputsDigest: _effectiveMetatypesInputsDigest,
                RawProfileInputsDigest: _rawProfileInputsDigest,
                SelectedCustomDataInputsDigest: _selectedCustomDataInputsDigest,
                AuthorityDigest: authorityDigest,
                MetatypeKarmaMultiplier: _metatypeKarmaMultiplier,
                MinimumInitiativeDiceFallback: _minimumInitiativeDice,
                DroneMods: _droneMods,
                EnabledSourcebooks: enabledSourcebooks,
                SourceAnchorIds:
                [
                    "metatypes.xml",
                    SettingsAnchor,
                    .. _customDirectories.Select(directory => $"customdata:{directory.Name}")
                ],
                Blockers: orderedBlockers,
                IsAuthoritative: orderedBlockers.Length == 0
                    && _metatypeKarmaMultiplier.HasValue
                    && _minimumInitiativeDice.HasValue
                    && _droneMods.HasValue);
            CharacterCreationMetatypeCatalogAuthority? cached;
            lock (_completionProjectionSync) { cached = _creationMetatypeCatalogSnapshot; }
            if (sourceContext.IsAuthoritative && !_sourceInputs.HasSourceDrift && cached is not null)
            {
                // This context owns one exact character/source snapshot. All live
                // file/profile/overlay checks above still run on every lookup.
                // Do not clone the complete metatypes XML just to reproject the
                // same few choices; callers receive detached collections instead.
                var detached = CopyMetatypeCatalog(cached);
                if (!_sourceInputs.HasSourceDrift)
                {
                    authority = detached;
                    return true;
                }
                return false;
            }
            if (!TryLoadEffectiveDocument(_catalog, "metatypes.xml", out XDocument? document)
                || document?.Root is null)
                return false;

            if (!TryProjectCurrentSourceDocument("metatypes.xml", [("metatypes", "metatype")], ref document))
                return false;

            authority = UsesCurrentCatalogSemantics
                ? ProjectCurrentCreationMetatypes1950(document, sourceContext)
                : CharacterCreationMetatypeCatalogProjector.ProjectLegacyForBuildMethod(document, sourceContext,
                    _buildMethod, _sourceInputs.CreationSourceExecutionSchema);
            if (_buildMethod == CharacterCreationBuildMethods.LifeModules)
                authority = ProjectLifeModuleVariantCatalog8582(document, authority);
            authority = AdmitSasquatch10724(authority);
            if (authority.IsAuthoritative && !_sourceInputs.HasSourceDrift)
            {
                var frozen = CopyMetatypeCatalog(authority);
                lock (_completionProjectionSync) { _creationMetatypeCatalogSnapshot = frozen; }
            }
            return true;
        }

        private static CharacterCreationMetatypeCatalogAuthority CopyMetatypeCatalog(
            CharacterCreationMetatypeCatalogAuthority source) => source with
        {
            SourceContext = source.SourceContext with
            {
                EnabledSourcebooks = source.SourceContext.EnabledSourcebooks.ToArray(),
                SourceAnchorIds = source.SourceContext.SourceAnchorIds.ToArray(),
                Blockers = source.SourceContext.Blockers.ToArray()
            },
            MetavariantOptions = source.MetavariantOptions?.Select(CopyMetatypeOption8582).ToArray(),
            Options = source.Options.Select(option => option with
            {
                Attributes = option.Attributes.ToArray(),
                CritterPowers9115 = option.CritterPowers9115?.ToArray(),
                GrantedQualities = option.GrantedQualities.Select(quality => quality with
                {
                    SourceAnchorIds = quality.SourceAnchorIds.ToArray()
                }).ToArray(),
                ExcludedMetavariants = option.ExcludedMetavariants.Select(variant => variant with
                {
                    Blockers = variant.Blockers.ToArray(),
                    SourceAnchorIds = variant.SourceAnchorIds.ToArray()
                }).ToArray(),
                Blockers = option.Blockers.ToArray(),
                SourceAnchorIds = option.SourceAnchorIds.ToArray()
            }).ToArray(),
            Blockers = source.Blockers.ToArray()
        };

        public bool TryResolveGroupMembershipKarmaCosts(out int joinCost, out int leaveCost)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            joinCost = _joinGroupKarma.GetValueOrDefault();
            leaveCost = _leaveGroupKarma.GetValueOrDefault();
            return !_sourceInputs.HasSourceDrift
                   && _joinGroupKarma.HasValue
                   && _leaveGroupKarma.HasValue;
        }

        public bool TryResolveActiveSkillSource(
            string sourceSkillId,
            out CharacterActiveSkillSource source)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            source = CharacterActiveSkillSource.Unavailable;
            if (_sourceInputs.HasSourceDrift)
                return false;
            if (!Guid.TryParse(sourceSkillId, out Guid parsedSourceId)
                || parsedSourceId == Guid.Empty
                || !TryResolveTarget(
                    "skills.xml",
                    ["skills"],
                    "skill",
                    parsedSourceId.ToString("D"),
                    name: string.Empty,
                    out XElement? skill)
                || skill is null
                || !Guid.TryParse(ReadValue(skill, "id"), out Guid resolvedSourceId)
                || resolvedSourceId != parsedSourceId)
            {
                return false;
            }

            string name = ReadValue(skill, "name");
            string category = ReadValue(skill, "category");
            string attribute = ReadValue(skill, "attribute");
            string sourceBook = ReadValue(skill, "source");
            if (string.IsNullOrWhiteSpace(name)
                || string.IsNullOrWhiteSpace(category)
                || string.IsNullOrWhiteSpace(attribute)
                || !string.IsNullOrWhiteSpace(sourceBook)
                    && (!_enabledSourcebooks.Contains(sourceBook) || _enabledSourcebooks.Count == 0))
            {
                return false;
            }

            source = new CharacterActiveSkillSource(
                resolvedSourceId.ToString("D"),
                name,
                category,
                ReadValue(skill, "skillgroup"),
                attribute,
                ParseBool(ReadValue(skill, "exotic")),
                ParseBool(ReadValue(skill, "requiresgroundmovement")),
                ParseBool(ReadValue(skill, "requiresswimmovement")),
                ParseBool(ReadValue(skill, "requiresflymovement")),
                skill.ToString(SaveOptions.DisableFormatting));
            return true;
        }

        public bool TryResolveKnowledgeSkillSource(
            string sourceSkillId,
            out CharacterKnowledgeSkillSource source)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            source = CharacterKnowledgeSkillSource.Unavailable;
            if (_sourceInputs.HasSourceDrift)
                return false;
            if (!Guid.TryParse(sourceSkillId, out Guid parsedSourceId)
                || parsedSourceId == Guid.Empty
                || !TryResolveTarget(
                    "skills.xml",
                    ["knowledgeskills"],
                    "skill",
                    parsedSourceId.ToString("D"),
                    name: string.Empty,
                    out XElement? skill)
                || skill is null
                || !Guid.TryParse(ReadValue(skill, "id"), out Guid resolvedSourceId)
                || resolvedSourceId != parsedSourceId)
            {
                return false;
            }

            string name = ReadValue(skill, "name");
            string category = ReadValue(skill, "category");
            string attribute = ReadValue(skill, "attribute");
            string sourceBook = ReadValue(skill, "source");
            if (string.IsNullOrWhiteSpace(name)
                || string.IsNullOrWhiteSpace(category)
                || string.IsNullOrWhiteSpace(attribute)
                || !string.IsNullOrWhiteSpace(sourceBook)
                    && (!_enabledSourcebooks.Contains(sourceBook) || _enabledSourcebooks.Count == 0))
            {
                return false;
            }

            source = new CharacterKnowledgeSkillSource(
                resolvedSourceId.ToString("D"),
                name,
                category,
                attribute,
                skill.ToString(SaveOptions.DisableFormatting));
            return true;
        }

        public bool TryResolveCareerQualityAnatomySources(out CharacterCareerQualityAnatomySources? sources)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            sources = null;
            // Ordinary owner Career contexts do not have retained Creation accounting.
            // Read exact current sources directly; do not weaken either Creation gate.
            bool Scalar(string name, bool required, out string value)
            {
                value = string.Empty;
                var rows = _character.Elements().Where(row => row.Name.LocalName == name).Take(2).ToArray();
                if (rows.Length == 0) return !required;
                if (rows.Length != 1 || rows[0].Name != name || rows[0].HasAttributes || rows[0].HasElements
                    || rows[0].Value != rows[0].Value.Trim()) return false;
                value = rows[0].Value;
                return !required || value.Length > 0;
            }
            if (_sourceInputs.HasSourceDrift || _character.Name != "character" || _character.HasAttributes
                || !Scalar("created", true, out var created) || !bool.TryParse(created, out var isCareer) || !isCareer
                || !Scalar("gameedition", true, out var edition) || edition != "SR5"
                || !Scalar("buildmethod", true, out var method) || method != _buildMethod
                || !Scalar("settings", true, out var profile) || profile != _settingsProfileId
                || !Scalar("metatypeguid", true, out var metatypeId)
                || !Scalar("metavariantguid", false, out var variantId)
                || !Scalar("metavariant", false, out var variantName)
                || !TryResolveCareerQualityMetatype(out var metatype, out var metatypeAuthority)
                || !TryResolveCareerSettingsProfile(out var settings, out var settingsAuthority)) return false;
            var containers = _character.Elements().Where(row => row.Name.LocalName == "qualities").Take(2).ToArray();
            if (containers.Length != 1 || containers[0].Name != "qualities" || containers[0].HasAttributes
                || containers[0].Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value))) return false;
            var saved = containers[0].Elements().Take(CharacterCareerReputationProjector.MaximumRowsPerContainer + 1).ToArray();
            if (saved.Length > CharacterCareerReputationProjector.MaximumRowsPerContainer
                || saved.Any(row => row.Name != "quality" || row.HasAttributes)) return false;
            var ids = new HashSet<Guid>();
            foreach (var row in saved)
            {
                var fields = row.Elements().Where(node => node.Name.LocalName == "sourceid").Take(2).ToArray();
                if (fields.Length != 1 || fields[0].Name != "sourceid" || fields[0].HasAttributes || fields[0].HasElements
                    || !Guid.TryParseExact(fields[0].Value, "D", out var id) || id == Guid.Empty) return false;
                ids.Add(id);
            }
            // Resolve only the saved contributors here. The owner already reads the
            // complete purchase catalog; re-enumerating it would duplicate that work.
            var selected = new List<CharacterCareerQualitySource>();
            foreach (var id in ids.Order())
            {
                if (!TryResolveCareerQualitySource(id, out var exact) || exact is null) return false;
                selected.Add(exact);
            }
            if (!TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out var qualityDigest)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, "qualities.xml", out var customDigest)) return false;
            string authority = string.Join('\0', "sr5-career-anatomy-qualities/v1", qualityDigest,
                customDigest, _rawProfileInputsDigest);
            // The bounded anatomy consumer does not compile granted gear. Passing the
            // complete source to the existing factory rejects unresolved gear grants.
            var blockers = new List<string>();
            var typed = CharacterCreationMagicResonanceAuthorityProjector.ResolveQualityReferences(
                selected.Select(row => (Reference: row.SourceId.ToString("D"), Selection: string.Empty)).ToArray(),
                selected.Select(row => XElement.Parse(row.RawSourceXml)).ToArray(), [],
                CharacterCreationQualitiesRules.ComputeSourceNodeDigest(authority), string.Empty,
                _enabledSourcebooks.Order(StringComparer.Ordinal).ToArray(), blockers);
            if (blockers.Count != 0 || typed.Length != selected.Count || _sourceInputs.HasSourceDrift) return false;
            var evidence = new CharacterCareerQualityAnatomySources(CharacterCareerQualityAnatomySources.Sr5CareerV1,
                CharacterCreationQualitiesRules.ComputeSourceNodeDigest(_character.ToString(SaveOptions.DisableFormatting)),
                method, profile, metatypeId, variantId, variantName, metatype, metatypeAuthority, settings, settingsAuthority,
                authority, Array.AsReadOnly(typed), string.Empty);
            sources = evidence with { Digest = CharacterCareerQualityAnatomySources.ComputeDigest(evidence) };
            return !_sourceInputs.HasSourceDrift;
        }

        public bool TryResolveCareerQualityMetatype(out string sourceXml, out string authorityState)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            if (UsesImportedCareerOwnerSemantics5698)
                return TryResolveImportedCareerMetatype5698(out sourceXml, out authorityState);
            sourceXml = authorityState = string.Empty;
            static bool Scalar(XElement parent, string name, bool required, out string value)
            {
                value = string.Empty;
                var rows = parent.Elements().Where(row => row.Name.LocalName == name).Take(2).ToArray();
                if (rows.Length == 0) return !required;
                if (rows.Length != 1 || rows[0].Name != name || rows[0].HasAttributes || rows[0].HasElements
                    || rows[0].Value != rows[0].Value.Trim()) return false;
                value = rows[0].Value;
                return !required || value.Length > 0;
            }
            if (!Scalar(_character, "metatypeguid", false, out var idText)) return false;
            if (_buildMethod is CharacterCreationBuildMethods.Karma or CharacterCreationBuildMethods.LifeModules)
            {
                // Native finalization retains metatypeid. Resolve that exact ID
                // against the selected profile and source; never infer it by name.
                if (!Scalar(_character, "metatypeid", false, out var nativeId)
                    || nativeId.Length != 0 && idText.Length != 0 && nativeId != idText) return false;
                if (idText.Length == 0)
                {
                    if (nativeId.Length == 0
                        || !Scalar(_character, "buildmethod", true, out var nativeMethod) || nativeMethod != _buildMethod
                        || !TryResolveCreationSourceProfile(out var profile) || profile.BuildMethod != nativeMethod)
                        return false;
                    idText = nativeId;
                }
            }
            if (_sourceInputs.HasSourceDrift
                || !Guid.TryParseExact(idText, "D", out var id) || id == Guid.Empty
                || !Scalar(_character, "metatype", true, out var name)
                || !Scalar(_character, "metavariantguid", false, out var variantId)
                || variantId.Length > 0 && (!Guid.TryParseExact(variantId, "D", out var variant) || variant != Guid.Empty)
                || !Scalar(_character, "metavariant", false, out var variantName)
                || variantName is not ("" or "None")
                || !TryResolveTarget("metatypes.xml", ["metatypes"], "metatype", id.ToString("D"),
                    string.Empty, out var metatype, out bool ambiguous, inspectIdentity: true)
                || metatype is null || ambiguous || metatype.Name != "metatype" || metatype.HasAttributes
                || !Scalar(metatype, "id", true, out var resolvedId) || !Guid.TryParseExact(resolvedId, "D", out var parsedId) || parsedId != id
                || !Scalar(metatype, "name", true, out var resolvedName) || resolvedName != name
                || !Scalar(metatype, "source", true, out var book) || !IsEnabledSource(book)
                || !TryComputeEffectiveInputDigest(_catalog, "metatypes.xml", out var sourceDigest)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, "metatypes.xml", out var customDigest)
                || _sourceInputs.HasSourceDrift) return false;
            sourceXml = metatype.ToString(SaveOptions.DisableFormatting);
            authorityState = string.Join('\0', "sr5-career-quality-metatype/v1", sourceDigest,
                customDigest, _rawProfileInputsDigest, sourceXml);
            return true;
        }

        public bool TryResolveCareerSettingsProfile(out string settingsXml, out string authorityState)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            settingsXml = authorityState = string.Empty;
            XElement[] savedSettings = _character.Elements("settings").Take(2).ToArray();
            if (_sourceInputs.HasSourceDrift || savedSettings.Length != 1
                || savedSettings[0].HasElements || savedSettings[0].HasAttributes
                || !string.Equals(savedSettings[0].Value.Trim(), _settingsProfileId, StringComparison.Ordinal)
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId,
                    string.Empty, out XElement? profile, out bool ambiguousProfile, inspectIdentity: true)
                || profile is null || ambiguousProfile || profile.HasAttributes
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || !string.Equals(BindSelectedProfile(settingsDigest, _settingsProfileId),
                    _rawProfileInputsDigest, StringComparison.Ordinal)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, SettingsFile,
                    out string customSettingsDigest)
                || _sourceInputs.HasSourceDrift)
                return false;

            // Only adapt the catalog row's wrapper to the existing settings
            // document shape. Every effective child is retained verbatim; costs
            // and flags are never filled from UI defaults or another profile.
            settingsXml = new XElement("settings", profile.Nodes()).ToString(SaveOptions.DisableFormatting);
            authorityState = string.Join('\0', "sr5-career-settings-profile/v1", _settingsProfileId,
                _rawProfileInputsDigest, customSettingsDigest, settingsXml);
            return true;
        }

        public bool TryResolveCareerQualitySettings(
            out CharacterCareerQualitySettings settings,
            out string rawRuleState)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            settings = new CharacterCareerQualitySettings(0, false, false);
            rawRuleState = string.Empty;
            if (_sourceInputs.HasSourceDrift
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId,
                    string.Empty, out XElement? profile, out bool ambiguousProfile, inspectIdentity: true)
                || profile is null || ambiguousProfile
                || !TryReadKarmaCost(profile, "karmaquality", out int cost)
                || cost > CharacterCareerQualityRules.MaximumKarma
                || !TryReadStrictBool(profile, "dontdoublequalities", out bool purchases)
                || !TryReadStrictBool(profile, "dontdoublequalityrefunds", out bool refunds)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, SettingsFile,
                    out string customSettingsDigest)
                || _sourceInputs.HasSourceDrift)
                return false;

            settings = new CharacterCareerQualitySettings(cost, purchases, refunds);
            rawRuleState = string.Join('\0', "sr5-career-quality-settings/v1",
                _settingsProfileId, _rawProfileInputsDigest, customSettingsDigest,
                cost.ToString(CultureInfo.InvariantCulture),
                purchases.ToString(CultureInfo.InvariantCulture),
                refunds.ToString(CultureInfo.InvariantCulture));
            return true;
        }

        public bool TryResolveCareerQualitySource(Guid sourceId, out CharacterCareerQualitySource? source)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            source = null;
            if (_sourceInputs.HasSourceDrift || sourceId == Guid.Empty
                || !TryResolveTarget("qualities.xml", ["qualities"], "quality", sourceId.ToString("D"),
                    string.Empty, out XElement? quality, out bool ambiguousQuality, inspectIdentity: true)
                || quality is null || ambiguousQuality
                || !TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out string sourceDigest)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, "qualities.xml",
                    out string customDigest))
                return false;

            if (!TryReadCareerQualityIdentity(quality, out Guid resolvedId, out string name, out string book)
                || resolvedId != sourceId || !IsEnabledSource(book)
                || _sourceInputs.HasSourceDrift)
                return false;

            source = new CharacterCareerQualitySource(resolvedId, name, book,
                quality.ToString(SaveOptions.DisableFormatting), sourceDigest, _rawProfileInputsDigest,
                customDigest);
            return true;
        }

        public bool TryResolveCareerQualityCatalog(out IReadOnlyList<CharacterCareerQualitySource> sources)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            sources = [];
            if (_sourceInputs.HasSourceDrift
                || !TryLoadEffectiveDocument(_catalog, "qualities.xml", out XDocument? document)
                || document?.Root?.Name != "chummer") return false;
            XElement[] containers = document.Root.Elements()
                .Where(row => row.Name.LocalName == "qualities").Take(2).ToArray();
            if (containers.Length != 1 || containers[0].Name != "qualities" || containers[0].HasAttributes)
                return false;
            XElement[] rows = containers[0].Elements().Take(4097).ToArray();
            if (rows.Length > 4096 || rows.Any(row => row.Name != "quality")) return false;
            // The normal catalog is already detached from the private source
            // snapshot. Custom overlays still need their ordered row resolver.
            if (_customDirectories.Count > 0
                && !TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out rows)) return false;
            if (_sourceInputs.HasSourceDrift
                || rows.Length > 4096
                || !TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out string sourceDigest)
                || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, "qualities.xml",
                    out string customDigest)) return false;
            var result = new List<CharacterCareerQualitySource>();
            var ids = new HashSet<Guid>();
            // Scratch only, owned by this synchronous catalog call. Every row
            // is freshly serialized with the same LINQ to XML wire semantics.
            using var xmlWriter = new ElementXmlWriter();
            foreach (XElement row in rows)
            {
                if (!TryReadCareerQualityIdentity(row, out Guid id, out string name, out string book)
                    || !ids.Add(id)) return false;
                if (!IsEnabledSource(book)) continue;
                CharacterCareerQualitySource source;
                if (_customDirectories.Count > 0)
                {
                    // Enumeration coalesces custom locators; resolve the exact
                    // identity again to retain ambiguity/overlay-order rejection.
                    if (!TryResolveCareerQualitySource(id, out var exact) || exact is null)
                        return false;
                    source = exact;
                }
                else source = new(id, name, book, xmlWriter.Serialize(row),
                    sourceDigest, _rawProfileInputsDigest, customDigest);
                result.Add(source);
            }
            if (_sourceInputs.HasSourceDrift) return false;
            sources = Array.AsReadOnly(result.OrderBy(row => row.SourceId).ToArray());
            return true;
        }

        private static bool TryReadCareerQualityIdentity(XElement quality, out Guid sourceId,
            out string name, out string book)
        {
            sourceId = Guid.Empty;
            name = book = string.Empty;
            // No duplicate/namespaced fields or structured text hidden by Value.
            static bool Literal(XElement parent, string field, out string value)
            {
                value = string.Empty;
                XElement[] nodes = parent.Elements().Where(node => node.Name.LocalName == field).Take(2).ToArray();
                if (nodes.Length != 1 || nodes[0].Name != field || nodes[0].HasAttributes || nodes[0].HasElements
                    || string.IsNullOrWhiteSpace(nodes[0].Value) || nodes[0].Value != nodes[0].Value.Trim()) return false;
                value = nodes[0].Value;
                return true;
            }
            return quality.Name == "quality" && !quality.HasAttributes
                && Literal(quality, "id", out string id) && Guid.TryParseExact(id, "D", out sourceId)
                && sourceId != Guid.Empty && Literal(quality, "name", out name) && Literal(quality, "source", out book);
        }

        public bool TryResolveCareerReputationSettings(
            out CharacterCareerReputationSettings settings,
            out string rawRuleState)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            settings = new CharacterCareerReputationSettings(false);
            rawRuleState = string.Empty;
            if (_sourceInputs.HasSourceDrift || !_useCalculatedPublicAwareness.HasValue
                || string.IsNullOrWhiteSpace(_reputationRuleState))
                return false;
            settings = new CharacterCareerReputationSettings(_useCalculatedPublicAwareness.Value);
            rawRuleState = _reputationRuleState;
            return true;
        }

        public bool TryResolveCareerSkillSpecializationSettings(
            out CharacterCareerSkillSpecializationSettings settings,
            out string rawRuleState)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            settings = new CharacterCareerSkillSpecializationSettings(0, 0, false);
            rawRuleState = string.Empty;
            if (_sourceInputs.HasSourceDrift)
                return false;
            if (!_karmaActiveSpecialization.HasValue
                || !_karmaKnowledgeSpecialization.HasValue
                || !_specializationsBreakSkillGroups.HasValue
                || string.IsNullOrWhiteSpace(_specializationRuleState))
            {
                return false;
            }

            settings = new CharacterCareerSkillSpecializationSettings(
                _karmaActiveSpecialization.Value,
                _karmaKnowledgeSpecialization.Value,
                _specializationsBreakSkillGroups.Value);
            rawRuleState = _specializationRuleState;
            return true;
        }

        public bool TryResolveCareerSkillSpecializationSource(
            string sourceSkillId,
            CharacterCareerSkillKind kind,
            out CharacterCareerSkillSpecializationSource source)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            source = CharacterCareerSkillSpecializationSource.Unavailable;
            if (_sourceInputs.HasSourceDrift)
                return false;
            if (kind is not (CharacterCareerSkillKind.Active or CharacterCareerSkillKind.Knowledge)
                || !Guid.TryParse(sourceSkillId, out Guid parsedSourceId)
                || parsedSourceId == Guid.Empty
                || !TryResolveTarget(
                    "skills.xml",
                    kind == CharacterCareerSkillKind.Knowledge ? ["knowledgeskills"] : ["skills"],
                    "skill",
                    parsedSourceId.ToString("D"),
                    name: string.Empty,
                    out XElement? skill)
                || skill is null
                || !Guid.TryParse(ReadValue(skill, "id"), out Guid resolvedSourceId)
                || resolvedSourceId != parsedSourceId)
            {
                return false;
            }

            return TryProjectSkillSpecializationSource(skill, resolvedSourceId, kind,
                ResolveSkillSpecializationWeapons9962,
                out source);
        }

        private bool TryProjectSkillSpecializationSource(
            XElement skill,
            Guid resolvedSourceId,
            CharacterCareerSkillKind kind,
            Func<XElement[]?> resolveWeapons,
            out CharacterCareerSkillSpecializationSource source,
            Func<XElement, string>? serializeSpecialization = null)
        {
            // Individual current-source queries need the same bounded scratch
            // reuse as ProjectSkills. Every row is still freshly serialized and
            // hashed; neither source text nor results survive this invocation.
            using var writer8083 = serializeSpecialization is null ? new ElementXmlWriter() : null;
            using var hash8083 = new SpecializationHashWriter();
            return TryProjectSkillSpecializationSourceCore(skill, resolvedSourceId, kind,
                resolveWeapons, out source, serializeSpecialization ?? writer8083!.Serialize, hash8083.Compute);
        }

        private bool TryProjectSkillSpecializationSourceCore(
            XElement skill,
            Guid resolvedSourceId,
            CharacterCareerSkillKind kind,
            Func<XElement[]?> resolveWeapons,
            out CharacterCareerSkillSpecializationSource source,
            Func<XElement, string>? serializeSpecialization,
            Func<string, string> computeLowerSha256,
            bool creationIgnoresSourceDisabled = false,
            Func<XElement[], SkillSpecializationWeaponIndex>? indexWeapons = null)
        {
            source = CharacterCareerSkillSpecializationSource.Unavailable;
            string name = ReadValue(skill, "name");
            string category = ReadValue(skill, "category");
            string sourceBook = ReadValue(skill, "source");
            // Only ProjectSkills supplies the exception after its strict row,
            // flag and duplicate-identity checks. Direct career lookup and
            // weapon sources keep their existing admission rules.
            if (string.IsNullOrWhiteSpace(name)
                || string.IsNullOrWhiteSpace(category)
                || (!creationIgnoresSourceDisabled && !IsEnabledSource(sourceBook)))
            {
                return false;
            }

            var options = new List<CharacterCareerSkillSpecializationOption>();
            var rawSourceEntries = new List<string>
            {
                serializeSpecialization is null
                    ? skill.ToString(SaveOptions.DisableFormatting)
                    : serializeSpecialization(skill)
            };
            int sourceIndex = 0;
            foreach (XElement specialization in skill.Element("specs")?.Elements("spec") ?? [])
            {
                string specializationName = specialization.Value.Trim();
                if (string.IsNullOrWhiteSpace(specializationName))
                {
                    continue;
                }

                string anchor = $"skills.xml#skill:{resolvedSourceId:D}/spec:{sourceIndex.ToString(CultureInfo.InvariantCulture)}";
                options.Add(new CharacterCareerSkillSpecializationOption(
                    ComputeSpecializationOptionIdentityCore(
                        resolvedSourceId,
                        CharacterCareerSkillSpecializationOptionKind.SourceCatalog,
                        specializationName,
                        anchor,
                        serializeSpecialization is null
                            ? specialization.ToString(SaveOptions.DisableFormatting)
                            : serializeSpecialization(specialization),
                        computeLowerSha256),
                    specializationName,
                    CharacterCareerSkillSpecializationOptionKind.SourceCatalog,
                    anchor));
                sourceIndex++;
            }

            bool isExotic = bool.TryParse(ReadValue(skill, "exotic"), out bool exotic) && exotic;
            if (kind == CharacterCareerSkillKind.Active
                && (isExotic || string.Equals(category, "Combat Active", StringComparison.Ordinal)))
            {
                if (resolveWeapons() is not { } weapons)
                {
                    return false;
                }

                HashSet<string> canonicalSpecializations = options
                    .Where(option => option.Kind == CharacterCareerSkillSpecializationOptionKind.SourceCatalog)
                    .Select(option => option.Name)
                    .ToHashSet(StringComparer.Ordinal);
                IEnumerable<XElement> candidates = indexWeapons is null
                    ? weapons
                    : indexWeapons(weapons).Select(name, isExotic, canonicalSpecializations);
                foreach (XElement weapon in candidates)
                {
                    string weaponName = ReadValue(weapon, "name");
                    string weaponSourceBook = ReadValue(weapon, "source");
                    // SelectExoticSkill.BuildList selects weapon identities by
                    // plural category or explicit useskill, not normal specs.
                    bool isRelevant = isExotic
                        ? string.Equals(ReadValue(weapon, "category"), name + "s", StringComparison.Ordinal)
                            || string.Equals(ReadValue(weapon, "useskill"), name, StringComparison.Ordinal)
                        : string.Equals(ReadValue(weapon, "category"), name, StringComparison.Ordinal)
                            || canonicalSpecializations.Contains(ReadValue(weapon, "spec"))
                            || canonicalSpecializations.Contains(ReadValue(weapon, "spec2"));
                    if (!isRelevant
                        || string.IsNullOrWhiteSpace(weaponName)
                        || !IsEnabledSource(weaponSourceBook))
                    {
                        continue;
                    }

                    string rawWeapon = serializeSpecialization is null
                        ? weapon.ToString(SaveOptions.DisableFormatting)
                        : serializeSpecialization(weapon);
                    string weaponId = Guid.TryParse(ReadValue(weapon, "id"), out Guid parsedWeaponId)
                        && parsedWeaponId != Guid.Empty
                            ? parsedWeaponId.ToString("D")
                            : computeLowerSha256(rawWeapon);
                    string anchor = $"weapons.xml#weapon:{weaponId}";
                    options.Add(new CharacterCareerSkillSpecializationOption(
                        ComputeSpecializationOptionIdentityCore(
                            resolvedSourceId,
                            CharacterCareerSkillSpecializationOptionKind.CombatWeapon,
                            weaponName,
                            anchor,
                            rawWeapon,
                            computeLowerSha256),
                        weaponName,
                        CharacterCareerSkillSpecializationOptionKind.CombatWeapon,
                        anchor));
                    rawSourceEntries.Add(rawWeapon);
                }
            }

            CharacterCareerSkillSpecializationOption[] orderedOptions = options
                .OrderBy(option => option.Name, StringComparer.Ordinal)
                .ThenBy(option => option.Kind)
                .ThenBy(option => option.OptionIdentity, StringComparer.Ordinal)
                .ToArray();
            if (orderedOptions.Select(option => option.OptionIdentity)
                    .Distinct(StringComparer.Ordinal)
                    .Count() != orderedOptions.Length)
            {
                return false;
            }

            string rawSourceState = string.Join('\0',
                _rawProfileInputsDigest,
                string.Join("|", _enabledSourcebooks.OrderBy(book => book, StringComparer.OrdinalIgnoreCase)),
                string.Join("|", rawSourceEntries.OrderBy(value => value, StringComparer.Ordinal)));
            source = new CharacterCareerSkillSpecializationSource(
                resolvedSourceId.ToString("D"),
                kind,
                name,
                category,
                orderedOptions,
                rawSourceState);
            return true;
        }

        // Owned only by ProjectSkills, over its resolved immutable-for-this-call
        // rows. Direct lookup keeps scanning its independently resolved weapons.
        private sealed class SkillSpecializationWeaponIndex
        {
            private readonly XElement[] _weapons;
            private readonly ILookup<string, int> _categories;
            private readonly ILookup<string, int> _useSkills;
            private readonly ILookup<string, int> _specs;
            private readonly ILookup<string, int> _specs2;

            public SkillSpecializationWeaponIndex(XElement[] weapons)
            {
                _weapons = weapons;
                _categories = Index("category");
                _useSkills = Index("useskill");
                _specs = Index("spec");
                _specs2 = Index("spec2");

                ILookup<string, int> Index(string field) => Enumerable.Range(0, weapons.Length)
                    .ToLookup(position => ReadValue(weapons[position], field), StringComparer.Ordinal);
            }

            public IEnumerable<XElement> Select(string name, bool isExotic, IReadOnlySet<string> specializations)
            {
                IEnumerable<int> positions = _categories[isExotic ? name + "s" : name];
                positions = isExotic
                    ? positions.Concat(_useSkills[name])
                    : positions.Concat(specializations.SelectMany(spec => _specs[spec].Concat(_specs2[spec])));
                // Deduplicate overlapping axes by position, never by row identity
                // or bytes: distinct source occurrences must remain in source order.
                return positions.Distinct().OrderBy(position => position).Select(position => _weapons[position]);
            }
        }

        private sealed class ElementXmlWriter : IDisposable
        {
            private readonly StringWriter _text = new(CultureInfo.InvariantCulture);
            private readonly XmlWriter _writer;

            public ElementXmlWriter()
            {
                _writer = XmlWriter.Create(_text, new XmlWriterSettings
                {
                    OmitXmlDeclaration = true,
                    Indent = false,
                    ConformanceLevel = ConformanceLevel.Fragment
                });
            }

            public string Serialize(XElement element)
            {
                // Keep LINQ to XML's namespace/escaping/node semantics. Each
                // top-level element closes its namespace scope, and flushing
                // before clearing leaves no buffered text for the next call,
                // even when two lazy sequences use this serializer in turn.
                // The owning operation disposes the writer and its buffers.
                element.WriteTo(_writer);
                _writer.Flush();
                string result = _text.ToString();
                _text.GetStringBuilder().Clear();
                return result;
            }

            public void Dispose()
            {
                _writer.Dispose();
                _text.Dispose();
            }
        }

        // Owned by one ProjectSkills call. Only encoding/crypto scratch is
        // reused; every value is freshly encoded and hashed, including NULs
        // and Encoding.UTF8's replacement fallback for invalid surrogates.
        private sealed class SpecializationHashWriter : IDisposable
        {
            private readonly byte[] _utf8 = new byte[4096];
            private readonly Encoder _encoder = Encoding.UTF8.GetEncoder();
            private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            private bool _disposed;

            public string Compute(string value)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                ArgumentNullException.ThrowIfNull(value);
                Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
                try
                {
                    ReadOnlySpan<char> remaining = value.AsSpan();
                    bool completed;
                    do
                    {
                        // Convert respects surrogate pairs across output-buffer
                        // boundaries, and flushes a final unmatched surrogate.
                        _encoder.Convert(remaining, _utf8.AsSpan(), flush: true,
                            out int charsUsed, out int bytesUsed, out completed);
                        _hash.AppendData(_utf8.AsSpan(0, bytesUsed));
                        remaining = remaining[charsUsed..];
                    }
                    while (!completed);

                    _hash.GetHashAndReset(digest);
                    return Convert.ToHexStringLower(digest);
                }
                catch
                {
                    // A failed encode/hash cannot leave partial state available
                    // for another value, even if its caller catches the failure.
                    Dispose();
                    throw;
                }
                finally
                {
                    _encoder.Reset();
                    CryptographicOperations.ZeroMemory(_utf8);
                    CryptographicOperations.ZeroMemory(digest);
                }
            }

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;
                try
                {
                    _hash.Dispose();
                }
                finally
                {
                    _encoder.Reset();
                    CryptographicOperations.ZeroMemory(_utf8);
                }
            }
        }

        private bool IsEnabledSource(string sourceBook)
            => string.IsNullOrWhiteSpace(sourceBook)
                || _enabledSourcebooks.Count != 0 && _enabledSourcebooks.Contains(sourceBook);

        private static string ComputeSpecializationOptionIdentity(
            Guid sourceSkillId,
            CharacterCareerSkillSpecializationOptionKind kind,
            string name,
            string sourceAnchor,
            string rawSource)
            => ComputeSpecializationOptionIdentityCore(sourceSkillId, kind, name,
                sourceAnchor, rawSource, ComputeLowerSha256);

        private static string ComputeSpecializationOptionIdentityCore(
            Guid sourceSkillId,
            CharacterCareerSkillSpecializationOptionKind kind,
            string name,
            string sourceAnchor,
            string rawSource,
            Func<string, string> computeLowerSha256)
            => computeLowerSha256(string.Join('\0',
                sourceSkillId.ToString("D"),
                kind.ToString(),
                name,
                sourceAnchor,
                rawSource));

        private static string ComputeLowerSha256(string value)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))
                .ToLowerInvariant();

        public bool TryResolveKarmaNuyenExchangeRates(
            out decimal workingForPeopleRate,
            out decimal workingForManRate)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            workingForPeopleRate = _workingForPeopleRate.GetValueOrDefault();
            workingForManRate = _workingForManRate.GetValueOrDefault();
            return !_sourceInputs.HasSourceDrift
                   && _workingForPeopleRate.HasValue
                   && _workingForManRate.HasValue;
        }

        public bool TryIsBookEnabled(string sourceCode, out bool enabled)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            enabled = false;
            if (_sourceInputs.HasSourceDrift || string.IsNullOrWhiteSpace(sourceCode))
            {
                return false;
            }

            enabled = _enabledSourcebooks.Contains(sourceCode.Trim());
            return true;
        }

        public bool TryResolveCyberwareGradeDeviceRating(
            string gradeName,
            string improvementSource,
            out int deviceRating)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            deviceRating = 0;
            if (_sourceInputs.HasSourceDrift)
                return false;
            string fileName;
            if (string.Equals(improvementSource, "Cyberware", StringComparison.Ordinal))
            {
                fileName = "cyberware.xml";
            }
            else if (string.Equals(improvementSource, "Bioware", StringComparison.Ordinal))
            {
                fileName = "bioware.xml";
            }
            else
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(gradeName)
                || !TryResolveTarget(
                    fileName,
                    ["grades"],
                    "grade",
                    sourceId: string.Empty,
                    gradeName,
                    out XElement? grade)
                || grade is null)
            {
                return false;
            }

            string configuredRating = ReadValue(grade, "devicerating");
            if (!string.IsNullOrEmpty(configuredRating))
            {
                return int.TryParse(
                    configuredRating,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out deviceRating);
            }

            deviceRating = gradeName.Contains("Alphaware", StringComparison.Ordinal) ? 3
                : gradeName.Contains("Betaware", StringComparison.Ordinal) ? 4
                : gradeName.Contains("Deltaware", StringComparison.Ordinal) ? 5
                : gradeName.Contains("Gammaware", StringComparison.Ordinal) ? 6
                : 2;
            return true;
        }

        public bool TryResolveCyberwareCommerceSource(
            string sourceId,
            string name,
            string improvementSource,
            out CharacterCyberwareCommerceSource source)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            source = CharacterCyberwareCommerceSource.Unavailable;
            if (_sourceInputs.HasSourceDrift)
                return false;
            if (!string.Equals(improvementSource, "Cyberware", StringComparison.Ordinal)
                || (_customDirectories.Count != 0 && !HasOnlyNativeLifestylePackage(_settingsProfileId))
                || !TryLoadEffectiveDocument(_catalog, "cyberware.xml", out XDocument? document)
                || document?.Root is null
                || !TryResolveTarget(
                    "cyberware.xml",
                    ["cyberwares"],
                    "cyberware",
                    sourceId,
                    name,
                    out XElement? item)
                || item is null)
            {
                return false;
            }

            if (_essenceDecimals is not int essenceDecimals
                || !string.Equals(ReadValue(item, "id"), sourceId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string itemSource = ReadValue(item, "source");
            if (!string.IsNullOrWhiteSpace(itemSource)
                && (!_enabledSourcebooks.Contains(itemSource) || _enabledSourcebooks.Count == 0))
            {
                return false;
            }

            List<CharacterCyberwareCommerceGradeSource> grades = [];
            foreach (XElement grade in document.Root.Element("grades")?.Elements("grade") ?? [])
            {
                string gradeSource = ReadValue(grade, "source");
                if (!string.IsNullOrWhiteSpace(gradeSource) && !_enabledSourcebooks.Contains(gradeSource))
                {
                    continue;
                }
                if (!Guid.TryParse(ReadValue(grade, "id"), out Guid gradeId)
                    || gradeId == Guid.Empty
                    || !decimal.TryParse(
                        ReadValue(grade, "cost"),
                        NumberStyles.Number,
                        CultureInfo.InvariantCulture,
                        out decimal costMultiplier)
                    || !decimal.TryParse(
                        ReadValue(grade, "ess"),
                        NumberStyles.Number,
                        CultureInfo.InvariantCulture,
                        out decimal essenceMultiplier)
                    || costMultiplier < 0m
                    || essenceMultiplier < 0m)
                {
                    return false;
                }

                string gradeName = ReadValue(grade, "name");
                HashSet<string> simpleFields = new(StringComparer.Ordinal)
                {
                    "id", "name", "translate", "ess", "cost", "devicerating", "avail", "source", "page", "altpage"
                };
                bool specialSemantics = string.IsNullOrWhiteSpace(gradeName)
                    || gradeName.Contains('(')
                    || grade.Elements().Any(element => !simpleFields.Contains(element.Name.LocalName));
                grades.Add(new CharacterCyberwareCommerceGradeSource(
                    gradeId.ToString("D"),
                    gradeName,
                    costMultiplier,
                    essenceMultiplier,
                    gradeSource,
                    specialSemantics));
            }

            if (grades.Count == 0)
            {
                return false;
            }

            HashSet<string> unsafeSourceFields = new(StringComparer.Ordinal)
            {
                "bonus", "pairbonus", "wirelessbonus", "wirelesspairbonus",
                "gears", "weapons", "vehicles", "addweapon", "addvehicle",
                "modularmount", "plugsintomodularmount"
            };
            bool unsafeSemantics = item.Elements().Any(element =>
                unsafeSourceFields.Contains(element.Name.LocalName));
            source = new CharacterCyberwareCommerceSource(
                SourceId: ReadValue(item, "id"),
                Name: ReadValue(item, "name"),
                Source: itemSource,
                MinimumRatingExpression: ReadValue(item, "minrating"),
                MaximumRatingExpression: ReadValue(item, "rating"),
                CostExpression: ReadValue(item, "cost"),
                EssenceExpression: ReadValue(item, "ess"),
                CapacityExpression: ReadValue(item, "capacity"),
                ForcedGrade: ReadValue(item, "forcegrade"),
                BannedGrades: item.Element("bannedgrades")?
                    .Elements("grade")
                    .Select(node => node.Value.Trim())
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .ToArray()
                    ?? [],
                Grades: grades,
                EssenceDecimals: essenceDecimals,
                DoNotRoundEssenceInternally: _doNotRoundEssenceInternally,
                EssenceModifierPostExpression: _essenceModifierPostExpression,
                SourceEntryUsesGeneratedOrImprovementSemantics: unsafeSemantics);
            return true;
        }

        public bool TryResolveQualityLevelSource(
            string sourceId,
            string name,
            out CharacterQualityLevelSource source)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            source = CharacterQualityLevelSource.Unavailable;
            if (_sourceInputs.HasSourceDrift)
                return false;
            if (!TryResolveTarget(
                    "qualities.xml",
                    ["qualities"],
                    "quality",
                    sourceId,
                    name,
                    out XElement? quality,
                    out bool ambiguousIdentity,
                    inspectIdentity: true)
                || quality is null
                || !Guid.TryParse(ReadValue(quality, "id"), out Guid parsedSourceId)
                || parsedSourceId == Guid.Empty
                || !int.TryParse(
                    ReadValue(quality, "limit"),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int maximumLevel)
                || maximumLevel <= 0)
            {
                return false;
            }

            string sourceBook = ReadValue(quality, "source");
            if (!string.IsNullOrWhiteSpace(sourceBook)
                && (!_enabledSourcebooks.Contains(sourceBook) || _enabledSourcebooks.Count == 0))
            {
                return false;
            }

            HashSet<string> safeFields = new(StringComparer.Ordinal)
            {
                "id", "name", "translate", "karma", "category", "limit",
                "bonus", "source", "page", "altpage"
            };
            bool unsupported = quality.Elements().Any(element =>
                    !safeFields.Contains(element.Name.LocalName))
                || quality.Elements("bonus").Any(element =>
                    element.HasElements || !string.IsNullOrWhiteSpace(element.Value));
            string citationSourceBook = string.Empty;
            int? citationSourcePage = null;
            string citationSourceNodeDigest = string.Empty;
            XElement[] sourceNodes = quality.Elements("source").ToArray();
            XElement[] pageNodes = quality.Elements("page").ToArray();
            XElement[] idNodes = quality.Elements("id").ToArray();
            XElement[] nameNodes = quality.Elements("name").ToArray();
            if (!ambiguousIdentity
                && !_sourceInputs.HasSourceDrift
                && idNodes.Length == 1
                && !idNodes[0].Elements().Any()
                && string.Equals(idNodes[0].Value.Trim(), parsedSourceId.ToString("D"), StringComparison.OrdinalIgnoreCase)
                && nameNodes.Length == 1
                && !nameNodes[0].Elements().Any()
                && !string.IsNullOrWhiteSpace(nameNodes[0].Value)
                && sourceNodes.Length == 1
                && pageNodes.Length == 1
                && !sourceNodes[0].Elements().Any()
                && !pageNodes[0].Elements().Any()
                && !string.IsNullOrWhiteSpace(sourceNodes[0].Value)
                && int.TryParse(
                    pageNodes[0].Value.Trim(),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int parsedPage)
                && parsedPage > 0)
            {
                citationSourceBook = sourceNodes[0].Value.Trim();
                citationSourcePage = parsedPage;
                citationSourceNodeDigest = CharacterCreationQualitiesRules.ComputeSourceNodeDigest(
                    quality.ToString(SaveOptions.DisableFormatting));
            }

            source = new CharacterQualityLevelSource(
                SourceId: parsedSourceId.ToString("D"),
                Name: ReadValue(quality, "name"),
                QualityType: ReadValue(quality, "category"),
                MaximumLevel: maximumLevel,
                NoLevels: quality.Element("nolevels") is not null,
                UsesUnsupportedSemantics: unsupported)
            {
                SourceBook = ambiguousIdentity ? string.Empty : citationSourceBook,
                SourcePage = ambiguousIdentity ? null : citationSourcePage,
                SourceNodeDigest = ambiguousIdentity ? string.Empty : citationSourceNodeDigest
            };
            return true;
        }

        public bool TryResolveTraditionDrainExpressions(out IReadOnlyList<string> expressions)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            expressions = Array.Empty<string>();
            if (_sourceInputs.HasSourceDrift)
                return false;
            if (!TryLoadEffectiveDocument(_catalog, "traditions.xml", out XDocument? document)
                || document?.Root is null)
            {
                return false;
            }

            XElement[] containers = document.Root.Elements("drainattributes").Take(2).ToArray();
            if (containers.Length != 1)
            {
                return false;
            }

            var values = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (XElement entry in containers[0].Elements("drainattribute"))
            {
                XElement[] names = entry.Elements("name").Take(2).ToArray();
                if (names.Length != 1
                    || string.IsNullOrWhiteSpace(names[0].Value)
                    || !seen.Add(names[0].Value))
                {
                    return false;
                }
                values.Add(names[0].Value);
            }

            if (values.Count == 0)
            {
                return false;
            }
            expressions = values;
            return true;
        }

        public bool TryResolveSpiritCatalogNames(
            string entityType,
            out IReadOnlyList<string> names)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            names = Array.Empty<string>();
            if (_sourceInputs.HasSourceDrift)
                return false;
            string fileName = entityType switch
            {
                "Spirit" => "traditions.xml",
                "Sprite" => "streams.xml",
                _ => string.Empty
            };
            if (fileName.Length == 0
                || !TryLoadEffectiveDocument(_catalog, fileName, out XDocument? document)
                || document?.Root is null)
            {
                return false;
            }

            XElement[] containers = document.Root.Elements("spirits").Take(2).ToArray();
            if (containers.Length != 1)
            {
                return false;
            }

            var locators = new List<TargetLocator>();
            var locatorKeys = new HashSet<string>(StringComparer.Ordinal);
            bool TryAddLocator(XElement entry, bool duplicateIsError)
            {
                if (!string.Equals(entry.Name.LocalName, "spirit", StringComparison.Ordinal))
                {
                    return false;
                }
                XElement[] ids = entry.Elements("id").Take(2).ToArray();
                XElement[] nameElements = entry.Elements("name").Take(2).ToArray();
                if (ids.Length > 1 || nameElements.Length > 1)
                {
                    return false;
                }

                string id = ids.SingleOrDefault()?.Value.Trim() ?? string.Empty;
                string name = nameElements.SingleOrDefault()?.Value ?? string.Empty;
                if (id.Length != 0
                    && (!Guid.TryParseExact(id, "D", out Guid parsedId) || parsedId == Guid.Empty))
                {
                    return false;
                }
                if (id.Length == 0 && string.IsNullOrWhiteSpace(name))
                {
                    return false;
                }

                TargetLocator locator = TargetLocator.Create(id, name);
                string key = locator.SourceId is Guid sourceId
                    ? $"id:{sourceId:D}"
                    : $"name:{locator.Name}";
                if (!locatorKeys.Add(key))
                {
                    return !duplicateIsError;
                }
                locators.Add(locator);
                return true;
            }

            foreach (XElement entry in containers[0].Elements())
            {
                if (!TryAddLocator(entry, duplicateIsError: true))
                {
                    return false;
                }
            }

            foreach (CustomDirectory directory in _customDirectories)
            {
                string[] relevantFiles;
                try
                {
                    relevantFiles = EnumerateSourceFiles(
                            directory.Path,
                            $"*_{fileName}",
                            SearchOption.AllDirectories)
                        .Where(path =>
                        {
                            string candidate = Path.GetFileName(path);
                            return candidate.StartsWith("override_", StringComparison.OrdinalIgnoreCase)
                                || candidate.StartsWith("custom_", StringComparison.OrdinalIgnoreCase)
                                || candidate.StartsWith("amend_", StringComparison.OrdinalIgnoreCase);
                        })
                        .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                        .ThenBy(path => path, StringComparer.Ordinal)
                        .ToArray();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return false;
                }

                foreach (string prefix in new[] { "override_", "custom_", "amend_" })
                {
                    foreach (string path in relevantFiles.Where(path =>
                                 Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!TryLoadXml(path, out XDocument? customDocument)
                            || customDocument?.Root is null)
                        {
                            return false;
                        }
                        XElement[] customContainers = customDocument.Root.Elements("spirits").Take(2).ToArray();
                        if (customContainers.Length > 1)
                        {
                            return false;
                        }
                        if (customContainers.Length == 0)
                        {
                            continue;
                        }
                        foreach (XElement entry in customContainers[0].Elements())
                        {
                            if (!TryAddLocator(entry, duplicateIsError: false))
                            {
                                return false;
                            }
                        }
                    }
                }
            }

            var values = new List<string>(locators.Count);
            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (TargetLocator locator in locators)
            {
                string sourceId = locator.SourceId?.ToString("D") ?? string.Empty;
                if (!TryResolveTarget(
                        fileName,
                        ["spirits"],
                        "spirit",
                        sourceId,
                        locator.Name,
                        out XElement? resolved))
                {
                    return false;
                }
                if (resolved is null)
                {
                    continue;
                }

                XElement[] nameElements = resolved.Elements("name").Take(2).ToArray();
                if (nameElements.Length != 1
                    || string.IsNullOrWhiteSpace(nameElements[0].Value)
                    || nameElements[0].Value.Length > CharacterSpiritNameChoiceRules.MaximumNameLength
                    || nameElements[0].Value.IndexOfAny(['\r', '\n', '\0']) >= 0
                    || !seenNames.Add(nameElements[0].Value))
                {
                    return false;
                }
                values.Add(nameElements[0].Value);
            }
            if (values.Count == 0)
            {
                return false;
            }
            names = values;
            return true;
        }

        public bool TryResolveTraditionSpiritNames(
            string entityType,
            string sourceId,
            out IReadOnlyList<string> names)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            names = Array.Empty<string>();
            if (_sourceInputs.HasSourceDrift)
                return false;
            string fileName = entityType switch
            {
                "Spirit" => "traditions.xml",
                "Sprite" => "streams.xml",
                _ => string.Empty
            };
            if (fileName.Length == 0
                || !Guid.TryParseExact(sourceId, "D", out Guid parsedSourceId)
                || parsedSourceId == Guid.Empty
                || !TryResolveTarget(
                    fileName,
                    ["traditions"],
                    "tradition",
                    sourceId,
                    string.Empty,
                    out XElement? tradition)
                || tradition is null)
            {
                return false;
            }

            XElement[] containers = tradition.Elements("spirits").Take(2).ToArray();
            if (containers.Length != 1)
            {
                return false;
            }

            var values = new List<string>();
            foreach (XElement entry in containers[0].Elements())
            {
                string value = entry.Value;
                if (string.IsNullOrWhiteSpace(value)
                    || value.Length > CharacterSpiritNameChoiceRules.MaximumNameLength
                    || value.IndexOfAny(['\r', '\n', '\0']) >= 0)
                {
                    return false;
                }
                values.Add(value);
            }
            if (values.Count == 0)
            {
                return false;
            }
            names = values;
            return true;
        }

        public bool TryResolveVehicleModBonuses(
            string sourceId,
            string name,
            out CharacterVehicleModSourceBonuses bonuses)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            bonuses = CharacterVehicleModSourceBonuses.Empty;
            if (_sourceInputs.HasSourceDrift)
                return false;
            if (!TryResolveTarget(
                    "vehicles.xml",
                    ["mods", "weaponmountmods"],
                    "mod",
                    sourceId,
                    name,
                    out XElement? modifier))
            {
                return false;
            }

            if (modifier is null)
            {
                return true;
            }

            XElement? bonus = modifier.Element("bonus");
            XElement? wirelessBonus = modifier.Element("wirelessbonus");
            bonuses = new CharacterVehicleModSourceBonuses(
                BodyExpression: ReadValue(bonus, "body"),
                DeviceRatingExpression: ReadValue(bonus, "devicerating"),
                MatrixConditionExpression: ReadValue(bonus, "matrixcmbonus"),
                WirelessBodyExpression: ReadValue(wirelessBonus, "body"),
                WirelessDeviceRatingExpression: ReadValue(wirelessBonus, "devicerating"),
                WirelessMatrixConditionExpression: ReadValue(wirelessBonus, "matrixcmbonus"));
            return true;
        }

        private bool TryResolveTarget(
            string fileName,
            IReadOnlyList<string> containerNames,
            string entryName,
            string sourceId,
            string name,
            out XElement? target)
            => TryResolveTarget(
                fileName,
                containerNames,
                entryName,
                sourceId,
                name,
                out target,
                out _,
                inspectIdentity: false);

        private bool TryResolveTarget(
            string fileName,
            IReadOnlyList<string> containerNames,
            string entryName,
            string sourceId,
            string name,
            out XElement? target,
            out bool ambiguousIdentity,
            bool inspectIdentity,
            bool sheetMetatypeSource = false)
        {
            target = null;
            ambiguousIdentity = false;
            if (_sourceInputs.StandaloneSettings5691 is not null && fileName == SettingsFile)
                return TryResolveStandaloneSettings5691(fileName, containerNames, entryName, sourceId, out target);
            TargetLocator locator = TargetLocator.Create(sourceId, name);
            // Current admission visits every catalog row. A selected directory
            // may affect only another catalog (for example critterpowers.xml);
            // copying the whole unamended gear/settings catalog for each lookup
            // does not add a source observation. The existing snapshot inventory
            // proves absence for this file and remains covered by its drift fence.
            // Ordinary/historical readers keep their existing path.
            bool hasTargetCustomInput6167 = _customDirectories.Count != 0;
            if (hasTargetCustomInput6167 && UsesCurrentCatalogSemantics)
            {
                // Selected settings already include their ordered amendments;
                // the full-document branch also returns before reapplying them.
                if (_sourceInputs.HasSelectedProfile(fileName)) hasTargetCustomInput6167 = false;
                else try
                {
                    // Use precisely the inventory the amendment branch reads.
                    // Retained captures need not contain a broader *.xml query.
                    hasTargetCustomInput6167 = _customDirectories.Any(directory =>
                        EnumerateSourceFiles(directory.Path, $"*_{fileName}", SearchOption.AllDirectories)
                            .Any(path => IsLegacyCustomDataInputFor(path, fileName)));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
            // Enter/reuse admission still validates the live bytes and source
            // identities. Only the copy is reduced here. Identity-sensitive reads
            // retain both effective and raw-contributor ambiguity checks; actual
            // amendments keep the existing full-document path below.
            if (inspectIdentity && !hasTargetCustomInput6167
                && _sourceInputs.TryGetEffectiveIdentityTarget(CreateSourceCacheKey("effective-document", fileName),
                    containerNames, entryName, locator, out target, out ambiguousIdentity))
            {
                if (!TryHasAmbiguousRawTargetContributor(fileName, containerNames, entryName, locator,
                        out bool rawAmbiguity) || rawAmbiguity)
                    ambiguousIdentity = true;
                if (_sourceInputs.HasSelectedProfile(fileName)) return target is not null;
                return FilterSourcebookTarget800(fileName, ref target, entryName == "skill"
                    && containerNames.Count == 1 && containerNames[0] is "skills" or "knowledgeskills")
                    && (!UsesCurrentCatalogSemantics || target is not null
                        && (sheetMetatypeSource
                            ? SheetMetatypeSourceAvailable(target)
                            : CurrentCreationTargetAvailable1950(fileName, entryName, target)));
            }
            if (!inspectIdentity && !hasTargetCustomInput6167
                && ActiveSourceInputs.Value is { } inputs
                && (_customDirectories.Count == 0
                    ? inputs.TryGetEffectiveTarget(CreateSourceCacheKey("effective-document", fileName),
                        containerNames, entryName, locator, out target)
                    // Preserve the old full-document branch's ancestor namespace
                    // scope, while returning only a private copy of the chosen row.
                    : inputs.TryGetEffectiveIdentityTarget(CreateSourceCacheKey("effective-document", fileName),
                        containerNames, entryName, locator, out target, out _)))
            {
                if (_customDirectories.Count != 0 && _sourceInputs.HasSelectedProfile(fileName))
                    return target is not null;
                return FilterSourcebookTarget800(fileName, ref target, entryName == "skill"
                    && containerNames.Count == 1 && containerNames[0] is "skills" or "knowledgeskills")
                    && (!UsesCurrentCatalogSemantics || target is not null
                        && (sheetMetatypeSource
                            ? SheetMetatypeSourceAvailable(target)
                            : CurrentCreationTargetAvailable1950(fileName, entryName, target)));
            }
            // Warm amended gear lookups can borrow the immutable snapshot to
            // prove that no custom entry changes this row. Matching rows, missing
            // rows and malformed inputs keep the complete original path below.
            if (UsesCurrentCatalogSemantics && fileName == "gear.xml" && hasTargetCustomInput6167
                && _sourceInputs.TryGetUnchangedGearTarget(CreateSourceCacheKey("effective-document", fileName),
                    containerNames, entryName, locator, EnumerateTargetCustomFiles(_customDirectories, fileName),
                    _sourceInputs.Accounting?.CurrentSourceSemantics == true, inspectIdentity,
                    out target, out ambiguousIdentity))
            {
                if (inspectIdentity && (!TryHasAmbiguousRawTargetContributor(fileName, containerNames,
                        entryName, locator, out bool rawAmbiguity) || rawAmbiguity))
                    ambiguousIdentity = true;
                return FilterSourcebookTarget800(fileName, ref target)
                    && (!UsesCurrentCatalogSemantics || target is not null
                        && CurrentCreationTargetAvailable1950(fileName, entryName, target));
            }
            if (!TryLoadEffectiveDocument(_catalog, fileName, out XDocument? document)
                || document?.Root is null)
            {
                return false;
            }

            if (inspectIdentity)
            {
                if (!TryHasAmbiguousRawTargetContributor(
                        fileName,
                        containerNames,
                        entryName,
                        locator,
                        out ambiguousIdentity))
                {
                    ambiguousIdentity = true;
                }

                if (CountTargetRows(document.Root, containerNames, entryName, locator) > 1)
                    ambiguousIdentity = true;
            }
            target = FindTarget(document.Root, containerNames, entryName, locator);
            // This profile already includes selected settings in the snapshot. Reapplying APPEND
            // or ADDNODE would disagree with the values captured during context construction.
            // Raw contributor ambiguity checks above still run for identity-sensitive consumers.
            if (_sourceInputs.HasSelectedProfile(fileName)) return target is not null;
            foreach (CustomDirectory directory in _customDirectories)
            {
                string[] relevantFiles;
                try
                {
                    relevantFiles = EnumerateSourceFiles(
                            directory.Path,
                            $"*_{fileName}",
                            SearchOption.AllDirectories)
                        .Where(path =>
                        {
                            string candidate = Path.GetFileName(path);
                            return candidate.StartsWith("override_", StringComparison.OrdinalIgnoreCase)
                                || candidate.StartsWith("custom_", StringComparison.OrdinalIgnoreCase)
                                || candidate.StartsWith("amend_", StringComparison.OrdinalIgnoreCase);
                        })
                        .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                        .ThenBy(path => path, StringComparer.Ordinal)
                        .ToArray();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return false;
                }

                foreach (string prefix in new[] { "override_", "custom_", "amend_" })
                {
                    foreach (string path in relevantFiles.Where(path =>
                                 Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!TryLoadXml(path, out XDocument? customDocument)
                            || customDocument?.Root is null
                            || !TryApplyCustomFile(
                                customDocument.Root,
                                prefix,
                                containerNames,
                                entryName,
                                locator,
                                ref target, currentSemantics: _sourceInputs.Accounting?.CurrentSourceSemantics == true))
                        {
                            return false;
                        }

                        if (inspectIdentity
                            && CountTargetRows(customDocument.Root, containerNames, entryName, locator) > 1)
                        {
                            ambiguousIdentity = true;
                        }
                    }
                }
            }

            return FilterSourcebookTarget800(fileName, ref target, entryName == "skill"
                    && containerNames.Count == 1 && containerNames[0] is "skills" or "knowledgeskills")
                    && (!UsesCurrentCatalogSemantics || target is not null
                        && (sheetMetatypeSource
                            ? SheetMetatypeSourceAvailable(target)
                            : CurrentCreationTargetAvailable1950(fileName, entryName, target)));
        }

        private bool TryHasAmbiguousRawTargetContributor(
            string fileName,
            IReadOnlyList<string> containerNames,
            string entryName,
            TargetLocator locator,
            out bool ambiguous)
        {
            ambiguous = false;
            try
            {
                string basePath = Path.Combine(_catalog.BaseDataPath, fileName);
                if (SourceFileExists(basePath))
                {
                    if (!_sourceInputs.TryInspectRawTargetIdentity(basePath, containerNames, entryName, locator,
                            out ambiguous)) return false;
                }

                foreach (ContentOverlayPack pack in _catalog.Overlays
                             .Where(pack => pack.Enabled)
                             .OrderBy(pack => pack.Priority)
                             .ThenBy(pack => pack.Id, StringComparer.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(pack.DataPath) || !SourceDirectoryExists(pack.DataPath))
                        continue;

                    if (string.Equals(pack.Mode, ContentOverlayModes.ReplaceFile, StringComparison.Ordinal))
                    {
                        string replacementPath = Path.Combine(pack.DataPath, fileName);
                        if (!SourceFileExists(replacementPath))
                            continue;
                        if (!_sourceInputs.TryInspectRawTargetIdentity(replacementPath, containerNames, entryName, locator,
                                out ambiguous)) return false;
                        continue;
                    }

                    if (!string.Equals(pack.Mode, ContentOverlayModes.MergeCatalog, StringComparison.Ordinal))
                        return false;

                    foreach (string fragmentPath in EnumerateSourceFiles(
                                 pack.DataPath,
                                 "*.xml",
                                 SearchOption.TopDirectoryOnly).OrderBy(path => SourcePathOrderKey(path), StringComparer.Ordinal))
                    {
                        if (!string.Equals(
                                ResolveCatalogTargetFileName(Path.GetFileName(fragmentPath)),
                                fileName,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (!_sourceInputs.TryInspectRawTargetIdentity(fragmentPath, containerNames, entryName, locator,
                                out bool fragmentAmbiguity)) return false;
                        if (fragmentAmbiguity) ambiguous = true;
                    }
                }

                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static int CountTargetRows(
            XElement root,
            IReadOnlyList<string> containerNames,
            string entryName,
            TargetLocator locator)
            => containerNames
                .SelectMany(containerName => root.Elements(containerName).SelectMany(container => container.Elements(entryName)))
                .Count(entry => LocatorMatches(entry, locator));

        private bool TryResolveRacialQualitySources(XDocument metatypes, out XElement[] qualities,
            CharacterCreationMetatypeCatalogProjector.PriorityVariantProjection? priorityVariants = null)
        {
            if (_customDirectories.Count != 0 || _catalog.Overlays.Any(pack => pack.Enabled))
                return TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out qualities);
            var metatypeRows = (metatypes.Root?.Element("metatypes")?.Elements("metatype") ?? []).ToArray();
            bool priority = _buildMethod is CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen;
            var references = metatypeRows
                .Where(row => row.Element("name")?.Value is "Elf" or "Ork" or "Dwarf"
                    || priority && row.Element("name")?.Value == "Troll")
                .SelectMany(row => row.Elements("qualities").Elements().Elements("quality"))
                .Select(row => row.Value.Trim()).ToHashSet(StringComparer.Ordinal);
            if (priority)
            {
                priorityVariants ??= new(_enabledSourcebooks.ToArray(), _sourceInputs.CreationSourceExecutionSchema);
                foreach (var parent in metatypeRows)
                    foreach (var child in parent.Elements("metavariants").Elements("metavariant"))
                        if (priorityVariants.TryProject(parent, child.Element("id")?.Value ?? string.Empty, out var variant))
                            references.UnionWith(variant.GrantedQualities.Select(quality => quality.Name));
            }
            if (!_sourceInputs.TryLoadQualityReferences(Path.Combine(_catalog.BaseDataPath, "qualities.xml"),
                references, out qualities)) return false;
            // Required grants cannot silently disappear through the optimized reference path.
            if (_sourceInputs.Sourcebooks800 && !_readingSourcebooks800)
                foreach (var quality in qualities)
                    if (!SourceGate800("qualities.xml", quality).Eligible) return false;
            return true;
        }

        private bool TryEnumerateTargets(
            string fileName,
            IReadOnlyList<string> containerNames,
            string entryName,
            out XElement[] targets)
        {
            targets = [];
            // The effective snapshot already includes catalog overlays. Selected
            // legacy custom directories still need the full amendment path below.
            // Entry/exit admission and per-call sourcebook filtering are unchanged.
            if (_customDirectories.Count == 0 && ActiveSourceInputs.Value is { } inputs
                && inputs.TryGetEffectiveTargets1250(CreateSourceCacheKey("effective-document", fileName),
                    containerNames, entryName, out targets))
                return FilterSourcebookTargets800(fileName, ref targets, entryName == "skill"
                    && containerNames.Count == 1 && containerNames[0] is "skills" or "knowledgeskills");
            // With no relevant selected input, independent current callers use
            // the same pure locator selection for every catalog. Copy only final
            // winners from the warm private tree. Keep complex container shapes
            // and raw/standalone settings on the original path.
            // Named sheet callers still re-enter the canonical identity resolver.
            if (_customDirectories.Count != 0 && UsesCurrentCatalogSemantics
                && !_sourceInputs.HasSelectedProfile(fileName)
                && _sourceInputs.Accounting?.DeferredRecursiveAncestors3000 == true
                && fileName != SettingsFile
                && containerNames.Count == 1
                && ReferenceEquals(ActiveSourceInputs.Value, _sourceInputs))
            {
                try
                {
                    if (_sourceInputs.TryGetUnamendedSelectedCatalogTargets6294(
                        CreateSourceCacheKey("effective-document", fileName), fileName, _customDirectories,
                        containerNames[0], entryName, out targets))
                    {
                        // No relevant inputs means TryCreate would return null on
                        // the original path. Reset before sourcebook filtering too.
                        if (fileName == "gear.xml") _currentGearAmendmentTrace = null;
                        return FilterSourcebookTargets800(fileName, ref targets, entryName == "skill"
                            && containerNames[0] is "skills" or "knowledgeskills");
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
            if (!TryLoadCurrentCatalogBaseDocument(fileName, out XDocument? document)
                || document?.Root is null)
            {
                return false;
            }

            if (_customDirectories.Count == 0)
            {
                // TryLoadEffectiveDocument already gives this call a detached
                // document, never the private source snapshot. Transfer its
                // entries rather than cloning the same XML tree a second time.
                // Detach them to retain the parentless-target contract and avoid
                // retaining the rest of the document through a returned row.
                targets = containerNames
                    .SelectMany(containerName => document.Root.Element(containerName)?.Elements(entryName) ?? [])
                    .ToArray();
                for (int i = 0; i < targets.Length; i++)
                {
                    // Repeated container names previously returned separate
                    // copies too. Only that unusual repeated row needs a clone.
                    if (targets[i].Parent is null) targets[i] = new XElement(targets[i]);
                    else targets[i].Remove();
                }
                return FilterSourcebookTargets800(fileName, ref targets, entryName == "skill"
                    && containerNames.Count == 1 && containerNames[0] is "skills" or "knowledgeskills");
            }
            var locators = new List<TargetLocator>();
            AddLocators(document.Root, containerNames, entryName, locators);
            var customInputs = new List<(string Path, string Prefix, XElement Root)>();
            foreach (CustomDirectory directory in _customDirectories)
            {
                string[] relevantFiles;
                try
                {
                    relevantFiles = EnumerateSourceFiles(
                            directory.Path,
                            $"*_{fileName}",
                            SearchOption.AllDirectories)
                        .Where(path =>
                        {
                            string candidate = Path.GetFileName(path);
                            return candidate.StartsWith("override_", StringComparison.OrdinalIgnoreCase)
                                || candidate.StartsWith("custom_", StringComparison.OrdinalIgnoreCase)
                                || candidate.StartsWith("amend_", StringComparison.OrdinalIgnoreCase);
                        })
                        .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                        .ThenBy(path => path, StringComparer.Ordinal)
                        .ToArray();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return false;
                }

                foreach (string prefix in new[] { "override_", "custom_", "amend_" })
                {
                    foreach (string path in relevantFiles.Where(path =>
                                 Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!TryLoadXml(path, out XDocument? customDocument)
                            || customDocument?.Root is null)
                        {
                            return false;
                        }
                        AddLocators(customDocument.Root, containerNames, entryName, locators);
                        customInputs.Add((path, prefix, customDocument.Root));
                    }
                }
            }

            CurrentGearAmendmentTrace? gearTrace = fileName == "gear.xml" && entryName == "gear"
                && containerNames.Count == 1 && containerNames[0] == "gears"
                && _sourceInputs.Accounting is { CaptureCurrentGear: true } gearAccounting
                    ? CurrentGearAmendmentTrace.TryCreate(gearAccounting, customInputs) : null;
            bool independentLifestyleTargets = fileName == "lifestyles.xml" && HasLifestyleMechanics2684;
            bool independentTargets = independentLifestyleTargets
                || _sourceInputs.Accounting?.DeferredRecursiveAncestors3000 == true
                // V8 Career metatypes must match the canonical catalog trace:
                // each alias starts from the same unamended row. Keep explicit
                // older readers and every declared source operation unchanged.
                || UsesCareerCondition5497 && fileName == "metatypes.xml" && entryName == "metatype"
                    && containerNames.Count == 1 && containerNames[0] == "metatypes";
            // The loader returned an invocation-owned document. With the full
            // selected-directory inventory observed and no inputs to apply, keep
            // its rows attached until alias resolution and final dedup complete.
            bool transferIndependentTargets = independentTargets && customInputs.Count == 0;
            var resolved = new Dictionary<string, XElement>(StringComparer.Ordinal);
            CatalogTargetLookup? baseLookup = new(document.Root, containerNames, entryName);
            foreach (TargetLocator locator in locators.Distinct()
                         .OrderBy(locator => locator.SourceId?.ToString("D") ?? string.Empty, StringComparer.Ordinal)
                         .ThenBy(locator => locator.Name, StringComparer.Ordinal))
            {
                XElement? target = baseLookup is null
                    ? FindTarget(document.Root, containerNames, entryName, locator)
                    : baseLookup.Find(locator);
                XElement? baseTarget = target;
                string baseId = ReadValue(baseTarget, "id"), baseName = ReadValue(baseTarget, "name");
                // A GUID/name locator and an ID-only amendment locator can refer to
                // the same base row. Native/V7 lifestyle and deferred-import V2 projections start
                // from that unamended row, so APPEND is not replayed through aliases.
                // Keep every source node and ordered operation; legacy profiles retain
                // their in-place identity behavior and the lookup invalidation below.
                if (independentTargets && !transferIndependentTargets && target is not null)
                    target = new XElement(target);
                foreach ((string _, string prefix, XElement customRoot) in customInputs)
                {
                    if (!TryApplyCustomFile(
                            customRoot,
                            prefix,
                            containerNames,
                            entryName,
                            locator,
                            ref target, currentGearAccounting: gearTrace,
                            currentSemantics: _sourceInputs.Accounting?.CurrentSourceSemantics == true))
                    {
                        return false;
                    }
                }
                // Legacy amendments can mutate the original base row in place,
                // even before replacing/removing the local target. If its lookup
                // identity drifted, subsequent locators must use the live scan.
                if (baseTarget is not null
                    && (!string.Equals(baseId, ReadValue(baseTarget, "id"), StringComparison.Ordinal)
                        || !string.Equals(baseName, ReadValue(baseTarget, "name"), StringComparison.Ordinal)))
                    baseLookup = null;
                if (target is null)
                {
                    continue;
                }

                string key = Guid.TryParse(ReadValue(target, "id"), out Guid targetId)
                    && targetId != Guid.Empty
                        ? $"id:{targetId:D}"
                        : $"name:{ReadValue(target, "name")}";
                if (string.Equals(key, "name:", StringComparison.Ordinal))
                {
                    return false;
                }
                resolved[key] = target;
            }

            targets = resolved
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Value)
                .ToArray();
            // Without amendments a row has one stable key, so aliases cannot
            // survive as shared output rows. Detach only the final winners,
            // preserving parentless ownership before sourcebook filtering.
            if (transferIndependentTargets)
                foreach (XElement target in targets) target.Remove();
            if (fileName == "gear.xml")
                _currentGearAmendmentTrace = gearTrace is not null && gearTrace.MatchesTargets(targets)
                    ? gearTrace : null;
            return FilterSourcebookTargets800(fileName, ref targets, entryName == "skill"
                    && containerNames.Count == 1 && containerNames[0] is "skills" or "knowledgeskills");
        }

        private static void AddLocators(
            XElement root,
            IReadOnlyList<string> containerNames,
            string entryName,
            ICollection<TargetLocator> locators)
        {
            foreach (XElement entry in containerNames
                         .SelectMany(containerName => root.Element(containerName)?.Elements(entryName) ?? []))
            {
                TargetLocator locator = TargetLocator.Create(
                    ReadValue(entry, "id"),
                    ReadValue(entry, "name"));
                if (locator.SourceId.HasValue || !string.IsNullOrWhiteSpace(locator.Name))
                {
                    locators.Add(locator);
                }
            }
        }

        private static bool TryReadDrugOptionalNonNegativeInt(
            XElement row,
            string name,
            int defaultValue,
            out int value)
        {
            string text = ReadValue(row, name);
            if (text.Length == 0)
            {
                value = defaultValue;
                return true;
            }
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
                   && value >= 0;
        }

        private static bool TryReadDrugAvailability(
            string text,
            out int availability,
            out CharacterCustomDrugLegality legality)
        {
            availability = 0;
            legality = CharacterCustomDrugLegality.Legal;
            Match match = Regex.Match(
                text,
                "^\\+(?<value>[0-9]+)(?<legality>[RF]?)$",
                RegexOptions.CultureInvariant);
            if (!match.Success
                || !int.TryParse(
                    match.Groups["value"].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out availability))
            {
                return false;
            }
            legality = match.Groups["legality"].Value switch
            {
                "R" => CharacterCustomDrugLegality.Restricted,
                "F" => CharacterCustomDrugLegality.Forbidden,
                _ => CharacterCustomDrugLegality.Legal
            };
            return true;
        }

        private static bool TryProjectDrugEffects(
            XElement component,
            out CharacterCustomDrugEffectLevel[] effects)
        {
            effects = [];
            XElement[] containers = component.Elements("effects").Take(2).ToArray();
            if (containers.Length != 1 || containers[0].HasAttributes)
                return false;
            var projected = new List<CharacterCustomDrugEffectLevel>();
            var levels = new HashSet<int>();
            foreach (XElement row in containers[0].Elements("effect"))
            {
                if (row.HasAttributes
                    || !TryReadDrugOptionalNonNegativeInt(row, "level", defaultValue: 0, out int level)
                    || !levels.Add(level))
                {
                    return false;
                }
                var attributes = new List<CharacterCustomDrugAttributeEffect>();
                var limits = new List<CharacterCustomDrugLimitEffect>();
                var qualities = new List<CharacterCustomDrugQualityEffect>();
                var information = new List<string>();
                int initiative = 0;
                int initiativeDice = 0;
                int crashDamage = 0;
                int speed = 0;
                int duration = 0;
                foreach (XElement value in row.Elements())
                {
                    switch (value.Name.LocalName)
                    {
                        case "level":
                            break;
                        case "attribute":
                            if (!TryReadDrugNamedDecimal(value, out string attribute, out decimal attributeValue))
                                return false;
                            attributes.Add(new CharacterCustomDrugAttributeEffect(attribute, attributeValue));
                            break;
                        case "limit":
                            if (!TryReadDrugNamedInt(value, out string limitName, out int limitValue))
                                return false;
                            limits.Add(new CharacterCustomDrugLimitEffect(limitName, limitValue));
                            break;
                        case "quality":
                            string qualityName = value.Value.Trim();
                            if (qualityName.Length == 0
                                || qualityName.Length > CharacterCustomDrugRules.MaximumNameLength
                                || qualityName.IndexOfAny(['\0', '\r', '\n']) >= 0)
                                return false;
                            int qualityRating = 0;
                            XAttribute? rating = value.Attribute("rating");
                            if (value.Attributes().Any(attribute => attribute != rating)
                                || rating is not null
                                   && (!int.TryParse(
                                           rating.Value,
                                           NumberStyles.None,
                                           CultureInfo.InvariantCulture,
                                           out qualityRating)
                                       || qualityRating < 0))
                                return false;
                            qualities.Add(new CharacterCustomDrugQualityEffect(qualityName, qualityRating));
                            break;
                        case "info":
                            string info = value.Value;
                            if (value.HasAttributes || value.HasElements || info.Length is 0 or > 512 || info.IndexOf('\0') >= 0)
                                return false;
                            information.Add(info);
                            break;
                        case "initiative":
                            if (!TryReadDrugScalarInt(value, out initiative))
                                return false;
                            break;
                        case "initiativedice":
                            if (!TryReadDrugScalarInt(value, out initiativeDice))
                                return false;
                            break;
                        case "crashdamage":
                            if (!TryReadDrugScalarInt(value, out crashDamage))
                                return false;
                            break;
                        case "speed":
                            if (!TryReadDrugScalarInt(value, out speed))
                                return false;
                            break;
                        case "duration":
                            if (!TryReadDrugScalarInt(value, out duration))
                                return false;
                            break;
                        default:
                            return false;
                    }
                }
                projected.Add(new CharacterCustomDrugEffectLevel(
                    level,
                    attributes.OrderBy(item => item.Attribute, StringComparer.Ordinal).ToArray(),
                    limits.OrderBy(item => item.Limit, StringComparer.Ordinal).ToArray(),
                    qualities.OrderBy(item => item.Name, StringComparer.Ordinal).ThenBy(item => item.Rating).ToArray(),
                    information.OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                    initiative,
                    initiativeDice,
                    crashDamage,
                    speed,
                    duration));
            }
            effects = projected.OrderBy(item => item.Level).ToArray();
            return effects.Length != 0;
        }

        private static bool TryReadDrugNamedDecimal(
            XElement value,
            out string name,
            out decimal number)
        {
            name = ReadValue(value, "name");
            number = 0m;
            return !value.HasAttributes
                   && value.Elements().All(child => child.Name.LocalName is "name" or "value")
                   && value.Elements("name").Count() == 1
                   && value.Elements("value").Count() == 1
                   && name.Length is > 0 and <= CharacterCustomDrugRules.MaximumNameLength
                   && name.IndexOfAny(['\0', '\r', '\n']) < 0
                   && decimal.TryParse(
                       ReadValue(value, "value"),
                       NumberStyles.Number,
                       CultureInfo.InvariantCulture,
                       out number);
        }

        private static bool TryReadDrugNamedInt(
            XElement value,
            out string name,
            out int number)
        {
            name = ReadValue(value, "name");
            number = 0;
            return !value.HasAttributes
                   && value.Elements().All(child => child.Name.LocalName is "name" or "value")
                   && value.Elements("name").Count() == 1
                   && value.Elements("value").Count() == 1
                   && name.Length is > 0 and <= CharacterCustomDrugRules.MaximumNameLength
                   && name.IndexOfAny(['\0', '\r', '\n']) < 0
                   && int.TryParse(
                       ReadValue(value, "value"),
                       NumberStyles.Integer,
                       CultureInfo.InvariantCulture,
                       out number);
        }

        private static bool TryReadDrugScalarInt(XElement value, out int number)
        {
            number = 0;
            return !value.HasAttributes
                   && !value.HasElements
                   && int.TryParse(
                       value.Value,
                       NumberStyles.Integer,
                       CultureInfo.InvariantCulture,
                       out number);
        }
    }

    private readonly record struct TargetLocator(Guid? SourceId, string Name)
    {
        public static TargetLocator Create(string sourceId, string name)
            => Guid.TryParse(sourceId, out Guid parsed) && parsed != Guid.Empty
                ? new TargetLocator(parsed, name?.Trim() ?? string.Empty)
                : new TargetLocator(null, name?.Trim() ?? string.Empty);
    }

    // Local to one resolved document and operation. Keep GUID and name aliases
    // separate: GUID locators never fall back to names, while name-only locators
    // also match named rows that have GUIDs. Counts retain every duplicate.
    private sealed class CatalogTargetLookup
    {
        private readonly Dictionary<Guid, (XElement? First, int Count)> _ids = [];
        private readonly Dictionary<string, (XElement? First, int Count)> _names = new(StringComparer.Ordinal);
        public long RowVisitCount { get; private set; }

        public CatalogTargetLookup(XElement root, IReadOnlyList<string> containerNames, string entryName)
        {
            foreach (string containerName in containerNames)
            {
                bool firstContainer = true;
                foreach (XElement container in root.Elements(containerName))
                {
                    foreach (XElement entry in container.Elements(entryName))
                    {
                        RowVisitCount++;
                        if (Guid.TryParse(ReadValue(entry, "id"), out Guid id))
                            Add(_ids, id, entry, firstContainer);
                        string name = ReadValue(entry, "name");
                        if (name.Length != 0) Add(_names, name, entry, firstContainer);
                    }
                    firstContainer = false;
                }
            }
        }

        private static void Add<TKey>(Dictionary<TKey, (XElement? First, int Count)> entries,
            TKey key, XElement entry, bool firstContainer) where TKey : notnull
        {
            entries.TryGetValue(key, out var previous);
            // CountTargetRows visits every container, but FindTarget visits only
            // the first container of each requested name. Preserve both rules.
            entries[key] = (previous.First ?? (firstContainer ? entry : null), checked(previous.Count + 1));
        }

        private (XElement? First, int Count) Match(TargetLocator locator)
        {
            if (locator.SourceId is Guid id)
                return _ids.TryGetValue(id, out var identified) ? identified : default;
            return !string.IsNullOrEmpty(locator.Name) && _names.TryGetValue(locator.Name, out var named)
                ? named : default;
        }

        public int Count(TargetLocator locator) => Match(locator).Count;
        public XElement? Find(TargetLocator locator) => Match(locator).First;
    }

    private static XElement? FindTarget(
        XElement root,
        IReadOnlyList<string> containerNames,
        string entryName,
        TargetLocator locator)
    {
        IEnumerable<XElement> entries = containerNames
            .SelectMany(containerName => root.Element(containerName)?.Elements(entryName) ?? []);
        return entries.FirstOrDefault(entry => LocatorMatches(entry, locator));
    }

    private static bool LocatorMatches(XElement entry, TargetLocator locator)
    {
        if (locator.SourceId is Guid sourceId)
        {
            return Guid.TryParse(ReadValue(entry, "id"), out Guid entryId) && entryId == sourceId;
        }

        return !string.IsNullOrEmpty(locator.Name)
            && string.Equals(ReadValue(entry, "name"), locator.Name, StringComparison.Ordinal);
    }

    private static bool TryApplyCustomFile(
        XElement customRoot,
        string prefix,
        IReadOnlyList<string> containerNames,
        string entryName,
        TargetLocator locator,
        ref XElement? target,
        XElement? boundIdentity = null,
        Func<XElement?, bool>? validateTarget = null, ProfileFileAccounting? accounting = null,
        CurrentGearAmendmentTrace? currentGearAccounting = null, bool currentSemantics = false)
    {
        if (validateTarget is not null && !validateTarget(target)) return false;
        foreach (XElement entry in containerNames.SelectMany(containerName =>
                     customRoot.Element(containerName)?.Elements(entryName) ?? []))
        {
            int? entryOperation = accounting?.BeginEntry(prefix, entry, target);
            if (string.Equals(prefix, "override_", StringComparison.OrdinalIgnoreCase))
            {
                if (target is not null && AmendmentMatchesTarget(entry, boundIdentity ?? target, locator,
                        out bool exact, currentSemantics) && exact)
                {
                    if (currentSemantics)
                        target.ReplaceNodes(new XElement(entry).Nodes());
                    else target = StripAmendAttributes(new XElement(entry));
                }
                accounting?.EndEntry(entryOperation, target);
                if (validateTarget is not null && !validateTarget(target)) return false;
                continue;
            }

            if (string.Equals(prefix, "custom_", StringComparison.OrdinalIgnoreCase))
            {
                if (target is null && LocatorMatches(entry, locator))
                {
                    target = StripAmendAttributes(new XElement(entry));
                }
                accounting?.EndEntry(entryOperation, target);
                if (validateTarget is not null && !validateTarget(target)) return false;
                continue;
            }

            bool matches = AmendmentMatchesTarget(entry, boundIdentity ?? target, locator, out bool amendmentExact, currentSemantics);
            accounting?.Selected(entry, matches, amendmentExact);
            if (!matches)
            {
                if (!amendmentExact)
                {
                    return false;
                }
                accounting?.EndEntry(entryOperation, target);
                continue;
            }

            string operation = ReadOperation(entry);
            // The optional observer sees the actual target before and after the
            // ordinary merger. It cannot replace or change the mutation.
            using var currentGearObservation = currentGearAccounting?.Observe(entry, target);
            switch (operation)
            {
                case "ADDNODE":
                    // The single-target representation cannot preserve duplicate
                    // whole entries. Do not silently ignore a declared addition.
                    if (currentSemantics) return false;
                    if (target is null && LocatorMatches(entry, locator))
                    {
                        target = StripAmendAttributes(new XElement(entry));
                    }
                    break;
                case "REMOVE":
                    target = null;
                    break;
                case "REPLACE":
                    if (!currentSemantics || target is not null || ParseBool(entry.Attribute("addifnotfound")?.Value))
                        target = StripAmendAttributes(new XElement(entry));
                    break;
                case "":
                case "RECURSE":
                    if (target is null)
                    {
                        if (ParseBool(entry.Attribute("addifnotfound")?.Value))
                        {
                            target = StripAmendAttributes(new XElement(entry));
                        }
                        break;
                    }
                    XElement currentTarget = target;
                    if (!TryMergeAmendment(target, entry,
                        validateTarget is null ? null : () => validateTarget(currentTarget), accounting, currentSemantics))
                    {
                        return false;
                    }
                    break;
                default:
                    return false;
            }
            accounting?.EndEntry(entryOperation, target);
            if (validateTarget is not null && !validateTarget(target)) return false;
        }

        return true;
    }

    private static bool AmendmentMatchesTarget(
        XElement amendment,
        XElement? target,
        TargetLocator locator,
        out bool exact, bool currentSemantics = false)
    {
        exact = true;
        string? xpathFilter = amendment.Attribute("xpathfilter")?.Value;
        if (xpathFilter is not null)
        {
            if (target is null)
            {
                return false;
            }

            if (Chummer5aLiteralAmendFilter.TryParse(xpathFilter, out var filter))
                return filter!.Matches(target);
            try
            {
                return (bool)target.XPathEvaluate($"boolean(self::*[{xpathFilter}])");
            }
            catch (XPathException)
            {
                exact = false;
                return false;
            }
        }

        XElement? id = amendment.Element("id");
        if (id is not null)
        {
            if (!Guid.TryParse(id.Value.Trim(), out Guid amendmentId))
            {
                exact = false;
                return false;
            }
            Guid? targetId = target is not null && Guid.TryParse(ReadValue(target, "id"), out Guid parsedTargetId)
                ? parsedTargetId
                : locator.SourceId;
            if (targetId != amendmentId) return false;
            return !currentSemantics || amendment.Elements()
                .Where(child => ParseBool(child.Attribute("isidnode")?.Value))
                .All(identifier => target is not null && string.Equals(
                    ReadValue(target, identifier.Name.LocalName), identifier.Value.Trim(), StringComparison.Ordinal));
        }

        XElement? name = amendment.Element("name");
        string operation = ReadOperation(amendment);
        bool nameIsIdentifier = name is not null
            && (string.Equals(operation, "REMOVE", StringComparison.Ordinal)
                || amendment.Elements().Any(child => child != name));
        if (nameIsIdentifier)
        {
            string targetName = target is null ? locator.Name : ReadValue(target, "name");
            if (!string.Equals(name!.Value.Trim(), targetName, StringComparison.Ordinal))
            {
                return false;
            }
        }

        foreach (XElement identifier in amendment.Elements()
                     .Where(child => ParseBool(child.Attribute("isidnode")?.Value)))
        {
            if (target is null
                || !string.Equals(ReadValue(target, identifier.Name.LocalName), identifier.Value.Trim(), StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryMergeAmendment(XElement target, XElement amendment, Func<bool>? validateMutation = null,
        ProfileFileAccounting? accounting = null, bool currentSemantics = false)
    {
        if (currentSemantics && ActiveSourceInputs.Value?.Accounting?.DeferredRecursiveAncestors3000 == true)
            return TryMergeDeferredAncestors3000(target, amendment, validateMutation, accounting);
        foreach (XElement child in amendment.Elements())
        {
            if (!TryApplyAmendmentNode(target, child, validateMutation, accounting, currentSemantics))
            {
                return false;
            }
        }

        return true;
    }

    // Opt-in import V2 only. XmlManager.AmendNodeChildren defers shallow ancestors,
    // flushes them only for a real insertion, and resolves the path again for each
    // descendant. Keep selectors immutable: neither retained XML nor input order changes.
    private static bool TryMergeDeferredAncestors3000(XElement target, XElement amendment,
        Func<bool>? validateMutation, ProfileFileAccounting? accounting)
    {
        var pending = new List<(XElement Node, XElement[] ParentPath)>();

        bool Reject(string code, XElement node, string reason)
        {
            ReportCompatibilityDiagnostics([RetainedCharacterRuleSourceInputs.CompatibilityDiagnostic(
                code, "amend", null, node, reason)]);
            return false;
        }

        static bool HasFilter(XElement node) => node.Attribute("xpathfilter") is not null || node.Element("id") is not null
            || node.Element("name") is { } name && (ReadOperation(node) == "REMOVE"
                || node.Elements().Any(child => child != name))
            || node.Elements().Any(child => ParseBool(child.Attribute("isidnode")?.Value));

        static List<XElement> Select(XElement parent, XElement node, bool allSiblings = false)
        {
            IEnumerable<XElement> matches = parent.Elements(node.Name);
            if (node.Attribute("xpathfilter") is { } selector)
                return Chummer5aLiteralAmendFilter.TryParse(selector.Value, out var filter)
                    ? matches.Where(filter!.Matches).Take(2).ToList() : [];
            if (node.Element("id") is { } id)
                matches = matches.Where(row => ReadValue(row, "id") == id.Value.Trim());
            else if (node.Element("name") is { } name && (ReadOperation(node) == "REMOVE"
                || node.Elements().Any(child => child != name)))
                matches = matches.Where(row => ReadValue(row, "name") == name.Value.Trim());
            foreach (var identifier in node.Elements().Where(child => ParseBool(child.Attribute("isidnode")?.Value)))
                matches = matches.Where(row => ReadValue(row, identifier.Name.LocalName) == identifier.Value.Trim());
            return allSiblings ? matches.ToList() : matches.Take(2).ToList();
        }

        bool Resolve(XElement[] path, out XElement? parent)
        {
            parent = target;
            foreach (var step in path)
            {
                var matches = Select(parent, step);
                if (matches.Count > 1) return Reject("ambiguous-amend-target", step,
                    "Deferred ancestor interpretation requires an unambiguous target path.");
                parent = matches.SingleOrDefault();
                if (parent is null) break;
            }
            return true;
        }

        bool Apply(XElement node, XElement[] parentPath)
        {
            string operation = ReadOperation(node);
            if (node.Attribute("xpathfilter") is { } filter &&
                !Chummer5aLiteralAmendFilter.TryParse(filter.Value, out _))
                return Reject("unsupported-xpath", node, "Deferred ancestor interpretation does not implement XPath filters.");
            if (operation is not ("" or "RECURSE" or "REMOVE" or "REPLACE" or "APPEND" or "ADDNODE"))
                return Reject("unsupported-operation", node, "The operation is outside the deferred ancestor profile.");
            if (!Resolve(parentPath, out var parent)) return false;
            // ADDNODE appends under the resolved parent regardless of the number
            // of existing siblings. An ambiguous parent still fails in Resolve.
            bool appendSibling = operation == "ADDNODE" && !HasFilter(node)
                && ActiveSourceInputs.Value?.UsesLiteralAmendFilters == true;
            var matches = parent is null ? new List<XElement>() : Select(parent, node, appendSibling);
            if (matches.Count > 1 && !appendSibling) return Reject("ambiguous-amend-target", node,
                "Deferred ancestor interpretation requires an unambiguous target.");
            bool children = node.HasElements;
            if (operation == "" || operation == "RECURSE" && !children)
                operation = children ? "RECURSE" : matches.Count == 0 ? "APPEND" : "REPLACE";
            bool add = ParseBool(node.Attribute("addifnotfound")?.Value);
            using var observed = accounting?.Observe(parent ?? target, node, operation, matches);
            using var catalogObserved = ActiveCurrentCatalogTrace.Value?.ObserveNode(parent ?? target, node, operation, matches.Count);

            // Unlike APPEND, legacy ADDNODE never flushes deferred ancestors.
            if (operation == "ADDNODE")
            {
                if (parent is null) return true;
                parent.Add(StripAmendAttributes(new XElement(node)));
                return validateMutation?.Invoke() ?? true;
            }
            if (operation == "RECURSE" && (matches.Count != 0 || !add))
            {
                var frame = (Node: node, ParentPath: parentPath);
                bool defer = pending.Count != 0 || matches.Count == 0;
                if (defer) pending.Add(frame);
                try
                {
                    foreach (var child in node.Elements())
                        if (!Apply(child, [.. parentPath, node])) return false;
                    return true;
                }
                finally { if (defer) pending.Remove(frame); }
            }
            if (matches.SingleOrDefault() is { } candidate)
            {
                switch (operation)
                {
                    case "REMOVE": candidate.Remove(); break;
                    case "REPLACE": candidate.ReplaceWith(StripAmendAttributes(new XElement(node))); break;
                    case "APPEND":
                        if (children) candidate.Add(node.Nodes().Select(CloneCleanNode));
                        else candidate.Value += node.Value;
                        break;
                    default: return false;
                }
                return validateMutation?.Invoke() ?? true;
            }
            if (operation != "APPEND" && !(add && (operation is "RECURSE" or "REPLACE"))) return true;

            // A filtered leaf cannot cause ancestor creation in XmlManager. A
            // filtered *ancestor* can create an unreachable empty shell there;
            // that shape remains explicitly unsupported instead of claiming lossless import.
            if (pending.Count != 0 && !HasFilter(node))
            {
                if (pending.Any(frame => HasFilter(frame.Node)))
                    return Reject("missing-filtered-recursive-parent-unsupported", node,
                        "Filtered missing ancestors cannot be admitted as a lossless deferred insertion.");
                foreach (var frame in pending)
                {
                    if (!Resolve(frame.ParentPath, out var ancestorParent)) return false;
                    if (ancestorParent is null) continue;
                    ancestorParent.Add(StripAmendAttributes(new XElement(frame.Node.Name, frame.Node.Attributes())));
                    if (validateMutation is not null && !validateMutation()) return false;
                }
                pending.Clear();
            }
            if (!Resolve(parentPath, out parent)) return false;
            if (parent is null) return true;
            parent.Add(StripAmendAttributes(new XElement(node)));
            return validateMutation?.Invoke() ?? true;
        }

        foreach (var child in amendment.Elements())
            if (!Apply(child, [])) return false;
        return true;
    }

    private static bool TryApplyAmendmentNode(XElement targetParent, XElement amendment, Func<bool>? validateMutation = null,
        ProfileFileAccounting? accounting = null, bool currentSemantics = false)
    {
        string operation = ReadOperation(amendment);
        string? xpathFilter = amendment.Attribute("xpathfilter")?.Value;
        List<XElement> candidates = targetParent.Elements(amendment.Name).ToList();
        if (xpathFilter is not null && Chummer5aLiteralAmendFilter.TryParse(xpathFilter, out var literalFilter))
        {
            candidates = candidates.Where(literalFilter!.Matches).ToList();
        }
        else if (xpathFilter is not null)
        {
            try
            {
                candidates = candidates
                    .Where(candidate => (bool)candidate.XPathEvaluate($"boolean(self::*[{xpathFilter}])"))
                    .ToList();
            }
            catch (XPathException)
            {
                return false;
            }
        }
        else
        {
            XElement? id = amendment.Element("id");
            XElement? name = amendment.Element("name");
            if (id is not null)
            {
                candidates = candidates.Where(candidate =>
                    string.Equals(ReadValue(candidate, "id"), id.Value.Trim(), StringComparison.Ordinal)).ToList();
            }
            else if (name is not null
                     && (string.Equals(operation, "REMOVE", StringComparison.Ordinal)
                         || amendment.Elements().Any(child => child != name)))
            {
                candidates = candidates.Where(candidate =>
                    string.Equals(ReadValue(candidate, "name"), name.Value.Trim(), StringComparison.Ordinal)).ToList();
            }

            XElement[] extraIdentifiers = amendment.Elements()
                .Where(child => ParseBool(child.Attribute("isidnode")?.Value))
                .ToArray();
            if (extraIdentifiers.Length > 0)
            {
                candidates = candidates.Where(candidate => extraIdentifiers.All(identifier =>
                    string.Equals(
                        ReadValue(candidate, identifier.Name.LocalName),
                        identifier.Value.Trim(),
                        StringComparison.Ordinal))).ToList();
            }
        }

        bool hasElementChildren = amendment.Elements().Any();
        if (string.IsNullOrEmpty(operation) || currentSemantics && operation == "RECURSE" && !hasElementChildren)
        {
            operation = hasElementChildren ? "RECURSE" : candidates.Count == 0 ? "APPEND" : "REPLACE";
        }
        using var observed = accounting?.Observe(targetParent, amendment, operation, candidates);
        using var currentCatalogObserved = currentSemantics
            ? ActiveCurrentCatalogTrace.Value?.ObserveNode(targetParent, amendment, operation, candidates.Count) : null;
        using var nativeLifestyleObserved = ActiveNativeLifestyleTrace4017.Value?
            .Observe(targetParent, amendment, operation, candidates.Count);


        if (string.Equals(operation, "ADDNODE", StringComparison.Ordinal))
        {
            targetParent.Add(StripAmendAttributes(new XElement(amendment)));
            return validateMutation?.Invoke() ?? true;
        }


        if (candidates.Count == 0)
        {
            if (currentSemantics && operation == "REMOVE") return true;
            // Correct legacy behavior defers ancestor creation while evaluating
            // descendants. Until that representation exists, do not copy a
            // missing recursive subtree and accidentally create removed nodes.
            if (currentSemantics && operation == "RECURSE" && hasElementChildren
                && !ParseBool(amendment.Attribute("addifnotfound")?.Value)) return false;
            if (operation is "APPEND"
                || ParseBool(amendment.Attribute("addifnotfound")?.Value)
                || operation == "RECURSE")
            {
                targetParent.Add(StripAmendAttributes(new XElement(amendment)));
                return validateMutation?.Invoke() ?? true;
            }
            return operation == "REMOVE";
        }

        foreach (XElement candidate in candidates)
        {
            switch (operation)
            {
                case "REMOVE":
                    candidate.Remove();
                    break;
                case "REPLACE":
                    candidate.ReplaceWith(StripAmendAttributes(new XElement(amendment)));
                    break;
                case "APPEND":
                    if (hasElementChildren)
                    {
                        candidate.Add(amendment.Nodes().Select(CloneCleanNode));
                    }
                    else
                    {
                        candidate.Value += amendment.Value;
                    }
                    break;
                case "RECURSE":
                    if (!TryMergeAmendment(candidate, amendment, validateMutation, accounting, currentSemantics))
                    {
                        return false;
                    }
                    break;
                case "REGEXREPLACE":
                    string? pattern = amendment.Attribute("regexpattern")?.Value;
                    if (pattern is null)
                    {
                        candidate.ReplaceWith(StripAmendAttributes(new XElement(amendment)));
                        break;
                    }
                    try
                    {
                        candidate.Value = Regex.Replace(candidate.Value, pattern, amendment.Value);
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                    break;
                default:
                    return false;
            }
            // Observe each mutation before the next candidate or recursive operation can run.
            if (validateMutation is not null && !validateMutation()) return false;
        }

        return true;
    }

    private static XNode CloneCleanNode(XNode node)
        => node switch
        {
            XElement element => StripAmendAttributes(new XElement(element)),
            XCData cdata => new XCData(cdata.Value),
            XText text => new XText(text.Value),
            _ => new XText(string.Empty)
        };

    private static XElement StripAmendAttributes(XElement element)
    {
        foreach (XElement current in element.DescendantsAndSelf())
        {
            current.Attribute("isidnode")?.Remove();
            current.Attribute("xpathfilter")?.Remove();
            current.Attribute("amendoperation")?.Remove();
            current.Attribute("addifnotfound")?.Remove();
            current.Attribute("regexpattern")?.Remove();
        }
        return element;
    }

    private static string ReadOperation(XElement element)
        => element.Attribute("amendoperation")?.Value.Trim().ToUpperInvariant() ?? string.Empty;

    private static bool TryLoadEffectiveDocument(
        ContentOverlayCatalog catalog,
        string fileName,
        out XDocument? document)
    {
        try
        {
            string cacheKey = CreateSourceCacheKey("effective-document", fileName);
            if (ActiveSourceInputs.Value is { } cachedInputs)
            {
                if (cachedInputs.TryGetEffectiveDocument(cacheKey, out document))
                    return document?.Root is not null;
                return cachedInputs.TryBuildEffectiveDocument6236(catalog, fileName, cacheKey, out document);
            }

            return TryBuildEffectiveDocumentCore6236(catalog, fileName, TryLoadXml, out document);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Existence checks may capture a newly observed file before the XML
            // loader runs. Its snapshot keeps any observed drift sticky; report
            // the failed read through this Try API without reviving that input.
            document = null;
            return false;
        }
    }

    private delegate bool EffectiveXmlLoader6236(string path, out XDocument? document);

    // This builder must not mutate a loader's input: retained callers lend their
    // private raw snapshots. All observations and overlay ordering stay here;
    // only the snapshot owner may retain the result before returning a copy.
    private static bool TryBuildEffectiveDocumentCore6236(ContentOverlayCatalog catalog, string fileName,
        EffectiveXmlLoader6236 loadXml, out XDocument? document)
    {
        document = null;
        string basePath = Path.Combine(catalog.BaseDataPath, fileName);
        if (SourceFileExists(basePath) && !loadXml(basePath, out document))
        {
            return false;
        }

        foreach (ContentOverlayPack pack in catalog.Overlays
                     .Where(pack => pack.Enabled)
                     .OrderBy(pack => pack.Priority)
                     .ThenBy(pack => pack.Id, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(pack.DataPath) || !SourceDirectoryExists(pack.DataPath))
            {
                continue;
            }

            if (string.Equals(pack.Mode, ContentOverlayModes.ReplaceFile, StringComparison.Ordinal))
            {
                string replacementPath = Path.Combine(pack.DataPath, fileName);
                if (SourceFileExists(replacementPath) && !loadXml(replacementPath, out document))
                {
                    return false;
                }
                continue;
            }

            if (!string.Equals(pack.Mode, ContentOverlayModes.MergeCatalog, StringComparison.Ordinal))
            {
                return false;
            }

            foreach (string fragmentPath in EnumerateSourceFiles(pack.DataPath, "*.xml", SearchOption.TopDirectoryOnly)
                         .OrderBy(path => SourcePathOrderKey(path), StringComparer.Ordinal))
            {
                if (!string.Equals(ResolveCatalogTargetFileName(Path.GetFileName(fragmentPath)), fileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!loadXml(fragmentPath, out XDocument? fragment) || fragment?.Root is null)
                {
                    return false;
                }
                document = document?.Root is null
                    ? new XDocument(fragment)
                    : MergeCatalogDocument(document, fragment);
            }
        }

        if (document?.Root is null)
            return false;

        return true;
    }

    private static bool TryComputeEffectiveInputDigest(
        ContentOverlayCatalog catalog,
        string fileName,
        out string digest)
        => TryComputeEffectiveInputDigest(catalog, fileName, out digest, out _, requireKnownAbsence: false);

    private static bool TryComputeEffectiveInputDigest(
        ContentOverlayCatalog catalog,
        string fileName,
        out string digest,
        out bool inputsAbsent,
        bool requireKnownAbsence)
    {
        inputsAbsent = false;
        string cacheKey = CreateSourceCacheKey("effective-input-digest", fileName);
        if (ActiveSourceInputs.Value is { } cachedInputs
            && cachedInputs.TryGetDigest(cacheKey, out digest))
        {
            return true;
        }

        digest = string.Empty;
        try
        {
            var inputs = new List<(string AuthorityId, string Path)>();
            string basePath = Path.Combine(catalog.BaseDataPath, fileName);
            if (SourceFileExists(basePath))
                inputs.Add(("base", basePath));
            else if (requireKnownAbsence)
                RequireLivePathAbsent5836(basePath);

            foreach (ContentOverlayPack pack in catalog.Overlays
                         .Where(pack => pack.Enabled)
                         .OrderBy(pack => pack.Priority)
                         .ThenBy(pack => pack.Id, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(pack.DataPath))
                    continue;
                if (!SourceDirectoryExists(pack.DataPath))
                {
                    if (requireKnownAbsence) RequireLivePathAbsent5836(pack.DataPath);
                    continue;
                }

                if (string.Equals(pack.Mode, ContentOverlayModes.ReplaceFile, StringComparison.Ordinal))
                {
                    string replacementPath = Path.Combine(pack.DataPath, fileName);
                    if (SourceFileExists(replacementPath))
                        inputs.Add(($"overlay:{pack.Id}:replace", replacementPath));
                    else if (requireKnownAbsence)
                        RequireLivePathAbsent5836(replacementPath);
                    continue;
                }

                if (!string.Equals(pack.Mode, ContentOverlayModes.MergeCatalog, StringComparison.Ordinal))
                    return false;

                foreach (string fragmentPath in EnumerateSourceFiles(
                             pack.DataPath,
                             "*.xml",
                             SearchOption.TopDirectoryOnly).OrderBy(path => SourcePathOrderKey(path), StringComparer.Ordinal))
                {
                    if (string.Equals(
                            ResolveCatalogTargetFileName(Path.GetFileName(fragmentPath)),
                            fileName,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        inputs.Add(($"overlay:{pack.Id}:merge:{Path.GetFileName(fragmentPath)}", fragmentPath));
                    }
                }
            }

            if (inputs.Count == 0)
            {
                // Existence/inventory facts were observed, but there are no bytes
                // to digest. Policy and read failures leave inputsAbsent false.
                inputsAbsent = true;
                return false;
            }

            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach ((string authorityId, string path) in inputs)
            {
                AppendFramed(hash, Encoding.UTF8.GetBytes(authorityId));
                AppendFramed(hash, ReadSourceBytes(path));
            }

            digest = "sha256:" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            ActiveSourceInputs.Value?.SetDigest(cacheKey, digest);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryComputeRawBaseFileDigest(
        ContentOverlayCatalog catalog,
        string fileName,
        out string digest)
    {
        string cacheKey = CreateSourceCacheKey("raw-base-digest", fileName);
        if (ActiveSourceInputs.Value is { } cachedInputs
            && cachedInputs.TryGetDigest(cacheKey, out digest))
        {
            return true;
        }

        digest = string.Empty;
        try
        {
            string path = Path.Combine(catalog.BaseDataPath, fileName);
            if (!SourceFileExists(path))
            {
                return false;
            }
            digest = "sha256:" + Convert.ToHexString(SHA256.HashData(ReadSourceBytes(path))).ToLowerInvariant();
            ActiveSourceInputs.Value?.SetDigest(cacheKey, digest);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryComputeSelectedCustomDataInputsDigest(
        IReadOnlyList<CustomDirectory> directories,
        out string digest)
    {
        string cacheKey = CreateSourceCacheKey(
            "selected-custom-data-inputs-digest",
            "metatypes");
        if (ActiveSourceInputs.Value is { } cachedInputs
            && cachedInputs.TryGetDigest(cacheKey, out digest))
        {
            return true;
        }

        digest = string.Empty;
        try
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            AppendFramed(hash, Encoding.UTF8.GetBytes("selected-metatype-custom-data-inputs-v1"));
            foreach (CustomDirectory directory in directories)
            {
                AppendFramed(hash, Encoding.UTF8.GetBytes(directory.Name));
                AppendFramed(hash, Encoding.UTF8.GetBytes(directory.ManifestId?.ToString("D") ?? string.Empty));
                AppendFramed(hash, Encoding.UTF8.GetBytes(string.Join('.', directory.Version.Parts)));

                string manifestPath = Path.Combine(directory.Path, "manifest.xml");
                if (SourceFileExists(manifestPath))
                {
                    AppendFramed(hash, Encoding.UTF8.GetBytes("manifest.xml"));
                    AppendFramed(hash, ReadSourceBytes(manifestPath));
                }

                foreach (string path in EnumerateSourceFiles(directory.Path, "*.xml", SearchOption.AllDirectories)
                             .Where(path => IsLegacyCustomDataInputFor(path, "metatypes.xml"))
                             .OrderBy(path => SourcePathOrderKey(Path.GetRelativePath(directory.Path, path)), StringComparer.Ordinal))
                {
                    string relativePath = Path.GetRelativePath(directory.Path, path).Replace('\\', '/');
                    AppendFramed(hash, Encoding.UTF8.GetBytes(relativePath));
                    AppendFramed(hash, ReadSourceBytes(path));
                }
            }
            digest = "sha256:" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            ActiveSourceInputs.Value?.SetDigest(cacheKey, digest);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryComputeSelectedCustomDataInputsDigestFor(
        IReadOnlyList<CustomDirectory> directories,
        string targetFileName,
        out string digest)
    {
        string cacheKey = CreateSourceCacheKey(
            "selected-custom-data-inputs-digest",
            targetFileName);
        if (ActiveSourceInputs.Value is { } cachedInputs
            && cachedInputs.TryGetDigest(cacheKey, out digest))
        {
            return true;
        }

        digest = string.Empty;
        if (string.IsNullOrWhiteSpace(targetFileName)
            || !string.Equals(targetFileName, Path.GetFileName(targetFileName), StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            AppendFramed(hash, Encoding.UTF8.GetBytes("selected-custom-data-inputs-for-v1"));
            AppendFramed(hash, Encoding.UTF8.GetBytes(targetFileName));
            foreach (CustomDirectory directory in directories)
            {
                AppendFramed(hash, Encoding.UTF8.GetBytes(directory.Name));
                AppendFramed(hash, Encoding.UTF8.GetBytes(
                    directory.ManifestId?.ToString("D") ?? string.Empty));
                AppendFramed(hash, Encoding.UTF8.GetBytes(string.Join('.', directory.Version.Parts)));

                string manifestPath = Path.Combine(directory.Path, "manifest.xml");
                if (SourceFileExists(manifestPath))
                {
                    AppendFramed(hash, Encoding.UTF8.GetBytes("manifest.xml"));
                    AppendFramed(hash, ReadSourceBytes(manifestPath));
                }

                foreach (string path in EnumerateSourceFiles(
                             directory.Path,
                             "*.xml",
                             SearchOption.AllDirectories)
                         .Where(path => IsLegacyCustomDataInputFor(path, targetFileName))
                         .OrderBy(
                             path => Path.GetRelativePath(directory.Path, path),
                             StringComparer.Ordinal))
                {
                    string relativePath = Path.GetRelativePath(directory.Path, path).Replace('\\', '/');
                    AppendFramed(hash, Encoding.UTF8.GetBytes(relativePath));
                    AppendFramed(hash, ReadSourceBytes(path));
                }
            }
            digest = "sha256:" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            ActiveSourceInputs.Value?.SetDigest(cacheKey, digest);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryComputeSelectedPriorityCustomDataInputsDigest(
        IReadOnlyList<CustomDirectory> directories,
        out string digest)
    {
        string cacheKey = CreateSourceCacheKey(
            "selected-priority-custom-data-inputs-digest",
            "priorities.xml");
        if (ActiveSourceInputs.Value is { } cachedInputs
            && cachedInputs.TryGetDigest(cacheKey, out digest))
        {
            return true;
        }

        digest = string.Empty;
        try
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            AppendFramed(hash, Encoding.UTF8.GetBytes("selected-priority-custom-data-inputs-v1"));
            foreach (CustomDirectory directory in directories)
            {
                AppendFramed(hash, Encoding.UTF8.GetBytes(directory.Name));
                AppendFramed(hash, Encoding.UTF8.GetBytes(
                    directory.ManifestId?.ToString("D") ?? string.Empty));
                AppendFramed(hash, Encoding.UTF8.GetBytes(
                    string.Join('.', directory.Version.Parts)));

                string manifestPath = Path.Combine(directory.Path, "manifest.xml");
                if (SourceFileExists(manifestPath))
                {
                    AppendFramed(hash, Encoding.UTF8.GetBytes("manifest.xml"));
                    AppendFramed(hash, ReadSourceBytes(manifestPath));
                }

                foreach (string path in EnumerateSourceFiles(
                             directory.Path,
                             "*.xml",
                             SearchOption.AllDirectories)
                         .Where(path => IsLegacyCustomDataInputFor(path, "priorities.xml"))
                         .OrderBy(
                             path => Path.GetRelativePath(directory.Path, path),
                             StringComparer.Ordinal))
                {
                    string relativePath = Path.GetRelativePath(directory.Path, path)
                        .Replace('\\', '/');
                    AppendFramed(hash, Encoding.UTF8.GetBytes(relativePath));
                    AppendFramed(hash, ReadSourceBytes(path));
                }
            }

            digest = "sha256:" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            ActiveSourceInputs.Value?.SetDigest(cacheKey, digest);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryHasSelectedCustomDataInputFor(
        IReadOnlyList<CustomDirectory> directories,
        string targetFileName,
        out bool hasInput)
    {
        hasInput = false;
        try
        {
            foreach (CustomDirectory directory in directories)
            {
                if (EnumerateSourceFiles(directory.Path, "*.xml", SearchOption.AllDirectories)
                    .Any(path => IsLegacyCustomDataInputFor(path, targetFileName)))
                {
                    hasInput = true;
                    return true;
                }
            }
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryLoadCreationPriorityDocument(
        ContentOverlayCatalog catalog,
        IReadOnlyList<CustomDirectory> directories,
        out XDocument? document,
        out bool customDataUnsupported,
        out string[] sourceAnchors)
    {
        customDataUnsupported = false;
        sourceAnchors = [];
        if (!TryLoadEffectiveDocument(catalog, "priorities.xml", out document)
            || document?.Root is null)
        {
            return false;
        }

        if (!TryResolveCreationPriorityCustomSources(directories, out CreationPriorityCustomSource[] sources))
            return false;
        try
        {
            foreach (CreationPriorityCustomSource source in sources)
            {
                if (!Path.GetFileName(source.Path).StartsWith("amend_", StringComparison.OrdinalIgnoreCase)
                    || !TryApplyCreationPriorityWeightAmendment(document, source.Path))
                    customDataUnsupported = true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            return false;
        }
        sourceAnchors = sources.Select(source => source.SourceAnchorId).ToArray();
        return true;
    }

    private sealed record CreationPriorityCustomSource(string Path, string SourceAnchorId);

    private static bool TryResolveCreationPriorityCustomSources(
        IReadOnlyList<CustomDirectory> directories, out CreationPriorityCustomSource[] sources)
    {
        sources = [];
        var resolved = new List<CreationPriorityCustomSource>();
        try
        {
            foreach (CustomDirectory directory in directories)
            {
                foreach (string path in EnumerateSourceFiles(
                             directory.Path,
                             "*.xml",
                             SearchOption.AllDirectories)
                         .Where(path => IsLegacyCustomDataInputFor(path, "priorities.xml"))
                         .OrderBy(
                             path => Path.GetRelativePath(directory.Path, path),
                             StringComparer.Ordinal))
                {
                    string relativePath = Path.GetRelativePath(directory.Path, path)
                        .Replace('\\', '/');
                    resolved.Add(new(path, $"customdata:{directory.Name}:{relativePath}"));
                }
            }
        }
        catch (Exception exception) when (exception is IOException
                                          or UnauthorizedAccessException
                                          or XmlException)
        {
            return false;
        }

        sources = resolved.ToArray();
        return true;
    }

    private static bool TryApplyCreationPriorityWeightAmendment(
        XDocument target,
        string amendmentPath)
    {
        if (!TryLoadXml(amendmentPath, out XDocument? amendment)
            || target.Root is null
            || amendment?.Root is null
            || amendment.Root.Name.NamespaceName.Length != 0
            || !string.Equals(amendment.Root.Name.LocalName, "chummer", StringComparison.Ordinal)
            || amendment.Root.HasAttributes)
        {
            return false;
        }

        XElement[] containers = amendment.Root.Elements().ToArray();
        if (containers.Length != 1
            || containers[0].Name.NamespaceName.Length != 0
            || !string.Equals(
                containers[0].Name.LocalName,
                "priortysumtotenvalues",
                StringComparison.Ordinal)
            || containers[0].HasAttributes)
        {
            return false;
        }

        var replacements = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (XElement value in containers[0].Elements())
        {
            string rank = value.Name.LocalName;
            if (value.Name.NamespaceName.Length != 0
                || rank.Length != 1
                || rank[0] is < 'A' or > 'Z'
                || value.HasAttributes
                || value.HasElements
                || !string.Equals(value.Value, value.Value.Trim(), StringComparison.Ordinal)
                || !int.TryParse(
                    value.Value,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int parsed)
                || parsed < 0
                || !replacements.TryAdd(rank, parsed))
            {
                return false;
            }
        }
        if (replacements.Count == 0)
            return false;

        XElement[] targetContainers = target.Root.Elements("priortysumtotenvalues")
            .Take(2)
            .ToArray();
        if (targetContainers.Length > 1
            || targetContainers.Any(container => container.HasAttributes))
        {
            return false;
        }

        XElement targetContainer;
        if (targetContainers.Length == 0)
        {
            targetContainer = new XElement("priortysumtotenvalues");
            XElement? priorities = target.Root.Element("priorities");
            if (priorities is null)
                target.Root.Add(targetContainer);
            else
                priorities.AddBeforeSelf(targetContainer);
        }
        else
        {
            targetContainer = targetContainers[0];
        }

        foreach ((string rank, int parsed) in replacements)
        {
            XElement[] existing = targetContainer.Elements(rank).Take(2).ToArray();
            if (existing.Length > 1
                || existing.Any(element => element.HasAttributes || element.HasElements))
            {
                return false;
            }
            if (existing.Length == 0)
                targetContainer.Add(new XElement(rank, parsed.ToString(CultureInfo.InvariantCulture)));
            else
                existing[0].Value = parsed.ToString(CultureInfo.InvariantCulture);
        }
        return true;
    }

    private static bool TryHasEnabledOverlayInput(
        ContentOverlayCatalog catalog,
        string fileName,
        out bool hasInput)
    {
        hasInput = false;
        try
        {
            foreach (ContentOverlayPack pack in catalog.Overlays.Where(pack => pack.Enabled))
            {
                if (string.IsNullOrWhiteSpace(pack.DataPath) || !SourceDirectoryExists(pack.DataPath))
                {
                    continue;
                }
                if (string.Equals(pack.Mode, ContentOverlayModes.ReplaceFile, StringComparison.Ordinal))
                {
                    if (SourceFileExists(Path.Combine(pack.DataPath, fileName)))
                    {
                        hasInput = true;
                        return true;
                    }
                    continue;
                }
                if (!string.Equals(pack.Mode, ContentOverlayModes.MergeCatalog, StringComparison.Ordinal))
                {
                    return false;
                }
                if (EnumerateSourceFiles(pack.DataPath, "*.xml", SearchOption.TopDirectoryOnly).Any(path =>
                        string.Equals(
                            ResolveCatalogTargetFileName(Path.GetFileName(path)),
                            fileName,
                            StringComparison.OrdinalIgnoreCase)))
                {
                    hasInput = true;
                    return true;
                }
            }
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsLegacyCustomDataInputFor(string path, string targetFileName)
    {
        string fileName = Path.GetFileName(path);
        return (fileName.StartsWith("override_", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("custom_", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("amend_", StringComparison.OrdinalIgnoreCase))
            && fileName.EndsWith($"_{targetFileName}", StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeMetatypeAuthorityDigest(
        string rawMetatypesXmlDigest,
        string effectiveMetatypesInputsDigest,
        string rawProfileInputsDigest,
        string selectedCustomDataInputsDigest,
        string settingsProfileId,
        int? metatypeKarmaMultiplier,
        int? minimumInitiativeDice,
        bool? droneMods,
        IReadOnlyList<string> enabledSourcebooks)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string[] authorityInputs =
        [
            CharacterCreationMetatypeCatalogSchemas.CatalogV1,
            rawMetatypesXmlDigest,
            effectiveMetatypesInputsDigest,
            rawProfileInputsDigest,
            selectedCustomDataInputsDigest,
            settingsProfileId.Trim(),
            metatypeKarmaMultiplier?.ToString(CultureInfo.InvariantCulture) ?? "missing",
            minimumInitiativeDice?.ToString(CultureInfo.InvariantCulture) ?? "missing",
            droneMods?.ToString(CultureInfo.InvariantCulture) ?? "missing",
            .. enabledSourcebooks
        ];
        foreach (string value in authorityInputs)
        {
            AppendFramed(hash, Encoding.UTF8.GetBytes(value));
        }
        return "sha256:" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static string BindSelectedProfile(string rawInputsDigest, string settingsProfileId)
        => CharacterCreationBootstrapProfiles.BindSettingsInputsDigest(rawInputsDigest, settingsProfileId);

    private static void AppendFramed(IncrementalHash hash, byte[] bytes)
    {
        Span<byte> length = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(length, bytes.LongLength);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    private static string ResolveCatalogTargetFileName(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        int markerIndex = stem.IndexOf('.');
        string canonicalStem = markerIndex >= 0 ? stem[..markerIndex] : stem;
        return string.IsNullOrWhiteSpace(canonicalStem) ? string.Empty : $"{canonicalStem}.xml";
    }

    private static XDocument MergeCatalogDocument(XDocument baseDocument, XDocument fragmentDocument)
    {
        XElement mergedRoot = baseDocument.Root is null ? new XElement("chummer") : new XElement(baseDocument.Root);
        if (fragmentDocument.Root is XElement fragmentRoot)
        {
            foreach (XElement fragmentChild in fragmentRoot.Elements())
            {
                XElement? targetChild = mergedRoot.Elements(fragmentChild.Name).FirstOrDefault();
                if (targetChild is null)
                {
                    mergedRoot.Add(new XElement(fragmentChild));
                    continue;
                }

                if (!fragmentChild.Elements().Any())
                {
                    targetChild.ReplaceWith(new XElement(fragmentChild));
                    continue;
                }

                foreach (XElement fragmentEntry in fragmentChild.Elements())
                {
                    string? key = TryResolveMergeKey(fragmentEntry);
                    XElement? existing = key is null
                        ? targetChild.Elements(fragmentEntry.Name).FirstOrDefault(candidate => XNode.DeepEquals(candidate, fragmentEntry))
                        : targetChild.Elements(fragmentEntry.Name).FirstOrDefault(candidate =>
                            string.Equals(TryResolveMergeKey(candidate), key, StringComparison.Ordinal));
                    if (existing is null)
                    {
                        targetChild.Add(new XElement(fragmentEntry));
                    }
                    else if (!XNode.DeepEquals(existing, fragmentEntry))
                    {
                        existing.ReplaceWith(new XElement(fragmentEntry));
                    }
                }
            }
        }

        return baseDocument.Declaration is null
            ? new XDocument(mergedRoot)
            : new XDocument(baseDocument.Declaration, mergedRoot);
    }

    private static string? TryResolveMergeKey(XElement element)
    {
        static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        string? id = Normalize(element.Element("id")?.Value) ?? Normalize(element.Attribute("id")?.Value);
        if (id is not null)
        {
            return $"id:{id}";
        }
        string? key = Normalize(element.Element("key")?.Value) ?? Normalize(element.Attribute("key")?.Value);
        if (key is not null)
        {
            return $"key:{key}";
        }
        string? name = Normalize(element.Element("name")?.Value) ?? Normalize(element.Attribute("name")?.Value);
        if (name is not null)
        {
            return $"name:{name}";
        }
        if (element.Elements().Any())
        {
            return null;
        }
        string? value = Normalize(element.Value);
        return value is null ? null : $"value:{value}";
    }

    private static bool TryLoadXml(string path, out XDocument? document)
    {
        if (ActiveSourceInputs.Value is { } sourceInputs)
            return sourceInputs.TryLoadXml(path, out document);

        document = null;
        try
        {
            XmlReaderSettings settings = new()
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using XmlReader reader = XmlReader.Create(path, settings);
            document = XDocument.Load(reader, LoadOptions.None);
            return document.Root is not null;
        }
        catch (Exception exception) when (exception is IOException
                                          or UnauthorizedAccessException
                                          or XmlException)
        {
            return false;
        }
    }

    private static byte[] ReadSourceBytes(string path)
        => ActiveSourceInputs.Value?.ReadAllBytes(path) ?? File.ReadAllBytes(path);

    private static bool SourceFileExists(string path)
        => ActiveSourceInputs.Value?.FileExists(path) ?? File.Exists(path);

    private static bool SourceDirectoryExists(string path)
        => ActiveSourceInputs.Value?.DirectoryExists(path) ?? Directory.Exists(path);

    private static string CreateSourceCacheKey(string kind, string identity)
        => ActiveSourceInputs.Value?.CreateCacheKey(kind, identity)
           ?? $"{kind}|{identity}";

    private static string[] EnumerateSourceFiles(
        string directory,
        string searchPattern,
        SearchOption searchOption)
        => ActiveSourceInputs.Value?.EnumerateFiles(directory, searchPattern, searchOption)
           ?? Directory.EnumerateFiles(directory, searchPattern, searchOption).ToArray();

    private static string[] EnumerateSourceDirectories(
        string directory,
        string searchPattern,
        SearchOption searchOption)
        => ActiveSourceInputs.Value?.EnumerateDirectories(directory, searchPattern, searchOption)
           ?? (Directory.Exists(directory)
               ? Directory.EnumerateDirectories(directory, searchPattern, searchOption).ToArray()
               : []);

    private static string ReadValue(XElement? parent, XName name)
        => parent?.Element(name)?.Value.Trim() ?? string.Empty;

    private static bool ParseBool(string? value)
        => string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value?.Trim(), "yes", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value?.Trim(), "1", StringComparison.Ordinal);
}
