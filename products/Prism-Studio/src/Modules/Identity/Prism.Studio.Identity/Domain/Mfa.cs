using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Domain;

/// <summary>
/// Time-based one-time passwords (RFC 6238 over RFC 4226): HMAC-SHA1, six digits, a step of 30 seconds, the parameters
/// every authenticator app reads from an <c>otpauth://</c> URI. A code is accepted in the current step and the steps
/// either side of it (<see cref="Window"/>), for clocks that drift, and a step once used is not accepted again.
/// </summary>
internal static class Totp
{
    /// <summary>The digits of a code.</summary>
    public const int Digits = 6;

    /// <summary>The length of a step, in seconds.</summary>
    public const int StepSeconds = 30;

    /// <summary>The steps accepted before and after the current one: one each way, so a code lives about 90 seconds.</summary>
    public const int Window = 1;

    /// <summary>The bytes of a secret: 160 bits, as RFC 4226 recommends for HMAC-SHA1.</summary>
    public const int SecretBytes = 20;

    /// <summary>A new secret from the cryptographic random number generator.</summary>
    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(SecretBytes);

    /// <summary>The step a moment falls in: the 30-second periods since the Unix epoch.</summary>
    public static long StepAt(DateTimeOffset now) => now.ToUnixTimeSeconds() / StepSeconds;

    /// <summary>The code of a step (RFC 4226, section 5.3: dynamic truncation of the HMAC of the step's counter).</summary>
    public static string Code(ReadOnlySpan<byte> secret, long step, int digits = Digits)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
#pragma warning disable CA5350 // RFC 6238 time-based codes are HMAC-SHA-1, as every authenticator app computes them; the secret is 160 bits.
        HMACSHA1.HashData(secret, counter, hash);
#pragma warning restore CA5350
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        var modulus = (int)Math.Pow(10, digits);
        return (binary % modulus).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
    }

    /// <summary>
    /// The step whose code the given one is, among the current step and <see cref="Window"/> either side, skipping steps
    /// up to <paramref name="lastUsedStep"/> so that a code works once; null when none matches. Spaces and hyphens in
    /// the code are ignored.
    /// </summary>
    public static long? Match(ReadOnlySpan<byte> secret, string? code, DateTimeOffset now, long? lastUsedStep)
    {
        var typed = Normalise(code);
        if (typed is null)
        {
            return null;
        }

        var current = StepAt(now);
        long? matched = null;

        // Every step of the window is computed, whichever matches, so that the time taken says nothing of which did.
        for (var step = current - Window; step <= current + Window; step++)
        {
            var expected = Encoding.ASCII.GetBytes(Code(secret, step));
            if (CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(typed)) && (lastUsedStep is null || step > lastUsedStep) && matched is null)
            {
                matched = step;
            }
        }

        return matched;
    }

    /// <summary>The URI an authenticator app reads, as a QR code or typed in (the Key Uri Format of the authenticator apps).</summary>
    public static string Uri(string issuer, string account, string base32Secret) =>
        $"otpauth://totp/{System.Uri.EscapeDataString(issuer)}:{System.Uri.EscapeDataString(account)}?secret={base32Secret}&issuer={System.Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";

    private static string? Normalise(string? code)
    {
        var digits = new string((code ?? string.Empty).Where(character => character is not (' ' or '-')).ToArray());
        return digits.Length == Digits && digits.All(char.IsAsciiDigit) ? digits : null;
    }
}

/// <summary>Base32 without padding (RFC 4648, section 6), the form authenticator apps take a secret in.</summary>
internal static class OtpBase32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Encode(ReadOnlySpan<byte> data)
    {
        var text = new StringBuilder(((data.Length * 8) + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var value in data)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(buffer >> (bits - 5)) & 0x1F]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            text.Append(Alphabet[(buffer << (5 - bits)) & 0x1F]);
        }

        return text.ToString();
    }

    /// <summary>The bytes of a Base32 text, case and spaces ignored; null when it is not Base32.</summary>
    public static byte[]? Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = new List<byte>(text.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var character in text.Where(character => character is not (' ' or '=')))
        {
            var value = Alphabet.IndexOf(char.ToUpperInvariant(character), StringComparison.Ordinal);
            if (value < 0)
            {
                return null;
            }

            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return [.. bytes];
    }
}

/// <summary>
/// Recovery codes: ten single-use codes of ten characters, shown once when a first second factor is set up or when the
/// user asks for new ones, and kept only as hashes. Each is 50 random bits, in an alphabet without look-alike characters.
/// </summary>
internal static class RecoveryCodes
{
    /// <summary>How many codes a set has.</summary>
    public const int Count = 10;

    private const string Alphabet = "abcdefghjkmnpqrstuvwxyz23456789";

