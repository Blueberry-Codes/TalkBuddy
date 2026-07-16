using System.Globalization;

namespace TalkBuddy.Services;

/// <summary>
/// Tiny recursive-descent expression evaluator for the calculate tool.
/// Supports + - * / % ^ (power), parentheses, unary minus, and decimal numbers.
/// Deliberately NOT a scripting engine — no variables, no functions, no side effects.
/// </summary>
public static class SafeCalculator
{
    public static double Evaluate(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            throw new ArgumentException("Expression is empty.");

        // Normalise friendly input: spaces, unicode operators, thousands separators ("1,000")
        var s = expression
            .Replace(" ", "").Replace(",", "")
            .Replace("×", "*").Replace("÷", "/").Replace("−", "-");

        // The parser recurses per '(' and per unary sign — an unbounded expression like
        // "((((…" thousands deep would overflow the stack, which is uncatchable and kills
        // the whole app. No legitimate arithmetic needs anywhere near this length.
        if (s.Length > 1_000)
            throw new ArgumentException("Expression is too long — keep it under 1,000 characters.");

        int pos = 0;
        var result = ParseAddSub(s, ref pos);
        if (pos != s.Length)
            throw new ArgumentException($"Unexpected character '{s[pos]}' in the expression.");
        if (double.IsNaN(result) || double.IsInfinity(result))
            throw new ArgumentException("Result is undefined (division by zero?).");
        return result;
    }

    private static double ParseAddSub(string s, ref int pos)
    {
        var value = ParseMulDiv(s, ref pos);
        while (pos < s.Length && (s[pos] == '+' || s[pos] == '-'))
        {
            var op  = s[pos++];
            var rhs = ParseMulDiv(s, ref pos);
            value = op == '+' ? value + rhs : value - rhs;
        }
        return value;
    }

    private static double ParseMulDiv(string s, ref int pos)
    {
        var value = ParsePower(s, ref pos);
        while (pos < s.Length && (s[pos] == '*' || s[pos] == '/' || s[pos] == '%'))
        {
            var op  = s[pos++];
            var rhs = ParsePower(s, ref pos);
            value = op switch { '*' => value * rhs, '/' => value / rhs, _ => value % rhs };
        }
        return value;
    }

    private static double ParsePower(string s, ref int pos)
    {
        var value = ParseUnary(s, ref pos);
        if (pos < s.Length && s[pos] == '^')
        {
            pos++;
            var exponent = ParsePower(s, ref pos); // right-associative: 2^3^2 = 2^9
            value = Math.Pow(value, exponent);
        }
        return value;
    }

    private static double ParseUnary(string s, ref int pos)
    {
        if (pos < s.Length && s[pos] == '-') { pos++; return -ParseUnary(s, ref pos); }
        if (pos < s.Length && s[pos] == '+') { pos++; return  ParseUnary(s, ref pos); }
        return ParseAtom(s, ref pos);
    }

    private static double ParseAtom(string s, ref int pos)
    {
        if (pos >= s.Length)
            throw new ArgumentException("Expression ended unexpectedly.");

        if (s[pos] == '(')
        {
            pos++;
            var value = ParseAddSub(s, ref pos);
            if (pos >= s.Length || s[pos] != ')')
                throw new ArgumentException("Missing closing parenthesis.");
            pos++;
            return value;
        }

        int start = pos;
        while (pos < s.Length && (char.IsDigit(s[pos]) || s[pos] == '.')) pos++;
        if (pos == start)
            throw new ArgumentException($"Expected a number but found '{s[pos]}'.");
        if (!double.TryParse(s[start..pos], NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            throw new ArgumentException($"'{s[start..pos]}' is not a valid number.");
        return number;
    }
}
