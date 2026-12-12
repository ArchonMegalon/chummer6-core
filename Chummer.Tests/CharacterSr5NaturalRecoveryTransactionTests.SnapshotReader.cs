using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;

namespace Chummer.Tests;

// Historical fixture snapshots use the default writer. Read the stored state explicitly
// because WorkspaceDocument has multiple construction paths.
internal sealed class WorkspaceSnapshotTestReader : JsonConverter<WorkspaceDocument>
{
    private static readonly JsonSerializerOptions SnapshotOptions = new()
    {
        Converters = { new WorkspaceSnapshotTestReader() }
    };

    internal static WorkspaceStoredDocument ReadSnapshot(string json) =>
        JsonSerializer.Deserialize<WorkspaceStoredDocument>(json, SnapshotOptions)
        ?? throw new JsonException("Missing workspace snapshot.");

    public override WorkspaceDocument Read(ref Utf8JsonReader reader, Type typeToConvert,
        JsonSerializerOptions options)
    {
        using var json = JsonDocument.ParseValue(ref reader);
        var root = json.RootElement;
        var state = root.GetProperty("State");
        return new(new WorkspaceDocumentState(state.GetProperty("RulesetId").GetString()!,
            state.GetProperty("SchemaVersion").GetInt32(), state.GetProperty("PayloadKind").GetString()!,
            state.GetProperty("Payload").GetString()!)
        {
            AuxiliaryState = state.GetProperty("AuxiliaryState").Deserialize<WorkspaceDocumentAuxiliaryState>(options)!
        }, (WorkspaceDocumentFormat)root.GetProperty("Format").GetInt32());
    }

    public override void Write(Utf8JsonWriter writer, WorkspaceDocument value, JsonSerializerOptions options)
        => throw new NotSupportedException("Use the default writer to verify the production wire policy.");
}
