namespace VisorTray.Core.Omnisearch;

/// <summary>
/// Lightweight local fuzzy matcher optimized for Windows application names and quick commands.
/// Returns 0 for no match, up to 1000 for an exact match.
/// </summary>
public static class FuzzyMatcher
{
    public static int Score(string? query, string? target)
    {
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(target))
        {
            return 0;
        }

        string q = query.Trim();
        string t = target.Trim();
        if (q.Length > t.Length)
        {
            return 0;
        }

        if (string.Equals(q, t, StringComparison.OrdinalIgnoreCase))
        {
            return 1000;
        }

        if (t.StartsWith(q, StringComparison.OrdinalIgnoreCase))
        {
            return 880 - Math.Min(80, t.Length - q.Length);
        }

        int substringIndex = t.IndexOf(q, StringComparison.OrdinalIgnoreCase);
        if (substringIndex > 0)
        {
            bool wordBoundary = IsWordBoundary(t, substringIndex);
            int baseScore = wordBoundary ? 780 : 660;
            return baseScore - Math.Min(60, substringIndex * 2) - Math.Min(40, t.Length - q.Length);
        }

        // Subsequence fuzzy match with bonuses for word starts and consecutive runs
        int qi = 0;
        int score = 320;
        int consecutive = 0;
        int wordHits = 0;
        int firstHitIndex = -1;

        for (int ti = 0; ti < t.Length && qi < q.Length; ti++)
        {
            if (char.ToLowerInvariant(t[ti]) == char.ToLowerInvariant(q[qi]))
            {
                if (firstHitIndex < 0)
                {
                    firstHitIndex = ti;
                }

                consecutive++;
                score += 18 + Math.Min(40, consecutive * 10);

                if (IsWordBoundary(t, ti))
                {
                    wordHits++;
                    score += 36;
                }

                qi++;
            }
            else
            {
                consecutive = 0;
            }
        }

        if (qi < q.Length)
        {
            return 0;
        }

        // Acronym bonus (e.g., "vsc" -> "Visual Studio Code")
        if (wordHits == q.Length)
        {
            score += 110;
        }

        score -= Math.Min(80, Math.Max(0, firstHitIndex) * 3);
        score -= Math.Min(60, t.Length - q.Length);
        return Math.Clamp(score, 100, 760);
    }

    private static bool IsWordBoundary(string text, int index)
    {
        if (index <= 0)
        {
            return true;
        }

        char prev = text[index - 1];
        char curr = text[index];
        return prev is ' ' or '-' or '_' or '.' or '/' or '\\' ||
               (char.IsLower(prev) && char.IsUpper(curr));
    }
}
