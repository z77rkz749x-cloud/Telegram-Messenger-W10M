using System;
using System.Threading;
using System.Threading.Tasks;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using Windows.Foundation.Metadata;
using Windows.Globalization;
using Windows.Media.SpeechRecognition;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace TelegramClient.UWP.Utils
{
    public static class VoiceDictationHelper
    {
        public static async Task<string> DictateTextAsync()
        {
            if (!ApiInformation.IsTypePresent("Windows.Media.SpeechRecognition.SpeechRecognizer"))
            {
                await ShowInfoAsync(AppResources.Get("DictationUnavailable", "Voice dictation is not available on this device."));
                return null;
            }

            Language chosenLang = null;
            try
            {
                var supported = SpeechRecognizer.SupportedTopicLanguages;
                if (supported != null)
                {
                    foreach (var l in supported)
                    {
                        if (l != null && l.LanguageTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
                        {
                            chosenLang = l;
                            break;
                        }
                    }
                    if (chosenLang == null)
                    {
                        string ov = TelegramAppService.Instance.LanguageOverride;
                        string prefix = !string.IsNullOrWhiteSpace(ov) ? ov.Split('-')[0] : null;
                        if (!string.IsNullOrWhiteSpace(prefix))
                        {
                            foreach (var l in supported)
                            {
                                if (l != null && l.LanguageTag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                                {
                                    chosenLang = l;
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            if (chosenLang == null)
            {
                try { chosenLang = SpeechRecognizer.SystemSpeechLanguage; } catch { }
            }

            SpeechRecognizer recognizer = null;
            var cts = new CancellationTokenSource();
            try
            {
                recognizer = chosenLang != null ? new SpeechRecognizer(chosenLang) : new SpeechRecognizer();
                var constraint = new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "chat");
                recognizer.Constraints.Add(constraint);
                var compileResult = await recognizer.CompileConstraintsAsync();
                if (compileResult.Status != SpeechRecognitionResultStatus.Success)
                {
                    await ShowPrivacyErrorAsync();
                    return null;
                }

                string langBadge = chosenLang != null ? chosenLang.DisplayName : "RU";
                var statusText = new TextBlock
                {
                    Text = AppResources.Get("DictationListening", "Listening... Speak clearly into microphone"),
                    FontSize = 14,
                    FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 0, 175, 240)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 6, 0, 8)
                };
                var langText = new TextBlock
                {
                    Text = langBadge,
                    FontSize = 12,
                    Opacity = 0.7
                };
                var livePreview = new TextBlock
                {
                    Text = "...",
                    FontSize = 16,
                    TextWrapping = TextWrapping.Wrap,
                    MinHeight = 54
                };

                var panel = new StackPanel { MinWidth = 260 };
                panel.Children.Add(langText);
                panel.Children.Add(statusText);
                panel.Children.Add(livePreview);

                recognizer.HypothesisGenerated += (_, args) =>
                {
                    string h = args?.Hypothesis?.Text;
                    if (!string.IsNullOrWhiteSpace(h))
                    {
                        Execute.BeginOnUIThread(() => { livePreview.Text = h; });
                    }
                };

                var dialog = new ContentDialog
                {
                    Title = AppResources.Get("DictationTitle", "Voice Dictation"),
                    Content = panel,
                    PrimaryButtonText = AppResources.Get("Done", "Done"),
                    SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
                };

                string finalText = null;
                bool stoppedByUser = false;

                var recogTask = Task.Run(async () =>
                {
                    try
                    {
                        var res = await recognizer.RecognizeAsync().AsTask(cts.Token).ConfigureAwait(false);
                        if (res != null && res.Status == SpeechRecognitionResultStatus.Success && !string.IsNullOrWhiteSpace(res.Text))
                        {
                            finalText = res.Text.Trim();
                        }
                    }
                    catch { }
                    finally
                    {
                        Execute.BeginOnUIThread(() =>
                        {
                            if (!stoppedByUser)
                            {
                                try { dialog.Hide(); } catch { }
                            }
                        });
                    }
                });

                var dialogResult = await dialog.ShowAsync();
                stoppedByUser = true;
                if (dialogResult == ContentDialogResult.Secondary)
                {
                    try { cts.Cancel(); } catch { }
                    try { await recognizer.StopRecognitionAsync(); } catch { }
                    return null;
                }

                try { await Task.WhenAny(recogTask, Task.Delay(500)); } catch { }
                if (string.IsNullOrWhiteSpace(finalText) && livePreview.Text != "..." && !string.IsNullOrWhiteSpace(livePreview.Text))
                    finalText = livePreview.Text.Trim();

                return string.IsNullOrWhiteSpace(finalText) ? null : finalText;
            }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x80045509))
            {
                await ShowPrivacyErrorAsync();
                return null;
            }
            catch
            {
                await ShowInfoAsync(AppResources.Get("DictationFailed", "Could not recognize speech."));
                return null;
            }
            finally
            {
                try { cts.Dispose(); } catch { }
                try { recognizer?.Dispose(); } catch { }
            }
        }

        private static async Task ShowPrivacyErrorAsync()
        {
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("DictationTitle", "Voice Dictation"),
                Content = AppResources.Get("DictationPrivacyPrompt", "Enable Speech recognition permission in Windows Privacy settings."),
                PrimaryButtonText = AppResources.Get("Settings", "Settings"),
                SecondaryButtonText = AppResources.Get("Close", "Close")
            };
            if (await dlg.ShowAsync() == ContentDialogResult.Primary)
            {
                try { await Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-speech")); } catch { }
            }
        }

        private static async Task ShowInfoAsync(string text)
        {
            try
            {
                await new ContentDialog
                {
                    Title = AppResources.Get("DictationTitle", "Voice Dictation"),
                    Content = text,
                    PrimaryButtonText = AppResources.Get("Close", "Close")
                }.ShowAsync();
            }
            catch { }
        }
    }
}
