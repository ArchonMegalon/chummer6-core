using System.Xml.Linq;
using Chummer.Application.BuildLab;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Api;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;

namespace Chummer.Rulesets.Sr6;

public sealed class Sr6WorkspaceCodec : IRulesetWorkspaceCodec
{
    public const int SchemaVersion = 1;
    public const string Sr6PayloadKind = "sr6/chum6-xml";
    private static readonly HashSet<string> SharedSectionIds = new(StringComparer.Ordinal)
    {
        "profile",
        "progress",
        "karmasummary",
        "conditionmonitor",
        "rules",
        "build",
        "movement",
        "awakening",
        "skills",
        "attributes",
        "attributedetails",
        "limitmodifiers",
        "inventory",
        "gear",
        "weapons",
        "weaponaccessories",
        "armors",
        "armormods",
        "cyberwares",
        "vehicles",
        "vehiclemods",
        "gearlocations",
        "armorlocations",
        "weaponlocations",
        "vehiclelocations",
        "drugs",
        "spells",
        "powers",
        "complexforms",
        "spirits",
        "sprites",
        "foci",
        "aiprograms",
        "martialarts",
        "metamagics",
        "arts",
        "initiationgrades",
        "critterpowers",
        "mentorspirits",
        "qualities",
        "contacts",
        "relationships",
        "enemies",
        "pets",
        "lifestyles",
        "sources",
        "expenses",
        "calendar",
        "improvements",
        "customdatadirectorynames",
        "spelldefense"
    };

    private readonly ICharacterFileQueries _characterFileQueries;
    private readonly ICharacterSectionQueries _sectionQueries;
    private readonly ICharacterMetadataCommands _metadataCommands;

    public Sr6WorkspaceCodec(
        ICharacterFileQueries characterFileQueries,
        ICharacterSectionQueries sectionQueries,
        ICharacterMetadataCommands metadataCommands)
    {
        _characterFileQueries = characterFileQueries;
        _sectionQueries = sectionQueries;
        _metadataCommands = metadataCommands;
    }

    public string RulesetId => RulesetDefaults.Sr6;

    int IRulesetWorkspaceCodec.SchemaVersion => SchemaVersion;

    public string PayloadKind => Sr6PayloadKind;

    public WorkspacePayloadEnvelope WrapImport(string rulesetId, WorkspaceImportDocument document)
    {
        string normalizedRulesetId = RulesetDefaults.NormalizeRequired(rulesetId);
        string xml = ToXmlContent(document.Content, document.Format);
        return new WorkspacePayloadEnvelope(
            RulesetId: normalizedRulesetId,
            SchemaVersion: SchemaVersion,
            PayloadKind: PayloadKind,
            Payload: xml);
    }

    public CharacterFileSummary ParseSummary(WorkspacePayloadEnvelope envelope)
        => _characterFileQueries.ParseSummary(new CharacterDocument(ToXmlContent(envelope.Payload, WorkspaceDocumentFormat.NativeXml)));

    public object ParseSection(string sectionId, WorkspacePayloadEnvelope envelope)
    {
        string xml = ToXmlContent(envelope.Payload, WorkspaceDocumentFormat.NativeXml);
        string normalizedSectionId = NormalizeSectionId(sectionId);
        if (normalizedSectionId == "sheetderived")
        {
            if (envelope.PayloadKind == "workspace")
            {
                try
                {
                    envelope = RequireProjectionEnvelope(envelope);
                }
                catch (System.Xml.XmlException)
                {
                    return Sr6SheetDerivedSection.Unavailable("sr6_sheet_envelope_mismatch");
                }
            }
            return Sr6SheetDerivedProjection.Parse(envelope);
        }
        RequireProjectionEnvelope(envelope);
        CharacterDocument document = new(xml) { ProjectionRulesetId = RulesetId };

