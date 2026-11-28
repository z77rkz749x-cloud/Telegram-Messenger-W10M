using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using Windows.Data.Json;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.Web.Http;

namespace TelegramClient.UWP.Utils
{
    public static class AiAssistantHelper
    {
        public static async Task<string> ShowChatAiMenuAsync(IList<MessageItem> messages, int readWatermarkId, string currentDraft, string peerTitle)
        {
            var svc = TelegramAppService.Instance;
            bool useCloud = svc.CustomAiProvider != "offline";
            string modeLabel = !string.IsNullOrWhiteSpace(svc.CustomAiApiKey) && (svc.CustomAiProvider == "openai" || svc.CustomAiProvider == "gemini")
                ? (svc.CustomAiProvider == "openai" ? "OpenAI" : "Gemini")
                : (useCloud
                    ? AppResources.Get("AiModeCloudDefault", "Cloud AI")
                    : AppResources.Get("AiModeOffline", "Smart Local Mode"));

            var statusTb = new TextBlock
            {
                Text = modeLabel + (string.IsNullOrWhiteSpace(peerTitle) ? string.Empty : " - " + peerTitle),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0, 175, 240)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            };

            var outputBox = new TextBox
            {
                IsReadOnly = false,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 110,
                MaxHeight = 200,
                Margin = new Thickness(0, 8, 0, 8),
                PlaceholderText = AppResources.Get("AiOutputPlaceholder", "Select an action below to analyze chat or improve your draft")
            };

            var questionBox = new TextBox
            {
                PlaceholderText = AppResources.Get("AiQuestionPlaceholder", "Ask AI about this chat..."),
                Text = string.Empty,
                Margin = new Thickness(0, 0, 6, 0)
            };

            var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };

            var sumBtn = new Button { Content = AppResources.Get("AiSummarizeAction", "Summarize unread and recent"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 6) };
            var rewriteBtn = new Button { Content = AppResources.Get("AiImproveDraftAction", "Improve draft text"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 6) };
            var translateBtn = new Button { Content = AppResources.Get("AiTranslateDraftAction", "Translate draft before send"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 6, 0) };
            var askBtn = new Button { Content = AppResources.Get("AiAskAction", "Ask AI"), HorizontalAlignment = HorizontalAlignment.Stretch };
            var settingsBtn = new Button { Content = AppResources.Get("AiSettingsAction", "AI Settings"), HorizontalAlignment = HorizontalAlignment.Stretch };

            string applyDraftText = null;
            bool userApplied = false;

