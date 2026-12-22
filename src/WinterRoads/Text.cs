using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WinterRoads;

public static partial class Text
{
    /// <summary>Lower case, without accents, with punctuation turned into single spaces.</summary>
    public static string Normalize(string? value)
    {
        var sb = new StringBuilder();
        foreach (var c in (value ?? "").Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        return Spaces().Replace(sb.ToString(), " ").Trim();
    }

    public static bool Contains(string? text, string query) =>
        Normalize(text).Contains(Normalize(query), StringComparison.Ordinal);

    /// <summary>Matches whole words, so "1" finds "Highway 1" but not "Highway 16" or "Highway 1A".</summary>
    public static bool MatchesRoad(string? roadName, string query)
    {
        var wanted = RoadWord().Replace(Normalize(query), "").Trim();
        return wanted.Length > 0 && $" {Normalize(roadName)} ".Contains($" {wanted} ", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\b(highway|hwy|route|autoroute|road|bc|qc)\b")] private static partial Regex RoadWord();
}
