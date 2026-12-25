using System.Buffers.Binary;

namespace Jellyfin.Plugin.PocketId.Pictures;

/// <summary>
/// Reads what a picture says about itself, without decoding it. A small file can say that it has a huge number of pixels, and
/// Jellyfin would need the memory for all of them as soon as somebody looks at it.
/// </summary>
internal static class PictureHeader
{
    /// <summary>The largest width and height. Pocket ID makes pictures of 300 by 300 pixels.</summary>
    internal const int MaxSide = 4096;

    private static ReadOnlySpan<byte> PngStart => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];

    /// <summary>Checks the type and the size. SVG is left out on purpose: it can hold scripts.</summary>
    /// <param name="content">The file.</param>
    /// <returns>The file extension for what it is, with the dot.</returns>
    /// <exception cref="PictureRefusedException">It is no picture, too large, or does not say how large it is.</exception>
    public static string Check(ReadOnlySpan<byte> content)
    {
        var (extension, size) =
            content.StartsWith(PngStart) ? (".png", SizeOfPng(content[PngStart.Length..]))
            : content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]) ? (".jpg", SizeOfJpeg(content[2..]))
            : content.Length > 12 && content.StartsWith("RIFF"u8) && content[8..].StartsWith("WEBP"u8) ? (".webp", SizeOfWebP(content[12..]))
            : (string.Empty, null);
        return size switch
        {
            null or (0, _) or (_, 0) => throw new PictureRefusedException("not_a_picture"),
            ( > MaxSide, _) or (_, > MaxSide) => throw new PictureRefusedException("too_many_pixels"),
            _ => extension,
        };
    }

    private static (uint Width, uint Height)? SizeOfPng(ReadOnlySpan<byte> header) => header.Length < 8
        ? null
        : (BinaryPrimitives.ReadUInt32BigEndian(header), BinaryPrimitives.ReadUInt32BigEndian(header[4..]));

    /// <summary>Goes from segment to segment until the one that begins the picture.</summary>
    private static (uint Width, uint Height)? SizeOfJpeg(ReadOnlySpan<byte> rest)
    {
        while (rest.Length >= 4 && rest[0] == 0xFF)
        {
            var marker = rest[1];
            if (marker == 0xFF)
            {
                rest = rest[1..];
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(rest[2..]);

            // C4, C8 and CC are tables. Below C0 and from D0 to DA there is no segment with a length, or the data begins.
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return rest.Length < 9
                    ? null
                    : (BinaryPrimitives.ReadUInt16BigEndian(rest[7..]), BinaryPrimitives.ReadUInt16BigEndian(rest[5..]));
            }

            if (marker is < 0xC0 or (>= 0xD0 and <= 0xDA) || length < 2 || rest.Length < 2 + length)
            {
                return null;
            }

            rest = rest[(2 + length)..];
        }

        return null;
    }

    /// <summary>The first part is a lossy or lossless picture, or says how large everything together is.</summary>
    private static (uint Width, uint Height)? SizeOfWebP(ReadOnlySpan<byte> part)
    {
        // Lossless pictures can be shorter than the header of the others.
        if (part.StartsWith("VP8L"u8) && part.Length >= 13 && part[8] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(part[9..]);
            return ((bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1);
        }

        return part.Length < 18 ? null
            : part.StartsWith("VP8X"u8) ? (UInt24(part[12..]) + 1, UInt24(part[15..]) + 1)
            : part.StartsWith("VP8 "u8) && part[11..].StartsWith((ReadOnlySpan<byte>)[0x9D, 0x01, 0x2A])
                ? (BinaryPrimitives.ReadUInt16LittleEndian(part[14..]) & 0x3FFFu, BinaryPrimitives.ReadUInt16LittleEndian(part[16..]) & 0x3FFFu)
            : null;
    }

    private static uint UInt24(ReadOnlySpan<byte> bytes) => bytes[0] | ((uint)bytes[1] << 8) | ((uint)bytes[2] << 16);
}
