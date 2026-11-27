using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using TL;
using TelegramClient.UWP.Models;
using Windows.Foundation.Metadata;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace TelegramClient.UWP.Utils
{
    public static class RichTextHelper
    {
        private static readonly Brush LinkBrush = new SolidColorBrush(Color.FromArgb(255, 45, 165, 224));
        private static readonly Brush SpoilerBrush = new SolidColorBrush(Color.FromArgb(190, 128, 148, 168));
        private static readonly FontFamily MonoFont = new FontFamily("Consolas");
        private static readonly bool HasNativeTextDecorations =
            ApiInformation.IsPropertyPresent("Windows.UI.Xaml.Documents.TextElement", "TextDecorations");

        public static readonly DependencyProperty SourceItemProperty =
            DependencyProperty.RegisterAttached(
                "SourceItem",
                typeof(MessageItem),
                typeof(RichTextHelper),
                new PropertyMetadata(null, OnSourceItemChanged));

        private static readonly DependencyProperty WatcherProperty =
            DependencyProperty.RegisterAttached(
                "Watcher",
                typeof(PropertyChangedEventHandler),
                typeof(RichTextHelper),
                new PropertyMetadata(null));

        public static MessageItem GetSourceItem(DependencyObject obj) => (MessageItem)obj.GetValue(SourceItemProperty);
        public static void SetSourceItem(DependencyObject obj, MessageItem value) => obj.SetValue(SourceItemProperty, value);

        private static void OnSourceItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is TextBlock tb)) return;

            if (e.OldValue is MessageItem oldItem && tb.GetValue(WatcherProperty) is PropertyChangedEventHandler oldHandler)
            {
                oldItem.PropertyChanged -= oldHandler;
                tb.ClearValue(WatcherProperty);
            }

            if (e.NewValue is MessageItem newItem)
            {
                PropertyChangedEventHandler handler = (s, args) =>
                {
                    if (args.PropertyName == nameof(MessageItem.Text) ||
                        args.PropertyName == nameof(MessageItem.SpoilersRevealed) ||
                        args.PropertyName == nameof(MessageItem.Entities) ||
                        args.PropertyName == nameof(MessageItem.MessageFontSize))
                    {
                        Render(tb, newItem);
                    }
                };
                newItem.PropertyChanged += handler;
                tb.SetValue(WatcherProperty, handler);
                Render(tb, newItem);
            }
            else
            {
                tb.Inlines.Clear();
            }
        }

        private static void Render(TextBlock tb, MessageItem item)
        {
            var text = item?.Text;
            if (string.IsNullOrEmpty(text))
            {
                tb.Inlines.Clear();
                tb.Text = string.Empty;
                return;
            }

            double baseFont = item.MessageFontSize > 0 ? item.MessageFontSize : 15.0;
            bool hasEntities = item.Entities != null && item.Entities.Length > 0;
            if (!hasEntities && !EmojiHelper.ContainsPotentialEmoji(text))
            {
                tb.FontSize = baseFont;
                tb.Text = text;
                return;
            }

            tb.Text = string.Empty;
            tb.Inlines.Clear();
            bool jumbo = !hasEntities && EmojiHelper.IsSingleJumboEmojiOnly(text);
            tb.FontSize = jumbo ? 30.0 : baseFont;
            double emojiSize = jumbo ? 34.0 : Math.Round(baseFont * 1.35);

            if (!hasEntities)
            {
                AppendTextWithEmojis(tb, text, bold: false, italic: false, underline: false, strike: false, code: false, foreground: null, emojiSize: emojiSize);
                return;
            }

            int len = text.Length;
            var cuts = new SortedSet<int> { 0, len };
            var valid = new List<(int start, int end, MessageEntity ent)>();
            List<long> customEmojiIds = null;

            foreach (var ent in item.Entities)
            {
                if (ent == null || ent.length <= 0) continue;
                int s = Math.Max(0, Math.Min(len, ent.offset));
                int e = Math.Max(s, Math.Min(len, ent.offset + ent.length));
                if (e > s)
                {
                    cuts.Add(s);
                    cuts.Add(e);
                    valid.Add((s, e, ent));
                    if (ent is MessageEntityCustomEmoji ce && ce.document_id > 0)
                    {
                        if (customEmojiIds == null) customEmojiIds = new List<long>();
                        customEmojiIds.Add(ce.document_id);
                    }
                }
            }
            if (customEmojiIds != null && customEmojiIds.Count > 1)
                _ = TelegramClient.UWP.Services.TelegramAppService.Instance.PrefetchCustomEmojiDocumentsAsync(customEmojiIds);

            if (valid.Count == 0)
            {
                bool jumboFallback = EmojiHelper.IsSingleJumboEmojiOnly(text);
                tb.FontSize = jumboFallback ? 30.0 : baseFont;
                AppendTextWithEmojis(tb, text, bold: false, italic: false, underline: false, strike: false, code: false, foreground: null, emojiSize: jumboFallback ? 34.0 : emojiSize);
                return;
            }

            var bounds = new List<int>(cuts);
            for (int i = 0; i < bounds.Count - 1; i++)
            {
                int segStart = bounds[i];
                int segEnd = bounds[i + 1];
                if (segEnd <= segStart) continue;

                bool bold = false, italic = false, underline = false, strike = false, code = false, quote = false, spoiler = false, accent = false;
                string linkUrl = null;
                long customEmojiDocId = 0;

                foreach (var (s, e, ent) in valid)
                {
                    if (s > segStart || e < segEnd) continue;
                    switch (ent)
                    {
                        case MessageEntityBold _:
                            bold = true;
                            break;
                        case MessageEntityItalic _:
                            italic = true;
                            break;
                        case MessageEntityUnderline _:
                            underline = true;
                            break;
                        case MessageEntityStrike _:
                            strike = true;
                            break;
                        case MessageEntityCode _:
                        case MessageEntityPre _:
                            code = true;
                            break;
                        case MessageEntityBlockquote _:
                            quote = true;
                            break;
                        case MessageEntitySpoiler _:
                            spoiler = true;
                            break;
                        case MessageEntityCustomEmoji ce:
                            customEmojiDocId = ce.document_id;
                            break;
                        case MessageEntityTextUrl tu when !string.IsNullOrEmpty(tu.url):
                            linkUrl = tu.url;
                            accent = true;
                            break;
                        case MessageEntityUrl _:
                            accent = true;
                            linkUrl = text.Substring(s, e - s);
                            break;
                        case MessageEntityMention _:
                        case MessageEntityHashtag _:
                        case MessageEntityBotCommand _:
                        case MessageEntityEmail _:
                        case MessageEntityPhone _:
                            accent = true;
                            break;
                    }
                }

                string seg = text.Substring(segStart, segEnd - segStart);
                if (spoiler && !item.SpoilersRevealed)
                {
                    AddStyledRun(tb, MaskSpoiler(seg), bold, italic || quote, underline, strike, code, SpoilerBrush);
                    continue;
                }

                if (customEmojiDocId != 0)
                {
                    var img = new Image
                    {
                        Width = emojiSize,
                        Height = emojiSize,
                        Stretch = Stretch.Uniform,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(1, 0, 1, -3)
                    };
                    var fallbackTokens = EmojiHelper.Tokenize(seg);
                    if (fallbackTokens.Count > 0 && fallbackTokens[0].IsEmoji)
                        img.Source = EmojiHelper.GetEmojiBitmap(fallbackTokens[0].Hex, jumbo);
                    tb.Inlines.Add(new InlineUIContainer { Child = img });
                    LoadCustomEmojiIntoImage(img, customEmojiDocId);
                    continue;
                }

                if (!string.IsNullOrEmpty(linkUrl))
                {
                    string targetUrl = linkUrl;
                    if (!targetUrl.Contains("://"))
                        targetUrl = "https://" + targetUrl;
                    if (Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri))
                    {
                        Inline linkInline = BuildStyledRun(seg, bold, italic || quote, underline, strike, code, LinkBrush);
                        var hl = new Hyperlink();
                        hl.Inlines.Add(linkInline);
                        hl.Click += async (s, args) =>
                        {
                            try { await Launcher.LaunchUriAsync(uri); } catch { }
                        };
                        tb.Inlines.Add(hl);
                        continue;
                    }
                }

                Brush fg = accent ? LinkBrush : null;
                if (code)
                {
                    AddStyledRun(tb, seg, bold, italic || quote, underline, strike, true, fg);
                }
                else
                {
                    AppendTextWithEmojis(tb, seg, bold, italic || quote, underline, strike, false, fg, emojiSize);
                }
            }
        }

        private static void AppendTextWithEmojis(TextBlock tb, string segment, bool bold, bool italic, bool underline, bool strike, bool code, Brush foreground, double emojiSize)
        {
            if (string.IsNullOrEmpty(segment)) return;
            var tokens = EmojiHelper.Tokenize(segment);
            bool jumbo = emojiSize >= 28.0;
            for (int i = 0; i < tokens.Count; i++)
            {
                var tok = tokens[i];
                if (tok.IsEmoji)
                {
                    var bmp = EmojiHelper.GetEmojiBitmap(tok.Hex, jumbo);
                    if (bmp != null)
                    {
                        var img = new Image
                        {
                            Source = bmp,
                            Width = emojiSize,
                            Height = emojiSize,
                            Stretch = Stretch.Uniform,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(1, 0, 1, -3)
                        };
                        tb.Inlines.Add(new InlineUIContainer { Child = img });
                        continue;
                    }
                }

                if (!string.IsNullOrEmpty(tok.Text))
                    AddStyledRun(tb, tok.Text, bold, italic, underline, strike, code, foreground);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyNativeStrikethrough(TextElement element)
        {
            element.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        }

        private static string ApplyCombiningStrike(string text)
        {
            var sb = new StringBuilder(text.Length * 2);
            foreach (char ch in text)
            {
                sb.Append(ch);
                if (!char.IsControl(ch) && !char.IsWhiteSpace(ch))
                    sb.Append('\u0336');
            }
            return sb.ToString();
        }

        private static Inline BuildStyledRun(string text, bool bold, bool italic, bool underline, bool strike, bool code, Brush foreground)
        {
            var finalText = (strike && !HasNativeTextDecorations) ? ApplyCombiningStrike(text) : text;
            var run = new Run { Text = finalText };
            if (code) run.FontFamily = MonoFont;
            if (foreground != null) run.Foreground = foreground;
            if (strike && HasNativeTextDecorations)
            {
                try { ApplyNativeStrikethrough(run); } catch { }
            }

            Inline inline = run;
            if (bold)
            {
                var b = new Bold();
                b.Inlines.Add(inline);
                inline = b;
            }
            if (italic)
            {
                var it = new Italic();
                it.Inlines.Add(inline);
                inline = it;
            }
            if (underline)
            {
                var u = new Underline();
                u.Inlines.Add(inline);
                inline = u;
            }
            return inline;
        }

        private static void AddStyledRun(TextBlock tb, string text, bool bold, bool italic, bool underline, bool strike, bool code, Brush foreground)
        {
            tb.Inlines.Add(BuildStyledRun(text, bold, italic, underline, strike, code, foreground));
        }

        private static string MaskSpoiler(string seg)
        {
            var chars = seg.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (!char.IsWhiteSpace(chars[i]))
                    chars[i] = '\u2592';
            }
            return new string(chars);
        }

        private static async void LoadCustomEmojiIntoImage(Image img, long documentId)
        {
            try
            {
                var bmp = await TelegramClient.UWP.Services.TelegramAppService.Instance.LoadCustomEmojiBitmapAsync(documentId);
                if (bmp != null) img.Source = bmp;
            }
            catch { }
        }
    }
}
