using System.Globalization;
using System.Text;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Rtpu;

/// <summary>
/// Execution context holding the 4 Siemens WebRTPU scopes (<c>HmiProps</c>, <c>LocalProps</c>,
/// <c>ParamProps</c>, <c>SysProps</c>) plus optional <c>Layout</c> and <c>EventArgs</c>.
/// </summary>
public sealed class RtpuScope
{
    public Dictionary<string, RtpuValue> HmiProps { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, RtpuValue> LocalProps { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, RtpuValue> ParamProps { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, RtpuValue> SysProps { get; } = new(StringComparer.Ordinal)
    {
        ["HasFocus"] = RtpuValue.FromBool(false),
        ["IsDesignMode"] = RtpuValue.FromBool(false)
    };
    public Dictionary<string, RtpuValue> Layout { get; } = new(StringComparer.Ordinal)
    {
        ["ActualWidth"] = RtpuValue.FromNumber(128),
        ["ActualHeight"] = RtpuValue.FromNumber(128)
    };
    public Dictionary<string, RtpuValue> EventArgs { get; } = new(StringComparer.Ordinal);

    public static readonly HashSet<string> AllowedRoots = new(StringComparer.Ordinal)
    {
        "HmiProps", "LocalProps", "ParamProps", "SysProps", "Converter", "Layout", "EventArgs"
    };

    public bool TryResolve(string qualifiedName, out RtpuValue value)
    {
        value = RtpuValue.Null;
        string[] parts = qualifiedName.Split('.');
        if (parts.Length < 2)
            return false;

        Dictionary<string, RtpuValue>? bag = parts[0] switch
        {
            "HmiProps" => HmiProps,
            "LocalProps" => LocalProps,
            "ParamProps" => ParamProps,
            "SysProps" => SysProps,
            "Layout" => Layout,
            "EventArgs" => EventArgs,
            _ => null
        };

        if (bag is null)
            return false;

        string key = string.Join('.', parts.Skip(1));
        if (bag.TryGetValue(key, out value))
            return true;

        return false;
    }
}

public sealed class RtpuExpressionException : Exception
{
    public int Position { get; }

    public RtpuExpressionException(string message, int position = 0)
        : base(message)
    {
        Position = position;
    }
}

/// <summary>
/// Full Siemens WinCC Unified WebRTPU Typed Expression Evaluator (TEE).
/// Supports XML-safe operators (<c>gt</c>, <c>ge</c>, <c>lt</c>, <c>le</c>, <c>eq</c>, <c>ne</c>,
/// <c>and</c>, <c>or</c>, <c>not</c>, <c>has</c>), ternary <c>? :</c>, math unary/binary operators,
/// hex color literals (<c>0xAARRGGBB</c>), scope validation, and HSV <c>Converter.*</c> functions.
/// </summary>
public static class RtpuExpressionEngine
{
    private enum TokKind
    {
        Eof, Number, String, Ident,
        LParen, RParen, Comma, Question, Colon,
        Plus, Minus, Star, Slash, Percent, Caret,
        EqEq, BangEq, Lt, Le, Gt, Ge, PipePipe, Bang
    }

    private readonly record struct Token(TokKind Kind, string Text, int Pos, double NumVal = 0);

    public static void ValidateSyntax(string expression)
    {
        string inner = UnwrapBraces(expression);
        List<Token> tokens = Tokenize(inner);
        var parser = new Parser(tokens, validateScopesOnly: true);
        _ = parser.ParseExpression();
        if (parser.Current.Kind != TokKind.Eof)
            throw new RtpuExpressionException($"Unexpected token '{parser.Current.Text}'.", parser.Current.Pos);
    }

    public static RtpuValue Evaluate(string expression, RtpuScope scope)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return RtpuValue.FromString(string.Empty);

        string trimmed = expression.Trim();

        // Single pure binding {{ expr }} or { expr }
        if (IsSingleWrappedExpression(trimmed, out string inner))
        {
            return EvaluateRaw(inner, scope);
        }

        // Mixed template string containing embedded {{ ... }} segments
        if (trimmed.Contains("{{", StringComparison.Ordinal))
        {
            return RtpuValue.FromString(EvaluateTemplateString(expression, scope));
        }

        return EvaluateRaw(trimmed, scope);
    }

    public static string EvaluateTemplateString(string template, RtpuScope scope)
    {
        var sb = new StringBuilder(template.Length);
        int i = 0;
        while (i < template.Length)
        {
            int start = template.IndexOf("{{", i, StringComparison.Ordinal);
            if (start < 0)
            {
                sb.Append(template, i, template.Length - i);
                break;
            }
            sb.Append(template, i, start - i);
            int end = template.IndexOf("}}", start + 2, StringComparison.Ordinal);
            if (end < 0)
            {
                sb.Append(template, start, template.Length - start);
                break;
            }
            string expr = template.Substring(start + 2, end - (start + 2));
            RtpuValue val = EvaluateRaw(expr, scope);
            sb.Append(val.AsString());
            i = end + 2;
        }
        return sb.ToString();
    }

    public static RtpuValue EvaluateRaw(string expression, RtpuScope scope)
    {
        List<Token> tokens = Tokenize(expression);
        var parser = new Parser(tokens, validateScopesOnly: false);
        ExprNode ast = parser.ParseExpression();
        if (parser.Current.Kind != TokKind.Eof)
            throw new RtpuExpressionException($"Unexpected token '{parser.Current.Text}'.", parser.Current.Pos);
        return ast.Eval(scope);
    }

    public static string UnwrapBraces(string expression)
    {
        string s = expression.Trim();
        if (s.StartsWith("{{", StringComparison.Ordinal) && s.EndsWith("}}", StringComparison.Ordinal) && s.Length >= 4)
            return s[2..^2].Trim();
        if (s.StartsWith('{') && s.EndsWith('}') && s.Length >= 2)
            return s[1..^1].Trim();
        return s;
    }

    private static bool IsSingleWrappedExpression(string trimmed, out string inner)
    {
        inner = string.Empty;
        if (trimmed.StartsWith("{{", StringComparison.Ordinal) && trimmed.EndsWith("}}", StringComparison.Ordinal) && trimmed.Length >= 4)
        {
            int nextClose = trimmed.IndexOf("}}", 2, StringComparison.Ordinal);
            if (nextClose == trimmed.Length - 2)
            {
                inner = trimmed[2..^2].Trim();
                return true;
            }
        }
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}') && !trimmed.StartsWith("{{", StringComparison.Ordinal) && trimmed.Length >= 2)
        {
            int nextClose = trimmed.IndexOf('}', 1);
            if (nextClose == trimmed.Length - 1)
            {
                inner = trimmed[1..^1].Trim();
                return true;
            }
        }
        return false;
    }

    private static List<Token> Tokenize(string s)
    {
        var list = new List<Token>();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }

            // Hex / binary integer literal (0x... / 0b...)
            if (c == '0' && i + 1 < s.Length && (s[i + 1] == 'x' || s[i + 1] == 'X'))
            {
                int start = i;
                i += 2;
                while (i < s.Length && IsHexDigit(s[i])) i++;
                string hex = s.Substring(start + 2, i - (start + 2));
                if (hex.Length == 0 || !ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong v))
                    throw new RtpuExpressionException($"Invalid hex literal at position {start}.", start);
                list.Add(new Token(TokKind.Number, s.Substring(start, i - start), start, v));
                continue;
            }

