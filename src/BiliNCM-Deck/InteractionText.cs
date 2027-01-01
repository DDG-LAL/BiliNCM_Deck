using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BiliNetEaseIntegratedApp
{
    internal static class InteractionText
    {
        private static readonly char[] SentencePunctuation = { '。', '！', '？', '!', '?', '；', ';', '，', ',', '、' };

        public static string NormalizeDisplayName(string raw, int maxChars, IEnumerable<string>? suffixes)
        {
            string value = RemoveWhitespace(raw ?? "");
            value = TrimEdgeDecorations(value);

            var suffixList = (suffixes ?? Array.Empty<string>())
                .Select(x => RemoveWhitespace(x ?? ""))
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (suffixList.Count == 0) suffixList.Add("official");

            bool changed = true;
            int guard = 0;
            while (changed && guard++ < 8)
            {
                changed = false;
                foreach (string suffix in suffixList)
                {
                    if (!value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                    string candidate = value.Substring(0, value.Length - suffix.Length);
                    candidate = TrimEdgeDecorations(candidate);
                    if (candidate.Length == 0) continue;
                    value = candidate;
                    changed = true;
                    break;
                }
            }

            value = TrimEdgeDecorations(RemoveWhitespace(value));
            if (value.Length == 0) value = "观众";
            return TakeLastTextElements(value, Math.Max(1, maxChars));
        }

        public static string RemoveWhitespace(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (!char.IsWhiteSpace(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        public static string TrimEdgeDecorations(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var elements = TextElements(value);
            int start = 0;
            int end = elements.Count;
            while (start < end && IsDecorationElement(elements[start])) start++;
            while (end > start && IsDecorationElement(elements[end - 1])) end--;
            if (start == 0 && end == elements.Count) return value;
            return string.Concat(elements.Skip(start).Take(end - start));
        }

        public static string TakeLastTextElements(string value, int count)
        {
            if (string.IsNullOrEmpty(value) || count <= 0) return "";
            var elements = TextElements(value);
            if (elements.Count <= count) return value;
            return string.Concat(elements.Skip(elements.Count - count));
        }

        public static string TruncateToLength(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || maxLength <= 0) return "";
            if (value.Length <= maxLength) return value;
            var sb = new StringBuilder(maxLength);
            foreach (string element in TextElements(value))
            {
                if (sb.Length + element.Length > maxLength) break;
                sb.Append(element);
            }
            return sb.ToString();
        }

        public static string FitMessage(string value, int maxLength, bool preferPunctuation = true)
        {
            string text = (value ?? "").Trim();
            if (text.Length <= maxLength) return text;
            string truncated = TruncateToLength(text, maxLength).TrimEnd();
            if (preferPunctuation)
            {
                int cut = truncated.LastIndexOfAny(SentencePunctuation);
                if (cut >= 8 && cut < truncated.Length - 1)
                    truncated = truncated.Substring(0, cut + 1);
            }
            return truncated.TrimEnd();
        }

        public static string ChoosePhrase(string defaultPhrase, IEnumerable<string>? custom)
        {
            string fallback = string.IsNullOrWhiteSpace(defaultPhrase) ? "谢谢你~" : defaultPhrase.Trim();
            var list = (custom ?? Enumerable.Empty<string>())
                .Select(x => (x ?? "").Trim())
                .Where(x => x.Length > 0)
                .Where(x => !string.Equals(x, fallback, StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (list.Count == 0) return fallback;
            return list[Random.Shared.Next(list.Count)];
        }

        public static string BuildBatchMessage(string template, IReadOnlyList<string> names, int totalCount, string phraseToken, string phrase, int maxChars, int maxNames)
        {
            string safeTemplate = template ?? "";
            int take = Math.Min(Math.Max(1, maxNames), Math.Max(1, totalCount));
            take = Math.Min(take, names.Count);
            for (int count = take; count >= 1; count--)
            {
                string namesText = string.Join("、", names.Take(count));
                if (totalCount > count) namesText += "等" + totalCount + "人";
                string candidate = safeTemplate
                    .Replace("{user}", namesText)
                    .Replace(phraseToken, phrase ?? "");
                if (candidate.Length <= maxChars)
                    return FitMessage(candidate, maxChars);
            }

            string generic = safeTemplate
                .Replace("{user}", "新朋友")
                .Replace(phraseToken, phrase ?? "");
            return FitMessage(generic, maxChars);
        }

        private static List<string> TextElements(string value)
        {
            var result = new List<string>();
            var enumerator = StringInfo.GetTextElementEnumerator(value);
            while (enumerator.MoveNext())
                result.Add(enumerator.GetTextElement());
            return result;
        }

        private static bool IsDecorationElement(string element)
        {
            if (string.IsNullOrEmpty(element)) return true;
            foreach (Rune rune in element.EnumerateRunes())
            {
                UnicodeCategory category = Rune.GetUnicodeCategory(rune);
                switch (category)
                {
                    case UnicodeCategory.UppercaseLetter:
                    case UnicodeCategory.LowercaseLetter:
                    case UnicodeCategory.TitlecaseLetter:
                    case UnicodeCategory.ModifierLetter:
                    case UnicodeCategory.OtherLetter:
                    case UnicodeCategory.NonSpacingMark:
                    case UnicodeCategory.SpacingCombiningMark:
                    case UnicodeCategory.EnclosingMark:
                    case UnicodeCategory.DecimalDigitNumber:
                    case UnicodeCategory.LetterNumber:
                    case UnicodeCategory.OtherNumber:
                        return false;
                }
            }
            return true;
        }
    }
}