    /// <summary>A new set of codes, as the user is shown them: <c>xxxxx-xxxxx</c>.</summary>
    public static IReadOnlyList<string> New() =>
        [.. Enumerable.Range(0, Count).Select(_ => $"{RandomNumberGenerator.GetString(Alphabet, 5)}-{RandomNumberGenerator.GetString(Alphabet, 5)}")];

    /// <summary>The hash of a code as typed: lower case, without spaces or hyphens.</summary>
    public static string Hash(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var normalised = new string(code.Where(character => character is not (' ' or '-')).Select(char.ToLowerInvariant).ToArray());
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalised)));
    }
}

/// <summary>
/// The second factors of a user (FR-ID-005), as the <c>mfa_state</c> column keeps them (design document 02): the
/// authenticator app's secret, by its reference in the secret store, never the secret itself; the last step a code was
/// accepted in; a secret being set up; and the hashes of the unused recovery codes. Passkeys are rows of their own.
/// </summary>
internal sealed record MfaState
{
    /// <summary>No second factor.</summary>
    public static MfaState None { get; } = new();

    /// <summary>The secret store's reference of the authenticator app's secret, once set up.</summary>
    public string? TotpSecret { get; init; }

    /// <summary>When the authenticator app was set up.</summary>
    public DateTimeOffset? TotpEnabledAt { get; init; }

    /// <summary>The last step a code was accepted in, so that a code is not accepted twice.</summary>
    public long? TotpLastStep { get; init; }

    /// <summary>The secret store's reference of a secret being set up, until a code of it confirms it.</summary>
    public string? PendingTotpSecret { get; init; }

    /// <summary>When the secret being set up was made.</summary>
    public DateTimeOffset? PendingTotpStartedAt { get; init; }

    /// <summary>The hashes of the recovery codes not used yet.</summary>
    public IReadOnlyList<string> RecoveryCodes { get; init; } = [];

    /// <summary>When the recovery codes were made.</summary>
    public DateTimeOffset? RecoveryCodesIssuedAt { get; init; }

    /// <summary>Whether an authenticator app is set up.</summary>
    [JsonIgnore]
    public bool TotpEnabled => TotpSecret is not null && TotpEnabledAt is not null;
}

/// <summary>
/// A passkey of a user (FR-ID-005): a WebAuthn credential registered through the framework's passkey handler. Only
/// the public key is kept; the private key never leaves the authenticator.
/// </summary>
internal sealed class UserPasskey
{
    /// <summary>The longest name.</summary>
    public const int MaximumNameLength = 100;

    public UserPasskey(Guid id, UserId userId, byte[] credentialId, byte[] publicKey, string name, DateTimeOffset createdAt)
    {
        Id = id;
        UserId = userId;
        CredentialId = credentialId;
        PublicKey = publicKey;
        Name = name;
        CreatedAt = createdAt;
        AttestationObject = ClientDataJson = [];
    }

    private UserPasskey()
    {
        CredentialId = PublicKey = AttestationObject = ClientDataJson = [];
        Name = string.Empty;
    }

    public Guid Id { get; private set; }

    public UserId UserId { get; private set; }

    /// <summary>The credential's id, as the authenticator made it; unique over every user.</summary>
    public byte[] CredentialId { get; private set; }

    /// <summary>The COSE public key.</summary>
    public byte[] PublicKey { get; private set; }

    /// <summary>The name the user gave it, such as "Laptop".</summary>
    public string Name { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The authenticator's signature counter, which must grow with each use when it is not zero.</summary>
    public long SignCount { get; set; }

    /// <summary>How the browser may reach the authenticator, such as <c>internal</c> or <c>usb</c>.</summary>
    public string[]? Transports { get; set; }

    public bool IsUserVerified { get; set; }

    public bool IsBackupEligible { get; set; }

    public bool IsBackedUp { get; set; }

    /// <summary>The attestation object of the registration, kept as the framework hands it over.</summary>
    public byte[] AttestationObject { get; set; }

    /// <summary>The client data of the registration.</summary>
    public byte[] ClientDataJson { get; set; }

    /// <summary>When it last signed the user in.</summary>
    public DateTimeOffset? LastUsedAt { get; private set; }

    /// <summary>Records a use: the new counter and backup state, and the time.</summary>
    public void RecordUse(long signCount, bool isBackedUp, DateTimeOffset now)
    {
        SignCount = signCount;
        IsBackedUp = isBackedUp;
        LastUsedAt = now;
    }

    /// <summary>Renames it.</summary>
    public void Rename(string name) => Name = name;
}

/// <summary>The second-factor methods, by their wire names.</summary>
internal static class SecondFactorMethods
{
    public const string Totp = "totp";
    public const string RecoveryCode = "recovery_code";
    public const string Passkey = "passkey";
}
