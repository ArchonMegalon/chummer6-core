using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Infrastructure.Workspaces;

public sealed partial class FileWorkspaceStore
{
    // Stack-local to CommitCompletion. No ambient state, cache, live owner lease
    // or Apply continuation survives the writer. Failed/uncertain writes never
    // publish this one-read handoff, even if a receipt later turns up on disk.
    private sealed class CompletionReadbackHandoff : IDisposable
    {
        internal sealed record Publication(byte[] Bytes, string Incarnation,
            CharacterCreationCompletionTransaction.CompletionReadbackObservation Observation);
        private readonly FileWorkspaceStore store;
        private readonly OwnerScope owner;
        private readonly CharacterWorkspaceId id;
        private readonly string path;
        private Publication? publication;
        private readonly int thread = Environment.CurrentManagedThreadId;
        private int opened;
        internal CompletionReadbackHandoff(FileWorkspaceStore store, OwnerScope owner, CharacterWorkspaceId id, string path)
            => (this.store, this.owner, this.id, this.path) = (store, owner, id, path);
        internal bool CanAcknowledge { get; private set; }
        public void Dispose() => Interlocked.Exchange(ref publication, null)?.Observation.Dispose();

        internal void Publish(FileWorkspaceStore writer, string target, PersistedWorkspaceRecord record,
            byte[] bytes, CharacterCreationCompletionTransaction.CompletionReadbackObservation? observation)
        {
            if (observation is null || !Matches(writer, owner, id, target) || opened != 0 || publication is not null
                || record.LocalHistory is not { } history || record.RetainedRuleSources is not { } manifest
                || manifest.OwnerId != owner.NormalizedValue || manifest.WorkspaceId != id.Value
                || manifest.IncarnationId != history.IncarnationId) return;
            if (observation.Detach() is { } detached)
                publication = new((byte[])bytes.Clone(), history.IncarnationId, detached);
        }

        private bool Matches(FileWorkspaceStore actualStore, OwnerScope actualOwner, CharacterWorkspaceId actualId,
            string actualPath) => ReferenceEquals(store, actualStore) && owner == actualOwner && id == actualId
                && thread == Environment.CurrentManagedThreadId && PathComparer.Equals(path, actualPath);

        internal Read? Open(FileWorkspaceStore reader, OwnerScope actualOwner, CharacterWorkspaceId actualId, string target)
        {
            var value = Interlocked.Exchange(ref publication, null);
            if (Interlocked.Exchange(ref opened, 1) != 0 || value is null)
            { value?.Observation.Dispose(); return null; }
            if (Matches(reader, actualOwner, actualId, target)) return new(this, value);
            value.Observation.Dispose();
            return null;
        }

        internal sealed class Read : IDisposable
        {
            private readonly CompletionReadbackHandoff handoff;
            private Publication? publication;
            private bool exactBytes;
            internal Read(CompletionReadbackHandoff handoff, Publication publication)
                => (this.handoff, this.publication) = (handoff, publication);
            public void Dispose() => Interlocked.Exchange(ref publication, null)?.Observation.Dispose();

            internal PersistedWorkspaceRecord? ReadRecord(FileStream stream)
            {
                var value = publication;
                if (value is null || stream.Length != value.Bytes.Length)
                {
                    Dispose();
                    return JsonSerializer.Deserialize(stream, WorkspaceRecordJsonContext.Default.PersistedWorkspaceRecord);
                }
                byte[] actual = new byte[value.Bytes.Length];
                stream.ReadExactly(actual);
                if (stream.ReadByte() != -1 || stream.Length != actual.Length)
                    throw new IOException("Completion record changed during readback.");
                exactBytes = actual.AsSpan().SequenceEqual(value.Bytes);
                if (!exactBytes) Dispose();
                return JsonSerializer.Deserialize(actual, WorkspaceRecordJsonContext.Default.PersistedWorkspaceRecord);
            }

            internal CharacterCreationCompletionTransaction.CompletionReadbackObservation.Recovery? Bind(
                PersistedWorkspaceRecord record, ICharacterCreationRuleSourceRecovery? recovery)
            {
                if (!exactBytes || publication is not { } value || recovery is null
                    || record.LocalHistory?.IncarnationId != value.Incarnation
                    || !handoff.Matches(handoff.store, handoff.owner, handoff.id, handoff.path)) return null;
                return value.Observation.Bind(handoff.store, handoff.store._retainedCharacterQueries,
                    handoff.owner, handoff.id, recovery);
            }

            internal void Complete(CharacterCreationCompletionTransaction.CompletionReadbackObservation.Recovery? recovery)
                => handoff.CanAcknowledge = exactBytes && publication is not null && recovery?.CanAcknowledge == true;
        }
    }
}
