namespace PrismRag.SharedKernel;

/// <summary>
/// Base32 text encoding with the alphabet of RFC 4648, in lower case and without padding. It yields
/// identifiers that are safe in URLs, file names and case-insensitive stores.
/// </summary>
internal static class Base32
{
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";
    private const int BitsPerCharacter = 5;

    public static string Encode(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return string.Empty;
        }

        var length = ((data.Length * 8) + BitsPerCharacter - 1) / BitsPerCharacter;
        return string.Create(length, data, static (characters, bytes) =>
        {
            var buffer = 0;
            var bitsInBuffer = 0;
            var position = 0;

            foreach (var value in bytes)
            {
                buffer = (buffer << 8) | value;
                bitsInBuffer += 8;

                while (bitsInBuffer >= BitsPerCharacter)
                {
                    bitsInBuffer -= BitsPerCharacter;
                    characters[position++] = Alphabet[(buffer >> bitsInBuffer) & 0x1F];
                }
            }

            if (bitsInBuffer > 0)
            {
                characters[position] = Alphabet[(buffer << (BitsPerCharacter - bitsInBuffer)) & 0x1F];
            }
        });
    }
}
