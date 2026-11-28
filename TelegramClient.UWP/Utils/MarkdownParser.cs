using System;
using System.Collections.Generic;
using System.Text;
using TL;

namespace TelegramClient.UWP.Utils
{
    public static class MarkdownParser
    {
        public static string ParseOutgoingMarkdown(string rawText, out MessageEntity[] entities)
        {
            entities = null;
            if (string.IsNullOrEmpty(rawText))
                return rawText;

            var entityList = new List<MessageEntity>();
            var sb = new StringBuilder(rawText.Length);
            int i = 0;
            int len = rawText.Length;

            while (i < len)
            {
                // 1. Line-start blockquote: "> quote"
                bool atLineStart = (i == 0 || rawText[i - 1] == '\n');
                if (atLineStart && i + 1 < len && rawText[i] == '>' && rawText[i + 1] == ' ')
                {
                    int lineStartOut = sb.Length;
                    int lineEnd = rawText.IndexOf('\n', i + 2);
                    if (lineEnd < 0) lineEnd = len;
                    string quoteSegment = rawText.Substring(i + 2, lineEnd - (i + 2));
                    AppendInlineParsed(quoteSegment, sb, entityList);
                    int quoteLen = sb.Length - lineStartOut;
                    if (quoteLen > 0)
                        entityList.Add(new MessageEntityBlockquote { offset = lineStartOut, length = quoteLen });
                    if (lineEnd < len)
                    {
                        sb.Append('\n');
                        i = lineEnd + 1;
                    }
                    else
                    {
                        i = len;
                    }
                    continue;
                }

                // 2. Fenced code block: ```lang\ncode```
                if (i + 5 < len && rawText[i] == '`' && rawText[i + 1] == '`' && rawText[i + 2] == '`')
                {
                    int close = rawText.IndexOf("```", i + 3, StringComparison.Ordinal);
                    if (close > i + 3)
                    {
                        string inner = rawText.Substring(i + 3, close - (i + 3));
                        string lang = string.Empty;
                        int nl = inner.IndexOf('\n');
                        if (nl >= 0 && nl <= 24)
                        {
                            string firstLine = inner.Substring(0, nl).Trim();
                            if (IsValidCodeLang(firstLine))
                            {
                                lang = firstLine;
                                inner = inner.Substring(nl + 1);
                            }
                        }
                        if (inner.EndsWith("\n", StringComparison.Ordinal) && inner.Length > 1)
                            inner = inner.Substring(0, inner.Length - 1);

                        int start = sb.Length;
                        sb.Append(inner);
                        if (inner.Length > 0)
                            entityList.Add(new MessageEntityPre { offset = start, length = inner.Length, language = lang });
                        i = close + 3;
                        continue;
                    }
                }

                // Consume normal segment up to next newline or ```
                int nextFence = rawText.IndexOf("```", i + 1, StringComparison.Ordinal);
                int nextNl = rawText.IndexOf('\n', i);
                int segEnd = len;
                if (nextFence >= 0 && nextFence < segEnd) segEnd = nextFence;
                if (nextNl >= 0 && nextNl < segEnd) segEnd = nextNl + 1;
                if (segEnd <= i) segEnd = i + 1;

                AppendInlineParsed(rawText.Substring(i, segEnd - i), sb, entityList);
                i = segEnd;
            }

            if (entityList.Count == 0)
                return rawText;

            entities = entityList.ToArray();
            return sb.ToString();
        }

        private static void AppendInlineParsed(string segment, StringBuilder sb, List<MessageEntity> entities)
        {
            int i = 0;
            int len = segment.Length;
            while (i < len)
            {
                // Inline `code`
                if (segment[i] == '`')
                {
                    int close = segment.IndexOf('`', i + 1);
                    if (close > i + 1 && close < len)
                    {
                        string code = segment.Substring(i + 1, close - (i + 1));
                        int off = sb.Length;
                        sb.Append(code);
                        entities.Add(new MessageEntityCode { offset = off, length = code.Length });
                        i = close + 1;
                        continue;
                    }
                }

                // Markdown link [label](url)
                if (segment[i] == '[')
                {
                    int closeBracket = segment.IndexOf("](", i + 1, StringComparison.Ordinal);
                    if (closeBracket > i + 1)
                    {
                        int closeParen = segment.IndexOf(')', closeBracket + 2);
                        if (closeParen > closeBracket + 2)
                        {
                            string url = segment.Substring(closeBracket + 2, closeParen - (closeBracket + 2)).Trim();
                            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                                || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                                || url.StartsWith("tg://", StringComparison.OrdinalIgnoreCase))
                            {
                                string label = segment.Substring(i + 1, closeBracket - (i + 1));
                                int off = sb.Length;
                                sb.Append(label);
                                if (label.Length > 0)
                                    entities.Add(new MessageEntityTextUrl { offset = off, length = label.Length, url = url });
                                i = closeParen + 1;
                                continue;
                            }
                        }
                    }
                }

                // Paired 2-char markers: **bold**, __italic__, ~~strike~~, ||spoiler||
                if (i + 4 < len)
                {
                    char c = segment[i];
                    if ((c == '*' || c == '_' || c == '~' || c == '|') && segment[i + 1] == c && !IsInsideRawUrl(segment, i))
                    {
                        string delim = new string(c, 2);
                        int close = segment.IndexOf(delim, i + 2, StringComparison.Ordinal);
                        if (close > i + 2)
                        {
                            string inner = segment.Substring(i + 2, close - (i + 2));
                            if (!string.IsNullOrEmpty(inner) && !char.IsWhiteSpace(inner[0]) && !char.IsWhiteSpace(inner[inner.Length - 1]))
                            {
                                int off = sb.Length;
                                sb.Append(inner);
                                switch (c)
                                {
                                    case '*': entities.Add(new MessageEntityBold { offset = off, length = inner.Length }); break;
                                    case '_': entities.Add(new MessageEntityItalic { offset = off, length = inner.Length }); break;
                                    case '~': entities.Add(new MessageEntityStrike { offset = off, length = inner.Length }); break;
                                    case '|': entities.Add(new MessageEntitySpoiler { offset = off, length = inner.Length }); break;
                                }
                                i = close + 2;
                                continue;
                            }
                        }
                    }
                }

                sb.Append(segment[i]);
                i++;
            }
        }

        private static bool IsInsideRawUrl(string text, int idx)
        {
            int start = idx;
            while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
            string token = text.Substring(start, idx - start);
            return token.IndexOf("://", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsValidCodeLang(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 20) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (!char.IsLetterOrDigit(ch) && ch != '#' && ch != '+' && ch != '-' && ch != '_')
                    return false;
            }
            return true;
        }
    }
}
