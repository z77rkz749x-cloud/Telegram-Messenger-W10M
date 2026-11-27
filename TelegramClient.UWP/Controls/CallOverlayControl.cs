using System;
using System.Globalization;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using TL;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Shapes;

namespace TelegramClient.UWP.Controls
{
    public sealed class CallOverlayControl : Grid
    {
        private readonly Border _minimizedBanner;
        private readonly TextBlock _bannerText;
        private readonly Grid _fullScreenRoot;
        private readonly Ellipse _avatarBg;
        private readonly TextBlock _avatarInitials;
        private readonly ImageBrush _avatarBrush;
        private readonly TextBlock _peerNameText;
        private readonly TextBlock _statusText;
        private readonly Border _emojiPill;
        private readonly TextBlock _emojiText;
        private readonly StackPanel _incomingButtonsPanel;
        private readonly StackPanel _activeButtonsPanel;
        private readonly Border _muteBadge;
        private readonly Border _speakerBadge;
        private readonly DispatcherTimer _durationTimer;

        private bool _isMinimized;
        private long _loadedAvatarUserId;
        private long _loadedAvatarPhotoId;

        public CallOverlayControl()
        {
            Visibility = Visibility.Collapsed;

            _durationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _durationTimer.Tick += OnDurationTick;

            // Minimized top bar ("Return to call · MM:SS")
            _bannerText = new TextBlock
            {
                Foreground = new SolidColorBrush(Colors.White),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _minimizedBanner = new Border
            {
                Height = 38,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(255, 46, 204, 113)),
                Padding = new Thickness(12, 0, 12, 0),
                Visibility = Visibility.Collapsed,
                Child = _bannerText
            };
            _minimizedBanner.Tapped += (s, e) =>
            {
                _isMinimized = false;
                RenderState();
            };

            // Full-screen gradient backdrop
            var grad = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1)
            };
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 22, 42, 64), Offset = 0 });
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 13, 24, 38), Offset = 1 });

            _fullScreenRoot = new Grid { Background = grad, Visibility = Visibility.Collapsed };
            _fullScreenRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _fullScreenRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _fullScreenRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top row: minimize + 4 E2E key-verification emojis
            var topGrid = new Grid { Padding = new Thickness(12, 16, 14, 8) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var minBtn = new Button
            {
                Width = 42,
                Height = 42,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Colors.White),
                Content = new TextBlock { Text = "\uE70D", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 18 }
            };
            minBtn.Click += (s, e) => MinimizeCall();
            SetColumn(minBtn, 0);

            _emojiText = new TextBlock
            {
                FontSize = 20,
                Foreground = new SolidColorBrush(Colors.White),
                VerticalAlignment = VerticalAlignment.Center
            };
            _emojiPill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 5, 12, 5),
                Visibility = Visibility.Collapsed,
                Child = _emojiText
            };
            _emojiPill.Tapped += async (s, e) =>
            {
                var dlg = new ContentDialog
                {
                    Title = AppResources.Get("TelegramCallTitle", "Telegram Call"),
                    Content = AppResources.Get("CallEncryptionHint", "If the four emoji look the same on both phones, this call is completely end-to-end encrypted."),
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                };
                await UiDialogHelper.ShowSafeAsync(dlg);
            };
            SetColumn(_emojiPill, 2);

            topGrid.Children.Add(minBtn);
            topGrid.Children.Add(_emojiPill);
            SetRow(topGrid, 0);

            // Center peer avatar + name + status/timer
            var centerStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(24, 0, 24, 24)
            };

            var avatarGrid = new Grid { Width = 116, Height = 116, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 18) };
            _avatarBg = new Ellipse { Width = 116, Height = 116, Fill = new SolidColorBrush(Color.FromArgb(255, 44, 165, 224)) };
            _avatarInitials = new TextBlock
            {
                Text = "T",
                FontSize = 40,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _avatarBrush = new ImageBrush { Stretch = Stretch.UniformToFill };
            var avatarImg = new Ellipse { Width = 116, Height = 116, Fill = _avatarBrush };
            avatarGrid.Children.Add(_avatarBg);
            avatarGrid.Children.Add(_avatarInitials);
            avatarGrid.Children.Add(avatarImg);

            _peerNameText = new TextBlock
            {
                Text = "Telegram",
                FontSize = 26,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 2
            };

            _statusText = new TextBlock
            {
                Text = string.Empty,
                FontSize = 15,
                Foreground = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            };

            centerStack.Children.Add(avatarGrid);
            centerStack.Children.Add(_peerNameText);
            centerStack.Children.Add(_statusText);
            SetRow(centerStack, 1);

            // Bottom controls container
            var bottomGrid = new Grid { Padding = new Thickness(24, 12, 24, 42) };

            // Incoming Ringing buttons: Decline (red) & Answer (green)
            _incomingButtonsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var declineBtn = CreateRoundIconButton(
                Color.FromArgb(255, 229, 57, 53),
                "ms-appx:///Assets/Images/W10M/ic_call_cancel_2x.png",
                AppResources.Get("DeclineCall", "Decline"),
                out _,
                async () => await VoipCallService.Instance.HangupAsync());
            declineBtn.Margin = new Thickness(0, 0, 48, 0);

            var answerBtn = CreateRoundIconButton(
                Color.FromArgb(255, 46, 204, 113),
                "ms-appx:///Assets/Images/W10M/ic_call_answer_2x.png",
                AppResources.Get("AnswerCall", "Answer"),
                out _,
                async () => await VoipCallService.Instance.AcceptIncomingCallAsync());

            _incomingButtonsPanel.Children.Add(declineBtn);
            _incomingButtonsPanel.Children.Add(answerBtn);

            // Outgoing / Active buttons: Mute, Speaker, Hangup
            _activeButtonsPanel = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var topControlsRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 26)
            };

            var muteCtrl = CreateRoundIconButton(
                Color.FromArgb(56, 255, 255, 255),
                "ms-appx:///Assets/Images/W10M/ic_call_mute_2x.png",
                AppResources.Get("CallMute", "Mute"),
                out _muteBadge,
                () => VoipCallService.Instance.ToggleMute());
            muteCtrl.Margin = new Thickness(0, 0, 26, 0);

            var chatCtrl = CreateRoundIconButton(
                Color.FromArgb(56, 255, 255, 255),
                "ms-appx:///Assets/Images/W10M/ic_call_chat_2x.png",
                AppResources.Get("Chats", "Chats"),
                out _,
                MinimizeCall);
            chatCtrl.Margin = new Thickness(0, 0, 26, 0);

            var speakerCtrl = CreateRoundIconButton(
                Color.FromArgb(56, 255, 255, 255),
                "ms-appx:///Assets/Images/W10M/ic_call_speaker_2x.png",
                AppResources.Get("CallSpeaker", "Speaker"),
                out _speakerBadge,
                () => VoipCallService.Instance.ToggleSpeaker());

            topControlsRow.Children.Add(muteCtrl);
            topControlsRow.Children.Add(chatCtrl);
            topControlsRow.Children.Add(speakerCtrl);

            var hangupBtn = CreateRoundIconButton(
                Color.FromArgb(255, 229, 57, 53),
                "ms-appx:///Assets/Images/W10M/ic_call_cancel_2x.png",
                string.Empty,
                out _,
                async () => await VoipCallService.Instance.HangupAsync());

            _activeButtonsPanel.Children.Add(topControlsRow);
            _activeButtonsPanel.Children.Add(hangupBtn);

            bottomGrid.Children.Add(_incomingButtonsPanel);
            bottomGrid.Children.Add(_activeButtonsPanel);
            SetRow(bottomGrid, 2);

            _fullScreenRoot.Children.Add(topGrid);
            _fullScreenRoot.Children.Add(centerStack);
            _fullScreenRoot.Children.Add(bottomGrid);

            Children.Add(_fullScreenRoot);
            Children.Add(_minimizedBanner);

            VoipCallService.Instance.StateChanged += (s, e) => RenderState();
            RenderState();
        }

        private static StackPanel CreateRoundIconButton(Color fill, string iconUri, string label, out Border circleBadge, Action onClick)
        {
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var badge = new Border
            {
                Width = 64,
                Height = 64,
                CornerRadius = new CornerRadius(32),
                Background = new SolidColorBrush(fill),
                Child = new Image
                {
                    Source = new BitmapImage(new Uri(iconUri)),
                    Width = 28,
                    Height = 28,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            var btn = new Button
            {
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Content = badge,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            btn.Click += (s, e) => onClick?.Invoke();
            stack.Children.Add(btn);

            if (!string.IsNullOrEmpty(label))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 0)
                });
            }

            circleBadge = badge;
            return stack;
        }

        public bool HandleBackPressed()
        {
            if (VoipCallService.Instance.IsCallVisible && !_isMinimized)
            {
                MinimizeCall();
                return true;
            }
            return false;
        }

        public void ExpandCall()
        {
            _isMinimized = false;
            RenderState();
        }

        private void MinimizeCall()
        {
            if (VoipCallService.Instance.State == VoipCallState.Ended) return;
            _isMinimized = true;
            RenderState();
        }

        private void OnDurationTick(object sender, object e)
        {
            var cs = VoipCallService.Instance;
            if (cs.State != VoipCallState.Active || cs.ConnectedAtUtc == default(DateTime))
                return;
            var elapsed = DateTime.UtcNow - cs.ConnectedAtUtc;
            var formatted = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", (int)elapsed.TotalMinutes, elapsed.Seconds);
            _statusText.Text = formatted;
            UpdateBannerText(formatted);
        }

        private void UpdateBannerText(string statusOrTime)
        {
            var peerName = _peerNameText.Text ?? "Telegram";
            _bannerText.Text = string.Format(
                CultureInfo.CurrentCulture,
                AppResources.Get("CallReturnBannerFmt", "Return to call · {0} · {1}"),
                peerName,
                statusOrTime);
        }

        private async void RenderState()
        {
            var cs = VoipCallService.Instance;
            if (!cs.IsCallVisible)
            {
                _durationTimer.Stop();
                _isMinimized = false;
                _loadedAvatarUserId = 0;
                _loadedAvatarPhotoId = 0;
                _avatarBrush.ImageSource = null;
                _avatarInitials.Visibility = Visibility.Visible;
                Visibility = Visibility.Collapsed;
                _fullScreenRoot.Visibility = Visibility.Collapsed;
                _minimizedBanner.Visibility = Visibility.Collapsed;
                return;
            }

            Visibility = Visibility.Visible;
            var user = cs.PeerUser;
            long uid = user != null ? user.id : cs.PeerUserId;
            string title = user != null ? PeerUiHelper.GetTitle(user, TelegramAppService.Instance.CurrentUserId) : AppResources.Get("TelegramCallTitle", "Telegram Call");
            _peerNameText.Text = title;
            _avatarBg.Fill = PeerUiHelper.GetAvatarBrush(uid);
            _avatarInitials.Text = PeerUiHelper.GetInitials(title);

            if (user != null)
            {
                long pid = PeerUiHelper.GetPhotoId(user);
                if (uid != _loadedAvatarUserId || pid != _loadedAvatarPhotoId)
                {
                    _loadedAvatarUserId = uid;
                    _loadedAvatarPhotoId = pid;
                    if (pid != 0)
                    {
                        var bmp = await TelegramAppService.Instance.LoadProfilePhotoAsync(user, pid, big: true);
                        if (bmp != null && cs.IsCallVisible && _loadedAvatarUserId == uid)
                        {
                            _avatarBrush.ImageSource = bmp;
                            _avatarInitials.Visibility = Visibility.Collapsed;
                        }
                    }
                    else
                    {
                        _avatarBrush.ImageSource = null;
                        _avatarInitials.Visibility = Visibility.Visible;
                    }
                }
            }

            if (cs.KeyEmojis != null && cs.KeyEmojis.Length == 4)
            {
                _emojiText.Text = string.Join(" ", cs.KeyEmojis);
                _emojiPill.Visibility = Visibility.Visible;
            }
            else
            {
                _emojiPill.Visibility = Visibility.Collapsed;
            }

            if (cs.State == VoipCallState.Active)
            {
                if (!_durationTimer.IsEnabled)
                    _durationTimer.Start();
                OnDurationTick(this, null);
            }
            else
            {
                _durationTimer.Stop();
                _statusText.Text = cs.StatusText ?? string.Empty;
                UpdateBannerText(cs.StatusText ?? string.Empty);
            }

            if (cs.State == VoipCallState.Ended)
                _isMinimized = false;

            _fullScreenRoot.Visibility = _isMinimized ? Visibility.Collapsed : Visibility.Visible;
            _minimizedBanner.Visibility = _isMinimized ? Visibility.Visible : Visibility.Collapsed;
            _incomingButtonsPanel.Visibility = cs.State == VoipCallState.IncomingRinging ? Visibility.Visible : Visibility.Collapsed;
            _activeButtonsPanel.Visibility = cs.State != VoipCallState.IncomingRinging ? Visibility.Visible : Visibility.Collapsed;

            _muteBadge.Background = new SolidColorBrush(cs.IsMuted ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(56, 255, 255, 255));
            _speakerBadge.Background = new SolidColorBrush(cs.IsSpeaker ? Color.FromArgb(255, 44, 165, 224) : Color.FromArgb(56, 255, 255, 255));
        }
    }
}
