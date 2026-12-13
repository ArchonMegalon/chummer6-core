using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

internal static class SessionPlayAuthorityDiagnostics
{
    // Keep the 61694002 representation in new durable authorities. Display copy is
    // applied only after journal/replay validation, never while hashing a record.
    internal static readonly SessionPlayDiagnostic Consumption = new("consumption-authority-unavailable", "consumables",
        "Gear quantity and purchase semantics do not authorize drug/equipment consumption effects.");

    // 3c52d74 also persisted this exact non-authorizing representation. Do not extend
    // compatibility to arbitrary wording, capabilities, mutation flags or digests.
    private const string InterimConsumptionMessage = "Gear quantity and purchase semantics do not authorize consumption effects. An exact Standard/Tank dose requires explicit campaign confirmation through WorkspaceDrugDoseInspect. Only its admitted active Con/Negotiation pools, including source-supported tolerance against current wounds, and their Social limit are calculated in Play; other drug effects and aftermath remain unsupported.";
    private static readonly SessionPlayDiagnostic InterimConsumption = Consumption with { Message = InterimConsumptionMessage };

    // Future display edits belong here; the two historical representations above
    // remain frozen, independently of whatever guidance the dashboard presents.
    private const string CurrentConsumptionMessage = InterimConsumptionMessage;

    internal static bool HasValidDigest(SessionPlayAuthority value)
        => value.Binding.AuthorityDigest == Digest(value with { Binding = value.Binding with { AuthorityDigest = "" } });

    // Select the historical representation for comparison and capability receipts.
    // Callers must still compare the complete authority at their existing boundary.
    // This never edits an origin, operation, result or canonical source.
    internal static SessionPlayAuthority AtBoundary(SessionPlayAuthority boundary, SessionPlayAuthority value)
    {
        var prior = boundary.Diagnostics.Where(d => d.Code == Consumption.Code).ToArray();
        var current = value.Diagnostics.Where(d => d.Code == Consumption.Code).ToArray();
        if (prior.Length != 1 || current.Length != 1 || prior[0] == current[0]
            || !Known(prior[0]) || !Known(current[0])) return value;

        Conflict(HasValidDigest(boundary) && HasValidDigest(value), "authority-digest-invalid");
        var compatible = value with {
            Diagnostics = value.Diagnostics.Select(d => d == current[0] ? prior[0] : d).ToArray(),
            Binding = value.Binding with { AuthorityDigest = "" }
        };
        return compatible with { Binding = compatible.Binding with { AuthorityDigest = Digest(compatible) } };
    }

    internal static IReadOnlyList<SessionPlayDiagnostic> ForDisplay(IReadOnlyList<SessionPlayDiagnostic> diagnostics)
        => diagnostics.Select(d => Known(d) ? d with { Message = CurrentConsumptionMessage } : d).ToArray();

    private static bool Known(SessionPlayDiagnostic value) => value == Consumption || value == InterimConsumption;
}
