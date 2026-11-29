using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FilesIo.Application.Uploads;

public static partial class FileNameRules
{
    public const string DefaultContentType = "application/octet-stream";

    private static readonly string[] ReservedWindowsNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    /// <summary>Returns an error message, or <c>null</c> when the display name is acceptable.</summary>
    public static string? ValidateFileName(string? fileName, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "File name is required.";
        }

        if (fileName.Length > maxLength)
        {
            return $"File name must be at most {maxLength} characters.";
        }

        if (!string.Equals(fileName, fileName.Trim(), StringComparison.Ordinal))
        {
            return "File name must not start or end with whitespace.";
        }

        var remaining = fileName.AsSpan();
        while (!remaining.IsEmpty)
        {
            // Rejects lone surrogates, which EnumerateRunes would silently turn into U+FFFD.
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
            {
                return "File name contains unsupported characters.";
            }

            remaining = remaining[consumed..];
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return "File name contains unsupported characters.";
            }

            // U+FFFD indicates a client-side decoding error; reject rather than store garbage.
            if (rune.Value is 0xFFFD or '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                return "File name must not contain path separators or reserved characters.";
            }
        }

        if (fileName.EndsWith('.'))
        {
            return "File name must not consist of or end with dots.";
        }

        var stem = fileName.Split('.')[0];
        if (ReservedWindowsNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
        {
            return "File name is reserved.";
        }

        return null;
    }

    /// <summary>Normalizes a declared MIME type; returns <c>null</c> when it is malformed.</summary>
    public static string? NormalizeContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return DefaultContentType;
        }

        var trimmed = contentType.Trim();
        if (trimmed.Length > 127 || !MimeType().IsMatch(trimmed))
        {
            return null;
        }

        return trimmed.ToLowerInvariant();
    }

    /// <summary>
    /// Builds an <c>attachment</c> Content-Disposition with an ASCII fallback and an RFC 5987 UTF-8 name.
    /// Input must already pass <see cref="ValidateFileName"/>.
    /// </summary>
    public static string AttachmentContentDisposition(string fileName)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        var fallback = new StringBuilder(fileName.Length);
        foreach (var c in fileName)
        {
            fallback.Append(c is >= ' ' and <= '~' and not '"' and not '\\' and not ';' and not '%' ? c : '_');
        }

        return $"attachment; filename=\"{fallback}\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
    }

    // type "/" subtype using RFC 6838 restricted-name characters; parameters are not accepted.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9!#$&^_.+-]{0,62}/[A-Za-z0-9][A-Za-z0-9!#$&^_.+-]{0,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex MimeType();
}