        return normalizedSectionId switch
        {
            "spelldefense" => Sr6SpellDefenseProjection.Parse(document),
            "build-lab" => BuildLabWorkspaceProjectionFactory.Create(
                profile: ParseRequiredSection<CharacterProfileSection>("profile", document),
                progress: ParseProgress(document),
                rules: ParseRequiredSection<CharacterRulesSection>("rules", document),
                build: ParseRequiredSection<CharacterBuildSection>("build", document),
                skills: ParseRequiredSection<CharacterSkillsSection>("skills", document),
                awakening: ParseRequiredSection<CharacterAwakeningSection>("awakening", document),
                rulesetId: RulesetDefaults.Sr6),
            _ => SharedSectionIds.Contains(normalizedSectionId)
                ? ParseSharedSection(normalizedSectionId, document)
                : CreateFallbackSection(sectionId)
        };
    }

    public CharacterValidationResult Validate(WorkspacePayloadEnvelope envelope)
    {
        CharacterDocument document = new(ToXmlContent(envelope.Payload, WorkspaceDocumentFormat.NativeXml));
        CharacterValidationResult result = _characterFileQueries.Validate(document);
        if (!result.IsValid)
            return result;

        XElement root = XDocument.Parse(document.Content).Root!;
        foreach (string field in ProgressFields)
        {
            if (root.Element(field) is { } node && !WorkspaceDecimal.TryParseExact(node.Value, out _))
                return new CharacterValidationResult(false, [.. result.Issues, new CharacterValidationIssue(
                    Severity: "Error",
                    Code: "InvalidProgressDecimal",
                    Message: $"SR6 field '{field}' must be an exactly representable invariant decimal number.",
                    Path: $"/character/{field}")]);
        }
        decimal karma = ReadProgressDecimal(root, "karma");
        if (karma != decimal.Truncate(karma) || karma < int.MinValue || karma > int.MaxValue)
        {
            return new CharacterValidationResult(false, [.. result.Issues, new CharacterValidationIssue(
                Severity: "Error",
                Code: "UnsupportedKarma",
                Message: "SR6 karma must be a whole number in the supported 32-bit range; fractional karma is not supported.",
                Path: "/character/karma")]);
        }

        return result;
    }

    public WorkspacePayloadEnvelope UpdateMetadata(WorkspacePayloadEnvelope envelope, UpdateWorkspaceMetadata command)
    {
        string normalizedXml = EnsureMetadataContractFields(ToXmlContent(envelope.Payload, WorkspaceDocumentFormat.NativeXml));
        UpdateCharacterMetadataResult result = _metadataCommands.UpdateMetadata(new UpdateCharacterMetadataCommand(
            Document: new CharacterDocument(normalizedXml),
            Update: new CharacterMetadataUpdate(
                Name: command.Name?.Trim() ?? string.Empty,
                Alias: command.Alias?.Trim() ?? string.Empty,
                Notes: command.Notes?.Trim() ?? string.Empty)
            {
                GameNotes = command.GameNotes?.Trim(),
                GroupNotes = command.GroupNotes?.Trim()
            }));

        return envelope with
        {
            SchemaVersion = envelope.SchemaVersion > 0 ? envelope.SchemaVersion : SchemaVersion,
            PayloadKind = string.IsNullOrWhiteSpace(envelope.PayloadKind) ? PayloadKind : envelope.PayloadKind,
            Payload = result.UpdatedDocument.Content
        };
    }

    public WorkspaceDownloadReceipt BuildDownload(
        CharacterWorkspaceId id,
        WorkspacePayloadEnvelope envelope,
        WorkspaceDocumentFormat format)
    {
        if (format == WorkspaceDocumentFormat.Json)
        {
            // Older HLO imports persisted XML with the source JSON label. This
            // recovery applies only to proven canonical SR6 XML, never raw JSON.
            const string error = "Legacy JSON-labelled workspace is not canonical SR6 XML.";
            if (envelope.RulesetId != RulesetId || envelope.SchemaVersion != SchemaVersion
                || envelope.PayloadKind != PayloadKind)
                throw new InvalidOperationException(error);

            try
            {
                if (WorkspaceRulesetDetection.ReadCharacterXmlMetadata(
                        envelope.Payload, 64 * 1024 * 1024).RulesetId != RulesetId
                    || !Validate(envelope).IsValid)
                    throw new InvalidOperationException(error);
            }
            catch (System.Xml.XmlException exception)
            {
                throw new InvalidOperationException(error, exception);
            }

            format = WorkspaceDocumentFormat.NativeXml;
        }

        RequireProjectionEnvelope(envelope);
        string xml = ToXmlContent(envelope.Payload, format);
        byte[] contentBytes = NativeWorkspaceXml.EncodeForDownload(xml);
        string contentBase64 = Convert.ToBase64String(contentBytes);
        string fileName = format switch
        {
            WorkspaceDocumentFormat.NativeXml => $"{id.Value}.chum6",
            _ => throw new InvalidOperationException($"Workspace format '{format}' is not supported.")
        };

        return new WorkspaceDownloadReceipt(
            Id: id,
            Format: format,
            ContentBase64: contentBase64,
            FileName: fileName,
            DocumentLength: xml.Length,
            RulesetId: RulesetDefaults.NormalizeOptional(envelope.RulesetId) ?? RulesetDefaults.Sr6);
    }

