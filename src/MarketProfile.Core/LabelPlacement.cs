namespace MarketProfile.Core;

/// <summary>Miejsce na wykresie zajęte przez opis albo wskaźnik (piksele).</summary>
public readonly record struct LabelBox(double Left, double Top, double Right, double Bottom);

/// <summary>Szukanie wolnego miejsca na opis linii: opis stoi przy krawędzi wykresu, a zajęte miejsca omija w poziomie.</summary>
public static class LabelPlacement
{
    /// <summary>Odstęp od omijanego miejsca (px).</summary>
    public const double Gap = 6;

    /// <summary>
    /// Lewa krawędź opisu o wysokości <paramref name="top"/>–<paramref name="bottom"/>, który przy krawędzi zaczynałby się
    /// w <paramref name="preferred"/>. Zajęte miejsca omija w stronę środka wykresu (<paramref name="moveLeft"/> – w lewo).
    /// Gdy wolnego miejsca między <paramref name="min"/> a <paramref name="max"/> nie ma – zostaje przy krawędzi.
    /// </summary>
    public static double FindLeft(IReadOnlyList<LabelBox> occupied, double top, double bottom, double width,
        double preferred, bool moveLeft, double min, double max)
    {
        var left = preferred;
        for (var moved = true; moved;)
        {
            moved = false;
            foreach (var box in occupied)
            {
                if (box.Top >= bottom || box.Bottom <= top || box.Left >= left + width || box.Right <= left)
                {
                    continue;
                }

                left = moveLeft ? box.Left - Gap - width : box.Right + Gap;
                moved = true; // nowe miejsce może kolidować z wcześniej sprawdzonym
                if (left < min || left + width > max)
                {
                    return preferred;
                }
            }
        }

        return left;
    }
}
