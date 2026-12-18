using System.Globalization;

namespace MarketProfile.Core.Volatility;

/// <summary>Punkt serii: chwila (początek świecy) i wartość (zamknięcie świecy albo wynik formuły).</summary>
public readonly record struct SeriesPoint(DateTimeOffset Time, double Value);

/// <summary>Błąd formuły serii (składnia albo nieznany symbol) z pozycją w tekście (od 0).</summary>
public sealed class SeriesFormulaException(string message, int position) : Exception(message)
{
    public int Position { get; } = position;
}

/// <summary>Zbiór symboli dozwolonych w formule (np. indeksy albo wskaźniki spółek) i podpowiedź do komunikatu błędu.</summary>
public interface ISymbolSet
{
    /// <summary>Czy symbol (wielkie litery) jest znany.</summary>
    bool IsKnown(string symbol);

    /// <summary>Krótka lista dostępnych symboli do komunikatu „Nieznany symbol…”.</summary>
    string Hint { get; }
}

/// <summary>
/// Formuła serii zakładki „Analizy”: symbol indeksu (<c>VIX</c>) albo działanie na kilku indeksach i liczbach,
/// np. <c>VIX/VIX3M</c>, <c>VIX*VIX3M</c>, <c>(VIX9D-VIX)/VIX*100</c>. Obsługiwane: + − × ÷ (<c>+ - * /</c>), nawiasy,
/// minus jednoargumentowy, liczby z kropką albo przecinkiem. Symbole – z <see cref="Instrument.AnalysisIndices"/>
/// (wielkość liter bez znaczenia) albo z podanego <see cref="ISymbolSet"/>. Symbol: litery, cyfry, „_” i „.”
/// (np. <c>AAPL.ROE</c> w zakładce „Fundamenty”).
/// </summary>
public sealed class SeriesFormula
{
    private readonly Node _root;

    private SeriesFormula(string text, Node root, IReadOnlySet<string> symbols)
    {
        Text = text;
        _root = root;
        Symbols = symbols;
    }

    /// <summary>Tekst formuły (bez zbędnych spacji na końcach).</summary>
    public string Text { get; }

    /// <summary>Symbole indeksów użyte w formule (wielkie litery).</summary>
    public IReadOnlySet<string> Symbols { get; }

    /// <summary>Czy formuła to sam symbol (bez działań).</summary>
    public bool IsSymbol => _root is SymbolNode;

    /// <summary>Znane symbole (indeksy analityczne).</summary>
    public static IReadOnlyList<string> KnownSymbols { get; } = [.. Instrument.AnalysisIndices.Select(i => i.Instrument.Symbol)];

    /// <summary>Indeksy analityczne – domyślny zbiór symboli.</summary>
    public static ISymbolSet IndexSymbols { get; } = new IndexSymbolSet();

    /// <summary>Parsuje formułę; błąd – <see cref="SeriesFormulaException"/> z opisem i pozycją.</summary>
    public static SeriesFormula Parse(string text, ISymbolSet? symbols = null)
    {
        text ??= string.Empty;
        var parser = new Parser(text, symbols ?? IndexSymbols);
        var root = parser.ParseAll();
        return new SeriesFormula(text.Trim(), root, parser.Symbols);
    }

    /// <summary>Parsuje formułę; zwraca null i opis błędu, gdy jest niepoprawna.</summary>
    public static SeriesFormula? TryParse(string text, out string? error) => TryParse(text, null, out error);

    /// <summary>Parsuje formułę z podanym zbiorem symboli; zwraca null i opis błędu, gdy jest niepoprawna.</summary>
    public static SeriesFormula? TryParse(string text, ISymbolSet? symbols, out string? error)
    {
        try
        {
            error = null;
            return Parse(text, symbols);
        }
        catch (SeriesFormulaException ex)
        {
            error = $"{ex.Message} (znak {ex.Position + 1})";
            return null;
        }
    }

    /// <summary>
    /// Wylicza serię: tylko chwile obecne we wszystkich seriach użytych symboli (złączenie po czasie);
    /// punkty z dzieleniem przez 0 (albo wynikiem nieskończonym) są pomijane. Brak danych symbolu – pusta seria.
    /// </summary>
    public IReadOnlyList<SeriesPoint> Evaluate(IReadOnlyDictionary<string, IReadOnlyList<SeriesPoint>> data)
    {
        var maps = new Dictionary<string, Dictionary<DateTimeOffset, double>>(StringComparer.OrdinalIgnoreCase);
        foreach (var symbol in Symbols)
        {
            if (!data.TryGetValue(symbol, out var points) || points.Count == 0)
            {
                return [];
            }

            var map = new Dictionary<DateTimeOffset, double>(points.Count);
            foreach (var p in points)
            {
                map[p.Time] = p.Value;
            }

            maps[symbol] = map;
        }

        if (maps.Count == 0)
        {
            return []; // sama liczba – bez osi czasu
        }

        // Chwile wspólne: od najkrótszej serii.
        var shortest = maps.Values.MinBy(m => m.Count)!;
        var times = shortest.Keys.Where(t => maps.Values.All(m => m.ContainsKey(t))).Order().ToList();
        var result = new List<SeriesPoint>(times.Count);
        foreach (var time in times)
        {
            var value = _root.Evaluate(symbol => maps[symbol][time]);
            if (double.IsFinite(value))
            {
                result.Add(new SeriesPoint(time, value));
            }
        }

        return result;
    }

