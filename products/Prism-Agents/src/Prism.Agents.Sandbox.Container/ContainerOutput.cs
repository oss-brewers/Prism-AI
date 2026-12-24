using System.Text;
using Docker.DotNet;

namespace Prism.Agents.Sandbox.Container;

/// <summary>Reads a program's two output streams (design 10, section 4): the first <c>OutputBytes</c> of each is kept and the rest is read and
/// dropped, so that a flood can neither block the program nor fill the host's memory. A stream cut at the limit ends on a whole character.</summary>
internal static class ContainerOutput
{
    /// <summary>What was read.</summary>
    /// <param name="Output">The output stream, up to the limit.</param>
    /// <param name="Error">The error stream, up to the limit.</param>
    /// <param name="Truncated">Whether either stream was cut.</param>
    public sealed record Streams(string Output, string Error, bool Truncated);

    /// <summary>Reads until the end of the streams, or until the read fails because the sandbox was stopped; what was read is kept.</summary>
    /// <param name="stream">The engine's multiplexed stream of an execution.</param>
    /// <param name="limit">The bytes kept of each stream.</param>
    /// <param name="ct">Stops the reading.</param>
    /// <returns>The two streams.</returns>
    public static async Task<Streams> ReadAsync(MultiplexedStream stream, long limit, CancellationToken ct)
    {
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        var (outputCut, errorCut) = (false, false);
        var buffer = new byte[81920];
        try
        {
            while (true)
            {
                var read = await stream.ReadOutputAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                if (read.EOF)
                {
                    break;
                }

                var toError = read.Target == MultiplexedStream.TargetStream.StandardError;
                var target = toError ? error : output;
                var room = (int)Math.Max(0, Math.Min(limit - target.Length, read.Count));
                target.Write(buffer, 0, room);
                if (read.Count > room)
                {
                    if (toError)
                    {
                        errorCut = true;
                    }
                    else
                    {
                        outputCut = true;
                    }
                }
            }
        }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The sandbox was stopped while the program wrote: what was read is kept.
        }

        return new Streams(Text(output, outputCut), Text(error, errorCut), outputCut || errorCut);
    }

    /// <summary>The text of bytes, decoded as UTF-8; when cut, a character cut at the end is dropped rather than replaced.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <param name="cut">Whether the bytes were cut at a limit.</param>
    /// <returns>The text.</returns>
    public static string Text(MemoryStream bytes, bool cut)
    {
        var data = bytes.GetBuffer().AsSpan(0, (int)bytes.Length);
        return Encoding.UTF8.GetString(cut ? data[..WholeCharacters(data)] : data);
    }

    // The length of the longest prefix that ends on a whole UTF-8 character.
    private static int WholeCharacters(ReadOnlySpan<byte> data)
    {
        var end = data.Length;
        var start = end;
        while (start > 0 && end - start < 4 && (data[start - 1] & 0xC0) == 0x80)
        {
            start--;
        }

        if (start == 0)
        {
            return end;
        }

        var lead = data[start - 1];
        var needed = lead >= 0xF0 ? 4 : lead >= 0xE0 ? 3 : lead >= 0xC0 ? 2 : 1;
        return end - (start - 1) >= needed ? end : start - 1;
    }
}
