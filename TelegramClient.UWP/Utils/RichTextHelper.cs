using System;
using System.Collections.Generic;
using System.ComponentModel;
using TL;
using TelegramClient.UWP.Models;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;

namespace TelegramClient.UWP.Utils
{
    public static class RichTextHelper
    {
        private static readonly Brush LinkBrush = new SolidColorBrush(Color.FromArgb(255, 45, 165, 224));
        private static readonly Brush SpoilerBrush = new SolidColorBrush(Color.FromArgb(190, 128, 148, 168));
        private static readonly FontFamily MonoFont = new FontFamily("Consolas");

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
                        args.PropertyName == nameof(MessageItem.Entities))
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
            tb.Inlines.Clear();
            var text = item?.Text;
            if (string.IsNullOrEmpty(text)) return;

            var entities = item.Entities;
            if (entities == null || entities.Length == 0)
            {
                tb.Inlines.Add(new Run { Text = text });
                return;
            }

            int len = text.Length;
            var cuts = new SortedSet<int> { 0, len };
            var valid = new List<(int start, int end, MessageEntity ent)>();

            foreach (var ent in entities)
            {
                if (ent == null || ent.length <= 0) continue;
                int s = Math.Max(0, Math.Min(len, ent.offset));
                int e = Math.Max(s, Math.Min(len, ent.offset + ent.length));
                if (e > s)
                {
                    cuts.Add(s);
                    cuts.Add(e);
                    valid.Add((s, e, ent));
                }
            }

            if (valid.Count == 0)
            {
                tb.Inlines.Add(new Run { Text = text });
                return;
            }

            var bounds = new List<int>(cuts);
            for (int i = 0; i < bounds.Count - 1; i++)
            {
                int segStart = bounds[i];
                int segEnd = bounds[i + 1];
                if (segEnd <= segStart) continue;

                bool bold = false, italic = false, underline = false, code = false, quote = false, spoiler = false, accent = false;
                string linkUrl = null;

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
                        case MessageEntityTextUrl tu when !string.IsNullOrEmpty(tu.url):
                            linkUrl = tu.url;
                            accent = true;
                            break;
                        case MessageEntityUrl _:
                            accent = true;
                            // Full URL substring covered by this entity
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
                    seg = MaskSpoiler(seg);
                }

                var run = new Run { Text = seg };
                if (code) run.FontFamily = MonoFont;
                if (spoiler && !item.SpoilersRevealed) run.Foreground = SpoilerBrush;
                else if (accent) run.Foreground = LinkBrush;

                Inline inline = run;
                if (bold)
                {
                    var b = new Bold();
                    b.Inlines.Add(inline);
                    inline = b;
                }
                if (italic || quote)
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

                if (!string.IsNullOrEmpty(linkUrl) && !(spoiler && !item.SpoilersRevealed))
                {
                    string targetUrl = linkUrl;
                    if (!targetUrl.Contains("://"))
                        targetUrl = "https://" + targetUrl;
                    if (Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri))
                    {
                        var hl = new Hyperlink();
                        hl.Inlines.Add(inline);
                        hl.Click += async (s, args) =>
                        {
                            try { await Launcher.LaunchUriAsync(uri); } catch { }
                        };
                        inline = hl;
                    }
                }

                tb.Inlines.Add(inline);
            }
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
    }
}
