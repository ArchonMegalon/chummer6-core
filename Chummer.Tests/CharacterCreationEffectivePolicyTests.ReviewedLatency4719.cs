using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void ReviewedLatency4719_genuine_Complete_Apply_profiles_admission_and_durable_readback()
    {
        using var trace = new ReviewedLatencyTrace4719();
        ReadyContext? context = null;
        try
        {
            using (trace.Measure(0)) context = ReviewedApplyContext4637();

            var writes = new CampaignWriteFault512(() => { });
            FileWorkspaceStore store;
            ReviewedApplyPrepared4637 prepared;
            using (trace.Measure(1))
            {
                store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
                prepared = PrepareReviewedApply4637(context, store, writes);
            }

            CharacterCreationFoundationResult<CharacterCreationFinalizationReceipt> applied;
            using (trace.Measure(2))
                applied = prepared.Service.ApplyReviewedWithCampaign(prepared.Owners.Capture(), prepared.Review,
                    prepared.Command, CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                        CharacterCreationCampaignPhase.Apply));

            var receipt = Success425(applied);
            Assert.AreEqual(prepared.Original.ContentRevision, receipt.PreviousContentRevision);
            Assert.AreEqual(prepared.Original.ContentRevision + 1, receipt.ContentRevision);
            Assert.IsTrue(writes.Flushed > 0, "The genuine reviewed Apply must reach the real save pipeline.");
            Assert.AreEqual(0, prepared.Owners.ActiveLeases);
            Assert.IsTrue(trace.SawApplyCheckpoint(857701), "Live campaign admission must be observed.");
            Assert.IsTrue(trace.SawApplyCheckpoint(857702), "The initial real TryBuild must return.");

            using (trace.Measure(3))
            {
                var cold = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
                var read = cold.Get(context.WorkspaceId);
                Assert.IsTrue(read.Success, read.Error);
                var saved = read.Value!;
                Assert.AreEqual(receipt.ContentRevision, saved.ContentRevision);
                Assert.AreEqual(receipt.SavedRevision, saved.SavedRevision);
                Assert.AreEqual(prepared.Review.Projection.CharacterXml, saved.Document.Content);
                Assert.IsTrue(bool.Parse(XDocument.Parse(saved.Document.Content).Root!.Element("created")!.Value));
                Assert.AreEqual(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(saved.Document.AuxiliaryState
                    .CharacterCreationFinalizationReceipts!.Single().Receipt));
            }
        }
        finally
        {
            using (trace.Measure(4)) context?.Dispose();
        }
    }

    // Test-local, synchronous numeric observations only. No listener payload,
    // character, path, source bytes, digest, owner or authority is retained.
    // In particular, do not extend/reseed admission or add a runner time limit.
    private sealed class ReviewedLatencyTrace4719 : EventListener
    {
        private static readonly string[] Stages = ["fixture", "prepare-review", "apply", "cold-readback", "cleanup"];
        private static readonly int[] Checkpoints =
        [
            1, 2, 3, 4, 5, 6, 7, 8, 9, 10,
            53, 54, 55, 56, 57, 58, 59, 60, 64, 65, 66, 67, 68, 69, 70, 71, 8574,
            857701, 857702, 857703, 857704, 857705, 857706, 857707, 857708, 857709
        ];
        private readonly int thread = Environment.CurrentManagedThreadId;
        private readonly long started = Stopwatch.GetTimestamp();
        private readonly int[,] counts = new int[Stages.Length, Checkpoints.Length];
        private readonly long[,] last = new long[Stages.Length, Checkpoints.Length];
        private readonly long[,] longestGap = new long[Stages.Length, Checkpoints.Length];
        private int stage = -1;
        private long previous;

        internal IDisposable Measure(int next)
        {
            stage = next;
            previous = Stopwatch.GetTimestamp();
            Write($"stage={Stages[next]}; enter_ms={Milliseconds(previous - started)}");
            return new Measurement(this, next, previous);
        }

        internal bool SawApplyCheckpoint(int checkpoint) => counts[2, Array.IndexOf(Checkpoints, checkpoint)] > 0;

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Chummer-Completion-Cost3340")
                EnableEvents(source, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs args)
        {
            // EventListener may call back from its base constructor, before our
            // fields exist. Only this test's synchronous call stack is observed.
            if (thread != Environment.CurrentManagedThreadId || counts is null || stage < 0
                || args.EventSource.Name != "Chummer-Completion-Cost3340"
                || args.EventId != 1 || args.Payload?.Count != 1 || args.Payload[0] is not int checkpoint)
                return;
            int index = Array.IndexOf(Checkpoints, checkpoint);
            if (index < 0) return;
            long now = Stopwatch.GetTimestamp();
            longestGap[stage, index] = Math.Max(longestGap[stage, index], now - previous);
            last[stage, index] = now;
            previous = now;
            if (counts[stage, index] < int.MaxValue) counts[stage, index]++;
            // At most one progress line per fixed stage/checkpoint. This also
            // leaves a boundary if the controller interrupts an unfinished run.
            if (counts[stage, index] == 1)
                Write($"stage={Stages[stage]}; checkpoint={checkpoint}; first_ms={Milliseconds(now - started)}");
        }

        private void Finish(int completed, long began)
        {
            long now = Stopwatch.GetTimestamp();
            stage = -1;
            Write($"stage={Stages[completed]}; exit_ms={Milliseconds(now - started)}; elapsed_ms={Milliseconds(now - began)}; "
                + $"tail_ms={Milliseconds(now - previous)}");
            for (int i = 0; i < Checkpoints.Length; i++)
                if (counts[completed, i] != 0)
                    Write($"stage={Stages[completed]}; checkpoint={Checkpoints[i]}; count={counts[completed, i]}; "
                        + $"last_ms={Milliseconds(last[completed, i] - started)}; preceding_gap_max_ms={Milliseconds(longestGap[completed, i])}");
        }

        // Checkpoint 857701 is after live campaign binding admission and before
        // initial TryBuild; 857702 follows it. 857703/4/5 bracket record/manifest
        // construction, 857706/7 the post-flush TryBuild, 857708 replacement, and
        // 857709 durable receipt lookup. Review 1..10 and 53..71/8574 further
        // split canonical evaluation. Gaps are observations, never authority or
        // a claim that a particular runner's 60-second cutoff was reached.
        private static string Milliseconds(long ticks)
            => (ticks * 1000d / Stopwatch.Frequency).ToString("F3", CultureInfo.InvariantCulture);

        private static void Write(string numericDiagnostic)
            => Console.WriteLine("ReviewedLatency4719 " + numericDiagnostic);

        private sealed class Measurement(ReviewedLatencyTrace4719 trace, int stage, long began) : IDisposable
        {
            public void Dispose() => trace.Finish(stage, began);
        }
    }
}