            if (c == '0' && i + 1 < s.Length && (s[i + 1] == 'b' || s[i + 1] == 'B'))
            {
                int start = i;
                i += 2;
                ulong v = 0;
                int digits = 0;
                while (i < s.Length && (s[i] == '0' || s[i] == '1'))
                {
                    v = (v << 1) | (uint)(s[i] - '0');
                    i++;
                    digits++;
                }
                if (digits == 0)
                    throw new RtpuExpressionException($"Invalid binary literal at position {start}.", start);
                list.Add(new Token(TokKind.Number, s.Substring(start, i - start), start, v));
                continue;
            }

            // Decimal / float / scientific number
            if (char.IsDigit(c) || (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
            {
                int start = i;
                while (i < s.Length && char.IsDigit(s[i])) i++;
                if (i < s.Length && s[i] == '.')
                {
                    i++;
                    while (i < s.Length && char.IsDigit(s[i])) i++;
                }
                if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
                {
                    i++;
                    if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                    while (i < s.Length && char.IsDigit(s[i])) i++;
                }
                string txt = s.Substring(start, i - start);
                if (!double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    throw new RtpuExpressionException($"Invalid number '{txt}'.", start);
                list.Add(new Token(TokKind.Number, txt, start, d));
                continue;
            }

            // Quoted string ('...' or "...")
            if (c == '\'' || c == '"')
            {
                int start = i;
                char quote = c;
                i++;
                var sb = new StringBuilder();
                bool closed = false;
                while (i < s.Length)
                {
                    char ch = s[i++];
                    if (ch == '\\' && i < s.Length)
                    {
                        char esc = s[i++];
                        sb.Append(esc switch
                        {
                            'n' => '\n',
                            'r' => '\r',
                            't' => '\t',
                            '\\' => '\\',
                            '\'' => '\'',
                            '"' => '"',
                            _ => esc
                        });
                    }
                    else if (ch == quote)
                    {
                        closed = true;
                        break;
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                }
                if (!closed)
                    throw new RtpuExpressionException("Unterminated string literal.", start);
                list.Add(new Token(TokKind.String, sb.ToString(), start));
                continue;
            }

            // Identifier or dotted property path (e.g. ParamProps.BasicColor, Converter.Darker)
            if (char.IsLetter(c) || c == '_' || c == '$')
            {
                int start = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '.' || s[i] == '$'))
                    i++;
                list.Add(new Token(TokKind.Ident, s.Substring(start, i - start), start));
                continue;
            }

            // Two-char operators
            if (i + 1 < s.Length)
            {
                string two = s.Substring(i, 2);
                TokKind? twoKind = two switch
                {
                    "==" => TokKind.EqEq,
                    "!=" => TokKind.BangEq,
                    "<=" => TokKind.Le,
                    ">=" => TokKind.Ge,
                    "||" => TokKind.PipePipe,
                    _ => null
                };
                if (twoKind.HasValue)
                {
                    list.Add(new Token(twoKind.Value, two, i));
                    i += 2;
                    continue;
                }
            }

            // Single-char operators
            TokKind? oneKind = c switch
            {
                '(' => TokKind.LParen,
                ')' => TokKind.RParen,
                ',' => TokKind.Comma,
                '?' => TokKind.Question,
                ':' => TokKind.Colon,
                '+' => TokKind.Plus,
                '-' => TokKind.Minus,
                '*' => TokKind.Star,
                '/' => TokKind.Slash,
                '%' => TokKind.Percent,
                '^' => TokKind.Caret,
                '<' => TokKind.Lt,
                '>' => TokKind.Gt,
                '!' => TokKind.Bang,
                _ => null
            };
            if (oneKind.HasValue)
            {
                list.Add(new Token(oneKind.Value, c.ToString(), i));
                i++;
                continue;
            }

            throw new RtpuExpressionException($"Unexpected character '{c}' at position {i}.", i);
        }

        list.Add(new Token(TokKind.Eof, string.Empty, s.Length));
        return list;
    }

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private abstract class ExprNode
    {
        public abstract RtpuValue Eval(RtpuScope scope);
    }

