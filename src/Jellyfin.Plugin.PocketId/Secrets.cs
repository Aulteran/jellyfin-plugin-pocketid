using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.PocketId;

/// <summary>Random values and their hashes.</summary>
public static class Secrets
{
    /// <summary>Makes a random value of 256 bits that is safe in cookies, addresses and names.</summary>
    /// <returns>64 lowercase hexadecimal digits.</returns>
    public static string New() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>Hashes a random value, so that the value itself need not be kept.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The SHA-256 hash.</returns>
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
