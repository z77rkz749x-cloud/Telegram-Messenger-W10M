using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TelegramClient.UWP.Media;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using Windows.Data.Json;
using Windows.Foundation.Metadata;
using Windows.Globalization;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Media.SpeechRecognition;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.Web.Http;

namespace TelegramClient.UWP.Utils
{
    public static class VoiceDictationHelper
    {
        private static readonly (string Tag, string Name)[] DictationLanguages = new[]
        {
            ("ru-RU", "Русский"),
            ("uk-UA", "Українська"),
            ("en-US", "English"),
            ("de-DE", "Deutsch"),
            ("es-ES", "Español"),
            ("fr-FR", "Français"),
            ("tr-TR", "Türkçe"),
            ("ar-SA", "العربية"),
            ("zh-CN", "中文")
        };

        public static async Task<string> DictateTextAsync()
        {
            var svc = TelegramAppService.Instance;
            string activeLangTag = svc.VoiceDictationLanguage;

            var langCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 8)
            };
            int preselect = 0;
            for (int i = 0; i < DictationLanguages.Length; i++)
            {
                var item = DictationLanguages[i];
                langCombo.Items.Add(new ComboBoxItem { Content = item.Name, Tag = item.Tag });
                if (string.Equals(item.Tag, activeLangTag, StringComparison.OrdinalIgnoreCase))
                    preselect = i;
            }
            langCombo.SelectedIndex = preselect;

