using System.Text;

namespace Prism.Agents.Security;

/// <summary>Reads an answer's body within a limit (design 06, sections 5 and 8; NFR-REL-3), so that a destination cannot fill the host's memory.
/// The rest of the body is not read.</summary>
public static class CappedContent
{
    /// <summary>The body of an answer as text, at most <paramref name="maxBytes"/> of it, and whether it was cut. The text is decoded with the
    /// answer's character set, or UTF-8; a character cut at the limit is dropped.</summary>
    /// <param name="response">The answer.</param>
    /// <param name="maxBytes">The most bytes read; zero or more.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The text, and whether the body was longer than the limit.</returns>
    public static async Task<(string Text, bool Truncated)> ReadAsStringAsync(HttpResponseMessage response, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        var (bytes, truncated) = await ReadAsBytesAsync(response, maxBytes, cancellationToken).ConfigureAwait(false);
        var encoding = response.Content.Headers.ContentType?.CharSet is { Length: > 0 } charset && Named(charset) is { } named ? named : Encoding.UTF8;
        var length = truncated && encoding.CodePage == Encoding.UTF8.CodePage ? Utf8Boundary(bytes) : bytes.Length;
        return (encoding.GetString(bytes, 0, length), truncated);
    }

    /// <summary>The body of an answer, at most <paramref name="maxBytes"/> of it, and whether it was cut.</summary>
    /// <param name="response">The answer.</param>
    /// <param name="maxBytes">The most bytes read; zero or more, below 2 GiB.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The bytes, and whether the body was longer than the limit.</returns>
    public static async Task<(byte[] Bytes, bool Truncated)> ReadAsBytesAsync(HttpResponseMessage response, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(maxBytes, int.MaxValue);
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var kept = new MemoryStream();
            var buffer = new byte[81920];
            while (kept.Length <= maxBytes)
            {
                var room = (int)Math.Min(buffer.Length, maxBytes + 1 - kept.Length);
                var count = await stream.ReadAsync(buffer.AsMemory(0, room), cancellationToken).ConfigureAwait(false);
                if (count == 0)
                {
                    break;
                }

                kept.Write(buffer, 0, count);
            }

            var truncated = kept.Length > maxBytes;
            var bytes = kept.ToArray();
            return (truncated ? bytes[..(int)maxBytes] : bytes, truncated);
        }
    }

    // The length of the longest prefix that ends on a whole UTF-8 character.
    private static int Utf8Boundary(byte[] bytes)
    {
        var end = bytes.Length;
        var start = end;
        while (start > 0 && end - start < 4 && (bytes[start - 1] & 0xC0) == 0x80)
        {
            start--;
        }

        if (start == 0)
        {
            return end;
        }

        var lead = bytes[start - 1];
        var needed = lead >= 0xF0 ? 4 : lead >= 0xE0 ? 3 : lead >= 0xC0 ? 2 : 1;
        return end - (start - 1) >= needed ? end : start - 1;
    }

    private static Encoding? Named(string name)
    {
        try
        {
            return Encoding.GetEncoding(name.Trim('"'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
