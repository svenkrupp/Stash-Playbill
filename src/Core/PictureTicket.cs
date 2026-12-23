using System;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace StashPlaybill.Core;

/// <summary>
/// A picture's address with a signature on it. An img tag can't log in, so the address itself has to prove that Playbill
/// handed it out: without the key nobody can ask for another picture than the ones that were offered.
/// </summary>
public static class PictureTicket
{
    private const int Sign = 16;

    public static string Make(byte[] key, string what)
    {
        var bytes = Encoding.UTF8.GetBytes(what);
        return Base64Url.EncodeToString(bytes) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(key, bytes).AsSpan(0, Sign));
    }

    /// <summary>What was signed, or null when it isn't one of ours.</summary>
    public static string? Read(byte[] key, string? ticket)
    {
        var parts = (ticket ?? string.Empty).Split('.');
        if (parts.Length != 2)
        {
            return null;
        }

        try
        {
            var bytes = Base64Url.DecodeFromChars(parts[0]);
            return CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, bytes).AsSpan(0, Sign), Base64Url.DecodeFromChars(parts[1])) ? Encoding.UTF8.GetString(bytes) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
