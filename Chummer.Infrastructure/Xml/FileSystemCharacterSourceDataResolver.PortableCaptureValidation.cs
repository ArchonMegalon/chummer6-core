using Chummer.Application.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    // Only the canonical live producer and its private operation wrapper can lend
    // a factory result. Unknown producers (including mutable wrappers) restore.
    internal static PortableCaptureValidation BeginPortableCaptureValidation(
        ICharacterSourceDataResolver? producer, ICharacterCreationRuleSourceCapture collector)
        => new(producer is FileSystemCharacterSourceDataResolver && collector is OperationScope operation
            ? operation.CaptureReads : null);

    internal sealed class PortableCaptureValidation : IDisposable
    {
        private readonly ValidatedReadScope? _reads;
        private readonly PortableCaptureValidation? _previous;
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private CharacterCreationRuleSourceCapture? _capture;
        private RuleSourceCapture? _validatedForExport;
        private bool _disposed;

        internal PortableCaptureValidation(ValidatedReadScope? reads)
        {
            _reads = reads;
            if (reads is not null)
            {
                _previous = reads.PortableCaptureValidation;
                reads.PortableCaptureValidation = this;
            }
        }

        private bool IsCurrent => !_disposed && _threadId == Environment.CurrentManagedThreadId
            && _reads is not null && _reads.IsCurrentPortableCaptureValidation(this);

        // Called only after CaptureRuleSources has frozen the complete selection,
        // checked the source exit fence and verified the retained policy/recipe.
        internal void Remember(CharacterCreationRuleSourceCapture capture)
        {
            if (IsCurrent && capture is RuleSourceCapture)
            {
                _validatedForExport = null;
                _capture = capture;
            }
        }

        internal bool TryRestore(CharacterCreationRuleSourceCapture capture, string characterXml,
            CancellationToken cancellationToken, out CharacterCreationRuleSourceCapture? restored)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool owned = IsCurrent && ReferenceEquals(_capture, capture);
            _capture = null; // One consumption; never a cache for a subsequent capture.
            _validatedForExport = null;
            restored = null;
            if (owned && capture is RuleSourceCapture canonical && canonical.SourcebookSelection is null)
            {
                // The factory's own bounded canonical writer produced these private
                // bytes from the same immutable inputs. Recheck their digest; no
                // caller can lend decoded inputs or change the frozen selection.
                if (!canonical.MatchesOriginalCharacter(characterXml)
                    || !canonical.HasIntactPrivateInputs()) return false;
                cancellationToken.ThrowIfCancellationRequested();
                _validatedForExport = canonical;
                restored = canonical;
                return true;
            }
            bool valid = TryRestoreRuleSourceCapture(capture.ExportPrivateInputs(), capture.IntegrityDigest, out restored);
            cancellationToken.ThrowIfCancellationRequested();
            return valid;
        }

        // A single export may carry the closed factory's validation beyond the
        // live read scope. It must still match the newly framed archive exactly.
        // Nothing is stored on the capture, resolver, workspace or public carrier.
        internal ExportCapture? TakeExportCapture()
            => IsCurrent && _validatedForExport is not null ? new ExportCapture(this) : null;

        internal sealed class ExportCapture
        {
            private readonly int _threadId = Environment.CurrentManagedThreadId;
            private RuleSourceCapture? _capture;

            internal ExportCapture(PortableCaptureValidation validation)
            {
                if (validation.IsCurrent) _capture = validation._validatedForExport;
                validation._validatedForExport = null;
            }

            internal bool TryReuse(ReadOnlySpan<byte> archive, string digest,
                CancellationToken cancellationToken, out CharacterCreationRuleSourceCapture? capture)
            {
                cancellationToken.ThrowIfCancellationRequested();
                capture = null;
                if (_threadId != Environment.CurrentManagedThreadId || _capture is not { } canonical
                    || canonical.IntegrityDigest != digest) return false;
                _capture = null; // One archive in one synchronous export, even on mismatch.
                if (!canonical.MatchesPortableExport(archive, digest)) return false;
                cancellationToken.ThrowIfCancellationRequested();
                capture = canonical;
                return true;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _capture = null;
            _validatedForExport = null;
            if (_reads is not null && ReferenceEquals(_reads.PortableCaptureValidation, this))
                _reads.PortableCaptureValidation = _previous;
        }
    }
}