            var statusText = new TextBlock
            {
                Text = AppResources.Get("DictationListening", "Listening... Speak clearly into microphone"),
                FontSize = 14,
                FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 44, 165, 224)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 6)
            };
            var livePreview = new TextBlock
            {
                Text = "...",
                FontSize = 16,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 46
            };
            var progressBar = new ProgressBar
            {
                IsIndeterminate = true,
                Visibility = Visibility.Collapsed,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 44, 165, 224)),
                Margin = new Thickness(0, 6, 0, 0)
            };

            var panel = new StackPanel { MinWidth = 260 };
            panel.Children.Add(langCombo);
            panel.Children.Add(statusText);
            panel.Children.Add(livePreview);
            panel.Children.Add(progressBar);

            SpeechRecognizer recognizer = null;
            MediaCapture mediaCapture = null;
            InMemoryRandomAccessStream audioStream = null;
            DispatcherTimer recordTimer = null;
            DateTime recordStartUtc = DateTime.UtcNow;
            var cts = new CancellationTokenSource();

            string finalText = null;
            bool stoppedByUser = false;
            bool usingMicFallback = false;
            bool micUnauthorized = false;
            bool noAudioInput = false;
            bool transcriptionFailed = false;
            Task recogTask = null;

            var dialog = new ContentDialog
            {
                Title = AppResources.Get("DictationTitle", "Voice Dictation"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("Done", "Done"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            void StopTimer()
            {
                try { recordTimer?.Stop(); } catch { }
            }

            async Task DisposeRecognizerAsync()
            {
                try { cts.Cancel(); } catch { }
                if (recognizer != null)
                {
                    try { await recognizer.StopRecognitionAsync(); } catch { }
                    try { recognizer.Dispose(); } catch { }
                    recognizer = null;
                }
            }

            async Task<byte[]> StopCaptureAndReadWavAsync()
            {
                StopTimer();
                if (mediaCapture != null)
                {
                    try { await mediaCapture.StopRecordAsync(); } catch { }
                    try { mediaCapture.Dispose(); } catch { }
                    mediaCapture = null;
                }
                if (audioStream == null) return null;
                try
                {
                    audioStream.Seek(0);
                    using (var rs = audioStream.AsStreamForRead())
                    using (var ms = new MemoryStream())
                    {
                        await rs.CopyToAsync(ms);
                        return ms.ToArray();
                    }
                }
                catch
                {
                    return null;
                }
                finally
                {
                    try { audioStream.Dispose(); } catch { }
                    audioStream = null;
                }
            }

            async Task<bool> StartMicRecordingAsync()
            {
                usingMicFallback = true;
                try
                {
                    var capture = new MediaCapture();
                    await capture.InitializeAsync(new MediaCaptureInitializationSettings
                    {
                        StreamingCaptureMode = StreamingCaptureMode.Audio
                    });
                    var stream = new InMemoryRandomAccessStream();
                    var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Low);
                    await capture.StartRecordToStreamAsync(profile, stream);

                    mediaCapture = capture;
                    audioStream = stream;
                    recordStartUtc = DateTime.UtcNow;
                    livePreview.Text = "0:00";

                    recordTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                    recordTimer.Tick += (_, __) =>
                    {
                        if (stoppedByUser || mediaCapture == null) return;
                        var elapsed = DateTime.UtcNow - recordStartUtc;
                        livePreview.Text = PeerUiHelper.FormatDuration(elapsed.TotalSeconds);
                    };
                    recordTimer.Start();
                    return true;
                }
                catch (UnauthorizedAccessException)
                {
                    micUnauthorized = true;
                    return false;
                }
                catch
                {
                    noAudioInput = true;
                    return false;
                }
            }

            async Task<bool> TryStartNativeSpeechAsync(string tag)
            {
                Language chosenLang = FindExactSpeechLanguage(tag);
                if (chosenLang == null) return false;

                SpeechRecognizer localRec = null;
                try
                {
                    localRec = new SpeechRecognizer(chosenLang);
                    localRec.Constraints.Add(new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "chat"));
                    var compileRes = await localRec.CompileConstraintsAsync();
                    if (compileRes.Status != SpeechRecognitionResultStatus.Success)
                    {
                        localRec.Dispose();
                        return false;
                    }

                    recognizer = localRec;
                    usingMicFallback = false;
                    livePreview.Text = "...";

                    recognizer.HypothesisGenerated += (_, args) =>
                    {
                        string h = args?.Hypothesis?.Text;
                        if (!string.IsNullOrWhiteSpace(h))
                        {
                            Execute.BeginOnUIThread(() =>
                            {
                                if (!usingMicFallback)
                                    livePreview.Text = h;
                            });
                        }
                    };

                    var token = cts.Token;
                    var recRef = recognizer;
                    recogTask = Task.Run(async () =>
                    {
                        bool fellBack = false;
                        try
                        {
                            var res = await recRef.RecognizeAsync().AsTask(token).ConfigureAwait(false);
                            if (res != null && res.Status == SpeechRecognitionResultStatus.Success && !string.IsNullOrWhiteSpace(res.Text))
                            {
                                finalText = res.Text.Trim();
                            }
                            else if (!stoppedByUser && !token.IsCancellationRequested)
                            {
                                fellBack = true;
                            }
                        }
                        catch
                        {
                            if (!stoppedByUser && !token.IsCancellationRequested)
                                fellBack = true;
                        }
                        finally
                        {
                            Execute.BeginOnUIThread(new Func<Task>(async () =>
                            {
                                if (stoppedByUser) return;
                                if (!string.IsNullOrWhiteSpace(finalText))
                                {
                                    try { dialog.Hide(); } catch { }
                                }
                                else if (fellBack && !usingMicFallback)
                                {
                                    try { recRef.Dispose(); } catch { }
                                    if (ReferenceEquals(recognizer, recRef))
                                        recognizer = null;
                                    if (!await StartMicRecordingAsync())
                                    {
                                        try { dialog.Hide(); } catch { }
                                    }
                                }
                            }));
                        }
                    });
                    return true;
                }
                catch
                {
                    try { localRec?.Dispose(); } catch { }
                    return false;
                }
            }

            try
            {
                bool started = await TryStartNativeSpeechAsync(activeLangTag);
                if (!started)
                {
                    if (!await StartMicRecordingAsync())
                    {
                        if (micUnauthorized)
                            await ShowMicPrivacyErrorAsync();
                        else
                            await ShowInfoAsync(AppResources.Get("VoiceRecordFailed", "Unable to record voice message on this device."));
                        return null;
                    }
                }

                langCombo.SelectionChanged += async (_, __) =>
                {
                    var selectedTag = (langCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                    if (string.IsNullOrWhiteSpace(selectedTag) || string.Equals(selectedTag, activeLangTag, StringComparison.OrdinalIgnoreCase))
                        return;

                    activeLangTag = selectedTag;
                    svc.VoiceDictationLanguage = activeLangTag;

                    if (!usingMicFallback && recognizer != null)
                    {
                        await DisposeRecognizerAsync();
                        cts.Dispose();
                        cts = new CancellationTokenSource();
                        if (!await TryStartNativeSpeechAsync(activeLangTag))
                            await StartMicRecordingAsync();
                    }
                };

                dialog.PrimaryButtonClick += async (_, args) =>
                {
                    stoppedByUser = true;
                    if (!usingMicFallback)
                    {
                        if (recogTask != null)
                        {
                            var deferral = args.GetDeferral();
                            try { await Task.WhenAny(recogTask, Task.Delay(600)); } catch { }
                            deferral.Complete();
                        }
                        return;
                    }

                    var micDeferral = args.GetDeferral();
                    try
                    {
                        dialog.IsPrimaryButtonEnabled = false;
                        langCombo.IsEnabled = false;
                        progressBar.Visibility = Visibility.Visible;
                        statusText.Text = AppResources.Get("TranscribingLabel", "Transcribing...");

                        byte[] wavBytes = await StopCaptureAndReadWavAsync();
                        double recSec = (DateTime.UtcNow - recordStartUtc).TotalSeconds;
                        if (wavBytes != null && wavBytes.Length > 44 && recSec >= 0.25)
                        {
                            finalText = await TranscribeWavBytesAsync(wavBytes, activeLangTag);
                            if (string.IsNullOrWhiteSpace(finalText))
                                transcriptionFailed = true;
                        }
                    }
                    catch
                    {
                        transcriptionFailed = true;
                    }
                    finally
                    {
                        micDeferral.Complete();
                    }
                };

                var dialogResult = await UiDialogHelper.ShowSafeAsync(dialog);
                stoppedByUser = true;

                if (dialogResult != ContentDialogResult.Primary)
                {
                    if (!usingMicFallback)
                        await DisposeRecognizerAsync();
                    else
                        await StopCaptureAndReadWavAsync();
                    return null;
                }

                if (!usingMicFallback)
                {
                    if (string.IsNullOrWhiteSpace(finalText) && livePreview.Text != "..." && !string.IsNullOrWhiteSpace(livePreview.Text))
                        finalText = livePreview.Text.Trim();
                }

                if (micUnauthorized)
                {
                    await ShowMicPrivacyErrorAsync();
                    return null;
                }
                if (noAudioInput)
                {
                    await ShowInfoAsync(AppResources.Get("VoiceRecordFailed", "Unable to record voice message on this device."));
                    return null;
                }
                if (transcriptionFailed || string.IsNullOrWhiteSpace(finalText))
                {
                    if (transcriptionFailed)
                        await ShowInfoAsync(AppResources.Get("DictationFailed", "Could not recognize speech."));
                    return null;
                }

                return finalText.Trim();
            }
            catch
            {
                await ShowInfoAsync(AppResources.Get("DictationFailed", "Could not recognize speech."));
                return null;
            }
            finally
            {
                StopTimer();
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
                try { recognizer?.Dispose(); } catch { }
                try { mediaCapture?.Dispose(); } catch { }
                try { audioStream?.Dispose(); } catch { }
            }
        }

        private static Language FindExactSpeechLanguage(string targetTag)
        {
            if (!ApiInformation.IsTypePresent("Windows.Media.SpeechRecognition.SpeechRecognizer"))
                return null;

            string normTag = string.IsNullOrWhiteSpace(targetTag) ? "ru-RU" : targetTag.Trim();
            string prefix = normTag.Split('-')[0];

            try
            {
                var lists = new[]
                {
                    SpeechRecognizer.SupportedTopicLanguages,
                    SpeechRecognizer.SupportedGrammarLanguages
                };

                foreach (var list in lists)
                {
                    if (list == null) continue;
                    foreach (var l in list)
                    {
                        if (l != null && string.Equals(l.LanguageTag, normTag, StringComparison.OrdinalIgnoreCase))
                            return l;
                    }
                    foreach (var l in list)
                    {
                        if (l != null && (l.LanguageTag.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(l.LanguageTag, prefix, StringComparison.OrdinalIgnoreCase)))
                            return l;
                    }
                }
            }
            catch { }

            return null;
        }

        private static async Task<string> TranscribeWavBytesAsync(byte[] wavBytes, string langTag)
        {
            var svc = TelegramAppService.Instance;

            // Optional Engine 2a: Personal Gemini audio transcription if user explicitly provided Gemini API key
            if (svc.CustomAiProvider == "gemini" && !string.IsNullOrWhiteSpace(svc.CustomAiApiKey))
            {
                try
                {
                    string geminiText = await TryTranscribeWithGeminiAsync(wavBytes, langTag, svc.CustomAiApiKey.Trim());
                    if (!string.IsNullOrWhiteSpace(geminiText))
                        return geminiText.Trim();
                }
                catch { }
            }

            // Default Engine 2b: Encode WAV -> Ogg Opus locally and transcribe via Telegram's native STT
            try
            {
                var encoded = await Task.Run(() => OpusWavEncoder.EncodeWavBytesToOggOpus(wavBytes));
                if (encoded.oggBytes != null && encoded.oggBytes.Length > 0)
                {
                    string tgText = await svc.TranscribeAudioBufferViaTelegramAsync(encoded.oggBytes, encoded.durationSeconds, encoded.waveform);
                    if (!string.IsNullOrWhiteSpace(tgText))
                        return tgText.Trim();
                }
            }
            catch { }

            return null;
        }

        private static async Task<string> TryTranscribeWithGeminiAsync(byte[] wavBytes, string langTag, string apiKey)
        {
            var promptPart = new JsonObject();
            promptPart["text"] = JsonValue.CreateStringValue("Transcribe this speech accurately in language " + langTag + ". Output only the spoken text, with proper punctuation and no commentary.");

            var inlineObj = new JsonObject();
            inlineObj["mimeType"] = JsonValue.CreateStringValue("audio/wav");
            inlineObj["data"] = JsonValue.CreateStringValue(Convert.ToBase64String(wavBytes));
            var audioPart = new JsonObject();
            audioPart["inlineData"] = inlineObj;

            var contentObj = new JsonObject();
            contentObj["parts"] = new JsonArray { promptPart, audioPart };
            var body = new JsonObject();
            body["contents"] = new JsonArray { contentObj };

            using (var http = new HttpClient())
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(18)))
            {
                string url = "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent?key=" + Uri.EscapeDataString(apiKey);
                var req = new HttpRequestMessage(HttpMethod.Post, new Uri(url));
                req.Content = new HttpStringContent(body.Stringify(), Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
                var resp = await http.SendRequestAsync(req).AsTask(cts.Token);
                if (!resp.IsSuccessStatusCode) return null;
                string raw = await resp.Content.ReadAsStringAsync();
                var json = JsonObject.Parse(raw);
                string ans = json.GetNamedArray("candidates")[0].GetObject().GetNamedObject("content").GetNamedArray("parts")[0].GetObject().GetNamedString("text");
                return string.IsNullOrWhiteSpace(ans) ? null : ans.Trim();
            }
        }

        private static async Task ShowMicPrivacyErrorAsync()
        {
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("DictationTitle", "Voice Dictation"),
                Content = AppResources.Get("MicPermissionDenied", "Microphone permission denied. Enable Microphone in Settings."),
                PrimaryButtonText = AppResources.Get("Settings", "Settings"),
                SecondaryButtonText = AppResources.Get("Close", "Close")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                try { await Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-microphone")); } catch { }
            }
        }

        private static async Task ShowInfoAsync(string text)
        {
            try
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog
                {
                    Title = AppResources.Get("DictationTitle", "Voice Dictation"),
                    Content = text,
                    PrimaryButtonText = AppResources.Get("Close", "Close")
                });
            }
            catch { }
        }
    }
}
