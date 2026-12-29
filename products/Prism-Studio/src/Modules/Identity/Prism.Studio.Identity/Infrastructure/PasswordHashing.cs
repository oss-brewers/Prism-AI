using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Domain;

namespace Prism.Studio.Identity.Infrastructure;

/// <summary>The cost of an Argon2id hash: the memory it fills in KiB, the passes over that memory, and its lanes.</summary>
/// <param name="MemoryKib">The memory, in KiB.</param>
/// <param name="Iterations">The passes over the memory.</param>
/// <param name="Parallelism">The lanes.</param>
internal sealed record Argon2Cost(int MemoryKib, int Iterations, int Parallelism)
{
    /// <summary>
    /// The cost every new hash is made with: OWASP's minimum for Argon2id (its Password Storage Cheat Sheet), 19 MiB,
    /// two passes and one lane. A hash of a lower cost is replaced at its next sign-in.
    /// </summary>
    public static Argon2Cost Current { get; } = new(19 * 1024, 2, 1);

    /// <summary>Whether a hash of this cost is weaker than one of <paramref name="other"/> in any of the three.</summary>
    public bool IsBelow(Argon2Cost other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return MemoryKib < other.MemoryKib || Iterations < other.Iterations || Parallelism < other.Parallelism;
    }
}

/// <summary>
/// Hashes passwords with Argon2id (RFC 9106, version 1.3), memory-hard as FR-ID-002 asks, through BouncyCastle's
/// managed implementation. A hash is a PHC string, <c>$argon2id$v=19$m=19456,t=2,p=1$&lt;salt&gt;$&lt;hash&gt;</c>, with
/// a random 16-byte salt and a 32-byte hash in unpadded base64: it carries its own cost, so the cost can be raised and
/// an older hash still verifies. A hash of a lower cost than <see cref="Argon2Cost.Current"/>, and a PBKDF2 hash of the
/// framework's hasher that the platform made before (design document 07, section 2), verify and are reported as needing
/// a rehash, which the sign-in then does. A malformed or tampered hash fails, and never throws.
/// </summary>
internal sealed class Argon2PasswordHasher : Application.IPasswordHasher
{
    private const string Algorithm = "argon2id";
    private const string Version = "v=19";
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    // What a stored hash may ask for, so that a tampered row cannot make a sign-in fill memory or run without end.
    private const int MinimumSaltBytes = 8;
    private const int MaximumSaltBytes = 64;
    private const int MinimumHashBytes = 16;
    private const int MaximumHashBytes = 64;
    private const int MaximumMemoryKib = 1024 * 1024;
    private const int MaximumIterations = 32;
    private const int MaximumParallelism = 16;

    // The framework's hasher reads its own format, iteration count and PRF from each hash; it is used to verify only.
    private static readonly PasswordHasher<User> _pbkdf2 = new(Options.Create(new PasswordHasherOptions { CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3 }));

    private readonly Argon2Cost _cost;

    /// <summary>A hasher of the current cost, as every host uses.</summary>
    public Argon2PasswordHasher()
        : this(Argon2Cost.Current)
    {
    }

    /// <summary>A hasher of another cost: a test's, to make hashes cheaply or to make one of an older cost.</summary>
    internal Argon2PasswordHasher(Argon2Cost cost)
    {
        ArgumentNullException.ThrowIfNull(cost);
        _cost = cost;
    }

    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Derive(password, salt, _cost, HashBytes);
        return string.Create(CultureInfo.InvariantCulture, $"${Algorithm}${Version}$m={_cost.MemoryKib},t={_cost.Iterations},p={_cost.Parallelism}${Encode(salt)}${Encode(hash)}");
    }

    public PasswordCheck Verify(string hash, string password)
    {
        if (string.IsNullOrEmpty(hash) || password is null)
        {
            return PasswordCheck.Failed;
        }

        return hash.StartsWith('$', StringComparison.Ordinal) ? VerifyArgon2(hash, password) : VerifyPbkdf2(hash, password);
    }

    private PasswordCheck VerifyArgon2(string encoded, string password)
    {
        if (Parse(encoded) is not { } parsed)
        {
            return PasswordCheck.Failed;
        }

        var (cost, salt, expected) = parsed;
        byte[] actual;
        try
        {
            actual = Derive(password, salt, cost, expected.Length);
        }
        catch (ArgumentException)
        {
            return PasswordCheck.Failed;
        }

        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            return PasswordCheck.Failed;
        }

        return cost.IsBelow(_cost) || salt.Length < SaltBytes || expected.Length < HashBytes ? PasswordCheck.SuccessRehashNeeded : PasswordCheck.Success;
    }

    // A hash the framework's hasher made before Argon2id (PBKDF2): right or wrong, never current.
    private static PasswordCheck VerifyPbkdf2(string hash, string password)
    {
        try
        {
            return _pbkdf2.VerifyHashedPassword(null!, hash, password) == PasswordVerificationResult.Failed ? PasswordCheck.Failed : PasswordCheck.SuccessRehashNeeded;
        }
        catch (FormatException)
        {
            return PasswordCheck.Failed;
        }
    }

    /// <summary>The cost, salt and hash of a PHC string of Argon2id, or null when it is not one this hasher reads.</summary>
    private static (Argon2Cost Cost, byte[] Salt, byte[] Hash)? Parse(string encoded)
    {
        var parts = encoded.Split('$');
        if (parts.Length != 6 || parts[0].Length != 0 || parts[1] != Algorithm || parts[2] != Version)
        {
            return null;
        }

        var parameters = parts[3].Split(',');
        if (parameters.Length != 3
            || !TryParameter(parameters[0], "m=", out var memory) || !TryParameter(parameters[1], "t=", out var iterations) || !TryParameter(parameters[2], "p=", out var parallelism)
            || iterations is < 1 or > MaximumIterations || parallelism is < 1 or > MaximumParallelism || memory < 8 * parallelism || memory > MaximumMemoryKib)
        {
            return null;
        }

        return Decode(parts[4]) is { Length: >= MinimumSaltBytes and <= MaximumSaltBytes } salt && Decode(parts[5]) is { Length: >= MinimumHashBytes and <= MaximumHashBytes } hash
            ? (new Argon2Cost(memory, iterations, parallelism), salt, hash)
            : null;
    }

    private static bool TryParameter(string parameter, string name, out int value)
    {
        value = 0;
        return parameter.StartsWith(name, StringComparison.Ordinal)
            && int.TryParse(parameter.AsSpan(name.Length), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static byte[] Derive(string password, byte[] salt, Argon2Cost cost, int length)
    {
        var parameters = new Argon2Parameters.Builder(Argon2Parameters.Argon2id)
            .WithVersion(Argon2Parameters.Version13)
            .WithMemoryAsKB(cost.MemoryKib)
            .WithIterations(cost.Iterations)
            .WithParallelism(cost.Parallelism)
            .WithSalt(salt)
            .Build();
        var generator = new Argon2BytesGenerator();
        generator.Init(parameters);
        var secret = Encoding.UTF8.GetBytes(password);
        var output = new byte[length];
        try
        {
            generator.GenerateBytes(secret, output);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        return output;
    }

    // PHC strings use base64 without its padding.
    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[]? Decode(string text)
    {
        if (text.Length == 0 || text.Length % 4 == 1 || text.Contains('=', StringComparison.Ordinal))
        {
            return null;
        }

        var padded = text + new string('=', (4 - (text.Length % 4)) % 4);
        var buffer = new byte[padded.Length / 4 * 3];
        return Convert.TryFromBase64String(padded, buffer, out var written) ? buffer[..written] : null;
    }
}