    private sealed class LiteralNode(RtpuValue val) : ExprNode
    {
        public override RtpuValue Eval(RtpuScope scope) => val;
    }

    private sealed class VarNode(string name) : ExprNode
    {
        public override RtpuValue Eval(RtpuScope scope)
        {
            if (Constants.TryGetValue(name, out RtpuValue c))
                return c;

            if (scope.TryResolve(name, out RtpuValue v))
                return v;

            int dot = name.IndexOf('.');
            string root = dot > 0 ? name[..dot] : name;
            if (!RtpuScope.AllowedRoots.Contains(root))
                throw new RtpuExpressionException($"Forbidden RTPU variable scope '{name}'. Allowed roots: HmiProps, LocalProps, ParamProps, SysProps, Converter, Layout, EventArgs.");

            return RtpuValue.Null;
        }
    }

    private sealed class UnaryNode(string op, ExprNode operand) : ExprNode
    {
        public override RtpuValue Eval(RtpuScope scope)
        {
            RtpuValue v = operand.Eval(scope);
            return op switch
            {
                "-" => RtpuValue.FromNumber(-v.AsNumber()),
                "+" => RtpuValue.FromNumber(v.AsNumber()),
                "!" or "not" => RtpuValue.FromBool(!v.AsBoolean()),
                "sin" => RtpuValue.FromNumber(Math.Sin(v.AsNumber())),
                "asin" => RtpuValue.FromNumber(Math.Asin(v.AsNumber())),
                "cos" => RtpuValue.FromNumber(Math.Cos(v.AsNumber())),
                "acos" => RtpuValue.FromNumber(Math.Acos(v.AsNumber())),
                "tan" => RtpuValue.FromNumber(Math.Tan(v.AsNumber())),
                "atan" => RtpuValue.FromNumber(Math.Atan(v.AsNumber())),
                "sqrt" => RtpuValue.FromNumber(Math.Sqrt(v.AsNumber())),
                "log" => RtpuValue.FromNumber(Math.Log10(v.AsNumber())),
                "ln" => RtpuValue.FromNumber(Math.Log(v.AsNumber())),
                "abs" => RtpuValue.FromNumber(Math.Abs(v.AsNumber())),
                "ceil" => RtpuValue.FromNumber(Math.Ceiling(v.AsNumber())),
                "floor" => RtpuValue.FromNumber(Math.Floor(v.AsNumber())),
                "round" => RtpuValue.FromNumber(Math.Round(v.AsNumber(), MidpointRounding.AwayFromZero)),
                "rad2deg" => RtpuValue.FromNumber(v.AsNumber() * (180.0 / Math.PI)),
                "deg2rad" => RtpuValue.FromNumber(v.AsNumber() * (Math.PI / 180.0)),
                _ => throw new RtpuExpressionException($"Unknown unary operator '{op}'.")
            };
        }
    }

