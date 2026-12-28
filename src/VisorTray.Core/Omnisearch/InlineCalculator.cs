using System.Globalization;
using System.Text.RegularExpressions;

namespace VisorTray.Core.Omnisearch;

/// <summary>
/// 100% offline recursive-descent arithmetic evaluator supporting +, -, *, /, %, ^,
/// parentheses, "X% of Y", pi/e constants, and basic math functions (sqrt, abs, round, floor, ceil).
/// </summary>
public static partial class InlineCalculator
{
    public static bool LooksLikeMathExpression(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string s = input.Trim();
        if (PercentOfPattern().IsMatch(s))
        {
            return true;
        }

        bool hasDigit = false;
        bool hasOperatorOrFunc = false;

        foreach (char c in s)
        {
            if (char.IsDigit(c))
            {
                hasDigit = true;
            }
            else if (c is '+' or '-' or '*' or '/' or '^' or '%' or '(' or ')')
            {
                hasOperatorOrFunc = true;
            }
        }

        if (!hasDigit)
        {
            return false;
        }

        if (hasOperatorOrFunc)
        {
            return true;
        }

        // Also match "1920x1080" style multiplication
        return MultiplyXPattern().IsMatch(s);
    }

    public static bool TryEvaluate(string? expression, out string formattedResult)
    {
        formattedResult = string.Empty;
        if (string.IsNullOrWhiteSpace(expression))
        {
            return false;
        }

        string s = expression.Trim();

        // Friendly percentage helper: "15% of 240" -> "(15 / 100) * 240"
        Match pctMatch = PercentOfPattern().Match(s);
        if (pctMatch.Success &&
            double.TryParse(pctMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pct) &&
            double.TryParse(pctMatch.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double total))
        {
            double pctVal = (pct / 100.0) * total;
            return TryFormatNumber(pctVal, out formattedResult);
        }

        // Normalize visual multiply signs and "1920x1080"
        s = s.Replace('×', '*').Replace('÷', '/').Replace(",", string.Empty);
        s = MultiplyXPattern().Replace(s, "$1*$2");

        try
        {
            var parser = new ExpressionParser(s);
            double value = parser.ParseExpression();
            parser.SkipWhitespace();
            if (!parser.IsAtEnd)
            {
                return false;
            }

            return TryFormatNumber(value, out formattedResult);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryFormatNumber(double value, out string formatted)
    {
        formatted = string.Empty;
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return false;
        }

        // Snap floating-point dust (e.g., 0.1 + 0.2 = 0.30000000000000004) cleanly
        double rounded = Math.Round(value, 10, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded) < 1e-12)
        {
            rounded = 0.0;
        }

        formatted = rounded == Math.Truncate(rounded) && Math.Abs(rounded) < 1e15
            ? ((long)rounded).ToString("N0", CultureInfo.InvariantCulture)
            : rounded.ToString("0.##########", CultureInfo.InvariantCulture);
        return true;
    }

    private ref struct ExpressionParser(string input)
    {
        private readonly string _input = input;
        private int _pos = 0;

        public readonly bool IsAtEnd => _pos >= _input.Length;

        public void SkipWhitespace()
        {
            while (_pos < _input.Length && char.IsWhiteSpace(_input[_pos]))
            {
                _pos++;
            }
        }

        public double ParseExpression()
        {
            double left = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (Match('+'))
                {
                    left += ParseTerm();
                }
                else if (Match('-'))
                {
                    left -= ParseTerm();
                }
                else
                {
                    return left;
                }
            }
        }

        private double ParseTerm()
        {
            double left = ParsePower();
            while (true)
            {
                SkipWhitespace();
                if (Match('*'))
                {
                    left *= ParsePower();
                }
                else if (Match('/'))
                {
                    double right = ParsePower();
                    if (Math.Abs(right) < 1e-15)
                    {
                        throw new DivideByZeroException();
                    }

                    left /= right;
                }
                else if (Match('%'))
                {
                    double right = ParsePower();
                    if (Math.Abs(right) < 1e-15)
                    {
                        throw new DivideByZeroException();
                    }

                    left %= right;
                }
                else
                {
                    return left;
                }
            }
        }

        private double ParsePower()
        {
            double baseVal = ParseUnary();
            SkipWhitespace();
            if (Match('^'))
            {
                double exp = ParsePower();
                return Math.Pow(baseVal, exp);
            }

            return baseVal;
        }

        private double ParseUnary()
        {
            SkipWhitespace();
            if (Match('+')) return ParseUnary();
            if (Match('-')) return -ParseUnary();
            return ParsePrimary();
        }

        private double ParsePrimary()
        {
            SkipWhitespace();
            if (Match('('))
            {
                double inner = ParseExpression();
                SkipWhitespace();
                if (!Match(')'))
                {
                    throw new FormatException("Missing closing parenthesis.");
                }

                return inner;
            }

            if (_pos < _input.Length && char.IsLetter(_input[_pos]))
            {
                int start = _pos;
                while (_pos < _input.Length && char.IsLetter(_input[_pos]))
                {
                    _pos++;
                }

                string ident = _input[start.._pos].ToLowerInvariant();
                if (ident == "pi") return Math.PI;
                if (ident == "e") return Math.E;

                SkipWhitespace();
                if (!Match('('))
                {
                    throw new FormatException($"Unknown identifier: {ident}");
                }

                double arg = ParseExpression();
                SkipWhitespace();
                if (!Match(')'))
                {
                    throw new FormatException("Missing closing parenthesis in function call.");
                }

                return ident switch
                {
                    "sqrt" => arg >= 0 ? Math.Sqrt(arg) : throw new ArgumentOutOfRangeException(nameof(arg)),
                    "abs" => Math.Abs(arg),
                    "round" => Math.Round(arg, MidpointRounding.AwayFromZero),
                    "floor" => Math.Floor(arg),
                    "ceil" or "ceiling" => Math.Ceiling(arg),
                    _ => throw new FormatException($"Unknown function: {ident}")
                };
            }

            int numStart = _pos;
            bool sawDot = false;
            while (_pos < _input.Length)
            {
                char c = _input[_pos];
                if (char.IsDigit(c))
                {
                    _pos++;
                }
                else if (c == '.' && !sawDot)
                {
                    sawDot = true;
                    _pos++;
                }
                else
                {
                    break;
                }
            }

            if (_pos == numStart)
            {
                throw new FormatException("Expected number.");
            }

            string token = _input[numStart.._pos];
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            {
                throw new FormatException($"Invalid number: {token}");
            }

            return number;
        }

        private bool Match(char expected)
        {
            if (_pos < _input.Length && _input[_pos] == expected)
            {
                _pos++;
                return true;
            }

            return false;
        }
    }

    [GeneratedRegex(@"^\s*(-?\d+(?:\.\d+)?)\s*%\s+of\s+(-?\d+(?:\.\d+)?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PercentOfPattern();

    [GeneratedRegex(@"(\d)\s*[xX]\s*(\d)")]
    private static partial Regex MultiplyXPattern();
}
