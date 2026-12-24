using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    public sealed partial class ValidatedReadScope
    {
        private ValidatedReadScope? _sourcebookVerificationReads5778;
        private byte[]? _sourcebookVerificationPayload5778;

        internal bool TryVerifySourcebookInputs5778(RetainedCharacterRuleSourceInputs inputs,
            out CharacterCreationSourcebookSelectionAuthority? authority, out byte[]? payload)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                // Live capture keeps its independent cold replay. Only this retained
                // owner may keep one successful replay's context and inventory.
                if (resolver._retainedInputs is null)
                    return VerifySourcebookInputs800(inputs, out authority, out payload);

                if (_sourcebookVerificationReads5778 is { } retainedReads)
                {
                    // Compare the complete private encoding, never an advertised digest.
                    // Different characters, selections, bytes, absences or directory
                    // inventories take the original cold path without replacing this slot.
                    return inputs.Export().AsSpan().SequenceEqual(_sourcebookVerificationPayload5778!)
                        ? VerifySourcebookInputs800(inputs, out authority, out payload, retainedReads)
                        : VerifySourcebookInputs800(inputs, out authority, out payload);
                }

                var candidate = CreateRetainedResolver(inputs).CreateValidatedReadScope();
                bool retained = false;
                try
                {
                    // Populate through the unchanged cold replay: all file/absence and
                    // directory observations, policy, projection and full byte checks run.
                    // Warm calls still run those checks and both operation fences; only
                    // this context's existing inventory memoization avoids rebuilding it.
                    if (!VerifySourcebookInputs800(inputs, out authority, out payload, candidate)) return false;
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    _sourcebookVerificationReads5778 = candidate;
                    _sourcebookVerificationPayload5778 = payload;
                    retained = true;
                    return true;
                }
                finally
                {
                    if (!retained) candidate.Dispose();
                }
            }
        }

        private void DisposeSourcebookVerification5778()
        {
            _sourcebookVerificationReads5778?.Dispose();
            _sourcebookVerificationReads5778 = null;
            _sourcebookVerificationPayload5778 = null;
        }
    }
}
