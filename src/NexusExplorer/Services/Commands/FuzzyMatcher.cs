namespace NexusExplorer.Services.Commands;

/// <summary>
/// Fuzzy matching for the Command Center. A query matches when its characters appear in order in
/// the text ("nwfld" matches "New folder"). Contiguous matches beat scattered ones, matches at word
/// starts beat matches inside words, and earlier and shorter texts win ties.
/// </summary>
public static class FuzzyMatcher
{
    private const int NoMatch = int.MinValue / 4;
    private const int BoundaryBonus = 8;
    private const int ConsecutiveBonus = 6;
    private const int FirstCharacterBonus = 10;
    private const int GapPenalty = 1;

    /// <summary>
    /// Scores <paramref name="query"/> against <paramref name="text"/>. Null when the query's characters
    /// do not all appear in order (case-insensitive). An empty query scores 0.
    /// </summary>
    public static int? Score(string query, string text)
    {
        query = query.Trim();
        if (query.Length == 0)
        {
            return 0;
        }

        if (string.IsNullOrEmpty(text) || query.Length > text.Length)
        {
            return null;
        }

        // A contiguous match is always ranked above any scattered one.
        var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            var score = 1000 + (query.Length * 12) - Math.Min(index, 40);
            if (index == 0)
            {
                score += 120;
            }
            else if (IsBoundary(text, index))
            {
                score += 80;
            }

            if (query.Length == text.Length)
            {
                score += 100;
            }

            return score - ((text.Length - query.Length) / 3);
        }

        var best = ScoreSubsequence(query, text);
        return best == NoMatch ? null : best - ((text.Length - query.Length) / 4);
    }

    /// <summary>
    /// Best alignment of <paramref name="query"/> as a subsequence of <paramref name="text"/>, by dynamic
    /// programming over (query position, text position). O(query × text).
    /// </summary>
    private static int ScoreSubsequence(string query, string text)
    {
        var n = query.Length;
        var m = text.Length;
        var previous = new int[m];
        var current = new int[m];

        for (var j = 0; j < m; j++)
        {
            previous[j] = Equal(query[0], text[j])
                ? CharacterScore(text, j) + (j == 0 ? FirstCharacterBonus : 0) - (j * GapPenalty)
                : NoMatch;
        }

        for (var i = 1; i < n; i++)
        {
            // Best of previous[k] + GapPenalty * k for k < j - 1 (a gap of j - k - 1 characters).
            var runningBest = NoMatch;
            for (var j = 0; j < m; j++)
            {
                if (j >= 2 && previous[j - 2] != NoMatch)
                {
                    runningBest = Math.Max(runningBest, previous[j - 2] + (GapPenalty * (j - 2)));
                }

                if (!Equal(query[i], text[j]) || j == 0)
                {
                    current[j] = NoMatch;
                    continue;
                }

                var fromGap = runningBest == NoMatch ? NoMatch : runningBest - (GapPenalty * (j - 1));
                var fromAdjacent = previous[j - 1] == NoMatch ? NoMatch : previous[j - 1] + ConsecutiveBonus;
                var bestPrevious = Math.Max(fromGap, fromAdjacent);
                current[j] = bestPrevious == NoMatch ? NoMatch : bestPrevious + CharacterScore(text, j);
            }

            (previous, current) = (current, previous);
        }

        var best = NoMatch;
        foreach (var value in previous)
        {
            best = Math.Max(best, value);
        }

        return best;
    }

    private static int CharacterScore(string text, int index) => 1 + (IsBoundary(text, index) ? BoundaryBonus : 0);

    private static bool Equal(char a, char b) => char.ToUpperInvariant(a) == char.ToUpperInvariant(b);

    /// <summary>True at the start of a word: first character, after a separator, a lower-to-upper case change, or the first digit of a number.</summary>
    public static bool IsBoundary(string text, int index)
    {
        if (index <= 0)
        {
            return true;
        }

        var previous = text[index - 1];
        var current = text[index];
        return previous is ' ' or '-' or '_' or '/' or '\\' or '.' or ':' or '(' or '“' or '"'
            || (char.IsUpper(current) && char.IsLower(previous))
            || (char.IsDigit(current) && !char.IsDigit(previous));
    }

    /// <summary>
    /// Scores a command: the best of its title, keywords (slightly lower weight) and, for multi-word
    /// queries, every word matching somewhere in the title, keywords or category. Null when nothing matches.
    /// </summary>
    public static int? ScoreCommand(string query, AppCommand command)
    {
        query = query.Trim();
        if (query.Length == 0)
        {
            return 0;
        }

        int? best = Score(query, command.Title);
        foreach (var keyword in command.Keywords)
        {
            if (Score(query, keyword) is { } k)
            {
                best = Math.Max(best ?? int.MinValue, (k * 8) / 10);
            }
        }

        if (Score(query, $"{command.Category} {command.Title}") is { } withCategory)
        {
            best = Math.Max(best ?? int.MinValue, (withCategory * 9) / 10);
        }

        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1)
        {
            var total = 0;
            var allMatched = true;
            foreach (var word in words)
            {
                var wordBest = Score(word, command.Title);
                foreach (var keyword in command.Keywords)
                {
                    if (Score(word, keyword) is { } k)
                    {
                        wordBest = Math.Max(wordBest ?? int.MinValue, (k * 8) / 10);
                    }
                }

                if (Score(word, command.Category) is { } c)
                {
                    wordBest = Math.Max(wordBest ?? int.MinValue, c / 2);
                }

                if (wordBest is null)
                {
                    allMatched = false;
                    break;
                }

                total += wordBest.Value;
            }

            if (allMatched)
            {
                best = Math.Max(best ?? int.MinValue, (total * 9) / (10 * words.Length));
            }
        }

        // Words in the description count only as a whole contiguous phrase, and rank low.
        if (best is null && query.Length >= 3
            && command.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            best = 50;
        }

        return best;
    }
}
