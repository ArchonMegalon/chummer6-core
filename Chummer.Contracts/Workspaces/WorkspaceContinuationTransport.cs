using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chummer.Contracts.Workspaces;

/// <summary>
/// Opt-in, self-contained transport for full continuations. Legacy JSON stays
/// byte-for-byte unchanged when it fits. This is transport custody, never owner,
/// restore, receipt, or rule-environment admission. Authenticate those separately.
/// </summary>
public static class WorkspaceContinuationTransport
{
    public const string ContractName = "chummer.workspace-continuation.brotli-segments/v1";
    public const int MaximumWireBytes = 512 * 1024;
    public const int MaximumCanonicalBytes = 2 * 1024 * 1024;
    public const int SegmentBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8
    };

    public static byte[] Encode(WorkspaceContinuationExport candidate, int maximumWireBytes)
    {
        CheckLimit(maximumWireBytes);
        // The larger budget applies only to this explicit versioned transport.
        // Core still validates the complete graph and its canonical digest.
        byte[] canonical = WorkspaceContinuationCodec.Encode(candidate, MaximumCanonicalBytes);
        try
        {
            if (canonical.Length <= maximumWireBytes)
                return canonical.ToArray();
            var segments = new List<Segment>();
            for (int offset = 0; offset < canonical.Length; offset += SegmentBytes)
            {
                var part = canonical.AsSpan(offset, Math.Min(SegmentBytes, canonical.Length - offset));
                byte[] compressed = new byte[BrotliEncoder.GetMaxCompressedLength(part.Length)];
                try
                {
                    if (!BrotliEncoder.TryCompress(part, compressed, out int written, quality: 5, window: 18))
                        throw new JsonException("Continuation compression failed.");
                    segments.Add(new(segments.Count, part.Length, Digest(part), Convert.ToBase64String(compressed, 0, written).TrimEnd('=').Replace('+', '-').Replace('/', '_')));
                }
                finally { CryptographicOperations.ZeroMemory(compressed); }
            }
            byte[] wire = JsonSerializer.SerializeToUtf8Bytes(new Envelope(ContractName,
                canonical.Length, Digest(canonical), candidate.SnapshotDigest, segments.ToArray()), Options);
            if (wire.Length > maximumWireBytes)
            {
                CryptographicOperations.ZeroMemory(wire);
                throw new JsonException("Full continuation exceeds bounded transport capacity.");
            }
            return wire;
        }
        finally { CryptographicOperations.ZeroMemory(canonical); }
    }

    /// <summary>Decode a transport when only the validated candidate is needed.</summary>
    public static bool TryDecodeCandidate(ReadOnlyMemory<byte> wire, int maximumWireBytes,
        [NotNullWhen(true)] out WorkspaceContinuationExport? candidate)
    {
        if (!TryDecodeCanonical(wire, maximumWireBytes, out candidate, out var canonical))
            return false;
        CryptographicOperations.ZeroMemory(canonical);
        return true;
    }

    /// <summary>
    /// Returns exact canonical Core bytes only after bounded reconstruction and
    /// full Core decoding. No nested carriers, partial histories or trailing data.
    /// The caller must clear the returned bytes after its synchronous observation.
    /// </summary>
    public static bool TryDecodeCanonical(ReadOnlyMemory<byte> wire, int maximumWireBytes,
        [NotNullWhen(true)] out WorkspaceContinuationExport? candidate,
        [NotNullWhen(true)] out byte[]? canonical)
    {
        CheckLimit(maximumWireBytes);
        candidate = null;
        canonical = null;
        if (wire.IsEmpty || wire.Length > maximumWireBytes) return false;
        byte[]? reconstructed = null;
        try
        {
            // Legacy's strict decoder continues to own the ordinary format and
            // its original limit. Do not reclassify oversized ordinary JSON.
            if (WorkspaceContinuationCodec.TryDecodeCandidate(wire, maximumWireBytes, out var legacy))
            {
                canonical = WorkspaceContinuationCodec.Encode(legacy, maximumWireBytes);
                candidate = legacy;
                return true;
            }
            using var document = JsonDocument.Parse(wire, new JsonDocumentOptions { MaxDepth = 8 });
            RejectDuplicates(document.RootElement);
            var envelope = document.RootElement.Deserialize<Envelope>(Options);
            if (envelope is null || envelope.ContractName != ContractName
                || envelope.Length <= maximumWireBytes || envelope.Length > MaximumCanonicalBytes
                || envelope.Segments is null
                || envelope.Segments.Length != (envelope.Length + SegmentBytes - 1) / SegmentBytes)
                return false;
            reconstructed = new byte[envelope.Length];
            int offset = 0;
            for (int index = 0; index < envelope.Segments.Length; index++)
            {
                Segment? segment = envelope.Segments[index];
                int length = Math.Min(SegmentBytes, envelope.Length - offset);
                if (segment is null || segment.Index != index || segment.Length != length
                    || segment.Data is null || segment.Data.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')
                    || segment.Data.Length > 4 * ((BrotliEncoder.GetMaxCompressedLength(length) + 2) / 3))
                    return false;
                string padded = segment.Data.Replace('-', '+').Replace('_', '/');
                byte[] compressed = Convert.FromBase64String(padded.PadRight((padded.Length + 3) / 4 * 4, '='));
                try
                {
                    using var decoder = new BrotliDecoder();
                    var part = reconstructed.AsSpan(offset, length);
                    if (decoder.Decompress(compressed, part, out int consumed, out int written) != OperationStatus.Done
                        || consumed != compressed.Length || written != length || Digest(part) != segment.Sha256)
                        return false;
                }
                finally { CryptographicOperations.ZeroMemory(compressed); }
                offset += length;
            }
            if (Digest(reconstructed) != envelope.Sha256
                || !WorkspaceContinuationCodec.TryDecodeCandidate(reconstructed, MaximumCanonicalBytes, out var decoded)
                || decoded.SnapshotDigest != envelope.SnapshotDigest)
                return false;
            // Do not accept noncanonical expansion or a second transport layer.
            byte[] encoded = WorkspaceContinuationCodec.Encode(decoded, MaximumCanonicalBytes);
            try { if (!encoded.AsSpan().SequenceEqual(reconstructed)) return false; }
            finally { CryptographicOperations.ZeroMemory(encoded); }
            canonical = reconstructed;
            reconstructed = null;
            candidate = decoded;
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException
            or ArgumentException or FormatException or OverflowException or KeyNotFoundException)
        {
            return false;
        }
        finally { if (reconstructed is not null) CryptographicOperations.ZeroMemory(reconstructed); }
    }

    private static void CheckLimit(int maximumWireBytes)
    {
        if (maximumWireBytes <= 0 || maximumWireBytes > MaximumWireBytes)
            throw new ArgumentOutOfRangeException(nameof(maximumWireBytes));
    }

    private static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new JsonException("Duplicate transport member.");
                RejectDuplicates(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) RejectDuplicates(item);
    }

    private sealed record Segment(int Index, int Length, string Sha256, string Data);
    private sealed record Envelope(string ContractName, int Length, string Sha256, string SnapshotDigest, Segment[] Segments);
}