    private sealed class BinaryNode(string op, ExprNode left, ExprNode right) : ExprNode
    {
        public override RtpuValue Eval(RtpuScope scope)
        {
            RtpuValue l = left.Eval(scope);
            RtpuValue r = right.Eval(scope);
            return op switch
            {
                "+" => (l.Kind == RtpuValueKind.String || r.Kind == RtpuValueKind.String)
                    ? RtpuValue.FromString(l.AsString() + r.AsString())
                    : RtpuValue.FromNumber(l.AsNumber() + r.AsNumber()),
                "||" => RtpuValue.FromString(l.AsString() + r.AsString()),
                "-" => RtpuValue.FromNumber(l.AsNumber() - r.AsNumber()),
                "*" => RtpuValue.FromNumber(l.AsNumber() * r.AsNumber()),
                "/" => RtpuValue.FromNumber(l.AsNumber() / r.AsNumber()),
                "%" => RtpuValue.FromNumber(l.AsNumber() % r.AsNumber()),
                "^" => RtpuValue.FromNumber(Math.Pow(l.AsNumber(), r.AsNumber())),
                "==" => RtpuValue.FromBool(RtpuValue.LooseEquals(l, r)),
                "!=" => RtpuValue.FromBool(!RtpuValue.LooseEquals(l, r)),
                "<" => RtpuValue.FromBool(l.AsNumber() < r.AsNumber()),
                "<=" => RtpuValue.FromBool(l.AsNumber() <= r.AsNumber()),
                ">" => RtpuValue.FromBool(l.AsNumber() > r.AsNumber()),
                ">=" => RtpuValue.FromBool(l.AsNumber() >= r.AsNumber()),
                _ => throw new RtpuExpressionException($"Unknown binary operator '{op}'.")
            };
        }
    }

    private sealed class LogicalNode(bool isAnd, ExprNode left, ExprNode right) : ExprNode
    {
        public override RtpuValue Eval(RtpuScope scope)
        {
            bool l = left.Eval(scope).AsBoolean();
            if (isAnd)
                return l ? RtpuValue.FromBool(right.Eval(scope).AsBoolean()) : RtpuValue.FromBool(false);
            return l ? RtpuValue.FromBool(true) : RtpuValue.FromBool(right.Eval(scope).AsBoolean());
        }
    }

    private sealed class TernaryNode(ExprNode cond, ExprNode whenTrue, ExprNode whenFalse) : ExprNode
    {
        public override RtpuValue Eval(RtpuScope scope) =>
            cond.Eval(scope).AsBoolean() ? whenTrue.Eval(scope) : whenFalse.Eval(scope);
    }

