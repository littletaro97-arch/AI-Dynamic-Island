using System.Buffers;
using System.IO;
using System.Text;
using System.Text.Json;

namespace YoyoClawCompanion.Services;

/// <summary>
/// Reads a bounded JSONL tail without creating one large string for the whole file.
/// Oversized bodies are ignored; completed tool records retain a small lifecycle envelope.
/// </summary>
internal static class JsonLineTailReader
{
    private const int MaxStatusRecordBytes = 256 * 1024;

    // A shared pool can pin one multi-MiB tail per worker thread. Keep one
    // cross-thread scratch buffer for long, filtered Codex scans instead.
    private static readonly ArrayPool<byte> ScanBuffers = ArrayPool<byte>.Create(512 * 1024, 1);

    private static IEnumerable<string> ReadMarked(FileStream stream, long start, int count,
        byte[][] markers, JsonLineCursor? cursor)
    {
        var buffer = ScanBuffers.Rent(512 * 1024);
        try
        {
            stream.Position = Math.Max(0, start - 1);
            var discard = start > 0 && stream.ReadByte() != '\n';
            int consumed = 0, carry = 0;
            long next = start;
            while (consumed < count)
            {
                var read = stream.Read(buffer, carry, Math.Min(count - consumed, buffer.Length - carry));
                if (read == 0) break;
                var origin = start + consumed - carry;
                consumed += read;
                var end = carry + read;
                var offset = 0;
                while (offset < end)
                {
                    var nl = buffer.AsSpan(offset, end - offset).IndexOf((byte)'\n');
                    if (nl < 0 && consumed < count) break;
                    var length = nl < 0 ? end - offset : nl;
                    if (length > 0 && buffer[offset + length - 1] == '\r') length--;
                    if (!discard && length is > 0 and <= MaxStatusRecordBytes &&
                        ContainsMarker(buffer, offset, length, markers))
                    {
                        var line = Encoding.UTF8.GetString(buffer, offset, length);
                        yield return origin + offset == start ? line.TrimStart('\uFEFF') : line;
                    }
                    if (nl < 0) { offset = end; break; }
                    offset += nl + 1;
                    next = origin + offset;
                    discard = false;
                }
                // Keep at most one partial record. A trailing CR may precede a split LF.
                carry = end - offset;
                if (carry > MaxStatusRecordBytes + 1) discard = true;
                if (discard) carry = 0;
                if (carry > 0 && offset > 0) Buffer.BlockCopy(buffer, offset, buffer, 0, carry);
            }
            cursor?.Advance(next, consumed);
        }
        finally { ScanBuffers.Return(buffer); }
    }

    internal static IEnumerable<string> Read(string path, int maxBytes, string[]? markers = null, JsonLineCursor? cursor = null, bool compactTools = false)
    {
        var encodedMarkers = markers?.Select(Encoding.UTF8.GetBytes).ToArray();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var fileStart = cursor?.Prepare(stream, maxBytes) ?? Math.Max(0, stream.Length - maxBytes);
        var byteCount = (int)Math.Min(maxBytes, stream.Length - fileStart);
        if (byteCount <= 0) { cursor?.Advance(fileStart, 0); yield break; }

        // WorkBuddy must still validate whole oversized tool-result envelopes.
        if (byteCount > MaxStatusRecordBytes && encodedMarkers != null && !compactTools)
        {
            foreach (var line in ReadMarked(stream, fileStart, byteCount, encodedMarkers, cursor)) yield return line;
            yield break;
        }
        var buffer = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            var skipPartialFirstLine = false;
            if (fileStart > 0)
            {
                stream.Position = fileStart - 1;
                skipPartialFirstLine = stream.ReadByte() != (byte)'\n';
            }
            stream.Seek(fileStart, SeekOrigin.Begin);
            var read = 0;
            while (read < byteCount)
            {
                var count = stream.Read(buffer, read, byteCount - read);
                if (count == 0) break;
                read += count;
            }

            var lineStart = 0;
            if (skipPartialFirstLine)
            {
                var newline = buffer.AsSpan(0, read).IndexOf((byte)'\n');
                lineStart = newline < 0 ? read : newline + 1;
            }

            var nextOffset = fileStart + lineStart;
            while (lineStart <= read)
            {
                int next = buffer.AsSpan(lineStart, read - lineStart).IndexOf((byte)'\n');
                int index = next < 0 ? read : lineStart + next;
                if (index < read) nextOffset = fileStart + index + 1;
                var length = index - lineStart;
                if (length > 0 && buffer[lineStart + length - 1] == (byte)'\r') length--;
                if (length is > 0 and <= MaxStatusRecordBytes)
                {
                    if (encodedMarkers is not null && !ContainsMarker(buffer, lineStart, length, encodedMarkers))
                    {
                        lineStart = index + 1;
                        continue;
                    }
                    // WorkBuddy only needs the root callId for tool results. Validate the complete
                    // record in UTF-8 before discarding its potentially very large output.
                    if (compactTools && length >= 4096 &&
                        buffer.AsSpan(lineStart, length).IndexOf("function_call_result"u8) >= 0 &&
                        ToolResultEnvelope(buffer.AsSpan(lineStart, length)) is { } compact)
                    {
                        yield return compact;
                        lineStart = index + 1;
                        continue;
                    }
                    var line = Encoding.UTF8.GetString(buffer, lineStart, length);
                    yield return lineStart == 0 ? line.TrimStart('\uFEFF') : line;
                }
                else if (length > MaxStatusRecordBytes && index < read
                    && (encodedMarkers is null || ContainsMarker(buffer, lineStart, length, encodedMarkers))
                    && ToolResultEnvelope(buffer.AsSpan(lineStart, length)) is { } envelope)
                {
                    yield return envelope;
                }
                lineStart = index + 1;
            }
            cursor?.Advance(nextOffset, read);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // Utf8JsonReader walks the existing bounded byte buffer without materializing large outputs.
    // Validate the complete record and only accept root-level lifecycle identifiers.
    private static string? ToolResultEnvelope(ReadOnlySpan<byte> line)
    {
        try
        {
            var reader = new Utf8JsonReader(line);
            string? type = null, callId = null;
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1) continue;
                var isType = reader.ValueTextEquals("type");
                var isCallId = reader.ValueTextEquals("callId");
                if (!reader.Read()) return null;
                if (reader.TokenType != JsonTokenType.String)
                {
                    if (isType || isCallId) return null;
                    reader.Skip();
                    continue;
                }
                if ((isType && type != null) || (isCallId && callId != null)) return null;
                if (isType && reader.ValueSpan.Length <= 64) type = reader.GetString();
                if (isCallId && reader.ValueSpan.Length <= 512) callId = reader.GetString();
            }
            return type == "function_call_result" && !string.IsNullOrWhiteSpace(callId)
                ? JsonSerializer.Serialize(new { type, callId }) : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool ContainsMarker(byte[] buffer, int start, int length, byte[][] markers)
    {
        foreach (var marker in markers)
            if (buffer.AsSpan(start, length).IndexOf(marker) >= 0) return true;
        return false;
    }
}
