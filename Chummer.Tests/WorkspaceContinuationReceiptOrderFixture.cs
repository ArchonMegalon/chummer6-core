using System.Xml.Linq;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Tests;

internal static class WorkspaceContinuationReceiptOrderFixture
{
    // Construct every value here; no retained character or runner receipt is embedded.
    internal static SessionConditionTransferCanonicalReceipt Create()
    {
        const string xml = "<character><physicalcmfilled>1</physicalcmfilled><stuncmfilled>0</stuncmfilled></character>";
        var document = new WorkspaceDocument(xml, "sr5");
        var binding = new SessionPlayBinding(OwnerScope.LocalSingleUser.NormalizedValue,
            new("TestCharacter", "1", "sr5", "TestRuntime"), Digest(document.State), "");
        var derived = new CharacterSheetDerivedSection([new("BOD", 3)], [], null,
            null, null, null, null, null, null)
        {
            Condition = new(10, 10, 3, 0, 0, 0, 3, 3, 0),
            // Deliberately differs from ordinal order. The review digest authenticates it.
            OtherPoolsAndModifiers = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["TestZulu"] = 7,
                ["TestAlpha"] = 3,
                ["TestMiddle"] = 5
            }
        };
        derived = derived with { AuthorityDigest = Digest(derived) };
        var initial = SessionPlayInitialConditionSource5412.Project(XElement.Parse(xml), derived,
            binding, Hash("TestEnvironment"));
        var authority = new SessionPlayAuthority(binding,
            [new("physical", "TestCondition", "TestPhysical", 1, 0, 10, [], true),
             new("stun", "TestCondition", "TestStun", 0, 0, 10, [], true)],
            derived, true, [], []) { InitialCondition5412 = initial };
        authority = authority with
        {
            Binding = binding with { AuthorityDigest = Digest(authority) }
        };
        var condition = SessionPlayElementalFollowups.ConditionState5412(10, 10, 1, 0, 0, 3, 3, null);
        var canonical = new SessionConditionTransferBinding(authority, 1, 1,
            "TestIncarnation", "TestSlot", document.AuxiliaryStateDigest, Hash("TestOwnerAuthority"));
        var review = new SessionConditionTransferReview("TestOperation", binding.OwnerId,
            binding.Version.CharacterId, OverlayId(authority.Binding), Hash("TestOrigin"),
            "local:TestCursor", new(initial.Digest, condition, "TestRevision"), canonical, "");
        review = review with { Digest = Digest(review) };
        var intent = new SessionConditionTransferIntent(review,
            new DateTimeOffset(2001, 2, 3, 4, 5, 6, TimeSpan.Zero));
        var receipt = new SessionConditionTransferCanonicalReceipt(intent, 2,
            SessionConditionTransferRules.PostimageDigest(document), Hash("condition-transfer/v1"), "")
        {
            EnvironmentDigest = initial.EnvironmentDigest
        };
        return receipt with { Digest = Digest(receipt) };
    }
}
