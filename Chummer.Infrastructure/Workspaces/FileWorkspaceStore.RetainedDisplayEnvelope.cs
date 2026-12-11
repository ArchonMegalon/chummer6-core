using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    private static bool IsRetainedSr5DisplayEnvelope(WorkspaceDocument document)
    {
        // The public WorkspaceDocument(string, "sr5") constructor uses the
        // legacy "workspace" envelope. Retained closures preserve that kind,
        // including historical receipt bindings. Both kinds contain SR5 XML;
        // do not rewrite the saved document or its frozen source environment.
        // The caller has already admitted the exact retained sources and still
        // applies SR5 parsing, validation, and the final live fences afterward.
        var envelope = document.PayloadEnvelope;
        return document.Format == WorkspaceDocumentFormat.NativeXml
            && envelope.RulesetId == "sr5" && envelope.SchemaVersion == 1
            && envelope.PayloadKind is "sr5/chum5-xml" or "workspace";
    }
}
