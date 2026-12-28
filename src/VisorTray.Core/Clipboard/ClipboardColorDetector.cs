using System.Globalization;
using System.Text.RegularExpressions;

namespace VisorTray.Core.Clipboard;

public static partial class ClipboardColorDetector
{
    public static bool TryParseColor(string? input, out string normalizedHex)
    {
        normalizedHex = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string trimmed = input.Trim();
        if (trimmed.Length > 40)
        {
            return false;
        }

        Match hexMatch = HexColorRegex().Match(trimmed);
        if (hexMatch.Success)
        {
            string digits = hexMatch.Groups[1].Value;
            normalizedHex = digits.Length switch
            {
                3 => $"#{digits[0]}{digits[0]}{digits[1]}{digits[1]}{digits[2]}{digits[2]}".ToUpperInvariant(),
                4 => $"#{digits[0]}{digits[0]}{digits[1]}{digits[1]}{digits[2]}{digits[2]}".ToUpperInvariant(),
                6 => $"#{digits}".ToUpperInvariant(),
                8 => $"#{digits[..6]}".ToUpperInvariant(),
                _ => string.Empty
            };
            return normalizedHex.Length == 7;
        }

        Match rgbMatch = RgbColorRegex().Match(trimmed);
        if (rgbMatch.Success &&
            int.TryParse(rgbMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) &&
            int.TryParse(rgbMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int g) &&
            int.TryParse(rgbMatch.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) &&
            r is >= 0 and <= 255 &&
            g is >= 0 and <= 255 &&
            b is >= 0 and <= 255)
        {
            normalizedHex = $"#{r:X2}{g:X2}{b:X2}";
            return true;
        }

        Match hslMatch = HslColorRegex().Match(trimmed);
        if (hslMatch.Success &&
            double.TryParse(hslMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double h) &&
            double.TryParse(hslMatch.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) &&
            double.TryParse(hslMatch.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double l) &&
            s is >= 0 and <= 100 &&
            l is >= 0 and <= 100)
        {
            var (hr, hg, hb) = HslToRgb(((h % 360) + 360) % 360, s / 100.0, l / 100.0);
            normalizedHex = $"#{hr:X2}{hg:X2}{hb:X2}";
            return true;
        }

        return false;
    }

    private static (byte R, byte G, byte B) HslToRgb(double h, double s, double l)
    {
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c / 2.0;

        (double r1, double g1, double b1) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return (
            (byte)Math.Clamp((int)Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round((b1 + m) * 255.0), 0, 255));
    }

    [GeneratedRegex(@"^#([0-9a-fA-F]{3}|[0-9a-fA-F]{4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")]
    private static partial Regex HexColorRegex();

    [GeneratedRegex(@"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*(?:0?\.\d+|1(?:\.0+)?|0|\d{1,3}%))?\s*\)$", RegexOptions.IgnoreCase)]
    private static partial Regex RgbColorRegex();

    [GeneratedRegex(@"^hsla?\(\s*(\d{1,3}(?:\.\d+)?)\s*,\s*(\d{1,3}(?:\.\d+)?)%\s*,\s*(\d{1,3}(?:\.\d+)?)%(?:\s*,\s*(?:0?\.\d+|1(?:\.0+)?|0|\d{1,3}%))?\s*\)$", RegexOptions.IgnoreCase)]
    private static partial Regex HslColorRegex();
}
