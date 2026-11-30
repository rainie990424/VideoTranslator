using System.Text.RegularExpressions;

namespace VideoTranslator.Core;

public static partial class TextTools
{
    [GeneratedRegex(@"[\[\(（【][^\]\)）】]{0,30}[\]\)）】]")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"(.{4,60}?)(?:\s*\1){3,}", RegexOptions.Singleline)]
    private static partial Regex Looping();

    [GeneratedRegex(@" {2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline)]
    private static partial Regex Think();

    /// <summary>
    /// Removes sound tags such as [Music] and collapses decoder loops (a phrase repeated
    /// four or more times in a row). Returns "" when nothing meaningful is left.
    /// </summary>
    public static string CleanTranscript(string text)
    {
        text = text.Replace("\r", "").Replace("\n", " ").Trim();
        // Only drop bracketed text when it is the whole result: speech may contain brackets.
        if (Bracketed().Replace(text, "").Trim().Length == 0) return "";
        text = Spaces().Replace(Looping().Replace(text, "$1"), " ").Trim();
        return text.Any(char.IsLetterOrDigit) ? text : "";
    }

    public static string CleanTranslation(string text)
    {
        text = Think().Replace(text, "").Trim();
        return Looping().Replace(text, "$1").Trim();
    }
}