    /// <summary>
    /// Seria w procentach zmiany od punktu <paramref name="baseIndex"/> (on = 0 %). Wartość bazowa 0 – pusta seria.
    /// </summary>
    public static IReadOnlyList<SeriesPoint> Normalize(IReadOnlyList<SeriesPoint> points, int baseIndex = 0)
    {
        if (baseIndex < 0 || baseIndex >= points.Count || points[baseIndex].Value == 0)
        {
            return [];
        }

        var basis = points[baseIndex].Value;
        return [.. points.Select(p => p with { Value = (p.Value / basis - 1) * 100 })];
    }

    public override string ToString() => Text;

    // =====================================================================
    // Drzewo wyrażenia
    // =====================================================================

    private abstract record Node
    {
        public abstract double Evaluate(Func<string, double> value);
    }

    private sealed record NumberNode(double Value) : Node
    {
        public override double Evaluate(Func<string, double> value) => Value;
    }

    private sealed record SymbolNode(string Symbol) : Node
    {
        public override double Evaluate(Func<string, double> value) => value(Symbol);
    }

    private sealed record NegateNode(Node Operand) : Node
    {
        public override double Evaluate(Func<string, double> value) => -Operand.Evaluate(value);
    }

    private sealed record BinaryNode(char Op, Node Left, Node Right) : Node
    {
        public override double Evaluate(Func<string, double> value)
        {
            var l = Left.Evaluate(value);
            var r = Right.Evaluate(value);
            return Op switch
            {
                '+' => l + r,
                '-' => l - r,
                '*' => l * r,
                _ => r == 0 ? double.NaN : l / r,
            };
        }
    }

    /// <summary>Parser zstępujący: wyrażenie = składnik {(+|−) składnik}, składnik = czynnik {(*|/) czynnik}.</summary>
    private sealed class IndexSymbolSet : ISymbolSet
    {
        public bool IsKnown(string symbol) => KnownSymbols.Contains(symbol);

        public string Hint => string.Join(", ", KnownSymbols);
    }

    private sealed class Parser(string text, ISymbolSet known)
    {
        private int _pos;

        public HashSet<string> Symbols { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Node ParseAll()
        {
            SkipSpaces();
            if (_pos >= text.Length)
            {
                throw new SeriesFormulaException("Pusta formuła", 0);
            }

            var node = ParseExpression();
            SkipSpaces();
            if (_pos < text.Length)
            {
                throw new SeriesFormulaException(text[_pos] == ')' ? "Nadmiarowy nawias „)”" : $"Nieoczekiwany znak „{text[_pos]}”", _pos);
            }

            return node;
        }

        private Node ParseExpression()
        {
            var node = ParseTerm();
            while (Peek() is '+' or '-')
            {
                var op = text[_pos++];
                node = new BinaryNode(op, node, ParseTerm());
            }

            return node;
        }

        private Node ParseTerm()
        {
            var node = ParseFactor();
            while (Peek() is '*' or '/' or '×' or '÷')
            {
                var op = text[_pos++] switch { '×' => '*', '÷' => '/', var c => c };
                node = new BinaryNode(op, node, ParseFactor());
            }

            return node;
        }

        private Node ParseFactor()
        {
            var c = Peek();
            if (c is null)
            {
                throw new SeriesFormulaException("Brak liczby albo symbolu na końcu formuły", text.Length);
            }

            if (c == '-' || c == '−')
            {
                _pos++;
                return new NegateNode(ParseFactor());
            }

            if (c == '+')
            {
                _pos++;
                return ParseFactor();
            }

            if (c == '(')
            {
                var open = _pos++;
                var inner = ParseExpression();
                if (Peek() != ')')
                {
                    throw new SeriesFormulaException("Brak nawiasu zamykającego „)”", open);
                }

                _pos++;
                return inner;
            }

            if (char.IsDigit(c.Value) || c is '.' or ',')
            {
                var start = _pos;
                while (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] is '.' or ','))
                {
                    _pos++;
                }

                var number = text[start.._pos].Replace(',', '.');
                if (!double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
                {
                    throw new SeriesFormulaException($"Niepoprawna liczba „{text[start.._pos]}”", start);
                }

                return new NumberNode(value);
            }

            if (char.IsLetter(c.Value))
            {
                var start = _pos;
                while (_pos < text.Length && (char.IsLetterOrDigit(text[_pos]) || text[_pos] is '_' or '.'))
                {
                    _pos++;
                }

                var name = text[start.._pos].ToUpperInvariant();
                if (!known.IsKnown(name))
                {
                    throw new SeriesFormulaException($"Nieznany symbol „{text[start.._pos]}” (dostępne: {known.Hint})", start);
                }

                Symbols.Add(name);
                return new SymbolNode(name);
            }

            throw new SeriesFormulaException($"Nieoczekiwany znak „{c}”", _pos);
        }

        private char? Peek()
        {
            SkipSpaces();
            return _pos < text.Length ? text[_pos] : null;
        }

        private void SkipSpaces()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos]))
            {
                _pos++;
            }
        }
    }
}