    private sealed class CallNode(string funcName, List<ExprNode> args) : ExprNode
    {
        public override RtpuValue Eval(RtpuScope scope)
        {
            // Short-circuiting built-ins matching Siemens WebRTPU TEE
            if (funcName == "if" && args.Count == 3)
                return args[0].Eval(scope).AsBoolean() ? args[1].Eval(scope) : args[2].Eval(scope);

            if (funcName == "and")
            {
                if (args.Count < 2)
                    throw new RtpuExpressionException($"Function 'and' expects at least 2 argument(s), got {args.Count}.");
                foreach (ExprNode a in args)
                {
                    if (!a.Eval(scope).AsBoolean())
                        return RtpuValue.FromBool(false);
                }
                return RtpuValue.FromBool(true);
            }

            if (funcName == "or")
            {
                if (args.Count < 2)
                    throw new RtpuExpressionException($"Function 'or' expects at least 2 argument(s), got {args.Count}.");
                foreach (ExprNode a in args)
                {
                    if (a.Eval(scope).AsBoolean())
                        return RtpuValue.FromBool(true);
                }
                return RtpuValue.FromBool(false);
            }

            var vals = new RtpuValue[args.Count];
            for (int i = 0; i < args.Count; i++)
                vals[i] = args[i].Eval(scope);

            return InvokeFunction(funcName, vals);
        }
    }

