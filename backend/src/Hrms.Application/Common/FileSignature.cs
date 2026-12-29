namespace Hrms.Application.Common;

/// <summary>Checks what a file really is from its first bytes, so a renamed file cannot pass as a PDF or a picture.</summary>
public static class FileSignature
{
    public static bool Matches(ReadOnlySpan<byte> content, string extension) => extension.ToLowerInvariant() switch
    {
        ".pdf" => content.StartsWith("%PDF-"u8),
        ".jpg" or ".jpeg" => content.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }),
        ".png" => content.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
        _ => false,
    };
}
