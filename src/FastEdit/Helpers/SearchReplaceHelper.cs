using System.Text.RegularExpressions;
using ICSharpCode.AvalonEdit.Document;

namespace FastEdit.Helpers;

public static class SearchReplaceHelper
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    public static bool TryReplaceSelection(
        TextDocument document,
        int selectionStart,
        int selectionLength,
        string searchPattern,
        string replaceText,
        bool matchCase,
        bool wholeWords,
        bool useRegex,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(document);
        error = null;

        if (string.IsNullOrEmpty(searchPattern) ||
            selectionLength <= 0 ||
            selectionStart < 0 ||
            selectionStart + selectionLength > document.TextLength)
        {
            return false;
        }

        var selectedText = document.GetText(selectionStart, selectionLength);

        if (useRegex)
        {
            if (!TryCreateRegex(searchPattern, matchCase, wholeWords, out var regex, out error))
                return false;

            try
            {
                var match = regex!.Match(selectedText);
                if (!match.Success || match.Index != 0 || match.Length != selectedText.Length)
                    return false;

                var replacement = match.Result(replaceText);
                document.Replace(selectionStart, selectionLength, replacement);
                return true;
            }
            catch (RegexMatchTimeoutException)
            {
                error = "Regular expression timed out.";
                return false;
            }
        }

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (!string.Equals(selectedText, searchPattern, comparison))
            return false;

        if (wholeWords && !HasWordBoundaries(document, selectionStart, selectionLength))
            return false;

        document.Replace(selectionStart, selectionLength, replaceText);
        return true;
    }

    public static int ReplaceAll(
        TextDocument document,
        string searchPattern,
        string replaceText,
        bool matchCase,
        bool wholeWords,
        bool useRegex,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(document);
        error = null;

        if (string.IsNullOrEmpty(searchPattern) || document.TextLength == 0)
            return 0;

        var text = document.Text;

        if (useRegex)
        {
            if (!TryCreateRegex(searchPattern, matchCase, wholeWords, out var regex, out error))
                return 0;

            var replacements = new List<(int Index, int Length, string Replacement)>();
            try
            {
                foreach (Match match in regex!.Matches(text))
                {
                    if (!match.Success)
                        continue;

                    replacements.Add((match.Index, match.Length, match.Result(replaceText)));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                error = "Regular expression timed out.";
                return 0;
            }

            if (replacements.Count == 0)
                return 0;

            document.BeginUpdate();
            try
            {
                for (var i = replacements.Count - 1; i >= 0; i--)
                {
                    var (index, length, replacement) = replacements[i];
                    document.Replace(index, length, replacement);
                }
            }
            finally
            {
                document.EndUpdate();
            }

            return replacements.Count;
        }

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var matches = new List<int>();
        var searchIndex = 0;
        while (searchIndex <= text.Length - searchPattern.Length)
        {
            var found = text.IndexOf(searchPattern, searchIndex, comparison);
            if (found < 0)
                break;

            if (!wholeWords || HasWordBoundaries(text, found, searchPattern.Length))
            {
                matches.Add(found);
                searchIndex = found + searchPattern.Length;
            }
            else
            {
                searchIndex = found + 1;
            }
        }

        if (matches.Count == 0)
            return 0;

        document.BeginUpdate();
        try
        {
            for (var i = matches.Count - 1; i >= 0; i--)
                document.Replace(matches[i], searchPattern.Length, replaceText);
        }
        finally
        {
            document.EndUpdate();
        }

        return matches.Count;
    }

    private static bool TryCreateRegex(
        string pattern,
        bool matchCase,
        bool wholeWords,
        out Regex? regex,
        out string? error)
    {
        error = null;
        var effectivePattern = wholeWords ? $@"\b(?:{pattern})\b" : pattern;
        var options = RegexOptions.Multiline;
        if (!matchCase)
            options |= RegexOptions.IgnoreCase;

        try
        {
            regex = new Regex(effectivePattern, options, RegexTimeout);
            return true;
        }
        catch (ArgumentException ex)
        {
            regex = null;
            error = $"Invalid regular expression: {ex.Message}";
            return false;
        }
    }

    private static bool HasWordBoundaries(TextDocument document, int start, int length)
    {
        if (length <= 0)
            return false;

        var startChar = document.GetCharAt(start);
        var endChar = document.GetCharAt(start + length - 1);

        if (IsWordChar(startChar) && start > 0 && IsWordChar(document.GetCharAt(start - 1)))
            return false;

        if (IsWordChar(endChar) &&
            start + length < document.TextLength &&
            IsWordChar(document.GetCharAt(start + length)))
        {
            return false;
        }

        return true;
    }

    private static bool HasWordBoundaries(string text, int start, int length)
    {
        if (length <= 0)
            return false;

        if (IsWordChar(text[start]) && start > 0 && IsWordChar(text[start - 1]))
            return false;

        if (IsWordChar(text[start + length - 1]) &&
            start + length < text.Length &&
            IsWordChar(text[start + length]))
        {
            return false;
        }

        return true;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
