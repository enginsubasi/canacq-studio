using System.Globalization;
using CanAcq.Core.Databases;

namespace CanAcq.Core.Analysis;

public sealed class ExpressionException(string message) : Exception(message);

/// <summary>
/// A formula over signals, such as <c>Motor_Status.MotorTorque * MotorSpeed * 2 * pi / 60000</c>.
/// Comparisons and logic yield 1 or 0, so the same language describes trigger conditions.
/// </summary>
public sealed class Expression
{
    private static readonly Dictionary<string, (int Arguments, Func<double[], double> Apply)> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["abs"] = (1, a => Math.Abs(a[0])), ["sqrt"] = (1, a => Math.Sqrt(a[0])), ["exp"] = (1, a => Math.Exp(a[0])),
        ["ln"] = (1, a => Math.Log(a[0])), ["log10"] = (1, a => Math.Log10(a[0])), ["sin"] = (1, a => Math.Sin(a[0])),
        ["cos"] = (1, a => Math.Cos(a[0])), ["tan"] = (1, a => Math.Tan(a[0])), ["round"] = (1, a => Math.Round(a[0])),
        ["floor"] = (1, a => Math.Floor(a[0])), ["ceil"] = (1, a => Math.Ceiling(a[0])), ["min"] = (2, a => Math.Min(a[0], a[1])),
        ["max"] = (2, a => Math.Max(a[0], a[1])), ["atan2"] = (2, a => Math.Atan2(a[0], a[1])), ["if"] = (3, a => a[0] != 0 ? a[1] : a[2]),
    };

    private readonly Func<double[], double> _evaluate;

    private Expression(string text, Func<double[], double> evaluate, IReadOnlyList<(MessageDefinition, SignalDefinition)> inputs) =>
        (Text, _evaluate, Inputs) = (text, evaluate, inputs);

    public string Text { get; }
    public IReadOnlyList<(MessageDefinition Message, SignalDefinition Signal)> Inputs { get; }

    public static IReadOnlyList<string> FunctionNames => [.. Functions.Keys.Order()];

    /// <param name="values">One value per entry of <see cref="Inputs"/>.</param>
    public double Evaluate(double[] values) => _evaluate(values);

    /// <exception cref="ExpressionException">The text is not a valid formula for these databases.</exception>
    public static Expression Parse(string text, DatabaseSet databases)
    {
        var parser = new Parser(text, databases);
        return new Expression(text, parser.ParseAll(), parser.Inputs);
    }

    private sealed class Parser(string text, DatabaseSet databases)
    {
        private const int MaximumDepth = 100;
        private int _position;
        private int _depth;

        public List<(MessageDefinition Message, SignalDefinition Signal)> Inputs { get; } = [];

        public Func<double[], double> ParseAll()
        {
            var result = Or();
            SkipSpace();
            if (_position < text.Length) throw new ExpressionException($"Unexpected '{text[_position]}' at position {_position + 1}.");
            return result;
        }

        private Func<double[], double> Or()
        {
            if (++_depth > MaximumDepth) throw new ExpressionException("The formula is nested too deeply.");
            var left = And();
            while (Accept("||")) { var (a, b) = (left, And()); left = v => a(v) != 0 || b(v) != 0 ? 1 : 0; }
            _depth--;
            return left;
        }

        private Func<double[], double> And()
        {
            var left = Compare();
            while (Accept("&&")) { var (a, b) = (left, Compare()); left = v => a(v) != 0 && b(v) != 0 ? 1 : 0; }
            return left;
        }

        private Func<double[], double> Compare()
        {
            var a = Sum();
            foreach (var symbol in new[] { ">=", "<=", "==", "!=", ">", "<" })
            {
                if (!Accept(symbol)) continue;
                var b = Sum();
                return symbol switch
                {
                    ">=" => v => a(v) >= b(v) ? 1 : 0, "<=" => v => a(v) <= b(v) ? 1 : 0, ">" => v => a(v) > b(v) ? 1 : 0, "<" => v => a(v) < b(v) ? 1 : 0,
                    // Scaled signal values are rarely exact, so equality allows for rounding.
                    "==" => v => Same(a(v), b(v)) ? 1 : 0, _ => v => Same(a(v), b(v)) ? 0 : 1,
                };
            }
            return a;

            static bool Same(double x, double y) => Math.Abs(x - y) <= 1e-9 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
        }

        private Func<double[], double> Sum()
        {
            var left = Product();
            while (true)
            {
                if (Accept("+")) { var (a, b) = (left, Product()); left = v => a(v) + b(v); }
                else if (Accept("-")) { var (a, b) = (left, Product()); left = v => a(v) - b(v); }
                else return left;
            }
        }

        private Func<double[], double> Product()
        {
            var left = Unary();
            while (true)
            {
                if (Accept("*")) { var (a, b) = (left, Unary()); left = v => a(v) * b(v); }
                else if (Accept("/")) { var (a, b) = (left, Unary()); left = v => a(v) / b(v); }
                else if (Accept("%")) { var (a, b) = (left, Unary()); left = v => a(v) % b(v); }
                else return left;
            }
        }

        private Func<double[], double> Unary()
        {
            var signs = 0;
            var negate = false;
            var invert = false;
            while (true)
            {
                if (Accept("-")) negate = !negate;
                else if (!Peek("!=") && Accept("!")) invert = true;
                else break;
                if (++signs > MaximumDepth) throw new ExpressionException("The formula has too many signs.");
            }
            var value = Power();
            if (invert) { var a = value; value = v => a(v) == 0 ? 1 : 0; }
            if (negate) { var a = value; value = v => -a(v); }
            return value;
        }

        private Func<double[], double> Power()
        {
            var a = Atom();
            if (!Accept("^")) return a;
            if (++_depth > MaximumDepth) throw new ExpressionException("The formula is nested too deeply.");
            var b = Unary();
            _depth--;
            return v => Math.Pow(a(v), b(v));
        }

        private Func<double[], double> Atom()
        {
            SkipSpace();
            if (_position >= text.Length) throw new ExpressionException("The formula ends too early.");
            if (Accept("("))
            {
                var inner = Or();
                Expect(")");
                return inner;
            }
            var c = text[_position];
            if (char.IsAsciiDigit(c) || c == '.') return Number();
            if (char.IsLetter(c) || c == '_') return Name();
            throw new ExpressionException($"Unexpected '{c}' at position {_position + 1}.");
        }

        private Func<double[], double> Number()
        {
            var start = _position;
            if (text.AsSpan(start).StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                _position += 2;
                while (_position < text.Length && char.IsAsciiHexDigit(text[_position])) _position++;
                if (long.TryParse(text.AsSpan(start + 2, _position - start - 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex)) return _ => hex;
            }
            else
            {
                while (_position < text.Length && (char.IsAsciiDigit(text[_position]) || text[_position] == '.'
                    || (text[_position] is 'e' or 'E' && _position + 1 < text.Length && (char.IsAsciiDigit(text[_position + 1]) || text[_position + 1] is '-' or '+'))
                    || (text[_position] is '-' or '+' && text[_position - 1] is 'e' or 'E'))) _position++;
                if (double.TryParse(text.AsSpan(start, _position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return _ => number;
            }
            throw new ExpressionException($"'{text[start.._position]}' is not a number.");
        }

        private Func<double[], double> Name()
        {
            var start = _position;
            while (_position < text.Length && (char.IsLetterOrDigit(text[_position]) || text[_position] is '_' or '.')) _position++;
            var name = text[start.._position];
            if (Accept("(")) return Call(name);
            if (name.Equals("pi", StringComparison.OrdinalIgnoreCase)) return _ => Math.PI;

            var input = Resolve(name);
            var index = Inputs.IndexOf(input);
            if (index < 0)
            {
                index = Inputs.Count;
                Inputs.Add(input);
            }
            return v => v[index];
        }

        private Func<double[], double> Call(string name)
        {
            if (!Functions.TryGetValue(name, out var function)) throw new ExpressionException($"'{name}' is not a known function.");
            var arguments = new List<Func<double[], double>>();
            if (!Accept(")"))
            {
                do arguments.Add(Or()); while (Accept(","));
                Expect(")");
            }
            if (arguments.Count != function.Arguments) throw new ExpressionException($"'{name}' needs {function.Arguments} values, not {arguments.Count}.");
            var all = arguments.ToArray();
            return v =>
            {
                var values = new double[all.Length];
                for (var i = 0; i < all.Length; i++) values[i] = all[i](v);
                return function.Apply(values);
            };
        }

        private (MessageDefinition, SignalDefinition) Resolve(string name)
        {
            var dot = name.IndexOf('.');
            if (dot >= 0)
                return databases.FindSignal(name[..dot], name[(dot + 1)..]) ?? throw new ExpressionException($"The signal '{name}' is not in the loaded databases.");
            var found = databases.Messages.SelectMany(m => m.Signals.Where(s => s.Name == name).Select(s => (m, s))).Take(2).ToList();
            return found.Count switch
            {
                1 => found[0],
                0 => throw new ExpressionException($"The signal '{name}' is not in the loaded databases."),
                _ => throw new ExpressionException($"Several messages contain '{name}'. Write it as Message.{name}."),
            };
        }

        private bool Peek(string symbol)
        {
            SkipSpace();
            return string.CompareOrdinal(text, _position, symbol, 0, symbol.Length) == 0;
        }

        private bool Accept(string symbol)
        {
            if (!Peek(symbol)) return false;
            _position += symbol.Length;
            return true;
        }

        private void Expect(string symbol)
        {
            if (!Accept(symbol)) throw new ExpressionException($"'{symbol}' is missing at position {_position + 1}.");
        }

        private void SkipSpace()
        {
            while (_position < text.Length && char.IsWhiteSpace(text[_position])) _position++;
        }
    }
}

/// <summary>Keeps the latest value of every input of an expression.</summary>
public sealed class ExpressionState(Expression expression)
{
    private readonly double[] _values = [.. expression.Inputs.Select(_ => double.NaN)];
    private readonly ILookup<uint, int> _byKey =
        expression.Inputs.Select((input, index) => (input.Message.Key, index)).ToLookup(x => x.Key, x => x.index);
    private int _missing = expression.Inputs.Count;

    /// <summary>Takes over the values of a frame. Returns true if the result may have changed and all inputs are known.</summary>
    public bool Update(in CanFrame frame, out double result)
    {
        result = double.NaN;
        var changed = false;
        foreach (var index in _byKey[frame.Key])
        {
            var (message, signal) = expression.Inputs[index];
            if (!message.TryDecode(frame, signal, out var value)) continue;
            if (double.IsNaN(_values[index])) _missing--;
            _values[index] = value.Physical;
            changed = true;
        }
        if (!changed || _missing > 0) return false;
        result = expression.Evaluate(_values);
        return true;
    }
}