    public DataExportBundle BuildExportBundle(WorkspacePayloadEnvelope envelope)
    {
        // Historical callers use missing sections to report unavailable
        // projections. Do not mix a different edition's sections into a bundle.
        // Workspace output also validates stored data before attaching native XML.
        var summary = ParseSummary(envelope);
        try
        {
            envelope = RequireProjectionEnvelope(envelope);
        }
        catch (System.Xml.XmlException)
        {
            return new DataExportBundle(summary, null, null, null, null, null, null, null);
        }
        var document = new CharacterDocument(ToXmlContent(envelope.Payload, WorkspaceDocumentFormat.NativeXml))
        {
            ProjectionRulesetId = RulesetId
        };

        return new DataExportBundle(
            Summary: summary,
            Profile: TryParseExportSection<CharacterProfileSection>("profile", document),
            Progress: TryParseExportSection<CharacterProgressSection>("progress", document),
            Attributes: TryParseExportSection<CharacterAttributesSection>("attributes", document),
            Skills: TryParseExportSection<CharacterSkillsSection>("skills", document),
            Inventory: TryParseExportSection<CharacterInventorySection>("inventory", document),
            Qualities: TryParseExportSection<CharacterQualitiesSection>("qualities", document),
            Contacts: TryParseExportSection<CharacterContactsSection>("contacts", document),
            Lifestyles: TryParseExportSection<CharacterLifestylesSection>("lifestyles", document))
        {
            Weapons = TryParseExportSection<CharacterWeaponsSection>("weapons", document),
            Armors = TryParseExportSection<CharacterArmorsSection>("armors", document),
            Sr6Derived = Sr6SheetDerivedProjection.Parse(envelope)
        };
    }

    private WorkspacePayloadEnvelope RequireProjectionEnvelope(WorkspacePayloadEnvelope envelope)
    {
        bool legacy = envelope.PayloadKind == "workspace";
        if (RulesetDefaults.NormalizeOptional(envelope.RulesetId) != RulesetId
            || envelope.SchemaVersion != SchemaVersion
            || !legacy && envelope.PayloadKind != PayloadKind)
            throw new System.Xml.XmlException("The workspace envelope conflicts with the SR6 codec.");
        var character = Sr6SheetDerivedProjection.ReadRoot(envelope.Payload);
        string? edition = CharacterXmlEditionResolver.Resolve(character, allowEmptyEdition: !legacy);
        if (legacy ? edition != RulesetId : edition is not null && edition != RulesetId)
            throw new System.Xml.XmlException("Character edition conflicts with the SR6 codec.");
        // This is a read/output adapter, not an import or persisted-state upgrade.
        return legacy ? envelope with { PayloadKind = PayloadKind } : envelope;
    }

    private object ParseSharedSection(string sectionId, CharacterDocument document)
        => sectionId is "progress" or "karmasummary"
            ? ParseProgress(document)
            : _sectionQueries.ParseSection(sectionId, document);

    private TSection? TryParseExportSection<TSection>(string sectionId, CharacterDocument document)
        where TSection : class
    {
        try
        {
            return ParseSharedSection(sectionId, document) as TSection;
        }
        catch
        {
            return null;
        }
    }

