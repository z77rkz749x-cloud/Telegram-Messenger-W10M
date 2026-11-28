using System;
using System.Globalization;
using System.Threading.Tasks;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.ApplicationModel.Resources;
using Windows.ApplicationModel.Resources.Core;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;

namespace TelegramClient.UWP.Resources
{
    public static class AppResources
    {
        private static readonly object _sync = new object();
        private static ResourceLoader _loader;
        private static ResourceMap _resourceMap;
        private static ResourceContext _resourceContext;

        private static void EnsureResources(out ResourceMap map, out ResourceContext ctx, out ResourceLoader loader)
        {
            lock (_sync)
            {
                if (_resourceMap == null)
                {
                    try
                    {
                        _resourceMap = ResourceManager.Current.MainResourceMap.GetSubtree("Resources");
                    }
                    catch
                    {
                        _resourceMap = null;
                    }
                }

                if (_resourceContext == null && _resourceMap != null)
                {
                    try
                    {
                        _resourceContext = ResourceContext.GetForViewIndependentUse();
                        var lang = TelegramAppService.Instance.LanguageOverride;
                        if (!string.IsNullOrWhiteSpace(lang))
                            _resourceContext.Languages = new[] { lang };
                    }
                    catch
                    {
                        _resourceContext = null;
                    }
                }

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

                map = _resourceMap;
                ctx = _resourceContext;
                loader = _loader;
            }
        }

        public static void Reset()
        {
            lock (_sync)
            {
                _loader = null;
                _resourceMap = null;
                _resourceContext = null;
            }
            Loc.BumpCultureEpoch();
        }

        public static void SetLanguageOverride(string lang)
        {
            try
            {
                Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = lang ?? string.Empty;
            }
            catch { }
            Reset();
        }

        public static async Task<bool> ShowLanguagePickerDialogAsync()
        {
            var langs = new[]
            {
                ("", Get("SystemDefaultLang", "System Default")),
                ("ru-RU", "Русский"),
                ("uk-UA", "Українська"),
                ("be-BY", "Беларуская"),
                ("kk-KZ", "Қазақша"),
                ("en-US", "English"),
                ("de-DE", "Deutsch"),
                ("es-ES", "Español"),
                ("fr-FR", "Français"),
                ("it-IT", "Italiano"),
                ("nl-NL", "Nederlands"),
                ("pl-PL", "Polski"),
                ("pt-PT", "Português"),
                ("tr-TR", "Türkçe"),
                ("cs-CZ", "Čeština"),
                ("ar-SA", "العربية"),
                ("zh-CN", "中文"),
                ("ja-JP", "日本語"),
                ("ko-KR", "한국어"),
                ("hi-IN", "हिन्दी"),
                ("id-ID", "Bahasa Indonesia"),
                ("vi-VN", "Tiếng Việt"),
                ("ro-RO", "Română"),
                ("hu-HU", "Magyar"),
                ("el-GR", "Ελληνικά")
            };

            string current = TelegramAppService.Instance.LanguageOverride ?? string.Empty;
            string chosenTag = null;
            ContentDialog dlg = null;

            var panel = new StackPanel { MinWidth = 260 };
            foreach (var entry in langs)
            {
                bool active = string.Equals(entry.Item1, current, StringComparison.OrdinalIgnoreCase);
                var btn = new Button
                {
                    Content = active ? ("✓ " + entry.Item2) : entry.Item2,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    Margin = new Thickness(0, 0, 0, 4)
                };
                string tag = entry.Item1;
                btn.Click += (_, __) =>
                {
                    chosenTag = tag;
                    try { dlg?.Hide(); } catch { }
                };
                panel.Children.Add(btn);
            }

            dlg = new ContentDialog
            {
                Title = Get("LanguageLabel", "Language"),
                Content = new ScrollViewer { Content = panel, MaxHeight = 380 },
                SecondaryButtonText = Get("Close", "Close")
            };

            await UiDialogHelper.ShowSafeAsync(dlg);
            if (chosenTag == null) return false;
            TelegramAppService.Instance.LanguageOverride = chosenTag;
            SetLanguageOverride(chosenTag);
            return true;
        }

        public static CultureInfo GetCurrentCulture()
        {
            try
            {
                var lang = TelegramAppService.Instance.LanguageOverride;
                if (!string.IsNullOrWhiteSpace(lang))
                    return new CultureInfo(lang);
            }
            catch { }
            return CultureInfo.CurrentUICulture;
        }

        public static string Get(string key, string fallback = "")
        {
            if (string.IsNullOrEmpty(key)) return fallback;
            try
            {
                EnsureResources(out var map, out var ctx, out var loader);
                if (map != null && ctx != null)
                {
                    var candidate = map.GetValue(key, ctx);
                    var val = candidate != null ? candidate.ValueAsString : null;
                    if (!string.IsNullOrEmpty(val))
                        return val;
                }
                if (loader != null)
                {
                    var val = loader.GetString(key);
                    if (!string.IsNullOrEmpty(val))
                        return val;
                }
            }
            catch
            {
            }
            return string.IsNullOrEmpty(fallback) ? key : fallback;
        }

        public static string Format(string key, string fallback, params object[] args)
        {
            var fmt = Get(key, fallback);
            try
            {
                return string.Format(GetCurrentCulture(), fmt, args);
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
