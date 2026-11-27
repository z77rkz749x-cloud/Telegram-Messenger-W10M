using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Networking;
using Windows.Networking.Sockets;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace TelegramClient.UWP.Utils
{
    public enum ProxyConnectionMode
    {
        Direct = 0,
        MtProxy = 1,
        Socks5 = 2
    }

    public static class ProxyDialogHelper
    {
        public static ProxyConnectionMode GetCurrentMode()
        {
            var svc = TelegramAppService.Instance;
            if (!string.IsNullOrWhiteSpace(svc.MtProxyUrl))
                return ProxyConnectionMode.MtProxy;
            if (svc.GetSocks5Config().enabled)
                return ProxyConnectionMode.Socks5;
            return ProxyConnectionMode.Direct;
        }

        public static bool TryParseProxyLink(string raw, out ProxyConnectionMode mode, out string host, out int port, out string secretOrUser, out string password, out string normalizedMtUrl)
        {
            mode = ProxyConnectionMode.Direct;
            host = string.Empty;
            port = 0;
            secretOrUser = string.Empty;
            password = string.Empty;
            normalizedMtUrl = string.Empty;

            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return false;

            string scheme = uri.Scheme?.ToLowerInvariant() ?? string.Empty;
            string abs = uri.AbsolutePath?.ToLowerInvariant() ?? string.Empty;
            string hostUri = uri.Host?.ToLowerInvariant() ?? string.Empty;

            bool isMt = (scheme == "tg" && hostUri == "proxy") || ((scheme == "https" || scheme == "http") && (abs.StartsWith("/proxy", StringComparison.Ordinal)));
            bool isSocks = (scheme == "tg" && hostUri == "socks") || ((scheme == "https" || scheme == "http") && (abs.StartsWith("/socks", StringComparison.Ordinal)));
            if (!isMt && !isSocks) return false;

            var q = ParseQuery(uri.Query);
            q.TryGetValue("server", out host);
            host = (host ?? string.Empty).Trim();
            if (q.TryGetValue("port", out var pStr))
                int.TryParse(pStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out port);

            if (string.IsNullOrEmpty(host) || port <= 0 || port > 65535) return false;

            if (isMt)
            {
                q.TryGetValue("secret", out secretOrUser);
                secretOrUser = (secretOrUser ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(secretOrUser)) return false;
                mode = ProxyConnectionMode.MtProxy;
                normalizedMtUrl = string.Format(
                    CultureInfo.InvariantCulture,
                    "https://t.me/proxy?server={0}&port={1}&secret={2}",
                    Uri.EscapeDataString(host),
                    port,
                    Uri.EscapeDataString(secretOrUser));
                return true;
            }
            else
            {
                q.TryGetValue("user", out secretOrUser);
                q.TryGetValue("pass", out password);
                secretOrUser = (secretOrUser ?? string.Empty).Trim();
                password = password ?? string.Empty;
                mode = ProxyConnectionMode.Socks5;
                return true;
            }
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query)) return dict;
            string q = query[0] == '?' ? query.Substring(1) : query;
            var parts = q.Split('&');
            foreach (var part in parts)
            {
                if (string.IsNullOrEmpty(part)) continue;
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string k = Uri.UnescapeDataString(part.Substring(0, eq).Replace('+', ' '));
                string v = Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
                dict[k] = v;
            }
            return dict;
        }

        public static async Task<long> MeasureTcpLatencyMsAsync(string host, int port, int timeoutMs = 4500)
        {
            if (string.IsNullOrWhiteSpace(host) || port <= 0 || port > 65535) return -1;
            try
            {
                using (var socket = new StreamSocket())
                {
                    var sw = Stopwatch.StartNew();
                    var connectTask = socket.ConnectAsync(new HostName(host.Trim()), port.ToString(CultureInfo.InvariantCulture)).AsTask();
                    var completed = await Task.WhenAny(connectTask, Task.Delay(timeoutMs));
                    if (completed != connectTask) return -1;
                    await connectTask;
                    sw.Stop();
                    return Math.Max(1L, sw.ElapsedMilliseconds);
                }
            }
            catch
            {
                return -1;
            }
        }

        public static UIElement BuildProxyEditor(out Func<Task> applyAsync, Action<string> onAppliedStatus = null)
        {
            var svc = TelegramAppService.Instance;
            var s5 = svc.GetSocks5Config();
            var initialMode = GetCurrentMode();

            var root = new StackPanel();

            var modeCombo = new ComboBox
            {
                Header = AppResources.Get("ProxyModeLabel", "Способ подключения"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 10)
            };
            modeCombo.Items.Add(new ComboBoxItem { Tag = "0", Content = AppResources.Get("ProxyModeDirect", "Прямое подключение") });
            modeCombo.Items.Add(new ComboBoxItem { Tag = "1", Content = AppResources.Get("ProxyModeMtProto", "Прокси Telegram") });
            modeCombo.Items.Add(new ComboBoxItem { Tag = "2", Content = AppResources.Get("ProxyModeSocks5", "Прокси SOCKS5") });
            modeCombo.SelectedIndex = (int)initialMode;
            root.Children.Add(modeCombo);

            // MTProxy section (hidden in Direct/SOCKS5)
            var mtPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var mtBox = new TextBox
            {
                Header = AppResources.Get("MtProxyLinkLabel", "Ссылка на прокси"),
                PlaceholderText = "https://t.me/proxy?server=...&port=...&secret=...",
                Text = svc.MtProxyUrl ?? string.Empty,
                Margin = new Thickness(0, 0, 0, 6)
            };
            mtPanel.Children.Add(mtBox);

            var pasteLinkBtn = new Button
            {
                Content = AppResources.Get("PasteProxyLinkBtn", "Вставить ссылку из буфера"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 4)
            };
            mtPanel.Children.Add(pasteLinkBtn);
            root.Children.Add(mtPanel);

            // SOCKS5 section (hidden in Direct/MTProxy)
            var socksPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var hostPortGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            hostPortGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            hostPortGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            hostPortGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var hostBox = new TextBox
            {
                Header = AppResources.Get("ProxyHost", "Сервер"),
                PlaceholderText = "127.0.0.1",
                Text = s5.host ?? string.Empty
            };
            Grid.SetColumn(hostBox, 0);
            var portBox = new TextBox
            {
                Header = AppResources.Get("ProxyPort", "Порт"),
                PlaceholderText = "1080",
                Text = s5.port > 0 ? s5.port.ToString(CultureInfo.InvariantCulture) : "1080",
                InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } }
            };
            Grid.SetColumn(portBox, 2);
            hostPortGrid.Children.Add(hostBox);
            hostPortGrid.Children.Add(portBox);
            socksPanel.Children.Add(hostPortGrid);

            var credGrid = new Grid();
            credGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            credGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            credGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var userBox = new TextBox
            {
                Header = AppResources.Get("UsernameOptionalLabel", "Логин"),
                Text = s5.username ?? string.Empty
            };
            Grid.SetColumn(userBox, 0);
            var passBox = new PasswordBox
            {
                Header = AppResources.Get("PasswordOptionalLabel", "Пароль"),
                Password = s5.password ?? string.Empty
            };
            Grid.SetColumn(passBox, 2);
            credGrid.Children.Add(userBox);
            credGrid.Children.Add(passBox);
            socksPanel.Children.Add(credGrid);
            root.Children.Add(socksPanel);

            // Latency test row
            var checkRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            checkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            checkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            checkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var testBtn = new Button
            {
                Content = AppResources.Get("CheckProxyLatencyBtn", "Проверить отклик"),
                Padding = new Thickness(12, 6, 12, 6)
            };
            var latencyText = new TextBlock
            {
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(testBtn, 0);
            Grid.SetColumn(latencyText, 2);
            checkRow.Children.Add(testBtn);
            checkRow.Children.Add(latencyText);
            root.Children.Add(checkRow);

            Action syncVisibility = () =>
            {
                int idx = modeCombo.SelectedIndex;
                mtPanel.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
                socksPanel.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
                latencyText.Text = string.Empty;
            };
            syncVisibility();
            modeCombo.SelectionChanged += (s, e) => syncVisibility();

            pasteLinkBtn.Click += async (s, e) =>
            {
                try
                {
                    var pkg = Clipboard.GetContent();
                    if (pkg != null && pkg.Contains(StandardDataFormats.Text))
                    {
                        string clip = await pkg.GetTextAsync();
                        if (TryParseProxyLink(clip, out var parsedMode, out var pHost, out var pPort, out var pSecUser, out var pPass, out var normMt))
                        {
                            if (parsedMode == ProxyConnectionMode.MtProxy)
                            {
                                modeCombo.SelectedIndex = 1;
                                mtBox.Text = normMt;
                            }
                            else
                            {
                                modeCombo.SelectedIndex = 2;
                                hostBox.Text = pHost;
                                portBox.Text = pPort.ToString(CultureInfo.InvariantCulture);
                                userBox.Text = pSecUser;
                                passBox.Password = pPass;
                            }
                            latencyText.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Colors.Gray);
                            latencyText.Text = AppResources.Get("ProxyLinkParsed", "Данные ссылки подставлены");
                        }
                        else if (!string.IsNullOrWhiteSpace(clip))
                        {
                            mtBox.Text = clip.Trim();
                        }
                    }
                }
                catch { }
            };

            testBtn.Click += async (s, e) =>
            {
                testBtn.IsEnabled = false;
                latencyText.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Colors.Gray);
                latencyText.Text = AppResources.Get("ProxyChecking", "Проверка...");
                try
                {
                    string checkHost = "149.154.167.50";
                    int checkPort = 443;
                    int idx = modeCombo.SelectedIndex;
                    if (idx == 1)
                    {
                        if (!TryParseProxyLink(mtBox.Text, out _, out checkHost, out checkPort, out _, out _, out _))
                        {
                            latencyText.Foreground = new SolidColorBrush(Color.FromArgb(255, 210, 50, 50));
                            latencyText.Text = AppResources.Get("ProxyInvalidLink", "Неверная ссылка прокси");
                            return;
                        }
                    }
                    else if (idx == 2)
                    {
                        checkHost = (hostBox.Text ?? string.Empty).Trim();
                        if (!int.TryParse(portBox.Text, out checkPort) || checkPort <= 0 || string.IsNullOrEmpty(checkHost))
                        {
                            latencyText.Foreground = new SolidColorBrush(Color.FromArgb(255, 210, 50, 50));
                            latencyText.Text = AppResources.Get("ProxyInvalidHostPort", "Укажите сервер и порт");
                            return;
                        }
                    }

                    long ms = await MeasureTcpLatencyMsAsync(checkHost, checkPort);
                    if (ms >= 0)
                    {
                        latencyText.Foreground = new SolidColorBrush(Color.FromArgb(255, 40, 165, 90));
                        latencyText.Text = AppResources.Format("ProxyLatencyOkFmt", "Отклик: {0} мс", ms);
                    }
                    else
                    {
                        latencyText.Foreground = new SolidColorBrush(Color.FromArgb(255, 210, 50, 50));
                        latencyText.Text = AppResources.Get("ProxyLatencyFail", "Сервер не отвечает");
                    }
                }
                finally
                {
                    testBtn.IsEnabled = true;
                }
            };

            applyAsync = async () =>
            {
                int idx = modeCombo.SelectedIndex;
                if (idx == 1)
                {
                    string mtRaw = (mtBox.Text ?? string.Empty).Trim();
                    if (TryParseProxyLink(mtRaw, out var pMode, out var pHost, out var pPort, out var pSecUser, out var pPass, out var normMt))
                    {
                        if (pMode == ProxyConnectionMode.MtProxy)
                            await svc.ApplyProxyConfigAsync(true, normMt, false, string.Empty, 1080, string.Empty, string.Empty);
                        else
                            await svc.ApplyProxyConfigAsync(false, string.Empty, true, pHost, pPort, pSecUser, pPass);
                    }
                    else
                    {
                        await svc.ApplyProxyConfigAsync(!string.IsNullOrEmpty(mtRaw), mtRaw, false, string.Empty, 1080, string.Empty, string.Empty);
                    }
                }
                else if (idx == 2)
                {
                    if (!int.TryParse(portBox.Text, out int port) || port <= 0) port = 1080;
                    await svc.ApplyProxyConfigAsync(false, string.Empty, true, hostBox.Text, port, userBox.Text, passBox.Password);
                }
                else
                {
                    await svc.ApplyProxyConfigAsync(false, string.Empty, false, string.Empty, 1080, string.Empty, string.Empty);
                }
                onAppliedStatus?.Invoke(svc.GetTransportInfo());
            };

            return root;
        }

        public static async Task<bool> ShowProxyDialogAsync()
        {
            var ui = BuildProxyEditor(out var applyAsync);
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("ProxyTitle", "Прокси"),
                Content = new ScrollViewer { Content = ui, MaxHeight = 380 },
                PrimaryButtonText = AppResources.Get("SaveBtnLabel", "Сохранить"),
                SecondaryButtonText = AppResources.Get("Cancel", "Отмена")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                await applyAsync();
                return true;
            }
            return false;
        }
    }
}
