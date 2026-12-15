using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.DependencyInjection;
using Chummer.Infrastructure.Workspaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCareerSkillGroupAdvanceServiceTests
{
    private static readonly CharacterWorkspaceId WorkspaceId = new("workspace-17");
    private static readonly CharacterCareerSkillGroupIdentity Identity = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Guid TransactionId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    [TestMethod]
    public void Quote_is_bound_to_authoritative_projection_workspace_and_revision()
    {
        var workspace = new AtomicWorkspace(Input(), revision: 17);
        var service = new CharacterCareerSkillGroupAdvanceService(workspace);

        CharacterCareerSkillGroupQuoteResult result = service.Quote(
            new CharacterCareerSkillGroupQuoteRequest(WorkspaceId, Identity));

        Assert.AreEqual(
            CharacterCareerSkillGroupAdvanceServiceOutcome.Available,
            result.Outcome);
        Assert.IsNotNull(result.Binding);
        CharacterCareerSkillGroupQuoteBinding binding = result.Binding!;
        Assert.AreEqual(
            CharacterCareerSkillGroupAdvanceServiceSchemas.QuoteV1,
            binding.ContractName);
        Assert.AreEqual(WorkspaceId, binding.WorkspaceId);
        Assert.AreEqual(17L, binding.WorkspaceRevision);
        Assert.AreEqual(Identity, binding.Identity);
        Assert.AreEqual(20, binding.Quote.KarmaCost);
        Assert.IsTrue(
            CharacterCareerSkillGroupAdvanceServiceIntegrity.IsCanonicalDigest(
                binding.BindingDigest));

        workspace.Input = workspace.Input with { AvailableKarma = 19 };
        CharacterCareerSkillGroupQuoteBinding rebound = service.Quote(
            new CharacterCareerSkillGroupQuoteRequest(WorkspaceId, Identity)).Binding!;
        Assert.AreNotEqual(binding.BindingDigest, rebound.BindingDigest);
        Assert.AreEqual(
            CharacterCareerSkillGroupAdvanceBlocker.InsufficientKarma,
            rebound.Quote.Blocker);
    }

    [TestMethod]
    public void QuoteGroups_matches_independent_quotes_in_order_with_one_read_and_no_writes()
    {
        CharacterCareerSkillGroupAdvanceInput other = OtherInput();
        CharacterCareerSkillGroupIdentity[] identities = [other.Identity, Identity];
        var independent = new CharacterCareerSkillGroupAdvanceService(
            new AtomicWorkspace(Input(), revision: 17) { OtherInput = other });
        CharacterCareerSkillGroupQuoteResult[] expected = identities
            .Select(identity => independent.Quote(new(WorkspaceId, identity)))
            .ToArray();
        var workspace = new AtomicWorkspace(Input(), revision: 17)
        {
            OtherInput = other,
            GroupReads = [Available(other), Available(Input())]
        };
        var service = new CharacterCareerSkillGroupAdvanceService(workspace);
        using var cancellation = new CancellationTokenSource();

        IReadOnlyList<CharacterCareerSkillGroupQuoteResult> results = service.QuoteGroups(
            WorkspaceId, identities, cancellation.Token);

        Assert.AreEqual(2, results.Count);
        for (int i = 0; i < identities.Length; i++)
        {
            AssertQuoteMatches(expected[i], results[i]);
            Assert.AreEqual(identities[i], results[i].Binding!.Identity);
        }
        Assert.AreEqual(10, results[0].Binding!.Quote.KarmaCost);
        Assert.AreEqual(20, results[1].Binding!.Quote.KarmaCost);
        Assert.AreEqual(1, workspace.GroupReadCount);
        Assert.AreEqual(0, workspace.ReadCount);
        Assert.AreEqual(cancellation.Token, workspace.GroupReadToken);
        CollectionAssert.AreEqual(identities, workspace.GroupReadIdentities!.ToArray());
        Assert.AreEqual(1, workspace.OperationCount);
        Assert.IsFalse(workspace.OperationActive);
        AssertPreviewDidNotWrite(workspace);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QuoteGroups_legacy_service_and_null_batch_use_individual_reads(bool legacyService)
    {
        CharacterCareerSkillGroupAdvanceInput other = OtherInput();
        CharacterCareerSkillGroupIdentity[] identities = [other.Identity, Identity];
        var workspace = new AtomicWorkspace(Input(), revision: 17) { OtherInput = other };
        ICharacterCareerSkillGroupAdvanceService service =
            new CharacterCareerSkillGroupAdvanceService(workspace);
        if (legacyService)
        {
            service = new LegacyService(service);
        }
        var independent = new CharacterCareerSkillGroupAdvanceService(
            new AtomicWorkspace(Input(), revision: 17) { OtherInput = other });

        IReadOnlyList<CharacterCareerSkillGroupQuoteResult> results = service.QuoteGroups(
            WorkspaceId, identities);

        Assert.AreEqual(2, results.Count);
        for (int i = 0; i < identities.Length; i++)
        {
            AssertQuoteMatches(independent.Quote(new(WorkspaceId, identities[i])), results[i]);
        }
        Assert.AreEqual(2, workspace.ReadCount);
        Assert.AreEqual(legacyService ? 0 : 1, workspace.GroupReadCount);
        Assert.IsFalse(workspace.OperationActive);
        AssertPreviewDidNotWrite(workspace);
    }

    [TestMethod]
    public void QuoteGroups_missing_current_group_is_unavailable_without_individual_fallback()
    {
        CharacterCareerSkillGroupAdvanceInput other = OtherInput();
        var workspace = new AtomicWorkspace(Input(), revision: 17)
        {
            OtherInput = other,
            GroupReads =
            [
                Available(Input()),
                new(CharacterCareerSkillGroupWorkspaceOutcome.Unavailable,
                    Error: "skill_group_missing")
            ]
        };
        var service = new CharacterCareerSkillGroupAdvanceService(workspace);

        IReadOnlyList<CharacterCareerSkillGroupQuoteResult> results = service.QuoteGroups(
            WorkspaceId, [Identity, other.Identity]);

        Assert.AreEqual(2, results.Count);
        var independent = new CharacterCareerSkillGroupAdvanceService(
            new AtomicWorkspace(Input(), revision: 17));
        AssertQuoteMatches(independent.Quote(new(WorkspaceId, Identity)), results[0]);
        Assert.AreEqual(CharacterCareerSkillGroupAdvanceServiceOutcome.Unavailable, results[1].Outcome);
        Assert.IsNull(results[1].Binding);
        CollectionAssert.AreEqual(new[] { "skill_group_missing" }, results[1].Blockers.ToArray());
        Assert.AreEqual(1, workspace.GroupReadCount);
        Assert.AreEqual(0, workspace.ReadCount);
        AssertPreviewDidNotWrite(workspace);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QuoteGroups_honors_cancellation_before_and_during_batch_read(bool cancelDuringRead)
    {
        using var cancellation = new CancellationTokenSource();
        CharacterCareerSkillGroupAdvanceInput other = OtherInput();
        var workspace = new AtomicWorkspace(Input(), revision: 17)
        {
            GroupReads = [Available(Input()), Available(other)],
            OnGroupRead = cancelDuringRead ? cancellation.Cancel : null
        };
        var service = new CharacterCareerSkillGroupAdvanceService(workspace);
        if (!cancelDuringRead)
        {
            cancellation.Cancel();
        }

        Assert.ThrowsExactly<OperationCanceledException>(() => service.QuoteGroups(
            WorkspaceId, [Identity, other.Identity], cancellation.Token));

        Assert.AreEqual(cancelDuringRead ? 1 : 0, workspace.GroupReadCount);
        Assert.AreEqual(0, workspace.ReadCount);
        Assert.IsFalse(workspace.OperationActive);
        AssertPreviewDidNotWrite(workspace);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QuoteGroups_rejects_reordered_or_mismatched_group_bindings(bool reordered)
    {
        CharacterCareerSkillGroupAdvanceInput other = OtherInput();
        var workspace = new AtomicWorkspace(Input(), revision: 17)
        {
            GroupReads = reordered
                ? [Available(other), Available(Input())]
                : [Available(Input()), Available(Input())]
        };
        var service = new CharacterCareerSkillGroupAdvanceService(workspace);
        var results = service.QuoteGroups(WorkspaceId, [Identity, other.Identity]);

        Assert.AreEqual(2, results.Count);
        if (!reordered)
            Assert.AreEqual(Identity, results[0].Binding!.Identity);
        for (int i = reordered ? 0 : 1; i < results.Count; i++)
        {
            Assert.AreEqual(CharacterCareerSkillGroupAdvanceServiceOutcome.Corrupt, results[i].Outcome);
            Assert.IsNull(results[i].Binding);
        }
        Assert.AreEqual(1, workspace.GroupReadCount);
        Assert.AreEqual(0, workspace.ReadCount);
        Assert.IsFalse(workspace.OperationActive);
        AssertPreviewDidNotWrite(workspace);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QuoteGroups_rejects_incomplete_or_mixed_revision_results(bool missingRow)
    {
        var other = OtherInput();
        var workspace = new AtomicWorkspace(Input(), revision: 17)
        {
            GroupReads = missingRow
                ? [Available(Input())]
                : [Available(Input()), Available(other) with { CurrentWorkspaceRevision = 18 }]
        };
        var service = new CharacterCareerSkillGroupAdvanceService(workspace);

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            service.QuoteGroups(WorkspaceId, [Identity, other.Identity]));
        Assert.AreEqual(1, workspace.GroupReadCount);
        Assert.AreEqual(0, workspace.ReadCount);
        Assert.IsFalse(workspace.OperationActive);
        AssertPreviewDidNotWrite(workspace);
    }

    [TestMethod]
    public void QuoteGroups_keeps_advance_and_recovery_on_fresh_individual_checks()
    {
        CharacterCareerSkillGroupAdvanceInput other = OtherInput();
        var workspace = new AtomicWorkspace(Input(), revision: 17)
        {
            GroupReads = [Available(Input()), Available(other)]
        };
        var service = new CharacterCareerSkillGroupAdvanceService(workspace);
        CharacterCareerSkillGroupAdvanceCommand command = Command(
            service.QuoteGroups(WorkspaceId, [Identity, other.Identity])[0].Binding!);
        workspace.Input = workspace.Input with { AvailableKarma = 19 };

        CharacterCareerSkillGroupAdvanceResult recovered = service.Lookup(command);

        Assert.AreEqual(CharacterCareerSkillGroupAdvanceServiceOutcome.Conflict, recovered.Outcome);
        Assert.AreEqual(1, workspace.LookupCount);
        Assert.AreEqual(0, workspace.ReadCount);

        CharacterCareerSkillGroupAdvanceResult advanced = service.Advance(command);

        Assert.AreEqual(CharacterCareerSkillGroupAdvanceServiceOutcome.Conflict, advanced.Outcome);
        Assert.AreEqual(2, workspace.LookupCount);
        Assert.AreEqual(1, workspace.ReadCount);
        Assert.AreEqual(1, workspace.GroupReadCount);
        Assert.AreEqual(0, workspace.CommitCount);
        Assert.AreEqual(0, workspace.ApplyCount);
        Assert.AreEqual(17L, workspace.Revision);
    }

    [TestMethod]
    public void Advance_is_atomic_digest_bound_and_replays_before_stale_revision()
    {
        var workspace = new AtomicWorkspace(Input(), revision: 17);
        var service = new CharacterCareerSkillGroupAdvanceService(workspace);
        CharacterCareerSkillGroupAdvanceCommand command = Command(service);

        CharacterCareerSkillGroupAdvanceResult applied = service.Advance(command);

        Assert.AreEqual(
            CharacterCareerSkillGroupAdvanceServiceOutcome.Applied,
            applied.Outcome);
        Assert.AreEqual(18L, applied.CurrentWorkspaceRevision);
        Assert.AreEqual(20, applied.Receipt!.CharacterKarmaAfter);
        Assert.AreEqual(2, applied.Receipt.GroupKarmaAfter);
        Assert.AreEqual(TransactionId, applied.Receipt.ExpenseId);
        Assert.IsTrue(
            CharacterCareerSkillGroupAdvanceServiceIntegrity.TryComputeResultDigest(
                applied with { ResultDigest = string.Empty },
                out string expectedResultDigest));
        Assert.AreEqual(expectedResultDigest, applied.ResultDigest);
        Assert.AreEqual(1, workspace.ApplyCount);

        CharacterCareerSkillGroupAdvanceResult replayed = service.Advance(command);

        Assert.AreEqual(
            CharacterCareerSkillGroupAdvanceServiceOutcome.Replayed,
            replayed.Outcome,
            "Lookup must resolve the receipt before the now-stale expected revision.");
        Assert.AreEqual(applied.Receipt, replayed.Receipt);
        Assert.AreEqual(1, workspace.ApplyCount);
    }

    [TestMethod]
    public void Reused_transaction_with_different_command_is_idempotency_conflict()
    {
        var workspace = new AtomicWorkspace(Input(), revision: 17);
        var service = new CharacterCareerSkillGroupAdvanceService(workspace);
        CharacterCareerSkillGroupAdvanceCommand command = Command(service);
        Assert.AreEqual(
            CharacterCareerSkillGroupAdvanceServiceOutcome.Applied,
            service.Advance(command).Outcome);

        CharacterCareerSkillGroupAdvanceResult collision = service.Advance(command with
        {
            ExpenseDateLocal = command.ExpenseDateLocal.AddMinutes(1)
        });

        Assert.AreEqual(
            CharacterCareerSkillGroupAdvanceServiceOutcome.IdempotencyConflict,
            collision.Outcome);
        Assert.AreEqual(1, workspace.ApplyCount);
    }

    [TestMethod]
    public void Tampered_binding_revision_and_missing_confirmation_fail_before_commit()
    {
        foreach (Func<CharacterCareerSkillGroupAdvanceCommand,
                     CharacterCareerSkillGroupAdvanceCommand> tamper in new Func<
                     CharacterCareerSkillGroupAdvanceCommand,
                     CharacterCareerSkillGroupAdvanceCommand>[]
                 {
                     command => command with
                     {
                         ExpectedBindingDigest = new string('0', 64)
                     },
                     command => command with
                     {
                         ExpectedRuleDigest = new string('1', 64)
                     },
                     command => command with
                     {
                         ExpectedWorkspaceRevision = command.ExpectedWorkspaceRevision + 1
                     },
                     command => command with { ExplicitlyConfirmed = false }
                 })
        {
            var workspace = new AtomicWorkspace(Input(), revision: 17);
            var service = new CharacterCareerSkillGroupAdvanceService(workspace);
            CharacterCareerSkillGroupAdvanceResult result = service.Advance(
                tamper(Command(service)));

            Assert.IsTrue(
                result.Outcome is CharacterCareerSkillGroupAdvanceServiceOutcome.Conflict
                    or CharacterCareerSkillGroupAdvanceServiceOutcome.Blocked);
            Assert.AreEqual(0, workspace.ApplyCount);
            Assert.AreEqual(17L, workspace.Revision);
        }
    }

    [TestMethod]
    public void Invalid_backend_receipt_and_unconfigured_backend_fail_closed()
    {
        var hostile = new AtomicWorkspace(Input(), revision: 17)
        {
            ForgeCommitReceipt = true
        };
        var hostileService = new CharacterCareerSkillGroupAdvanceService(hostile);
        CharacterCareerSkillGroupAdvanceResult forged = hostileService.Advance(
            Command(hostileService));
        Assert.AreEqual(
            CharacterCareerSkillGroupAdvanceServiceOutcome.Corrupt,
            forged.Outcome);
        Assert.IsNull(forged.Receipt);

        var unavailableService = new CharacterCareerSkillGroupAdvanceService(
            new UnavailableCharacterCareerSkillGroupAdvanceWorkspace());
        CharacterCareerSkillGroupQuoteResult unavailable = unavailableService.Quote(
            new CharacterCareerSkillGroupQuoteRequest(WorkspaceId, Identity));
        Assert.AreEqual(
            CharacterCareerSkillGroupAdvanceServiceOutcome.Unavailable,
            unavailable.Outcome);
        Assert.IsNull(unavailable.Binding);
    }

    [TestMethod]
    public void Headless_composition_defaults_closed_and_preserves_host_backend()
    {
        var defaultServices = new ServiceCollection();
        defaultServices.AddChummerHeadlessCore(
            AppContext.BaseDirectory,
            AppContext.BaseDirectory);
        using (ServiceProvider defaultProvider =
               defaultServices.BuildServiceProvider())
        {
            Assert.IsInstanceOfType<
                UnavailableCharacterCareerSkillGroupAdvanceWorkspace>(
                defaultProvider.GetRequiredService<
                    ICharacterCareerSkillGroupAdvanceWorkspace>());
            Assert.IsInstanceOfType<CharacterCareerSkillGroupAdvanceService>(
                defaultProvider.GetRequiredService<
                    ICharacterCareerSkillGroupAdvanceService>());
        }

        var backend = new AtomicWorkspace(Input(), revision: 17);
        var configuredServices = new ServiceCollection();
        configuredServices.AddSingleton<
            ICharacterCareerSkillGroupAdvanceWorkspace>(backend);
        configuredServices.AddChummerHeadlessCore(
            AppContext.BaseDirectory,
            AppContext.BaseDirectory);
        using ServiceProvider configuredProvider =
            configuredServices.BuildServiceProvider();
        Assert.AreSame(
            backend,
            configuredProvider.GetRequiredService<
                ICharacterCareerSkillGroupAdvanceWorkspace>());
    }

    private static CharacterCareerSkillGroupAdvanceCommand Command(
        ICharacterCareerSkillGroupAdvanceService service)
        => Command(service.Quote(new(WorkspaceId, Identity)).Binding!);

    private static CharacterCareerSkillGroupAdvanceCommand Command(
        CharacterCareerSkillGroupQuoteBinding binding)
        => new(
            CharacterCareerSkillGroupAdvanceServiceSchemas.CommandV1,
            binding.WorkspaceId,
            binding.WorkspaceRevision,
            binding.Identity,
            binding.Quote.LogicalRevision,
            binding.Quote.SourceRevision,
            binding.Quote.RuleDigest,
            binding.BindingDigest,
            TransactionId,
            new DateTime(2081, 5, 12, 14, 30, 0, DateTimeKind.Unspecified),
            ExplicitlyConfirmed: true);

    private static CharacterCareerSkillGroupWorkspaceReadResult Available(
        CharacterCareerSkillGroupAdvanceInput input)
        => new(CharacterCareerSkillGroupWorkspaceOutcome.Available, 17, input);

    private static void AssertQuoteMatches(
        CharacterCareerSkillGroupQuoteResult expected,
        CharacterCareerSkillGroupQuoteResult actual)
    {
        Assert.AreEqual(expected.Outcome, actual.Outcome);
        CollectionAssert.AreEqual(expected.Blockers.ToArray(), actual.Blockers.ToArray());
        Assert.IsNotNull(expected.Binding);
        Assert.IsNotNull(actual.Binding);
        CharacterCareerSkillGroupAdvanceQuote expectedQuote = expected.Binding!.Quote;
        CharacterCareerSkillGroupAdvanceQuote actualQuote = actual.Binding!.Quote;
        CollectionAssert.AreEqual(expectedQuote.Prerequisites.ToArray(), actualQuote.Prerequisites.ToArray());
        Assert.AreEqual(expectedQuote, actualQuote with { Prerequisites = expectedQuote.Prerequisites });
        Assert.AreEqual(expected.Binding, actual.Binding with { Quote = expectedQuote });
    }

    private static void AssertPreviewDidNotWrite(AtomicWorkspace workspace)
    {
        Assert.AreEqual(0, workspace.LookupCount);
        Assert.AreEqual(0, workspace.CommitCount);
        Assert.AreEqual(0, workspace.ApplyCount);
        Assert.AreEqual(17L, workspace.Revision);
    }

    private static CharacterCareerSkillGroupAdvanceInput Input()
        => new(
            Identity,
            Created: true,
            RulesetId: CharacterCareerSkillGroupAdvanceRules.RulesetId,
            TargetOwnedByCharacter: true,
            MemberProjectionIsExact: true,
            Name: "Stealth",
            BasePoints: 2,
            KarmaPoints: 1,
            RatingMaximum: 6,
            AvailableKarma: 40,
            Disabled: false,
            Broken: false,
            new CharacterCareerSkillGroupAdvanceSettings(5, 5),
            Members:
            [
                new(
                    Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
                    3,
                    true,
                    "Physical Active"),
                new(
                    Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"),
                    3,
                    true,
                    "Physical Active")
            ],
            Modifiers: [],
            RawSourceState: "<skills><skill>Stealth member source</skill></skills>",
            RawRuleState: "settings:v1");

    private static CharacterCareerSkillGroupAdvanceInput OtherInput()
        => Input() with
        {
            Identity = new(Guid.Parse("33333333-3333-3333-3333-333333333333")),
            Name = "Athletics",
            BasePoints = 1,
            KarmaPoints = 0,
            Members =
            [
                new(Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"), 1, true, "Physical Active"),
                new(Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd"), 1, true, "Physical Active")
            ],
            RawSourceState = "<skills><skill>Athletics member source</skill></skills>"
        };

    private sealed class LegacyService(ICharacterCareerSkillGroupAdvanceService service) :
        ICharacterCareerSkillGroupAdvanceService
    {
        public CharacterCareerSkillGroupQuoteResult Quote(CharacterCareerSkillGroupQuoteRequest request)
            => service.Quote(request);

        public CharacterCareerSkillGroupAdvanceResult Advance(CharacterCareerSkillGroupAdvanceCommand command)
            => service.Advance(command);
    }

    private sealed class AtomicWorkspace :
        ICharacterCareerSkillGroupAdvanceWorkspace, ICharacterCareerSkillGroupOperationScope
    {
        private readonly Dictionary<Guid, LedgerEntry> _ledger = [];

        public AtomicWorkspace(
            CharacterCareerSkillGroupAdvanceInput input,
            long revision)
        {
            Input = input;
            Revision = revision;
        }

        public CharacterCareerSkillGroupAdvanceInput Input { get; set; }

        public CharacterCareerSkillGroupAdvanceInput? OtherInput { get; init; }

        public IReadOnlyList<CharacterCareerSkillGroupWorkspaceReadResult>? GroupReads { get; init; }

        public Action? OnGroupRead { get; init; }

        public IReadOnlyList<CharacterCareerSkillGroupIdentity>? GroupReadIdentities { get; private set; }

        public CancellationToken GroupReadToken { get; private set; }

        public int GroupReadCount { get; private set; }

        public int ReadCount { get; private set; }

        public int LookupCount { get; private set; }

        public int CommitCount { get; private set; }

        public int OperationCount { get; private set; }

        public bool OperationActive { get; private set; }

        public long Revision { get; private set; }

        public int ApplyCount { get; private set; }

        public bool ForgeCommitReceipt { get; init; }

        public CharacterCareerSkillGroupWorkspaceReadResult Read(
            CharacterWorkspaceId workspaceId,
            CharacterCareerSkillGroupIdentity identity)
        {
            Assert.IsTrue(OperationActive);
            ReadCount++;
            CharacterCareerSkillGroupAdvanceInput? input = identity == Input.Identity
                ? Input
                : identity == OtherInput?.Identity ? OtherInput : null;
            return workspaceId == WorkspaceId && input is not null
                ? new(
                    CharacterCareerSkillGroupWorkspaceOutcome.Available,
                    Revision,
                    input)
                : new(CharacterCareerSkillGroupWorkspaceOutcome.Missing);
        }

        public IReadOnlyList<CharacterCareerSkillGroupWorkspaceReadResult>? ReadGroups(
            CharacterWorkspaceId workspaceId,
            IReadOnlyList<CharacterCareerSkillGroupIdentity> identities,
            CancellationToken token = default)
        {
            Assert.IsTrue(OperationActive);
            Assert.AreEqual(WorkspaceId, workspaceId);
            GroupReadCount++;
            GroupReadIdentities = identities;
            GroupReadToken = token;
            OnGroupRead?.Invoke();
            return GroupReads;
        }

        public IDisposable BeginSkillGroupOperation(CancellationToken cancellationToken)
        {
            Assert.IsFalse(OperationActive);
            OperationCount++;
            OperationActive = true;
            return new Operation(this);
        }

        public CharacterCareerSkillGroupWorkspaceLookupResult Lookup(
            CharacterWorkspaceId workspaceId,
            Guid transactionId,
            string commandDigest)
        {
            LookupCount++;
            if (workspaceId != WorkspaceId)
            {
                return new(CharacterCareerSkillGroupWorkspaceOutcome.Missing);
            }
            if (!_ledger.TryGetValue(transactionId, out LedgerEntry? entry))
            {
                return new(
                    CharacterCareerSkillGroupWorkspaceOutcome.NotFound,
                    Revision);
            }
            return string.Equals(
                    entry.CommandDigest,
                    commandDigest,
                    StringComparison.Ordinal)
                ? new(
                    CharacterCareerSkillGroupWorkspaceOutcome.Replayed,
                    Revision,
                    entry.CommandDigest,
                    entry.ReviewedQuote,
                    entry.Receipt)
                : new(
                    CharacterCareerSkillGroupWorkspaceOutcome.IdempotencyConflict,
                    Revision,
                    entry.CommandDigest);
        }

        public CharacterCareerSkillGroupWorkspaceCommitResult Commit(
            CharacterCareerSkillGroupWorkspaceCommitRequest request)
        {
            CommitCount++;
            CharacterCareerSkillGroupWorkspaceLookupResult replay = Lookup(
                request.WorkspaceId,
                request.Plan.TransactionId,
                request.CommandDigest);
            if (replay.Outcome != CharacterCareerSkillGroupWorkspaceOutcome.NotFound)
            {
                return new(
                    replay.Outcome,
                    replay.CurrentWorkspaceRevision,
                    replay.ExistingCommandDigest,
                    replay.ReviewedQuote,
                    replay.Receipt,
                    replay.Error);
            }
            if (request.ExpectedWorkspaceRevision != Revision)
            {
                return new(
                    CharacterCareerSkillGroupWorkspaceOutcome.Conflict,
                    Revision,
                    Error: "stale_workspace_revision");
            }

            CharacterCareerSkillGroupAdvanceInput postInput = Input with
            {
                KarmaPoints = request.Plan.SavedGroupKarmaPoints,
                AvailableKarma = request.Plan.SavedCharacterKarma,
                Members = Input.Members.Select(member => member.Enabled
                    ? member with
                    {
                        TotalBaseRating = member.TotalBaseRating + 1
                    }
                    : member).ToArray()
            };
            if (!CharacterCareerSkillGroupAdvanceRules.TryCreateQuote(
                    postInput,
                    out CharacterCareerSkillGroupAdvanceQuote postQuote))
            {
                return new(
                    CharacterCareerSkillGroupWorkspaceOutcome.Corrupt,
                    Revision);
            }
            var expense = new CharacterCareerSkillGroupExpenseObservation(
                MatchingEntryCount: 1,
                request.Plan.ExpenseId,
                request.Plan.ExpenseDateLocal,
                request.Plan.ExpenseAmount,
                request.Plan.ExpenseReason,
                ExpenseType: "Karma",
                Refund: false,
                ForceCareerVisible: true,
                request.Plan.KarmaUndoType,
                request.Plan.NuyenUndoType,
                request.Plan.UndoObjectId,
                request.Plan.UndoQuantity,
                request.Plan.UndoExtra);
            if (!CharacterCareerSkillGroupAdvanceRules.TryCreateReceipt(
                    request.Plan.TransactionId,
                    request.ReviewedQuote,
                    request.Plan,
                    postQuote,
                    expense,
                    out CharacterCareerSkillGroupAdvanceReceipt receipt))
            {
                return new(
                    CharacterCareerSkillGroupWorkspaceOutcome.Corrupt,
                    Revision);
            }

            Input = postInput;
            Revision++;
            ApplyCount++;
            _ledger.Add(
                request.Plan.TransactionId,
                new LedgerEntry(request.CommandDigest, request.ReviewedQuote, receipt));
            CharacterCareerSkillGroupAdvanceReceipt returned = ForgeCommitReceipt
                ? receipt with { ExpenseAmount = receipt.ExpenseAmount + 1 }
                : receipt;
            return new(
                CharacterCareerSkillGroupWorkspaceOutcome.Applied,
                Revision,
                request.CommandDigest,
                request.ReviewedQuote,
                returned);
        }

        private sealed record LedgerEntry(
            string CommandDigest,
            CharacterCareerSkillGroupAdvanceQuote ReviewedQuote,
            CharacterCareerSkillGroupAdvanceReceipt Receipt);

        private sealed class Operation(AtomicWorkspace workspace) : IDisposable
        {
            public void Dispose() => workspace.OperationActive = false;
        }
    }
}
