using System.Security.Cryptography;
using Jellyfin.Plugin.PocketId.SignIn;
using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.Pictures;

/// <summary>A picture whose size and type have been checked.</summary>
/// <param name="Content">The file.</param>
/// <param name="Extension">The file extension for what it really is, with the dot.</param>
public sealed record Picture(byte[] Content, string Extension)
{
    /// <summary>Gets a hash that names the content.</summary>
    public string Hash { get; } = Convert.ToHexStringLower(SHA256.HashData(Content))[..32];
}

/// <summary>The picture is not used.</summary>
/// <param name="reason">A fixed word for the log. Never text from a response.</param>
public sealed class PictureRefusedException(string reason) : Exception(reason);

/// <summary>Reads a person's picture from the configured Pocket ID, and from nowhere else.</summary>
/// <param name="pocketId">Pocket ID.</param>
public sealed class PictureDownload(PocketIdClient pocketId)
{
    /// <summary>Pocket ID makes pictures of 300 by 300 pixels, which stay far below this.</summary>
    internal const int MaxBytes = 2 * 1024 * 1024;

    private static readonly string[] AllowedTypes = ["image/png", "image/jpeg", "image/webp"];

    private static ReadOnlySpan<byte> Png => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static ReadOnlySpan<byte> Jpeg => [0xFF, 0xD8, 0xFF];

    /// <summary>Gets the time for the whole download.</summary>
    internal TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Checks the <c>picture</c> claim. Only the one address that Pocket ID uses for this person is allowed, so the claim
    /// cannot send the server anywhere else.
    /// </summary>
    /// <param name="person">The person.</param>
    /// <param name="claim">The claim.</param>
    /// <returns>Whether it is that address.</returns>
    public static bool IsPictureOf(PersonKey person, string? claim) =>
        Guid.TryParseExact(person.Subject, "D", out _) && claim == AddressOf(person);

    /// <summary>Reads the picture.</summary>
    /// <param name="person">The person, whose claim has been checked.</param>
    /// <param name="cancellationToken">Stops the download.</param>
    /// <returns>The picture.</returns>
    /// <exception cref="PictureRefusedException">The answer is not a picture that can be used.</exception>
    public async Task<Picture> GetAsync(PersonKey person, CancellationToken cancellationToken)
    {
        // The client's own time limit ends with the headers.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Limit);
        using var client = pocketId.CreateHttpClient();
        // Pocket ID lets proxies keep a picture for 15 minutes, except with this parameter.
        using var response = await client.GetAsync(
            AddressOf(person) + "?skipCache=1", HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        if (response.StatusCode != System.Net.HttpStatusCode.OK)
        {
            throw new PictureRefusedException("status_" + (int)response.StatusCode);
        }

        if (!AllowedTypes.Contains(response.Content.Headers.ContentType?.MediaType, StringComparer.OrdinalIgnoreCase))
        {
            throw new PictureRefusedException("not_a_picture");
        }

        var content = await ReadAsync(response.Content, limit.Token).ConfigureAwait(false);
        return new Picture(content, ExtensionOf(content) ?? throw new PictureRefusedException("not_a_picture"));
    }

    private static string AddressOf(PersonKey person) => $"{person.Issuer}/api/users/{person.Subject}/profile-picture.png";

    /// <summary>Counts what arrives, because the length in the header is only a claim, and may be missing.</summary>
    private static async Task<byte[]> ReadAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var result = new MemoryStream();
            var part = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(part, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (result.Length + read > MaxBytes)
                {
                    throw new PictureRefusedException("too_large");
                }

                result.Write(part, 0, read);
            }

            return result.ToArray();
        }
    }

    /// <summary>Looks at how the file begins. SVG is left out on purpose: it can hold scripts.</summary>
    private static string? ExtensionOf(ReadOnlySpan<byte> content) =>
        content.StartsWith(Png) ? ".png"
        : content.StartsWith(Jpeg) ? ".jpg"
        : content.Length >= 12 && content.StartsWith("RIFF"u8) && content[8..].StartsWith("WEBP"u8) ? ".webp"
        : null;
}