            var langCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                SelectedIndex = 0
            };
            var langTargets = new[]
            {
                ("ru", "Русский"),
                ("uk", "Українська"),
                ("en", "English"),
                ("de", "Deutsch"),
                ("es", "Español"),
                ("fr", "Français"),
                ("ar", "العربية"),
                ("zh", "中文")
            };
            foreach (var lt in langTargets)
                langCombo.Items.Add(new ComboBoxItem { Content = lt.Item2, Tag = lt.Item1 });
            langCombo.SelectedIndex = 2;

            string BuildTranscriptContext()
            {
                if (messages == null || messages.Count == 0) return string.Empty;
                var sb = new StringBuilder();
                int start = Math.Max(0, messages.Count - 28);
                for (int i = start; i < messages.Count; i++)
                {
                    var m = messages[i];
                    if (m == null || m.IsService || m.IsDateSeparator || string.IsNullOrWhiteSpace(m.Text)) continue;
                    string who = m.IsOut ? "Me" : (string.IsNullOrWhiteSpace(m.SenderName) ? "User" : m.SenderName);
                    string line = m.Text.Replace("\r", " ").Replace("\n", " ");
                    if (line.Length > 240) line = line.Substring(0, 240);
                    sb.Append(who).Append(": ").AppendLine(line);
                }
                return sb.ToString();
            }

            sumBtn.Click += async (_, __) =>
            {
                progress.Visibility = Visibility.Visible;
                try
                {
                    string localSummary = SmartChatIntelligence.BuildSmartSummary(messages, readWatermarkId);
                    string ctx = BuildTranscriptContext();
                    if (svc.CustomAiProvider != "offline" && !string.IsNullOrWhiteSpace(ctx))
                    {
                        string prompt = "Provide a clear, brief bullet-point summary of these Telegram messages in the user's language, keeping names and key facts:\n" + ctx;
                        string aiRes = await TryAskCloudAiAsync(prompt).ConfigureAwait(true);
                        outputBox.Text = !string.IsNullOrWhiteSpace(aiRes) ? aiRes : localSummary;
                    }
                    else
                    {
                        outputBox.Text = localSummary;
                    }
                }
                catch
                {
                    outputBox.Text = SmartChatIntelligence.BuildSmartSummary(messages, readWatermarkId);
                }
                finally
                {
                    progress.Visibility = Visibility.Collapsed;
                }
            };

            rewriteBtn.Click += async (_, __) =>
            {
                string draft = !string.IsNullOrWhiteSpace(currentDraft) ? currentDraft : outputBox.Text;
                if (string.IsNullOrWhiteSpace(draft))
                {
                    outputBox.Text = AppResources.Get("AiEmptyDraftHint", "Type a message first to improve it.");
                    return;
                }
                progress.Visibility = Visibility.Visible;
                try
                {
                    string improved = null;
                    if (svc.CustomAiProvider != "offline")
                    {
                        improved = await TryAskCloudAiAsync("Fix spelling, punctuation, and make this message clear and natural without changing its language or adding extra commentary:\n" + draft).ConfigureAwait(true);
                    }
                    if (string.IsNullOrWhiteSpace(improved))
                        improved = PolishTextOffline(draft);
                    outputBox.Text = improved;
                    applyDraftText = improved;
                }
                finally
                {
                    progress.Visibility = Visibility.Collapsed;
                }
            };

            translateBtn.Click += async (_, __) =>
            {
                string draft = !string.IsNullOrWhiteSpace(currentDraft) ? currentDraft : outputBox.Text;
                if (string.IsNullOrWhiteSpace(draft))
                {
                    outputBox.Text = AppResources.Get("AiEmptyDraftHint", "Type a message first to improve it.");
                    return;
                }
                progress.Visibility = Visibility.Visible;
                try
                {
                    string target = (langCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "en";
                    string translated = await svc.TranslateDraftTextAsync(draft, target).ConfigureAwait(true);
                    if (string.IsNullOrWhiteSpace(translated) && svc.CustomAiProvider != "offline")
                        translated = await TryAskCloudAiAsync("Translate to language code " + target + " only, no notes:\n" + draft).ConfigureAwait(true);
                    if (!string.IsNullOrWhiteSpace(translated))
                    {
                        outputBox.Text = translated;
                        applyDraftText = translated;
                    }
                    else
                    {
                        outputBox.Text = AppResources.Get("TranslationFailed", "Could not translate message.");
                    }
                }
                catch
                {
                    outputBox.Text = AppResources.Get("TranslationFailed", "Could not translate message.");
                }
                finally
                {
                    progress.Visibility = Visibility.Collapsed;
                }
            };

            askBtn.Click += async (_, __) =>
            {
                string q = (questionBox.Text ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(q)) return;
                progress.Visibility = Visibility.Visible;
                try
                {
                    string ctx = BuildTranscriptContext();
                    string ans = null;
                    if (svc.CustomAiProvider != "offline")
                        ans = await TryAskCloudAiAsync("Answer clearly in the user's language.\nChat context:\n" + ctx + "\nQuestion: " + q).ConfigureAwait(true);
                    if (string.IsNullOrWhiteSpace(ans))
                        ans = AnswerOfflineQuestion(messages, q);
                    outputBox.Text = ans;
                }
                finally
                {
                    progress.Visibility = Visibility.Collapsed;
                }
            };

            var root = new StackPanel { MinWidth = 280 };
            root.Children.Add(statusTb);
            root.Children.Add(progress);
            root.Children.Add(sumBtn);
            root.Children.Add(rewriteBtn);
            var trRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            trRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            trRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            Grid.SetColumn(translateBtn, 0);
            Grid.SetColumn(langCombo, 1);
            trRow.Children.Add(translateBtn);
            trRow.Children.Add(langCombo);
            root.Children.Add(trRow);

            var askRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            askRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            askRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(questionBox, 0);
            Grid.SetColumn(askBtn, 1);
            askRow.Children.Add(questionBox);
            askRow.Children.Add(askBtn);
            root.Children.Add(askRow);
            root.Children.Add(outputBox);
            root.Children.Add(settingsBtn);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("AiAssistantTitle", "AI Assistant"),
                Content = new ScrollViewer { Content = root, MaxHeight = 460 },
                PrimaryButtonText = AppResources.Get("AiUseTextAction", "Insert into message"),
                SecondaryButtonText = AppResources.Get("Close", "Close")
            };

            bool openSettings = false;
            settingsBtn.Click += (_, __) =>
            {
                openSettings = true;
                try { dlg.Hide(); } catch { }
            };

            var res = await UiDialogHelper.ShowSafeAsync(dlg);
            if (openSettings)
            {
                await ShowAiSettingsDialogAsync();
                return null;
            }

            if (res == ContentDialogResult.Primary)
            {
                userApplied = true;
                string txt = !string.IsNullOrWhiteSpace(outputBox.Text) ? outputBox.Text.Trim() : applyDraftText;
                return userApplied && !string.IsNullOrWhiteSpace(txt) ? txt : null;
            }
            return null;
        }

        public static async Task ShowAiSettingsDialogAsync()
        {
            var svc = TelegramAppService.Instance;
            var providerBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 8) };
            providerBox.Items.Add(new ComboBoxItem { Content = AppResources.Get("AiModeCloudDefault", "Cloud AI"), Tag = "cloud" });
            providerBox.Items.Add(new ComboBoxItem { Content = AppResources.Get("AiModeOffline", "Smart Local Mode"), Tag = "offline" });
            providerBox.Items.Add(new ComboBoxItem { Content = "Google Gemini", Tag = "gemini" });
            providerBox.Items.Add(new ComboBoxItem { Content = "OpenAI", Tag = "openai" });

            string cur = svc.CustomAiProvider;
            providerBox.SelectedIndex = cur == "offline" ? 1 : (cur == "gemini" ? 2 : (cur == "openai" ? 3 : 0));

            var keyBox = new TextBox
            {
                Header = AppResources.Get("AiApiKeyLabel", "Personal AI Key"),
                PlaceholderText = "AIza... / sk-...",
                Text = svc.CustomAiApiKey ?? string.Empty
            };

            var panel = new StackPanel { MinWidth = 260 };
            panel.Children.Add(new TextBlock
            {
                Text = AppResources.Get("AiSettingsHint", "Cloud AI works automatically without setup. Add a personal key if desired."),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Opacity = 0.8,
                Margin = new Thickness(0, 0, 0, 8)
            });
            panel.Children.Add(providerBox);
            panel.Children.Add(keyBox);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("AiSettingsAction", "AI Settings"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                string tag = (providerBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "cloud";
                svc.CustomAiProvider = tag;
                svc.CustomAiApiKey = (keyBox.Text ?? string.Empty).Trim();
            }
        }

        private static string PolishTextOffline(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return raw;
            string s = System.Text.RegularExpressions.Regex.Replace(raw.Trim(), @"\s{2,}", " ");
            if (s.Length > 0 && char.IsLetter(s[0]) && char.IsLower(s[0]))
                s = char.ToUpper(s[0]) + s.Substring(1);
            char last = s[s.Length - 1];
            if (last != '.' && last != '!' && last != '?' && last != '…')
                s += ".";
            return s;
        }

        private static string AnswerOfflineQuestion(IList<MessageItem> messages, string query)
        {
            if (messages == null || messages.Count == 0)
                return AppResources.Get("SmartSummaryEmpty", "No messages to summarize in this view yet.");
            var tokens = query.Split(new[] { ' ', ',', '.', '?', '!', ':' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t.Length >= 3)
                .Select(t => t.ToLowerInvariant())
                .Distinct()
                .ToList();

            var matches = new List<string>();
            for (int i = messages.Count - 1; i >= 0 && matches.Count < 4; i--)
            {
                var m = messages[i];
                if (m == null || m.IsService || m.IsDateSeparator || string.IsNullOrWhiteSpace(m.Text)) continue;
                string lower = m.Text.ToLowerInvariant();
                if (tokens.Count == 0 || tokens.Any(tok => lower.Contains(tok)))
                {
                    string sender = m.IsOut ? "Me" : (string.IsNullOrWhiteSpace(m.SenderName) ? "Chat" : m.SenderName);
                    string snippet = m.Text.Replace("\r", " ").Replace("\n", " ");
                    if (snippet.Length > 150) snippet = snippet.Substring(0, 150) + "...";
                    matches.Add("• " + sender + ": " + snippet);
                }
            }

            if (matches.Count == 0)
                return SmartChatIntelligence.BuildSmartSummary(messages, 0);
            matches.Reverse();
            return string.Join("\n", matches);
        }

        private static async Task<string> TryAskCloudAiAsync(string prompt)
        {
            var svc = TelegramAppService.Instance;
            string provider = svc.CustomAiProvider;
            if (provider == "offline") return null;

            string key = (svc.CustomAiApiKey ?? string.Empty).Trim();

            using (var http = new HttpClient())
            {
                if ((provider == "openai" || provider == "gemini") && !string.IsNullOrWhiteSpace(key))
                {
                    try
                    {
                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                        {
                            if (provider == "openai")
                            {
                                var body = new JsonObject();
                                body["model"] = JsonValue.CreateStringValue("gpt-4o-mini");
                                var msgObj = new JsonObject();
                                msgObj["role"] = JsonValue.CreateStringValue("user");
                                msgObj["content"] = JsonValue.CreateStringValue(prompt);
                                body["messages"] = new JsonArray { msgObj };

                                var req = new HttpRequestMessage(HttpMethod.Post, new Uri("https://api.openai.com/v1/chat/completions"));
                                req.Headers.Add("Authorization", "Bearer " + key);
                                req.Content = new HttpStringContent(body.Stringify(), Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
                                var resp = await http.SendRequestAsync(req).AsTask(cts.Token);
                                if (resp.IsSuccessStatusCode)
                                {
                                    string raw = await resp.Content.ReadAsStringAsync();
                                    var json = JsonObject.Parse(raw);
                                    string ans = json.GetNamedArray("choices")[0].GetObject().GetNamedObject("message").GetNamedString("content");
                                    if (!string.IsNullOrWhiteSpace(ans)) return ans.Trim();
                                }
                            }
                            else
                            {
                                var textPart = new JsonObject();
                                textPart["text"] = JsonValue.CreateStringValue(prompt);
                                var contentObj = new JsonObject();
                                contentObj["parts"] = new JsonArray { textPart };
                                var body = new JsonObject();
                                body["contents"] = new JsonArray { contentObj };

                                string url = "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent?key=" + Uri.EscapeDataString(key);
                                var req = new HttpRequestMessage(HttpMethod.Post, new Uri(url));
                                req.Content = new HttpStringContent(body.Stringify(), Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
                                var resp = await http.SendRequestAsync(req).AsTask(cts.Token);
                                if (resp.IsSuccessStatusCode)
                                {
                                    string raw = await resp.Content.ReadAsStringAsync();
                                    var json = JsonObject.Parse(raw);
                                    string ans = json.GetNamedArray("candidates")[0].GetObject().GetNamedObject("content").GetNamedArray("parts")[0].GetObject().GetNamedString("text");
                                    if (!string.IsNullOrWhiteSpace(ans)) return ans.Trim();
                                }
                            }
                        }
                    }
                    catch { }
                }

                // Keyless built-in cloud AI fallback (works out of the box with zero setup)
                try
                {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(14)))
                    {
                        var body = new JsonObject();
                        body["model"] = JsonValue.CreateStringValue("openai");
                        var msgObj = new JsonObject();
                        msgObj["role"] = JsonValue.CreateStringValue("user");
                        msgObj["content"] = JsonValue.CreateStringValue(prompt);
                        body["messages"] = new JsonArray { msgObj };

                        var req = new HttpRequestMessage(HttpMethod.Post, new Uri("https://text.pollinations.ai/openai"));
                        req.Content = new HttpStringContent(body.Stringify(), Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
                        var resp = await http.SendRequestAsync(req).AsTask(cts.Token);
                        if (!resp.IsSuccessStatusCode) return null;

                        string raw = await resp.Content.ReadAsStringAsync();
                        if (string.IsNullOrWhiteSpace(raw)) return null;
                        raw = raw.Trim();
                        if (raw.StartsWith("{"))
                        {
                            var json = JsonObject.Parse(raw);
                            if (json.ContainsKey("choices"))
                            {
                                var choices = json.GetNamedArray("choices");
                                if (choices != null && choices.Count > 0)
                                {
                                    string ans = choices[0].GetObject().GetNamedObject("message").GetNamedString("content");
                                    if (!string.IsNullOrWhiteSpace(ans)) return ans.Trim();
                                }
                            }
                            return null;
                        }
                        if (!raw.StartsWith("<"))
                            return raw;
                    }
                }
                catch { }
            }
            return null;
        }
    }
}
