namespace Asisya.Application.Categories;

internal static class ImageFormatDetector
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] Gif87 = "GIF87a"u8.ToArray();
    private static readonly byte[] Gif89 = "GIF89a"u8.ToArray();
    private static readonly byte[] Riff = "RIFF"u8.ToArray();
    private static readonly byte[] Webp = "WEBP"u8.ToArray();

    public static string? DetectContentType(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(Png))
        {
            return "image/png";
        }

        if (data.StartsWith(Jpeg))
        {
            return "image/jpeg";
        }

        if (data.StartsWith(Gif87) || data.StartsWith(Gif89))
        {
            return "image/gif";
        }

        if (data.Length >= 12 && data.StartsWith(Riff) && data.Slice(8, 4).SequenceEqual(Webp))
        {
            return "image/webp";
        }

        return null;
    }
}
