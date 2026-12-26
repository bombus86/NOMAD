using System.Globalization;

namespace Nomad.Chat;

/// <summary>
/// Безпечне обчислення простих арифметичних виразів без LLM, eval/exec, рефлексії чи динамічного коду.
/// Підтримка: цілі та дробові числа (роздільник . або ,), операції + - * /, дужки, унарні + і -,
/// символи × ÷ −. Обмеження: довжина виразу ≤ 120 символів, ≤ 64 токени, глибина дужок ≤ 16,
/// ≤ 15 цифр у числі. Обчислення виконується в decimal із перевіркою переповнення.
/// </summary>
public static class SafeArithmetic
{
    public const int MaxExpressionLength = 120;
    public const int MaxTokens = 64;
    public const int MaxDepth = 16;
    public const int MaxDigits = 15;
    public const int MaxFractionDigits = 10;

    public enum Status
    {
        Ok,
        NotArithmetic,
        TooLong,
        TooComplex,
        SyntaxError,
        DivisionByZero,
        Overflow
    }

    public readonly record struct EvalResult(Status Status, decimal Value);

    private static readonly string[] QueryPrefixes =
    {
        // uk
        "скільки буде", "скільки дорівнює", "скільки це буде", "чому дорівнює", "порахуй", "порахуйте",
        "обчисли", "обчисліть", "розрахуй", "розрахуйте", "виріши", "вирішіть",
        // ru
        "сколько будет", "сколько равно", "сколько это будет", "чему равно", "посчитай", "посчитайте",
        "вычисли", "вычислите", "рассчитай", "рассчитайте", "реши", "решите",
        // en
        "what is", "what's", "whats", "calculate", "compute", "solve", "how much is", "what does", "evaluate"
    };

    private static readonly string[] PolitePhrases = { "будь ласка", "пожалуйста", "please" };

    private enum TokenKind { Number, Plus, Minus, Star, Slash, LParen, RParen }

    private readonly record struct Token(TokenKind Kind, decimal Value);

    /// <summary>
    /// Визначає, чи є текст запитом на обчислення, і повертає виділений вираз (без обчислення).
    /// Розпізнає як «голий» вираз («2+2*2», «2+2*2=», «(2+2)*2»), так і типові фрази
    /// uk/ru/en («Скільки буде 2+2*2?», «Порахуй 2+2*2», «What is 2+2*2?»).
    /// </summary>
    public static bool TryParseQuery(string? text, out string expression)
    {
        expression = "";
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().TrimStart('\uFEFF').Trim();
        if (s.Length == 0) return false;

        // Нормалізація типографських знаків.
        s = s.Replace('×', '*').Replace('÷', '/').Replace('−', '-').Replace('–', '-').Replace('—', '-')
             .Replace('\u00A0', ' ').Replace('\u2212', '-');

        var body = s;
        var prefixed = false;
        var lower = body.ToLowerInvariant();
        foreach (var prefix in QueryPrefixes)
        {
            if (!lower.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (lower.Length > prefix.Length && char.IsLetter(lower[prefix.Length])) continue;
            body = body[prefix.Length..].TrimStart(' ', ':', '=', '?', '!', ',');
            prefixed = true;
            break;
        }

        // Ввічливі слова на початку/наприкінці не є частиною виразу.
        body = StripPolite(body);

        // «2+2*2 = ?»: відрізаємо '=' лише якщо праворуч немає виразу (порожньо або лише знаки питання).
        var eq = body.IndexOf('=');
        if (eq >= 0)
        {
            var right = body[(eq + 1)..].Trim(' ', '?', '!', '.', ',');
            if (right.Length > 0) return false;
            body = body[..eq];
        }

        body = body.Trim().TrimEnd('?', '!', '=', '.').Trim();
        body = StripPolite(body).TrimEnd('?', '!', '=', '.').Trim();
        if (body.Length == 0) return false;
        if (!LooksLikeExpression(body)) return false;

        // Задовгий, але схожий на арифметику вираз повертаємо, щоб чесно повідомити про ліміт
        // (лише за наявності префікса або якщо це справді послідовність цифр/операторів).
        if (body.Length > MaxExpressionLength && !prefixed && !LooksLikeExpression(body)) return false;
        expression = body;
        return true;
    }

    private static string StripPolite(string value)
    {
        var s = value.Trim();
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var p in PolitePhrases)
            {
                if (s.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                {
                    var rest = s[p.Length..];
                    if (rest.Length == 0 || !char.IsLetter(rest[0]))
                    {
                        s = rest.TrimStart(' ', ',', ':', '-', '—');
                        changed = true;
                        break;
                    }
                }
                if (s.EndsWith(p, StringComparison.OrdinalIgnoreCase))
                {
                    var head = s[..^p.Length];
                    if (head.Length == 0 || !char.IsLetter(head[^1]))
                    {
                        s = head.TrimEnd(' ', ',', ':', '-', '—');
                        changed = true;
                        break;
                    }
                }
            }
        }
        return s;
    }

