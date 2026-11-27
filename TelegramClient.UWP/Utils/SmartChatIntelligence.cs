using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TL;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;

namespace TelegramClient.UWP.Utils
{
    public sealed class TimestampMatch
    {
        public string Label { get; set; }
        public int Seconds { get; set; }
    }

    public sealed class ReminderHint
    {
        public string Label { get; set; }
        public DateTime TargetLocalTime { get; set; }
    }

    public static class SmartChatIntelligence
    {
        private static readonly Regex TimestampRegex =
            new Regex(@"\b(?:(?<h>\d{1,2}):)?(?<m>[0-5]?\d):(?<s>[0-5]\d)\b", RegexOptions.Compiled);

        private static readonly Regex UrlRegex =
            new Regex(@"https?://[^\s<>]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex OtpKeywordContextRegex =
            new Regex(@"(?:код|пароль|подтвержден|провероч|вход|otp|code|pin|passcode|verif|sms|смс|auth|token)[^\r\n\d]{0,36}(?<!\d)(?<code>\d{4,8})(?!\d)|(?<!\d)(?<code>\d{4,8})(?!\d)[^\r\n\d]{0,28}(?:код|пароль|подтвержден|провероч|code|otp|pin|verif)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex StandaloneOtpRegex =
            new Regex(@"(?<![\d:./+\-])\b(?<code>\d{5,6})\b(?![\d:./])", RegexOptions.Compiled);

        private static readonly Regex TimeHintRegex =
            new Regex(@"(?:в|at|на|до|till|by)?\s*(?<h>[01]?\d|2[0-3]):(?<m>[0-5]\d)\b",
                RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private struct SpanSpec
        {
            public int TypeKind; // 0=bold,1=italic,2=strike,3=spoiler,4=code,5=blockquote
            public int Start;
            public int Length;
        }

        public static void ParseFormattedEntities(string raw, out string cleanText, out MessageEntity[] entities)
        {
            if (string.IsNullOrEmpty(raw))
            {
                cleanText = raw ?? string.Empty;
                entities = null;
                return;
            }

            // First pass: strip "> " line prefixes while tracking blockquote ranges on the intermediate string
            var linePassSb = new StringBuilder(raw.Length);
            var quoteLineRanges = new List<(int start, int end)>();
            int pos = 0;
            while (pos < raw.Length)
            {
                int nl = raw.IndexOf('\n', pos);
                int lineEnd = nl >= 0 ? nl : raw.Length;
                int contentLen = lineEnd - pos;
                bool hasCr = contentLen > 0 && raw[lineEnd - 1] == '\r';
                if (hasCr) contentLen--;

                int lineOutStart = linePassSb.Length;
                if (contentLen >= 2 && raw[pos] == '>' && raw[pos + 1] == ' ')
                {
                    string body = raw.Substring(pos + 2, contentLen - 2);
                    linePassSb.Append(body);
                    int lineOutEnd = linePassSb.Length;
                    if (lineOutEnd > lineOutStart)
                        quoteLineRanges.Add((lineOutStart, lineOutEnd));
                }
                else
                {
                    linePassSb.Append(raw, pos, contentLen);
                }

                if (nl >= 0)
                {
                    if (hasCr) linePassSb.Append('\r');
                    linePassSb.Append('\n');
                    pos = nl + 1;
                }
                else
                {
                    break;
                }
            }

            string mid = linePassSb.ToString();
            var outSb = new StringBuilder(mid.Length);
            var spans = new List<SpanSpec>();

            // Map indices from mid -> outSb so blockquote offsets remain accurate after inline marker stripping
            var midToOut = new int[mid.Length + 1];
            int i = 0;
            while (i < mid.Length)
            {
                // 1. Inline `code`
                if (mid[i] == '`')
                {
                    int close = FindClosingDelimiter(mid, "`", i + 1);
                    if (close > i + 1)
                    {
                        int outStart = outSb.Length;
                        for (int k = i; k <= close; k++) midToOut[k] = outSb.Length;
                        outSb.Append(mid, i + 1, close - i - 1);
                        spans.Add(new SpanSpec { TypeKind = 4, Start = outStart, Length = outSb.Length - outStart });
                        i = close + 1;
                        continue;
                    }
                }

                // 2. Two-char delimiters: **bold**, __italic__, ~~strike~~, ||spoiler||
                if (i + 1 < mid.Length)
                {
                    string tok = mid.Substring(i, 2);
                    int kind = -1;
                    if (tok == "**") kind = 0;
                    else if (tok == "__") kind = 1;
                    else if (tok == "~~") kind = 2;
                    else if (tok == "||") kind = 3;

                    if (kind >= 0)
                    {
                        int close = FindClosingDelimiter(mid, tok, i + 2);
                        if (close > i + 2)
                        {
                            int outStart = outSb.Length;
                            for (int k = i; k < i + 2; k++) midToOut[k] = outSb.Length;
                            for (int k = i + 2; k < close; k++)
                            {
                                midToOut[k] = outSb.Length;
                                outSb.Append(mid[k]);
                            }
                            for (int k = close; k < close + 2; k++) midToOut[k] = outSb.Length;
                            int innerLen = outSb.Length - outStart;
                            if (innerLen > 0)
                                spans.Add(new SpanSpec { TypeKind = kind, Start = outStart, Length = innerLen });
                            i = close + 2;
                            continue;
                        }
                    }
                }

                midToOut[i] = outSb.Length;
                outSb.Append(mid[i]);
                i++;
            }
            midToOut[mid.Length] = outSb.Length;

            foreach (var qr in quoteLineRanges)
            {
                int os = midToOut[Math.Max(0, Math.Min(mid.Length, qr.start))];
                int oe = midToOut[Math.Max(0, Math.Min(mid.Length, qr.end))];
                if (oe > os)
                    spans.Add(new SpanSpec { TypeKind = 5, Start = os, Length = oe - os });
            }

            cleanText = outSb.ToString();
            if (spans.Count == 0)
            {
                entities = null;
                return;
            }

            var list = new List<MessageEntity>(spans.Count);
            foreach (var sp in spans)
            {
                if (sp.Length <= 0 || sp.Start < 0 || sp.Start + sp.Length > cleanText.Length) continue;
                switch (sp.TypeKind)
                {
                    case 0: list.Add(new MessageEntityBold { offset = sp.Start, length = sp.Length }); break;
                    case 1: list.Add(new MessageEntityItalic { offset = sp.Start, length = sp.Length }); break;
                    case 2: list.Add(new MessageEntityStrike { offset = sp.Start, length = sp.Length }); break;
                    case 3: list.Add(new MessageEntitySpoiler { offset = sp.Start, length = sp.Length }); break;
                    case 4: list.Add(new MessageEntityCode { offset = sp.Start, length = sp.Length }); break;
                    case 5: list.Add(new MessageEntityBlockquote { offset = sp.Start, length = sp.Length }); break;
                }
            }
            entities = list.Count > 0 ? list.ToArray() : null;
        }

        private static int FindClosingDelimiter(string s, string delim, int searchFrom)
        {
            int cur = searchFrom;
            while (cur < s.Length)
            {
                int hit = s.IndexOf(delim, cur, StringComparison.Ordinal);
                if (hit < 0) return -1;
                if (hit > searchFrom) return hit;
                cur = hit + delim.Length;
            }
            return -1;
        }

        public static List<TimestampMatch> ExtractTimestamps(string text)
        {
            var result = new List<TimestampMatch>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            var seenSec = new HashSet<int>();
            foreach (Match m in TimestampRegex.Matches(text))
            {
                if (!m.Success) continue;
                int h = 0;
                if (m.Groups["h"].Success && !int.TryParse(m.Groups["h"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out h))
                    continue;
                if (!int.TryParse(m.Groups["m"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int min)) continue;
                if (!int.TryParse(m.Groups["s"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sec)) continue;

                int total = h * 3600 + min * 60 + sec;
                if (total <= 0 || total > 43200) continue;
                if (!seenSec.Add(total)) continue;

                result.Add(new TimestampMatch { Label = m.Value, Seconds = total });
                if (result.Count >= 8) break;
            }
            return result;
        }

        public static string ExtractOtpCode(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 800) return null;

            string cleaned = UrlRegex.Replace(text, " ");
            var ctx = OtpKeywordContextRegex.Match(cleaned);
            if (ctx.Success && !string.IsNullOrEmpty(ctx.Groups["code"].Value))
            {
                string cand = ctx.Groups["code"].Value;
                if (!LooksLikeYear(cand)) return cand;
            }

            var standalone = StandaloneOtpRegex.Match(cleaned);
            if (standalone.Success && !string.IsNullOrEmpty(standalone.Groups["code"].Value))
            {
                string cand = standalone.Groups["code"].Value;
                if (!LooksLikeYear(cand) && !HasRepeatedSameDigit(cand))
                    return cand;
            }
            return null;
        }

        private static bool LooksLikeYear(string digits)
        {
            if (digits.Length == 4 && int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
                return y >= 1980 && y <= 2040;
            return false;
        }

        private static bool HasRepeatedSameDigit(string s)
        {
            for (int i = 1; i < s.Length; i++)
                if (s[i] != s[0]) return false;
            return s.Length >= 4;
        }

        public static ReminderHint ExtractReminderHint(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var now = DateTime.Now;
            bool tomorrow = text.IndexOf("завтра", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("tomorrow", StringComparison.OrdinalIgnoreCase) >= 0;

            var tm = TimeHintRegex.Match(text);
            if (tm.Success &&
                int.TryParse(tm.Groups["h"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) &&
                int.TryParse(tm.Groups["m"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m))
            {
                var target = new DateTime(now.Year, now.Month, now.Day, h, m, 0, DateTimeKind.Local);
                if (tomorrow || target <= now.AddMinutes(1))
                    target = target.AddDays(1);
                return new ReminderHint
                {
                    Label = target.ToString("HH:mm", CultureInfo.InvariantCulture),
                    TargetLocalTime = target
                };
            }

            if (tomorrow)
            {
                var target = now.Date.AddDays(1).AddHours(9);
                return new ReminderHint
                {
                    Label = target.ToString("dd.MM 09:00", CultureInfo.InvariantCulture),
                    TargetLocalTime = target
                };
            }
            return null;
        }

        public static List<string> SuggestSmartReplies(string incomingText, bool isChannel)
        {
            var list = new List<string>(3);
            if (isChannel || string.IsNullOrWhiteSpace(incomingText)) return list;

            string t = incomingText.Trim();
            string lower = t.ToLowerInvariant();

            if (ExtractOtpCode(t) != null)
                return list;

            bool hasQuestion = t.IndexOf('?') >= 0
                || lower.StartsWith("как ") || lower.StartsWith("когда ") || lower.StartsWith("где ")
                || lower.StartsWith("can ") || lower.StartsWith("will ") || lower.StartsWith("did ")
                || lower.StartsWith("are ") || lower.StartsWith("do you") || lower.StartsWith("можешь");

            bool hasThanksTrigger = lower.Contains("спасиб") || lower.Contains("дяку") || lower.Contains("благодар")
                || lower.Contains("thank") || lower.Contains("danke") || lower.Contains("graci") || lower.Contains("merci");

            bool hasMeetTrigger = lower.Contains("встрет") || lower.Contains("позже") || lower.Contains("завтра")
                || lower.Contains("позвон") || lower.Contains("later") || lower.Contains("tomorrow") || lower.Contains("call")
                || TimeHintRegex.IsMatch(t);

            if (hasQuestion)
            {
                list.Add(AppResources.Get("SmartReplyYes", "Yes"));
                list.Add(AppResources.Get("SmartReplyOk", "Okay"));
                list.Add(AppResources.Get("SmartReplyLater", "I will check later"));
                return list;
            }

            if (hasThanksTrigger)
            {
                list.Add(AppResources.Get("SmartReplyThanks", "Thank you!"));
                list.Add(AppResources.Get("SmartReplyOk", "Okay"));
                list.Add("👍");
                return list;
            }

            if (hasMeetTrigger)
            {
                list.Add(AppResources.Get("SmartReplyOk", "Okay"));
                list.Add(AppResources.Get("SmartReplyLater", "I will check later"));
                list.Add("👍");
                return list;
            }

            if (t.Length <= 140)
            {
                list.Add(AppResources.Get("SmartReplyOk", "Okay"));
                list.Add("👍");
            }
            return list;
        }

        public static string BuildSmartSummary(IList<MessageItem> messages, int readWatermarkId)
        {
            if (messages == null || messages.Count == 0)
                return AppResources.Get("SmartSummaryEmpty", "No messages to summarize in this view yet.");

            var source = new List<MessageItem>();
            bool usedUnread = false;
            if (readWatermarkId > 0)
            {
                for (int i = 0; i < messages.Count; i++)
                {
                    var m = messages[i];
                    if (m != null && !m.IsService && !m.IsDateSeparator && !m.IsOut && m.MessageId > readWatermarkId)
                        source.Add(m);
                }
                usedUnread = source.Count > 0;
            }

            if (source.Count == 0)
            {
                int start = Math.Max(0, messages.Count - 35);
                for (int i = start; i < messages.Count; i++)
                {
                    var m = messages[i];
                    if (m != null && !m.IsService && !m.IsDateSeparator)
                        source.Add(m);
                }
            }

            if (source.Count == 0)
                return AppResources.Get("SmartSummaryEmpty", "No messages to summarize in this view yet.");

            var keyNotes = new List<string>();
            var questions = new List<string>();
            var codesOrTimes = new List<string>();
            var links = new List<string>();

            for (int i = source.Count - 1; i >= 0; i--)
            {
                var m = source[i];
                string text = (m.Text ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(text)) continue;

                string author = string.IsNullOrWhiteSpace(m.SenderName) ? string.Empty : (m.SenderName + ": ");
                string compact = text.Replace("\r\n", " ").Replace("\n", " ").Trim();
                if (compact.Length > 105) compact = compact.Substring(0, 102) + "...";

                var code = ExtractOtpCode(text);
                if (!string.IsNullOrEmpty(code) && codesOrTimes.Count < 4)
                    codesOrTimes.Add("• " + author + code);
                else
                {
                    var rem = ExtractReminderHint(text);
                    if (rem != null && codesOrTimes.Count < 4)
                        codesOrTimes.Add("• " + author + rem.Label + " — " + compact);
                }

                if (text.IndexOf('?') >= 0 && questions.Count < 4)
                    questions.Add("• " + author + compact);

                foreach (Match lm in UrlRegex.Matches(text))
                {
                    if (links.Count >= 4) break;
                    string u = lm.Value.TrimEnd('.', ',', ';');
                    if (!links.Contains("• " + u)) links.Add("• " + u);
                }

                if (keyNotes.Count < 5 && text.Length >= 6)
                    keyNotes.Add("• " + author + compact);
            }

            if (keyNotes.Count == 0 && questions.Count == 0 && codesOrTimes.Count == 0 && links.Count == 0)
                return AppResources.Get("SmartSummaryEmpty", "No messages to summarize in this view yet.");

            var sb = new StringBuilder();
            string topHdr = usedUnread
                ? AppResources.Get("SmartSummaryUnreadHdr", "Unread highlights")
                : AppResources.Get("SmartSummaryRecentHdr", "Recent messages");
            sb.AppendLine(topHdr + " · " + source.Count);
            foreach (var n in keyNotes) sb.AppendLine(n);

            if (questions.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(AppResources.Get("SmartSummaryQuestionsHdr", "Questions"));
                foreach (var q in questions) sb.AppendLine(q);
            }

            if (codesOrTimes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(AppResources.Get("SmartSummaryNumbersHdr", "Codes and times"));
                foreach (var c in codesOrTimes) sb.AppendLine(c);
            }

            if (links.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(AppResources.Get("SmartSummaryLinksHdr", "Links"));
                foreach (var l in links) sb.AppendLine(l);
            }

            return sb.ToString().Trim();
        }
    }
}
