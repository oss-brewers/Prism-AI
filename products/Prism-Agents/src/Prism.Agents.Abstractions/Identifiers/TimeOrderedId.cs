using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Prism.Agents;

/// <summary>Generates version 7 UUIDs that sort in the order they were made (design 01, section 9; RFC 9562, section 6.2, method 1): the
/// 48-bit millisecond timestamp of the clock, then a 12-bit counter that orders the identifiers of one millisecond, then random bits.
/// Each clock has its own sequence, so a test's fake clock does not move the identifiers of the system clock.</summary>
internal static class TimeOrderedId
{
    private const int CounterMax = 0xFFF;
    private static readonly ConditionalWeakTable<TimeProvider, Sequence> Sequences = new();

    public static string Next(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        var (milliseconds, counter) = Sequences.GetValue(time, static _ => new Sequence()).Advance(time.GetUtcNow().ToUnixTimeMilliseconds());
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes[8..]);
        for (var i = 0; i < 6; i++)
        {
            bytes[i] = (byte)(milliseconds >> (8 * (5 - i)));
        }

        bytes[6] = (byte)(0x70 | ((counter >> 8) & 0x0F));
        bytes[7] = (byte)counter;
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true).ToString("D");
    }

    private sealed class Sequence
    {
        private readonly Lock _gate = new();
        private long _milliseconds = long.MinValue;
        private int _counter;

        public (long Milliseconds, int Counter) Advance(long now)
        {
            lock (_gate)
            {
                if (now > _milliseconds)
                {
                    _milliseconds = now;
                    _counter = RandomNumberGenerator.GetInt32(0, (CounterMax + 1) / 2);
                }
                else if (++_counter > CounterMax)
                {
                    // The counter of this millisecond is spent, or the clock went back: borrow the next millisecond so that the order holds.
                    _milliseconds++;
                    _counter = 0;
                }

                return (_milliseconds, _counter);
            }
        }
    }
}
