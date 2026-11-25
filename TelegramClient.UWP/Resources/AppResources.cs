using System;
using Windows.ApplicationModel.Resources;
using Windows.UI.Text;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;

namespace TelegramClient.UWP.Resources
{
    public static class AppResources
    {
        private static ResourceLoader _loader;

        private static ResourceLoader Loader
        {
            get
            {
                if (_loader == null)
                {
                    try
                    {
                        _loader = ResourceLoader.GetForViewIndependentUse();
                    }
                    catch
                    {
                        _loader = null;
                    }
                }
                return _loader;
            }
        }

        public static void Reset()
        {
            _loader = null;
        }

        public static string Get(string key, string fallback = "")
        {
            try
            {
                var val = Loader != null ? Loader.GetString(key) : null;
                return !string.IsNullOrEmpty(val) ? val : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        public static string Format(string key, string fallback, params object[] args)
        {
            var fmt = Get(key, fallback);
            try
            {
                return string.Format(fmt, args);
            }
            catch
            {
                return fmt;
            }
        }

        public static void SetFormattedText(TextBlock tb, string markdown)
        {
            if (tb == null) return;
            tb.Inlines.Clear();
            if (string.IsNullOrEmpty(markdown)) return;

            int idx = 0;
            while (idx < markdown.Length)
            {
                int start = markdown.IndexOf("**", idx, StringComparison.Ordinal);
                if (start < 0)
                {
                    tb.Inlines.Add(new Run { Text = markdown.Substring(idx) });
                    break;
                }

                if (start > idx)
                {
                    tb.Inlines.Add(new Run { Text = markdown.Substring(idx, start - idx) });
                }

                int end = markdown.IndexOf("**", start + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    tb.Inlines.Add(new Run { Text = markdown.Substring(start) });
                    break;
                }

                var boldText = markdown.Substring(start + 2, end - (start + 2));
                tb.Inlines.Add(new Run { Text = boldText, FontWeight = FontWeights.SemiBold });
                idx = end + 2;
            }
        }
    }
}
