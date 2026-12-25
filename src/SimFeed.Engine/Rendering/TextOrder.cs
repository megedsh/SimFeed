using System.Globalization;
using System.Text;

namespace SimFeed.Engine.Rendering;

/// <summary>
/// Puts a line that has Hebrew in the order in which it is drawn, from left to right. Numbers and Latin words in it keep
/// their own direction. This is the part of the Unicode rules that a short label needs.
/// </summary>
public static class TextOrder
{
    /// <summary>Sign is + and -, Unit is % and currencies, and Separator is what can stand inside a number, such as a comma.</summary>
    enum Kind { Left, Right, Digit, Sign, Unit, Separator, Neutral }

    const string Brackets = "()[]{}";
    const string Mirrored = "()[]{}<>";

    public static string LeftToRight(string line)
    {
        if (line.All(c => c < '\u0300')) return line;
        // Accents become part of their letter where they can. Marks such as Hebrew vowels have no place of their own, and are left out.
        // Going through runes first replaces broken surrogates, which Normalize refuses.
        Rune[] letters = [.. string.Concat(line.EnumerateRunes()).Normalize(NormalizationForm.FormC).EnumerateRunes()
            .Where(r => Rune.GetUnicodeCategory(r) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format))];
        var kinds = Array.ConvertAll(letters, KindOf);
        if (!kinds.Contains(Kind.Right)) return string.Concat(letters);
        // The first letter with a direction decides for the line.
        var whole = kinds.First(k => k is Kind.Left or Kind.Right);
        JoinNumbers(kinds, whole);
        PlaceBrackets(letters, kinds, whole);
        // What is between two parts with the same direction goes that way too, and the rest goes the way of the line.
        for (var i = 0; i < kinds.Length; i++)
        {
            if (kinds[i] != Kind.Neutral) continue;
            var end = i;
            while (end < kinds.Length && kinds[end] == Kind.Neutral) end++;
            Kind before = i == 0 ? whole : Side(kinds[i - 1]), after = end == kinds.Length ? whole : Side(kinds[end]);
            Array.Fill(kinds, before == after ? before : whole, i, end - i);
            i = end;
        }

        // Odd levels go from right to left.
        var levels = Array.ConvertAll(kinds, k => k switch { Kind.Right => 1, Kind.Digit => 2, _ => whole == Kind.Right ? 2 : 0 });
        for (var i = 0; i < letters.Length; i++)
            if (levels[i] == 1 && letters[i].IsAscii && Mirrored.IndexOf((char)letters[i].Value) is >= 0 and var at) letters[i] = new(Mirrored[at ^ 1]);
        for (var level = 2; level > 0; level--)
            for (var i = 0; i < letters.Length; i++)
            {
                var from = i;
                while (i < letters.Length && levels[i] >= level) i++;
                Array.Reverse(letters, from, i - from);
                Array.Reverse(levels, from, i - from);
            }
        return string.Concat(letters);
    }

    /// <summary>12.5, 10:30, 5%, $5 and #7 are one number. After Latin letters, a number is a part of them.</summary>
    static void JoinNumbers(Kind[] kinds, Kind whole)
    {
        for (var i = 1; i < kinds.Length - 1; i++)
            if (kinds[i] is Kind.Sign or Kind.Separator && kinds[i - 1] == Kind.Digit && kinds[i + 1] == Kind.Digit) kinds[i] = Kind.Digit;
        for (var i = 0; i < kinds.Length; i++)
        {
            if (kinds[i] != Kind.Unit) continue;
            var end = i;
            while (end < kinds.Length && kinds[end] == Kind.Unit) end++;
            var number = i > 0 && kinds[i - 1] == Kind.Digit || end < kinds.Length && kinds[end] == Kind.Digit;
            Array.Fill(kinds, number ? Kind.Digit : Kind.Neutral, i, end - i);
            i = end - 1;
        }
        var last = whole;
        for (var i = 0; i < kinds.Length; i++)
        {
            if (kinds[i] is Kind.Left or Kind.Right) last = kinds[i];
            else if (kinds[i] == Kind.Digit && last == Kind.Left) kinds[i] = Kind.Left;
            else if (kinds[i] is Kind.Sign or Kind.Separator) kinds[i] = Kind.Neutral;
        }
    }

    /// <summary>Both brackets of a pair go the same way, by what is between them. Otherwise "רכב UAV (7)" would lose one of them to the other end.</summary>
    static void PlaceBrackets(Rune[] letters, Kind[] kinds, Kind whole)
    {
        var open = new List<(int At, int Shape)>();
        var pairs = new List<(int From, int To)>();
        for (var i = 0; i < letters.Length; i++)
        {
            if (kinds[i] != Kind.Neutral || !letters[i].IsAscii || Brackets.IndexOf((char)letters[i].Value) is not (>= 0 and var shape)) continue;
            if (shape % 2 == 0) open.Add((i, shape));
            else if (open.FindLastIndex(o => o.Shape == shape - 1) is >= 0 and var match)
            {
                pairs.Add((open[match].At, i));
                open.RemoveRange(match, open.Count - match);
            }
        }
        foreach (var (from, to) in pairs.OrderBy(p => p.From))
        {
            var inside = kinds[(from + 1)..to].Where(k => k != Kind.Neutral).Select(Side).ToList();
            if (inside.Count == 0) continue;
            var before = Array.FindLastIndex(kinds, from, k => k != Kind.Neutral);
            kinds[from] = kinds[to] = inside.Contains(whole) || (before < 0 ? whole : Side(kinds[before])) == whole ? whole : inside[0];
        }
    }

    /// <summary>A number in Hebrew counts as Hebrew.</summary>
    static Kind Side(Kind kind) => kind == Kind.Digit ? Kind.Right : kind;

    static Kind KindOf(Rune r) => r.Value switch
    {
        _ when Rune.IsDigit(r) => Kind.Digit,
        >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF => Kind.Right,
        '+' or '-' => Kind.Sign,
        '#' or '%' or '°' or '±' => Kind.Unit,
        '.' or ',' or ':' or '/' => Kind.Separator,
        _ when Rune.GetUnicodeCategory(r) == UnicodeCategory.CurrencySymbol => Kind.Unit,
        _ when Rune.IsLetter(r) => Kind.Left,
        _ => Kind.Neutral,
    };
}