    private static RtpuValue InvokeFunction(string name, RtpuValue[] args)
    {
        // Built-in XML-safe logical / comparison / math functions
        switch (name)
        {
            case "gt": RequireArgs(name, args, 2); return RtpuValue.FromBool(args[0].AsNumber() > args[1].AsNumber());
            case "ge": RequireArgs(name, args, 2); return RtpuValue.FromBool(args[0].AsNumber() >= args[1].AsNumber());
            case "lt": RequireArgs(name, args, 2); return RtpuValue.FromBool(args[0].AsNumber() < args[1].AsNumber());
            case "le": RequireArgs(name, args, 2); return RtpuValue.FromBool(args[0].AsNumber() <= args[1].AsNumber());
            case "eq": RequireArgs(name, args, 2); return RtpuValue.FromBool(RtpuValue.LooseEquals(args[0], args[1]));
            case "ne": RequireArgs(name, args, 2); return RtpuValue.FromBool(!RtpuValue.LooseEquals(args[0], args[1]));
            case "and":
                RequireMinArgs(name, args, 2);
                foreach (RtpuValue a in args) if (!a.AsBoolean()) return RtpuValue.FromBool(false);
                return RtpuValue.FromBool(true);
            case "or":
                RequireMinArgs(name, args, 2);
                foreach (RtpuValue a in args) if (a.AsBoolean()) return RtpuValue.FromBool(true);
                return RtpuValue.FromBool(false);
            case "not": RequireArgs(name, args, 1); return RtpuValue.FromBool(!args[0].AsBoolean());
            case "has":
                RequireArgs(name, args, 2);
                return RtpuValue.FromBool((((long)args[0].AsNumber()) & ((long)args[1].AsNumber())) != 0);
            case "pow": RequireArgs(name, args, 2); return RtpuValue.FromNumber(Math.Pow(args[0].AsNumber(), args[1].AsNumber()));
            case "atan2": RequireArgs(name, args, 2); return RtpuValue.FromNumber(Math.Atan2(args[0].AsNumber(), args[1].AsNumber()));
            case "sin": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Sin(args[0].AsNumber()));
            case "asin": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Asin(args[0].AsNumber()));
            case "cos": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Cos(args[0].AsNumber()));
            case "acos": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Acos(args[0].AsNumber()));
            case "tan": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Tan(args[0].AsNumber()));
            case "atan": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Atan(args[0].AsNumber()));
            case "sqrt": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Sqrt(args[0].AsNumber()));
            case "log": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Log10(args[0].AsNumber()));
            case "ln": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Log(args[0].AsNumber()));
            case "abs": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Abs(args[0].AsNumber()));
            case "ceil": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Ceiling(args[0].AsNumber()));
            case "floor": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Floor(args[0].AsNumber()));
            case "round": RequireArgs(name, args, 1); return RtpuValue.FromNumber(Math.Round(args[0].AsNumber(), MidpointRounding.AwayFromZero));
            case "rad2deg": RequireArgs(name, args, 1); return RtpuValue.FromNumber(args[0].AsNumber() * (180.0 / Math.PI));
            case "deg2rad": RequireArgs(name, args, 1); return RtpuValue.FromNumber(args[0].AsNumber() * (Math.PI / 180.0));
            case "min": RequireArgs(name, args, 2); return RtpuValue.FromNumber(Math.Min(args[0].AsNumber(), args[1].AsNumber()));
            case "max": RequireArgs(name, args, 2); return RtpuValue.FromNumber(Math.Max(args[0].AsNumber(), args[1].AsNumber()));

            // Siemens WebRTPU Converter.* functions
            case "Converter.RGB":
                RequireArgs(name, args, 1);
                return RtpuValue.FromString(HmiColorMath.ToRgbString(args[0].AsUInt32()));
            case "Converter.RGBA":
                RequireArgs(name, args, 1);
                return RtpuValue.FromString(HmiColorMath.ToRgbaString(args[0].AsUInt32()));
            case "Converter.Alpha":
                RequireArgs(name, args, 1);
                return RtpuValue.FromNumber(HmiColorMath.Alpha(args[0].AsUInt32()));
            case "Converter.Darker":
                RequireArgs(name, args, 2);
                return RtpuValue.FromUInt(HmiColorMath.Darker(args[0].AsUInt32(), args[1].AsNumber()));
            case "Converter.Lighter":
                RequireArgs(name, args, 2);
                return RtpuValue.FromUInt(HmiColorMath.Lighter(args[0].AsUInt32(), args[1].AsNumber()));
            case "Converter.Illuminate":
                RequireMinArgs(name, args, 2);
                uint? low = args.Length >= 3 ? args[2].AsUInt32() : null;
                uint? high = args.Length >= 4 ? args[3].AsUInt32() : null;
                return RtpuValue.FromUInt(HmiColorMath.Illuminate(args[0].AsUInt32(), args[1].AsNumber(), low, high));
            case "Converter.MergeColors":
                RequireArgs(name, args, 3);
                return RtpuValue.FromUInt(HmiColorMath.MergeColors(args[0].AsUInt32(), args[1].AsUInt32(), args[2].AsNumber()));
            case "Converter.Bounds":
                RequireArgs(name, args, 3);
                return RtpuValue.FromNumber(Math.Clamp(args[0].AsNumber(), args[1].AsNumber(), args[2].AsNumber()));
            case "Converter.Min":
                RequireArgs(name, args, 2);
                return RtpuValue.FromNumber(Math.Min(args[0].AsNumber(), args[1].AsNumber()));
            case "Converter.Max":
                RequireArgs(name, args, 2);
                return RtpuValue.FromNumber(Math.Max(args[0].AsNumber(), args[1].AsNumber()));
            case "Converter.IsString":
                RequireArgs(name, args, 1);
                return RtpuValue.FromBool(args[0].Kind == RtpuValueKind.String);
            case "Converter.IsNumber":
                RequireArgs(name, args, 1);
                return RtpuValue.FromBool(args[0].Kind == RtpuValueKind.Number);
            case "Converter.IsNaN":
                RequireArgs(name, args, 1);
                return RtpuValue.FromBool(double.IsNaN(args[0].AsNumber()));
            case "Converter.IsBoolean":
                RequireArgs(name, args, 1);
                return RtpuValue.FromBool(args[0].Kind == RtpuValueKind.Boolean);
            case "Converter.ToNumeric":
                RequireArgs(name, args, 1);
                return RtpuValue.FromNumber(args[0].AsNumber());
            case "Converter.Hex2Dec":
                RequireArgs(name, args, 1);
                string hs = args[0].AsString().Trim();
                if (hs.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hs = hs[2..];
                return ulong.TryParse(hs, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hd)
                    ? RtpuValue.FromNumber(hd)
                    : RtpuValue.FromNumber(double.NaN);
            case "Converter.Bin2Dec":
                RequireArgs(name, args, 1);
                string bs = args[0].AsString().Trim();
                if (bs.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) bs = bs[2..];
                try { return RtpuValue.FromNumber(Convert.ToUInt64(bs, 2)); }
                catch { return RtpuValue.FromNumber(double.NaN); }
            case "Converter.FormatPattern":
                RequireArgs(name, args, 2);
                return RtpuValue.FromString(FormatNumericPattern(args[0], args[1].AsString()));
            default:
                throw new RtpuExpressionException($"Unknown RTPU function '{name}'.");
        }
    }

    private static string FormatNumericPattern(RtpuValue val, string pattern)
    {
        double n = val.AsNumber();
        if (double.IsNaN(n)) return val.AsString();
        if (string.IsNullOrWhiteSpace(pattern)) return RtpuValue.FormatNumber(n);
        if (pattern.Contains("{F", StringComparison.OrdinalIgnoreCase))
        {
            int idx = pattern.IndexOf("{F", StringComparison.OrdinalIgnoreCase);
            int end = pattern.IndexOf('}', idx);
            if (end > idx + 2 && int.TryParse(pattern.Substring(idx + 2, end - idx - 2), out int dec))
            {
                string formatted = n.ToString($"F{Math.Clamp(dec, 0, 6)}", CultureInfo.InvariantCulture);
                return pattern[..idx] + formatted + pattern[(end + 1)..];
            }
        }
        return n.ToString(pattern, CultureInfo.InvariantCulture);
    }

    private static void RequireArgs(string name, RtpuValue[] args, int count)
    {
        if (args.Length != count)
            throw new RtpuExpressionException($"Function '{name}' expects {count} argument(s), got {args.Length}.");
    }

    private static void RequireMinArgs(string name, RtpuValue[] args, int min)
    {
        if (args.Length < min)
            throw new RtpuExpressionException($"Function '{name}' expects at least {min} argument(s), got {args.Length}.");
    }

    private static readonly Dictionary<string, RtpuValue> Constants = new(StringComparer.Ordinal)
    {
        ["true"] = RtpuValue.FromBool(true),
        ["false"] = RtpuValue.FromBool(false),
        ["null"] = RtpuValue.Null,
        ["PI"] = RtpuValue.FromNumber(Math.PI),
        ["E"] = RtpuValue.FromNumber(Math.E)
    };

    private static readonly HashSet<string> NamedUnaryOps = new(StringComparer.Ordinal)
    {
        "sin", "asin", "cos", "acos", "tan", "atan",
        "sqrt", "log", "ln", "abs", "ceil", "floor", "round",
        "not", "rad2deg", "deg2rad"
    };

    private static readonly HashSet<string> BuiltinFunctions = new(StringComparer.Ordinal)
    {
        "gt", "ge", "lt", "le", "eq", "ne", "and", "or", "not", "has",
        "pow", "atan2", "if", "min", "max",
        "sin", "asin", "cos", "acos", "tan", "atan",
        "sqrt", "log", "ln", "abs", "ceil", "floor", "round",
        "rad2deg", "deg2rad"
    };

    private sealed class Parser(List<Token> tokens, bool validateScopesOnly)
    {
        private int _pos;
        public Token Current => tokens[_pos];
        private Token Advance() => tokens[_pos++];

        public ExprNode ParseExpression() => ParseTernary();

        private ExprNode ParseTernary()
        {
            ExprNode expr = ParseOr();
            if (Current.Kind == TokKind.Question)
            {
                Advance();
                ExprNode whenTrue = ParseTernary();
                Expect(TokKind.Colon, ":");
                ExprNode whenFalse = ParseTernary();
                return new TernaryNode(expr, whenTrue, whenFalse);
            }
            return expr;
        }

        private ExprNode ParseOr()
        {
            ExprNode left = ParseAnd();
            while (Current.Kind == TokKind.Ident && Current.Text == "or")
            {
                Advance();
                ExprNode right = ParseAnd();
                left = new LogicalNode(isAnd: false, left, right);
            }
            return left;
        }

        private ExprNode ParseAnd()
        {
            ExprNode left = ParseComparison();
            while (Current.Kind == TokKind.Ident && Current.Text == "and")
            {
                Advance();
                ExprNode right = ParseComparison();
                left = new LogicalNode(isAnd: true, left, right);
            }
            return left;
        }

        private ExprNode ParseComparison()
        {
            ExprNode left = ParseAdditive();
            while (Current.Kind is TokKind.EqEq or TokKind.BangEq or TokKind.Lt or TokKind.Le or TokKind.Gt or TokKind.Ge)
            {
                Token op = Advance();
                ExprNode right = ParseAdditive();
                left = new BinaryNode(op.Text, left, right);
            }
            return left;
        }

        private ExprNode ParseAdditive()
        {
            ExprNode left = ParseMultiplicative();
            while (Current.Kind is TokKind.Plus or TokKind.Minus or TokKind.PipePipe)
            {
                Token op = Advance();
                ExprNode right = ParseMultiplicative();
                left = new BinaryNode(op.Text, left, right);
            }
            return left;
        }

        private ExprNode ParseMultiplicative()
        {
            ExprNode left = ParseUnary();
            while (Current.Kind is TokKind.Star or TokKind.Slash or TokKind.Percent)
            {
                Token op = Advance();
                ExprNode right = ParseUnary();
                left = new BinaryNode(op.Text, left, right);
            }
            return left;
        }

        private ExprNode ParseUnary()
        {
            if (Current.Kind is TokKind.Minus or TokKind.Plus or TokKind.Bang)
            {
                Token op = Advance();
                return new UnaryNode(op.Text, ParseUnary());
            }

            if (Current.Kind == TokKind.Ident && NamedUnaryOps.Contains(Current.Text) &&
                _pos + 1 < tokens.Count && tokens[_pos + 1].Kind != TokKind.LParen)
            {
                Token op = Advance();
                return new UnaryNode(op.Text, ParseUnary());
            }

            return ParsePower();
        }

        private ExprNode ParsePower()
        {
            ExprNode left = ParsePrimary();
            if (Current.Kind == TokKind.Caret)
            {
                Advance();
                ExprNode right = ParseUnary();
                return new BinaryNode("^", left, right);
            }
            return left;
        }

        private ExprNode ParsePrimary()
        {
            Token t = Current;

            if (t.Kind == TokKind.Number)
            {
                Advance();
                return new LiteralNode(RtpuValue.FromNumber(t.NumVal));
            }

            if (t.Kind == TokKind.String)
            {
                Advance();
                return new LiteralNode(RtpuValue.FromString(t.Text));
            }

            if (t.Kind == TokKind.LParen)
            {
                Advance();
                ExprNode inner = ParseExpression();
                Expect(TokKind.RParen, ")");
                return inner;
            }

            if (t.Kind == TokKind.Ident)
            {
                Advance();
                if (Current.Kind == TokKind.LParen)
                {
                    Advance();
                    var args = new List<ExprNode>();
                    if (Current.Kind != TokKind.RParen)
                    {
                        args.Add(ParseExpression());
                        while (Current.Kind == TokKind.Comma)
                        {
                            Advance();
                            args.Add(ParseExpression());
                        }
                    }
                    Expect(TokKind.RParen, ")");
                    if (validateScopesOnly && !t.Text.StartsWith("Converter.", StringComparison.Ordinal) && !BuiltinFunctions.Contains(t.Text))
                        throw new RtpuExpressionException($"Unknown RTPU function '{t.Text}'.", t.Pos);
                    return new CallNode(t.Text, args);
                }

                if (validateScopesOnly && !Constants.ContainsKey(t.Text))
                {
                    int dot = t.Text.IndexOf('.');
                    string root = dot > 0 ? t.Text[..dot] : t.Text;
                    if (!RtpuScope.AllowedRoots.Contains(root))
                        throw new RtpuExpressionException($"Invalid RTPU scope '{t.Text}'. Allowed: HmiProps, LocalProps, ParamProps, SysProps, Converter, Layout, EventArgs.", t.Pos);
                }

                return new VarNode(t.Text);
            }

            throw new RtpuExpressionException($"Unexpected token '{t.Text}' at position {t.Pos}.", t.Pos);
        }

        private void Expect(TokKind kind, string expected)
        {
            if (Current.Kind != kind)
                throw new RtpuExpressionException($"Expected '{expected}' but found '{Current.Text}'.", Current.Pos);
            Advance();
        }
    }
}