    private CharacterProgressSection ParseProgress(CharacterDocument document)
    {
        CharacterProgressSection progress = ParseRequiredSection<CharacterProgressSection>("progress", document);
        XElement root = XDocument.Parse(document.Content).Root!;
        // The shared legacy projection reads decimals in the current culture.
        // SR6 native XML has invariant numeric text, including older HLO imports.
        return progress with
        {
            Karma = ReadProgressDecimal(root, "karma"),
            Nuyen = ReadProgressDecimal(root, "nuyen"),
            StartingNuyen = ReadProgressDecimal(root, "startingnuyen"),
            TotalEssence = ReadProgressDecimal(root, "totaless")
        };
    }

    private static readonly string[] ProgressFields = ["karma", "nuyen", "startingnuyen", "totaless"];

    private static decimal ReadProgressDecimal(XElement root, string field)
    {
        string? value = root.Element(field)?.Value;
        if (value is null)
            return 0m;
        if (!WorkspaceDecimal.TryParseExact(value, out decimal parsed))
            throw new System.Xml.XmlException($"SR6 node '/character/{field}' must be an invariant decimal number.");
        return parsed;
    }

    private TSection ParseRequiredSection<TSection>(string sectionId, CharacterDocument document)
        where TSection : class
        => _sectionQueries.ParseSection(sectionId, document) as TSection
           ?? throw new InvalidOperationException($"SR6 section '{sectionId}' did not project '{typeof(TSection).Name}'.");

    private static Dictionary<string, object?> CreateFallbackSection(string sectionId)
        => new(StringComparer.Ordinal)
        {
            ["sectionId"] = sectionId,
            ["rulesetId"] = RulesetDefaults.Sr6
        };

    private static string NormalizeSectionId(string? sectionId)
        => (sectionId ?? string.Empty).Trim().ToLowerInvariant();

    private static string EnsureMetadataContractFields(string xml)
    {
        XDocument document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        XElement root = document.Root
            ?? throw new InvalidOperationException("Root node must be <character>.");
        if (!string.Equals(root.Name.LocalName, "character", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Root node must be <character>.");
        }

        EnsureElement(root, "name", string.Empty);
        EnsureElement(root, "alias", string.Empty);
        // A pending SR6 draft deliberately has no metatype yet. Creating an empty
        // node during an ordinary rename would make that saved draft fail the
        // next validation/reopen. Never guess Human or repair an invalid empty
        // metatype into an admitted pending state.
        bool pendingSelection = root.Elements("gameedition").Count() == 1
            && root.Element("gameedition")?.Value == "SR6"
            && root.Elements("buildmethod").Count() == 1
            && Sr6CharacterCreationBuildMethods.IsKnown(root.Element("buildmethod")?.Value)
            && root.Elements("created").Count() == 1
            && bool.TryParse(root.Element("created")?.Value, out bool created)
            && !created;
        if (!pendingSelection || root.Element("metatype") is not null)
            EnsureElement(root, "metatype", string.Empty);
        EnsureElement(root, "buildmethod", string.Empty);
        EnsureElement(root, "createdversion", string.Empty);
        EnsureElement(root, "appversion", string.Empty);
        EnsureElement(root, "karma", "0");
        EnsureElement(root, "nuyen", "0");
        EnsureElement(root, "created", "False");

        return document.ToString(SaveOptions.DisableFormatting);
    }

    private static void EnsureElement(XElement root, string name, string fallbackValue)
    {
        XElement? element = root.Element(name);
        if (element is null)
        {
            root.Add(new XElement(name, fallbackValue));
            return;
        }

        if (string.IsNullOrWhiteSpace(element.Value))
        {
            element.Value = fallbackValue;
        }
    }

    private static string ToXmlContent(string content, WorkspaceDocumentFormat format)
    {
        if (format == WorkspaceDocumentFormat.Json)
        {
            return HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(content, "workspace-import.json");
        }

        if (format != WorkspaceDocumentFormat.NativeXml)
        {
            throw new InvalidOperationException($"Workspace format '{format}' is not supported.");
        }

        if (!string.IsNullOrEmpty(content) && content[0] == '\uFEFF')
        {
            return content[1..];
        }

        return content;
    }
}
