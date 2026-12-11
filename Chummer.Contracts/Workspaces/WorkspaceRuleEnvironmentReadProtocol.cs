using System;

namespace Chummer.Contracts.Workspaces;

/// <summary>Read-only wire capability; never part of a stored transfer's identity.</summary>
public static class WorkspaceRuleEnvironmentReadProtocol
{
    public const int MaxChunks = 16;
    public const int MaxBytes = MaxChunks * WorkspaceRuleEnvironmentTransfer.ChunkBytes;
    // Base64 of 256 KiB plus bounded response metadata. Upload limits are unchanged.
    public const int MaxResponseBytes = 384 * 1024;

    public static int ByteLength(WorkspaceRuleEnvironmentTransfer transfer, int index, int count)
    {
        // Subtraction avoids overflow for hostile index/count values.
        if (index < 0 || count < 1 || count > MaxChunks || index >= transfer.ChunkCount
            || count > transfer.ChunkCount - index)
            throw new ArgumentOutOfRangeException(nameof(count));
        return (count - 1) * WorkspaceRuleEnvironmentTransfer.ChunkBytes
            + transfer.ChunkLength(index + count - 1);
    }
}

public sealed record WorkspaceRuleEnvironmentReadResult(bool Found, byte[]? Bytes, int Index, int Count);