    private static bool LooksLikeExpression(string s)
    {
        var hasDigit = false;
        var hasOperator = false;
        foreach (var ch in s)
        {
            if (ch is >= '0' and <= '9') { hasDigit = true; continue; }
            if (ch is '+' or '-' or '*' or '/' or '(' or ')' or '.' or ',' or ' ')
            {
                if (ch is '+' or '-' or '*' or '/' or '(' or ')') hasOperator = true;
                continue;
            }
            return false;
        }
        return hasDigit && hasOperator;
    }

    /// <summary>Обчислює вираз. Ніколи не виконує код із тексту; будь-яка помилка повертається як статус.</summary>
    public static EvalResult Evaluate(string? expression)
    {
        var s = Normalize(expression);
        if (s.Length == 0) return new(Status.SyntaxError, 0);
        if (s.Length > MaxExpressionLength) return new(Status.TooLong, 0);

        var tokens = new List<Token>();
        var i = 0;
        while (i < s.Length)
        {
            var ch = s[i];
            if (ch == ' ') { i++; continue; }
            if (ch is '+' or '-' or '*' or '/' or '(' or ')')
            {
                tokens.Add(new Token(ch switch
                {
                    '+' => TokenKind.Plus,
                    '-' => TokenKind.Minus,
                    '*' => TokenKind.Star,
                    '/' => TokenKind.Slash,
                    '(' => TokenKind.LParen,
                    _ => TokenKind.RParen
                }, 0));
                i++;
                if (tokens.Count > MaxTokens) return new(Status.TooComplex, 0);
                continue;
            }
            if (ch is >= '0' and <= '9' or '.')
            {
                var start = i;
                var digits = 0;
                var dots = 0;
                while (i < s.Length && (s[i] is >= '0' and <= '9' or '.'))
                {
                    if (s[i] == '.')
                    {
                        dots++;
                        if (dots > 1) return new(Status.SyntaxError, 0);
                    }
                    else
                    {
                        digits++;
                        if (digits > MaxDigits) return new(Status.TooComplex, 0);
                    }
                    i++;
                }
                var raw = s[start..i];
                if (raw == ".") return new(Status.SyntaxError, 0);
                if (!decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                    return new(Status.Overflow, 0);
                tokens.Add(new Token(TokenKind.Number, number));
                if (tokens.Count > MaxTokens) return new(Status.TooComplex, 0);
                continue;
            }
            return new(Status.SyntaxError, 0);
        }

        if (tokens.Count == 0) return new(Status.SyntaxError, 0);
        var parser = new Parser(tokens);
        var value = parser.ParseExpression(0);
        if (parser.Error != Status.Ok) return new(parser.Error, 0);
        if (!parser.AtEnd) return new(Status.SyntaxError, 0);
        return new(Status.Ok, value);
    }

    /// <summary>Формат результату без зайвих нулів; до 10 знаків після коми, крапка як десятковий роздільник.</summary>
    public static string Format(decimal value)
    {
        if (value == 0m) return "0";
        var rounded = decimal.Round(value, MaxFractionDigits, MidpointRounding.AwayFromZero);
        if (rounded == 0m) return "0";
        return rounded.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    private static string Normalize(string? expression)
    {
        var s = (expression ?? "").Trim().TrimStart('\uFEFF');
        s = s.Replace('×', '*').Replace('÷', '/').Replace('−', '-').Replace('–', '-').Replace('—', '-')
             .Replace('\u00A0', ' ').Replace('\u2212', '-').Replace(',', '.');
        var sb = new System.Text.StringBuilder(s.Length);
        var lastSpace = false;
        foreach (var ch in s)
        {
            if (ch is ' ' or '\t' or '\r' or '\n')
            {
                if (!lastSpace && sb.Length > 0) sb.Append(' ');
                lastSpace = true;
                continue;
            }
            lastSpace = false;
            sb.Append(ch);
        }
        return sb.ToString().Trim();
    }

    private sealed class Parser
    {
        private readonly List<Token> _tokens;
        private int _index;
        public Status Error = Status.Ok;

        public Parser(List<Token> tokens) => _tokens = tokens;

        public bool AtEnd => _index >= _tokens.Count;
        private Token? Peek => _index < _tokens.Count ? _tokens[_index] : null;

        public decimal ParseExpression(int depth)
        {
            if (depth > MaxDepth) { Error = Status.TooComplex; return 0; }
            var value = ParseTerm(depth);
            while (Error == Status.Ok && Peek is { Kind: TokenKind.Plus or TokenKind.Minus } op)
            {
                _index++;
                var right = ParseTerm(depth);
                if (Error != Status.Ok) return 0;
                try
                {
                    value = op.Kind == TokenKind.Plus ? checked(value + right) : checked(value - right);
                }
                catch (OverflowException)
                {
                    Error = Status.Overflow;
                    return 0;
                }
            }
            return value;
        }

        private decimal ParseTerm(int depth)
        {
            var value = ParseUnary(depth);
            while (Error == Status.Ok && Peek is { Kind: TokenKind.Star or TokenKind.Slash } op)
            {
                _index++;
                var right = ParseUnary(depth);
                if (Error != Status.Ok) return 0;
                if (op.Kind == TokenKind.Slash)
                {
                    if (right == 0m)
                    {
                        Error = Status.DivisionByZero;
                        return 0;
                    }
                    try { value = value / right; }
                    catch (OverflowException) { Error = Status.Overflow; return 0; }
                }
                else
                {
                    try { value = checked(value * right); }
                    catch (OverflowException) { Error = Status.Overflow; return 0; }
                }
            }
            return value;
        }

        private decimal ParseUnary(int depth)
        {
            if (depth > MaxDepth) { Error = Status.TooComplex; return 0; }
            if (Peek is { Kind: TokenKind.Plus or TokenKind.Minus } op)
            {
                _index++;
                var value = ParseUnary(depth + 1);
                if (Error != Status.Ok) return 0;
                return op.Kind == TokenKind.Minus ? -value : value;
            }
            return ParsePrimary(depth);
        }

        private decimal ParsePrimary(int depth)
        {
            if (Peek is { Kind: TokenKind.Number } number)
            {
                _index++;
                return number.Value;
            }
            if (Peek is { Kind: TokenKind.LParen })
            {
                _index++;
                var value = ParseExpression(depth + 1);
                if (Error != Status.Ok) return 0;
                if (Peek is not { Kind: TokenKind.RParen })
                {
                    Error = Status.SyntaxError;
                    return 0;
                }
                _index++;
                return value;
            }
            Error = Status.SyntaxError;
            return 0;
        }
    }
}
