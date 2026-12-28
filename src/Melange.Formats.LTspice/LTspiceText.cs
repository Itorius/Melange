using System.Text;

namespace Melange.Formats.LTspice;

/// <summary>
/// Decodes and encodes LTspice's text files, which come as UTF-16 LE (LTspice 24 often writes it, with or
/// without a byte order mark), UTF-8, or the Windows code page of older versions.
/// </summary>
public static class LTspiceText
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes is [0xFF, 0xFE, ..])
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        // ASCII text in UTF-16 LE without a mark has a zero in every second byte.
        if (bytes.Length >= 4 && bytes[1] == 0 && bytes[3] == 0 && bytes[0] != 0)
        {
            return Encoding.Unicode.GetString(bytes);
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Latin-1 matches Windows-1252 for the characters LTspice libraries use, such as µ.
            return Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary>
    /// The bytes of a schematic or symbol in the Windows code page, one per character. LTspice 26 does not open these files in
    /// UTF-16, and takes UTF-8 for the code page. Characters it lacks are replaced as <see cref="Encodable"/> does.
    /// </summary>
    public static byte[] Encode(string text) => Encoding.Latin1.GetBytes(Encodable(text));

    /// <summary>The text with only characters <see cref="Encode"/> can write: common others spelled out (Ω as Ohm), the rest as <c>?</c>.</summary>
    public static string Encodable(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Ascii.IsValid(text))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            // Latin-1 matches Windows-1252 except for its control characters.
            result.Append(rune.Value switch
            {
                < 0x80 or (>= 0xA0 and <= 0xFF) => rune.ToString(),
                'μ' => "µ", // the Greek letter as the micro sign
                'Ω' or 0x2126 => "Ohm",
                '√' => "sqrt",
                'Δ' => "delta ",
                'π' => "pi",
                '≤' => "<=",
                '≥' => ">=",
                '≈' => "~",
                '−' or '–' or '—' => "-",
                '‘' or '’' => "'",
                '“' or '”' => "\"",
                '…' => "...",
                '→' => "->",
                '•' => "·",
                _ => "?",
            });
        }

        return result.ToString();
    }
}
