using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.Globalization;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public sealed partial class SettingsView : Page
    {
        private bool _initializing;
        private bool _privacyLoading;
        private string _activeCategory;
        private Func<Task> _applyProxyAction;
        private bool _proxyEditorBuilt;
        private bool _openedDirectlyToSection;
        private bool _controlsSynced;
        private bool _remoteDataLoaded;
        private int _navSeq;
        private int _lastAccountEpoch = -1;
        private int _lastLocEpoch = -1;
        private int _sectionAnimSeq;
        private Birthday _myBirthday;
        private static string _pendingReturnCategory;

        public SettingsView()
        {
            _initializing = true;
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            Loc.MarkTreeUpToDate(this);
            _lastLocEpoch = Loc.CurrentCultureEpoch;
        }

        private void EnsureProxyEditorBuilt()
        {
            if (_proxyEditorBuilt) return;
            _proxyEditorBuilt = true;
            ProxyEditorHost.Content = ProxyDialogHelper.BuildProxyEditor(out _applyProxyAction, status =>
            {
                TransportStatusText.Text = status;
            });
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            int navToken = ++_navSeq;
            MetroAnimationHelper.PlayTurnstileEnter(this, e.NavigationMode == NavigationMode.Back);
            _openedDirectlyToSection = false;
            _controlsSynced = false;

            var svc = TelegramAppService.Instance;
            svc.AccountSwitched -= OnSettingsAccountSwitched;
            svc.AccountSwitched += OnSettingsAccountSwitched;
            if (_lastAccountEpoch != svc.AccountEpoch)
            {
                _lastAccountEpoch = svc.AccountEpoch;
                _remoteDataLoaded = false;
                _controlsSynced = false;
                _myBirthday = null;
                BioTextBox.Text = string.Empty;
            }
            if (_lastLocEpoch != Loc.CurrentCultureEpoch)
            {
                _lastLocEpoch = Loc.CurrentCultureEpoch;
                Loc.RefreshTree(this);
            }
            AboutVersionText.Text = AppResources.Format("VersionFormat", "Version {0}", "1.0.1.0");
            RefreshProfileHeaderUi(svc);
            RefreshAccountsHubPanel(svc);
            RefreshHubSummaries(svc);

            string directSection = e.Parameter as string;
            string savedCategory = svc.ResumeWhereLeftOff
                ? (SettingsHelper.GetValue<string>("SettingsLastCategory", string.Empty) ?? string.Empty)
                : string.Empty;
            if (!string.IsNullOrEmpty(directSection))
            {
                _pendingReturnCategory = null;
                _openedDirectlyToSection = true;
                EnsureSettingsControlsSynced(svc);
                ShowCategory(directSection, animate: false);
            }
            else if (e.NavigationMode == NavigationMode.Back && !string.IsNullOrEmpty(_pendingReturnCategory))
            {
                var restoreCat = _pendingReturnCategory;
                _pendingReturnCategory = null;
                EnsureSettingsControlsSynced(svc);
                ShowCategory(restoreCat, animate: false);
            }
            else if (e.NavigationMode == NavigationMode.New && !string.IsNullOrEmpty(savedCategory))
            {
                _pendingReturnCategory = null;
                EnsureSettingsControlsSynced(svc);
                ShowCategory(savedCategory, animate: false);
            }
            else
            {
                _pendingReturnCategory = null;
                ShowHub(animateBack: false);
            }

            // Defer secondary section control binding & network/storage probes past the 330ms Turnstile transition
            // so opening Settings renders smoothly at 60 FPS with zero UI stall.
            _ = LoadDeferredAfterTransitionAsync(navToken);
        }

        private void EnsureSettingsControlsSynced(TelegramAppService svc)
        {
            if (_controlsSynced || svc == null) return;
            _controlsSynced = true;
            _initializing = true;
            try
            {
                SelectComboByTag(ThemeComboBox, svc.AppThemePreference ?? "System");
                NotificationsSwitch.IsOn = svc.NotificationsEnabled;
                SoundsSwitch.IsOn = svc.SoundsEnabled;
                InAppSoundsSwitch.IsOn = svc.InAppSoundsEnabled;
                VibrationSwitch.IsOn = svc.VibrationEnabled;
                SelectComboByTag(NotificationSoundComboBox, svc.NotificationSoundFile ?? "Default.wav");
                if (NotificationSoundComboBox.SelectedIndex < 0) NotificationSoundComboBox.SelectedIndex = 1;
                PreviewSwitch.IsOn = svc.ShowNotificationPreview;
                WakeScreenOnPushSwitch.IsOn = svc.WakeScreenOnPush;
                KeepAliveBgSwitch.IsOn = svc.KeepAliveExtendedSession;
                SendByEnterSwitch.IsOn = svc.SendByEnter;
                AutoPlayGifsSwitch.IsOn = svc.AutoPlayGifs;
                PowerSavingAnimationsSwitch.IsOn = svc.PowerSavingAnimations;
                ResumeWhereLeftOffSwitch.IsOn = svc.ResumeWhereLeftOff;
                ConfirmStickersSwitch.IsOn = svc.ConfirmStickerSend;
                SmartRepliesSwitch.IsOn = svc.SmartRepliesEnabled;
                AiAssistantEnabledSwitch.IsOn = svc.AiAssistantEnabled;
                VoiceDictationEnabledSwitch.IsOn = svc.VoiceDictationEnabled;
                SelectComboByTag(VoiceDictationLangComboBox, svc.VoiceDictationLanguage ?? "ru-RU");
                if (VoiceDictationLangComboBox.SelectedIndex < 0) VoiceDictationLangComboBox.SelectedIndex = 0;
                SelectComboByTag(DoubleTapReactionComboBox, svc.DoubleTapReactionEmoji ?? "❤️");
                if (DoubleTapReactionComboBox.SelectedIndex < 0) DoubleTapReactionComboBox.SelectedIndex = 0;
                AutoDownloadPhotosSwitch.IsOn = svc.AutoDownloadPhotos;
                AutoDownloadVoiceSwitch.IsOn = svc.AutoDownloadVoice;
                SaveToGallerySwitch.IsOn = svc.SavePhotosToGallery;
                WarnWeakNetworkSwitch.IsOn = svc.WarnWeakNetworkEnabled;
                VoiceWarnWeakNetworkSwitch.IsOn = svc.VoiceWarnWeakNetworkEnabled;
                AutoDataSaverCellularSwitch.IsOn = svc.AutoDataSaverCellular;
                SelectComboByTag(ContactSortComboBox, svc.ContactSortByOnline ? "Online" : "Name");
                TransportStatusText.Text = svc.GetTransportInfo();

                int targetFont = (int)Math.Round(svc.MessageFontSize);
                SelectComboByTag(FontSizeComboBox, targetFont.ToString(CultureInfo.InvariantCulture));
                if (FontSizeComboBox.SelectedIndex < 0) FontSizeComboBox.SelectedIndex = 1;

                SelectComboByTag(LanguageComboBox, svc.LanguageOverride ?? string.Empty);
                if (LanguageComboBox.SelectedIndex < 0) LanguageComboBox.SelectedIndex = 0;
                ShowTranslateOptionSwitch.IsOn = svc.TranslateMessagesEnabled;

                RefreshSoundOptionLabels();
                RefreshPasscodeUi(svc);
                RefreshHubSummaries(svc);
            }
            finally
            {
                _initializing = false;
            }
        }

        private async Task LoadDeferredAfterTransitionAsync(int navToken)
        {
            try
            {
                await Task.Delay(390);
                if (navToken != _navSeq) return;

                var svc = TelegramAppService.Instance;
                EnsureSettingsControlsSynced(svc);

                if (!string.IsNullOrEmpty(_activeCategory) && _activeCategory == "data")
                    EnsureProxyEditorBuilt();

                RefreshFoldersListUi();

                if (!_remoteDataLoaded)
                {
                    _remoteDataLoaded = true;
                    RefreshCacheStatsAsync();
                    RefreshDevicesSummaryAsync();
                    LoadPrivacyAndNotificationSettingsAsync();

                    var me = svc.CurrentUser;
                    if (me != null)
                    {
                        await RefreshMyAvatarImageAsync(me);
                        if (navToken != _navSeq) return;
                        var fullMe = await svc.GetFullUserAsync(me);
                        if (navToken == _navSeq && fullMe?.full_user != null)
                        {
                            if (!string.IsNullOrEmpty(fullMe.full_user.about))
                                BioTextBox.Text = fullMe.full_user.about;
                            _myBirthday = fullMe.full_user.birthday;
                            RefreshBirthdayUi();
                        }
                    }
                }
            }
            catch { _initializing = false; }
        }

        protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
        {
            base.OnNavigatingFrom(e);
            TelegramAppService.Instance.AccountSwitched -= OnSettingsAccountSwitched;
            App.ActivePageBackHandler = null;
            if (e.NavigationMode == NavigationMode.New && !_openedDirectlyToSection)
                _pendingReturnCategory = _activeCategory;
            else
                _pendingReturnCategory = null;
        }

        private void OnSettingsAccountSwitched(object sender, EventArgs e)
        {
            var svc = TelegramAppService.Instance;
            _lastAccountEpoch = svc.AccountEpoch;
            _remoteDataLoaded = false;
            _controlsSynced = false;
            _myBirthday = null;
            BioTextBox.Text = string.Empty;
            RefreshProfileHeaderUi(svc);
            RefreshAccountsHubPanel(svc);
            RefreshHubSummaries(svc);
        }

        private FrameworkElement GetCategoryPanel(string category)
        {
            switch (category)
            {
                case "profile": return SectionProfile;
                case "notifications": return SectionNotifications;
                case "privacy": return SectionPrivacy;
                case "chats": return SectionChats;
                case "data": return SectionData;
                case "folders": return SectionFolders;
                case "language": return SectionLanguage;
                case "about": return SectionAbout;
                default: return SettingsHubPanel;
            }
        }

        private void ApplyVisibleSection(string category)
        {
            SettingsHubPanel.Visibility = string.IsNullOrEmpty(category) ? Visibility.Visible : Visibility.Collapsed;
            SectionProfile.Visibility = category == "profile" ? Visibility.Visible : Visibility.Collapsed;
            SectionNotifications.Visibility = category == "notifications" ? Visibility.Visible : Visibility.Collapsed;
            SectionPrivacy.Visibility = category == "privacy" ? Visibility.Visible : Visibility.Collapsed;
            SectionChats.Visibility = category == "chats" ? Visibility.Visible : Visibility.Collapsed;
            SectionData.Visibility = category == "data" ? Visibility.Visible : Visibility.Collapsed;
            SectionFolders.Visibility = category == "folders" ? Visibility.Visible : Visibility.Collapsed;
            SectionLanguage.Visibility = category == "language" ? Visibility.Visible : Visibility.Collapsed;
            SectionAbout.Visibility = category == "about" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowHub(bool animateBack = true)
        {
            string prevCategory = _activeCategory;
            bool wasInCategory = !string.IsNullOrEmpty(prevCategory);
            _activeCategory = null;
            if (wasInCategory && !_openedDirectlyToSection)
                SettingsHelper.SetValue("SettingsLastCategory", string.Empty);

            int animSeq = ++_sectionAnimSeq;
            FrameworkElement outgoing = wasInCategory ? GetCategoryPanel(prevCategory) : null;

            void SwapToHub()
            {
                if (animSeq != _sectionAnimSeq) return;
                ApplyVisibleSection(null);
                HeaderTitle.Text = AppResources.Get("Settings", "Settings").ToUpper();
                App.ActivePageBackHandler = null;
                App.UpdateBackButtonVisibility(Frame);
                try { SettingsScrollViewer.ChangeView(null, 0, null, true); } catch { }
                if (animateBack && wasInCategory)
                    MetroAnimationHelper.PlayTurnstileEnter(SettingsHubPanel, isBack: true);
                RefreshHubSummaries(TelegramAppService.Instance);
            }

            if (animateBack && wasInCategory && outgoing != null && outgoing.Visibility == Visibility.Visible)
            {
                MetroAnimationHelper.PlayTurnstileExit(outgoing, isBack: true, SwapToHub, durationMs: 85);
            }
            else
            {
                SwapToHub();
            }
        }

        private void ShowCategory(string category, bool animate = true)
        {
            if (string.IsNullOrEmpty(category))
            {
                ShowHub();
                return;
            }

            EnsureSettingsControlsSynced(TelegramAppService.Instance);
            string prevCategory = _activeCategory;
            _activeCategory = category;
            if (!_openedDirectlyToSection)
                SettingsHelper.SetValue("SettingsLastCategory", category);
            if (category == "data")
                EnsureProxyEditorBuilt();

            int animSeq = ++_sectionAnimSeq;
            FrameworkElement outgoing = GetCategoryPanel(prevCategory);
            FrameworkElement targetSection = GetCategoryPanel(category);

            void SwapToCategory()
            {
                if (animSeq != _sectionAnimSeq) return;
                ApplyVisibleSection(category);
                HeaderTitle.Text = GetCategoryHeaderTitle(category).ToUpper();
                App.ActivePageBackHandler = HandleHardwareBack;
                App.UpdateBackButtonVisibility(Frame);
                try { SettingsScrollViewer.ChangeView(null, 0, null, true); } catch { }

                if (animate && targetSection != null)
                    MetroAnimationHelper.PlayTurnstileEnter(targetSection, isBack: false);

                if (category == "folders")
                    _ = RefreshFoldersAsync();
                else if (category == "data")
                    TransportStatusText.Text = TelegramAppService.Instance.GetTransportInfo();
            }

            if (animate && outgoing != null && !ReferenceEquals(outgoing, targetSection) && outgoing.Visibility == Visibility.Visible)
            {
                MetroAnimationHelper.PlayTurnstileExit(outgoing, isBack: false, SwapToCategory, durationMs: 85);
            }
            else
            {
                SwapToCategory();
            }
        }

        private bool HandleHardwareBack()
        {
            if (_openedDirectlyToSection)
                return false;
            if (!string.IsNullOrEmpty(_activeCategory))
            {
                ShowHub(animateBack: true);
                return true;
            }
            return false;
        }

        private static string GetCategoryHeaderTitle(string category)
        {
            switch (category)
            {
                case "profile": return AppResources.Get("MyProfileCategory", "My Profile");
                case "notifications": return AppResources.Get("NotificationsSounds", "Notifications and Sounds");
                case "privacy": return AppResources.Get("PrivacySecurityCategory", "Privacy and Security");
                case "chats": return AppResources.Get("ChatSettingsCategory", "Chat Settings");
                case "data": return AppResources.Get("DataStorageCategory", "Data and Storage");
                case "folders": return AppResources.Get("ChatFoldersCategory", "Chat Folders");
                case "language": return AppResources.Get("LanguageLabel", "Language");
                case "about": return "Telegram Messenger";
                default: return AppResources.Get("Settings", "Settings");
            }
        }

        private void CategoryRow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is string tag && !string.IsNullOrEmpty(tag))
                ShowCategory(tag);
        }

        private void HubProfile_Tapped(object sender, TappedRoutedEventArgs e)
        {
            ShowCategory("profile");
        }

        private void RefreshAccountsHubPanel(TelegramAppService svc)
        {
            if (AccountsListPanel == null || svc == null) return;
            AccountsListPanel.Children.Clear();

            var slots = svc.GetAccountSlots();
            var fgBrush = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.Black);
            var subtleBrush = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 130, 130, 130));
            var accentBrush = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));

            for (int i = 0; i < slots.Count; i++)
            {
                var info = slots[i];
                int slotIdx = info.Slot;

                var rowBtn = new Button
                {
                    HorizontalAlignment = Windows.UI.Xaml.HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = Windows.UI.Xaml.HorizontalAlignment.Stretch,
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0, 7, 0, 7)
                };

                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var dot = new Border
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new CornerRadius(14),
                    Background = info.IsActive ? accentBrush : PeerUiHelper.GetAvatarBrush(info.UserId != 0 ? info.UserId : slotIdx + 1),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                dot.Child = new TextBlock
                {
                    Text = PeerUiHelper.GetInitials(info.DisplayName),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(dot, 0);

                var txtStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                txtStack.Children.Add(new TextBlock
                {
                    Text = info.DisplayName,
                    FontSize = 15,
                    FontWeight = info.IsActive ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = fgBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1
                });
                string subLine = !string.IsNullOrEmpty(info.Username)
                    ? ("@" + info.Username.TrimStart('@'))
                    : (!string.IsNullOrEmpty(info.Phone) ? ("+" + info.Phone.TrimStart('+')) : string.Empty);
                if (!string.IsNullOrEmpty(subLine))
                {
                    txtStack.Children.Add(new TextBlock
                    {
                        Text = subLine,
                        FontSize = 12,
                        Foreground = subtleBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 1
                    });
                }
                Grid.SetColumn(txtStack, 1);

                rowGrid.Children.Add(dot);
                rowGrid.Children.Add(txtStack);

                if (info.IsActive)
                {
                    var chk = new TextBlock
                    {
                        Text = "\uE73E",
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        FontSize = 15,
                        Foreground = accentBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 0, 0)
                    };
                    Grid.SetColumn(chk, 2);
                    rowGrid.Children.Add(chk);
                }

                rowBtn.Content = rowGrid;
                rowBtn.Click += async (s, ev) =>
                {
                    if (slotIdx == TelegramAppService.Instance.ActiveAccountSlot) return;
                    await TelegramAppService.Instance.SwitchAccountAsync(slotIdx, allowBlankForNewLogin: false);
                    _lastAccountEpoch = TelegramAppService.Instance.AccountEpoch;
                    _remoteDataLoaded = false;
                    _controlsSynced = false;
                    _myBirthday = null;
                    BioTextBox.Text = string.Empty;
                    RefreshProfileHeaderUi(TelegramAppService.Instance);
                    RefreshAccountsHubPanel(TelegramAppService.Instance);
                    RefreshHubSummaries(TelegramAppService.Instance);
                    _ = LoadDeferredAfterTransitionAsync(++_navSeq);
                };
                AccountsListPanel.Children.Add(rowBtn);
            }

            if (AddAccountHubButton != null)
                AddAccountHubButton.Visibility = svc.FirstFreeAccountSlot() >= 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void AddAccountButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            int freeSlot = svc.FirstFreeAccountSlot();
            if (freeSlot < 0) return;

            svc.PendingReturnAccountSlot = svc.ActiveAccountSlot;
            await svc.SwitchAccountAsync(freeSlot, allowBlankForNewLogin: true);
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(SignInView));
        }

        private void RefreshHubSummaries(TelegramAppService svc)
        {
            if (svc == null) return;

            HubNotificationsSubText.Text = svc.NotificationsEnabled
                ? AppResources.Get("NotificationsSub", "Sounds, vibration, preview")
                : AppResources.Get("NotificationsMutedSub", "Disabled");

            HubLanguageSubText.Text = (LanguageComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString()
                ?? AppResources.Get("SystemDefaultLang", "System Default");

            HubAboutSubText.Text = AppResources.Format("VersionFormat", "Version {0}", "1.0.1.0");

            var filtersCount = svc.GetCachedDialogFilters().Count;
            HubFoldersSubText.Text = filtersCount > 0
                ? AppResources.Format("FoldersCountFmt", "{0} folders", filtersCount)
                : AppResources.Get("ChatFoldersSub", "Organize chats into folders");

            HubPrivacySubText.Text = svc.HasPasscode
                ? AppResources.Get("PasscodeActiveSub", "Passcode lock on")
                : AppResources.Get("PrivacySub", "Passcode lock, devices, blocked users");
        }

        private async Task RefreshMyAvatarImageAsync(User me)
        {
            if (me == null) return;
            var photoId = PeerUiHelper.GetPhotoId(me);
            if (photoId != 0)
            {
                var bmp = await TelegramAppService.Instance.LoadProfilePhotoAsync(me, photoId, big: true);
                if (bmp != null)
                {
                    ProfileAvatarBrush.ImageSource = bmp;
                    ProfileInitials.Visibility = Visibility.Collapsed;
                    ProfileSectionAvatarBrush.ImageSource = bmp;
                    ProfileSectionInitials.Visibility = Visibility.Collapsed;
                    return;
                }
            }
            ProfileAvatarBrush.ImageSource = null;
            ProfileInitials.Visibility = Visibility.Visible;
            ProfileSectionAvatarBrush.ImageSource = null;
            ProfileSectionInitials.Visibility = Visibility.Visible;
        }

        private void RefreshProfileHeaderUi(TelegramAppService svc)
        {
            ProfileAvatarBrush.ImageSource = null;
            ProfileInitials.Visibility = Visibility.Visible;
            ProfileSectionAvatarBrush.ImageSource = null;
            ProfileSectionInitials.Visibility = Visibility.Visible;

            var me = svc.CurrentUser;
            var displayName = svc.GetMyDisplayName();
            var initials = PeerUiHelper.GetInitials(displayName);
            ProfileNameText.Text = displayName;
            ProfileInitials.Text = initials;
            ProfileSectionNameText.Text = displayName;
            ProfileSectionInitials.Text = initials;

            var phoneVal = me != null && !string.IsNullOrEmpty(me.phone) ? me.phone : SettingsHelper.GetValue<string>("MyPhone");
            var unameVal = me != null && !string.IsNullOrEmpty(me.MainUsername) ? me.MainUsername : SettingsHelper.GetValue<string>("MyUsername");
            var sub = !string.IsNullOrEmpty(phoneVal) ? ("+" + phoneVal.TrimStart('+')) : string.Empty;
            if (!string.IsNullOrEmpty(unameVal))
                sub = string.IsNullOrEmpty(sub) ? ("@" + unameVal.TrimStart('@')) : (sub + " • @" + unameVal.TrimStart('@'));
            ProfileSubText.Text = sub;
            ProfileSectionSubText.Text = sub;

            bool isPrem = svc.IsCurrentUserPremium;
            PremiumStarBadge.Visibility = isPrem ? Visibility.Visible : Visibility.Collapsed;
            PremiumProfilePanel.Visibility = isPrem ? Visibility.Visible : Visibility.Collapsed;
            PremiumPrivacyPanel.Visibility = isPrem ? Visibility.Visible : Visibility.Collapsed;
            if (isPrem)
                UpdateEmojiStatusSummary(svc);
        }

        private void UpdateEmojiStatusSummary(TelegramAppService svc)
        {
            var docId = svc.GetMyEmojiStatusDocId();
            EmojiStatusSubText.Text = docId.HasValue
                ? AppResources.Get("EmojiStatusActive", "Custom emoji status active")
                : AppResources.Get("EmojiStatusNone", "No status");
        }

        private void RefreshSoundOptionLabels()
        {
            foreach (ComboBoxItem item in NotificationSoundComboBox.Items)
            {
                var tag = item.Tag as string ?? string.Empty;
                if (string.Equals(tag, "System", StringComparison.OrdinalIgnoreCase))
                    item.Content = AppResources.Get("SoundSystemDefault", "System default");
                else if (string.Equals(tag, "Default.wav", StringComparison.OrdinalIgnoreCase))
                    item.Content = AppResources.Get("SoundDefault", "Default · Telegram");
                else if (tag.StartsWith("Sound", StringComparison.OrdinalIgnoreCase) && tag.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    var numStr = tag.Substring(5, tag.Length - 9);
                    if (int.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
                        item.Content = AppResources.Format("SoundOptionFmt", "Alert {0}", num);
                }
            }
        }

        private void RefreshPasscodeUi(TelegramAppService svc)
        {
            bool has = svc.HasPasscode;
            PasscodeStatusText.Text = has
                ? AppResources.Get("PasscodeActiveStatus", "Passcode lock is enabled")
                : AppResources.Get("PasscodeOffStatus", "Passcode lock is off");
            PasscodeSetChangeButton.Content = has
                ? AppResources.Get("PasscodeChangeBtn", "Change Passcode")
                : AppResources.Get("PasscodeSetBtn", "Set Passcode");
            PasscodeTurnOffButton.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            PasscodeAutoLockPanel.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            if (has)
            {
                SelectComboByTag(PasscodeAutoLockComboBox, svc.PasscodeAutoLockMinutes.ToString(CultureInfo.InvariantCulture));
                if (PasscodeAutoLockComboBox.SelectedIndex < 0) PasscodeAutoLockComboBox.SelectedIndex = 2;
                _ = SyncWindowsHelloSwitchAsync(svc);
            }
            else if (WindowsHelloSwitch != null)
            {
                WindowsHelloSwitch.Visibility = Visibility.Collapsed;
                WindowsHelloSwitch.IsOn = false;
            }
        }

        private async Task SyncWindowsHelloSwitchAsync(TelegramAppService svc)
        {
            if (WindowsHelloSwitch == null || svc == null) return;
            bool avail = await svc.IsWindowsHelloAvailableAsync();
            if (!svc.HasPasscode)
            {
                WindowsHelloSwitch.Visibility = Visibility.Collapsed;
                return;
            }
            _initializing = true;
            try
            {
                WindowsHelloSwitch.IsOn = avail && svc.WindowsHelloEnabled;
                WindowsHelloSwitch.Visibility = avail ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _initializing = false;
            }
        }

        private void WindowsHelloSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.WindowsHelloEnabled = WindowsHelloSwitch.IsOn;
        }

        private async void PasscodeSetChangeButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (svc.HasPasscode)
            {
                var curBox = new PasswordBox
                {
                    Header = AppResources.Get("PasscodeEnterPrompt", "Enter current passcode"),
                    MaxLength = 8,
                    InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.NumericPin) } }
                };
                var curDlg = new ContentDialog
                {
                    Title = AppResources.Get("PasscodeLockTitle", "Passcode Lock"),
                    Content = curBox,
                    PrimaryButtonText = AppResources.Get("Ok", "OK"),
                    SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
                };
                if (await UiDialogHelper.ShowSafeAsync(curDlg) != ContentDialogResult.Primary) return;
                if (!svc.VerifyPasscode(curBox.Password))
                {
                    await UiDialogHelper.ShowSafeAsync(new ContentDialog
                    {
                        Title = AppResources.Get("PasscodeLockTitle", "Passcode Lock"),
                        Content = AppResources.Get("PasscodeWrong", "Incorrect passcode."),
                        PrimaryButtonText = AppResources.Get("Ok", "OK")
                    });
                    return;
                }
            }

            var pin1 = new PasswordBox
            {
                Header = AppResources.Get("PasscodeNewPrompt", "Enter new 4-digit passcode"),
                MaxLength = 4,
                InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.NumericPin) } },
                Margin = new Thickness(0, 0, 0, 10)
            };
            var pin2 = new PasswordBox
            {
                Header = AppResources.Get("PasscodeConfirmPrompt", "Re-enter passcode"),
                MaxLength = 4,
                InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.NumericPin) } }
            };
            var stack = new StackPanel();
            stack.Children.Add(pin1);
            stack.Children.Add(pin2);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("PasscodeLockTitle", "Passcode Lock"),
                Content = stack,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;

            var p1 = (pin1.Password ?? string.Empty).Trim();
            var p2 = (pin2.Password ?? string.Empty).Trim();
            if (p1.Length != 4 || !p1.All(char.IsDigit))
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog
                {
                    Title = AppResources.Get("PasscodeLockTitle", "Passcode Lock"),
                    Content = AppResources.Get("PasscodeDigitsOnly", "Passcode must be 4 digits."),
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                });
                return;
            }
            if (!string.Equals(p1, p2, StringComparison.Ordinal))
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog
                {
                    Title = AppResources.Get("PasscodeLockTitle", "Passcode Lock"),
                    Content = AppResources.Get("PasscodeMismatch", "Passcodes do not match."),
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                });
                return;
            }

            svc.SetPasscode(p1);
            _initializing = true;
            RefreshPasscodeUi(svc);
            RefreshHubSummaries(svc);
            _initializing = false;
        }

        private async void PasscodeTurnOffButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (!svc.HasPasscode) return;

            var curBox = new PasswordBox
            {
                Header = AppResources.Get("PasscodeEnterPrompt", "Enter current passcode"),
                MaxLength = 4,
                InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.NumericPin) } }
            };
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("PasscodeTurnOffBtn", "Turn Off Passcode"),
                Content = curBox,
                PrimaryButtonText = AppResources.Get("Ok", "OK"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;
            if (!svc.VerifyPasscode(curBox.Password))
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog
                {
                    Title = AppResources.Get("PasscodeLockTitle", "Passcode Lock"),
                    Content = AppResources.Get("PasscodeWrong", "Incorrect passcode."),
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                });
                return;
            }

            svc.ClearPasscode();
            _initializing = true;
            RefreshPasscodeUi(svc);
            RefreshHubSummaries(svc);
            _initializing = false;
        }

        private void PasscodeAutoLockComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var tag = (PasscodeAutoLockComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mins))
                TelegramAppService.Instance.PasscodeAutoLockMinutes = mins;
        }

        // --- Cloud Chat Folders Manager ---

        private async Task RefreshFoldersAsync()
        {
            try
            {
                await TelegramAppService.Instance.RefreshDialogFiltersAsync();
            }
            catch { }
            RefreshFoldersListUi();
        }

        private void RefreshFoldersListUi()
        {
            if (FoldersListPanel == null) return;
            FoldersListPanel.Children.Clear();

            var svc = TelegramAppService.Instance;
            var filters = svc.GetCachedDialogFilters();
            FoldersEmptyText.Visibility = filters.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            bool hasUnreadPreset = filters.OfType<DialogFilter>().Any(f => f.flags.HasFlag(DialogFilter.Flags.exclude_read));
            bool hasPersonalPreset = filters.OfType<DialogFilter>().Any(f => f.flags.HasFlag(DialogFilter.Flags.contacts) && !f.flags.HasFlag(DialogFilter.Flags.groups));
            PresetUnreadButton.IsEnabled = !hasUnreadPreset;
            PresetPersonalButton.IsEnabled = !hasPersonalPreset;

            var surfaceBrush = PeerUiHelper.GetThemeBrush("AppSurfaceBrush", Color.FromArgb(255, 245, 245, 245));
            var dividerBrush = PeerUiHelper.GetThemeBrush("AppDividerBrush", Color.FromArgb(40, 128, 128, 128));
            var fgBrush = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.Black);
            var subtleBrush = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 130, 130, 130));
            var accentBrush = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));

            foreach (var fb in filters)
            {
                if (fb == null) continue;
                var title = fb.Title?.text ?? "Folder";
                int id = fb.ID;
                var summary = BuildFolderSummary(fb);

                var card = new Border
                {
                    Background = surfaceBrush,
                    BorderBrush = dividerBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 10, 12, 10),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                textStack.Children.Add(new TextBlock
                {
                    Text = title,
                    FontSize = 16,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = fgBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (!string.IsNullOrEmpty(summary))
                {
                    textStack.Children.Add(new TextBlock
                    {
                        Text = summary,
                        FontSize = 12,
                        Foreground = subtleBrush,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 0)
                    });
                }
                Grid.SetColumn(textStack, 0);

                var btnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (fb is DialogFilter df)
                {
                    var editBtn = new Button
                    {
                        Content = AppResources.Get("EditAction", "Edit"),
                        Background = new SolidColorBrush(Colors.Transparent),
                        BorderThickness = new Thickness(0),
                        Foreground = accentBrush,
                        FontWeight = FontWeights.SemiBold,
                        Padding = new Thickness(8, 6, 8, 6)
                    };
                    var capturedFilter = df;
                    editBtn.Click += async (s, a) => await ShowFolderEditorDialogAsync(capturedFilter);
                    btnRow.Children.Add(editBtn);
                }

                var delBtn = new Button
                {
                    Content = AppResources.Get("Delete", "Delete"),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Foreground = PeerUiHelper.ErrorRedBrush,
                    Padding = new Thickness(8, 6, 4, 6)
                };
                delBtn.Click += async (s, a) =>
                {
                    delBtn.IsEnabled = false;
                    try
                    {
                        await svc.DeleteDialogFilterAsync(id);
                        RefreshFoldersListUi();
                        RefreshHubSummaries(svc);
                    }
                    catch (Exception ex)
                    {
                        delBtn.IsEnabled = true;
                        await UiDialogHelper.ShowSafeAsync(new ContentDialog
                        {
                            Title = AppResources.Get("ChatFoldersCategory", "Chat Folders"),
                            Content = ex.Message,
                            PrimaryButtonText = AppResources.Get("Ok", "OK")
                        });
                    }
                };
                btnRow.Children.Add(delBtn);
                Grid.SetColumn(btnRow, 1);

                grid.Children.Add(textStack);
                grid.Children.Add(btnRow);
                card.Child = grid;
                FoldersListPanel.Children.Add(card);
            }

            RefreshHubSummaries(svc);
        }

        private static string BuildFolderSummary(DialogFilterBase fb)
        {
            if (fb is DialogFilterChatlist cl)
            {
                int count = (cl.pinned_peers?.Length ?? 0) + (cl.include_peers?.Length ?? 0);
                return AppResources.Format("FolderChatsCountFmt", "{0} chats", count);
            }
            if (!(fb is DialogFilter f)) return string.Empty;

            var parts = new List<string>();
            if (f.flags.HasFlag(DialogFilter.Flags.contacts)) parts.Add(AppResources.Get("FolderIncludeContacts", "Contacts"));
            if (f.flags.HasFlag(DialogFilter.Flags.non_contacts)) parts.Add(AppResources.Get("FolderIncludeNonContacts", "Non-contacts"));
            if (f.flags.HasFlag(DialogFilter.Flags.groups)) parts.Add(AppResources.Get("FolderIncludeGroups", "Groups"));
            if (f.flags.HasFlag(DialogFilter.Flags.broadcasts)) parts.Add(AppResources.Get("FolderIncludeChannels", "Channels"));
            if (f.flags.HasFlag(DialogFilter.Flags.bots)) parts.Add(AppResources.Get("FolderIncludeBots", "Bots"));
            if (f.flags.HasFlag(DialogFilter.Flags.exclude_read)) parts.Add(AppResources.Get("FolderPresetUnread", "Unread"));
            int peerCount = (f.pinned_peers?.Length ?? 0) + (f.include_peers?.Length ?? 0);
            if (peerCount > 0) parts.Add(AppResources.Format("FolderChatsCountFmt", "{0} chats", peerCount));
            return string.Join(" · ", parts);
        }

        private async void CreateFolderButton_Click(object sender, RoutedEventArgs e)
        {
            await ShowFolderEditorDialogAsync(null);
        }

        private async Task ShowFolderEditorDialogAsync(DialogFilter existing)
        {
            var svc = TelegramAppService.Instance;
            var nameBox = new TextBox
            {
                Header = AppResources.Get("FolderNameLabel", "Folder name"),
                PlaceholderText = AppResources.Get("FolderNamePlaceholder", "Work, News, Friends..."),
                MaxLength = 12,
                Text = existing?.title?.text ?? string.Empty,
                Margin = new Thickness(0, 0, 0, 10)
            };

            var cbContacts = new CheckBox { Content = AppResources.Get("FolderIncludeContacts", "Contacts"), IsChecked = existing?.flags.HasFlag(DialogFilter.Flags.contacts) ?? false };
            var cbNonContacts = new CheckBox { Content = AppResources.Get("FolderIncludeNonContacts", "Non-contacts"), IsChecked = existing?.flags.HasFlag(DialogFilter.Flags.non_contacts) ?? false };
            var cbGroups = new CheckBox { Content = AppResources.Get("FolderIncludeGroups", "Groups"), IsChecked = existing?.flags.HasFlag(DialogFilter.Flags.groups) ?? false };
            var cbChannels = new CheckBox { Content = AppResources.Get("FolderIncludeChannels", "Channels"), IsChecked = existing?.flags.HasFlag(DialogFilter.Flags.broadcasts) ?? false };
            var cbBots = new CheckBox { Content = AppResources.Get("FolderIncludeBots", "Bots"), IsChecked = existing?.flags.HasFlag(DialogFilter.Flags.bots) ?? false };
            var cbExMuted = new CheckBox { Content = AppResources.Get("FolderExcludeMuted", "Exclude muted"), IsChecked = existing?.flags.HasFlag(DialogFilter.Flags.exclude_muted) ?? false };
            var cbExRead = new CheckBox { Content = AppResources.Get("FolderExcludeRead", "Exclude read"), IsChecked = existing?.flags.HasFlag(DialogFilter.Flags.exclude_read) ?? false };
            var cbExArchived = new CheckBox { Content = AppResources.Get("FolderExcludeArchived", "Exclude archived"), IsChecked = existing?.flags.HasFlag(DialogFilter.Flags.exclude_archived) ?? true };

            var panel = new StackPanel();
            panel.Children.Add(nameBox);
            panel.Children.Add(cbContacts);
            panel.Children.Add(cbNonContacts);
            panel.Children.Add(cbGroups);
            panel.Children.Add(cbChannels);
            panel.Children.Add(cbBots);
            panel.Children.Add(new Border { Height = 1, Background = PeerUiHelper.GetThemeBrush("AppDividerBrush", Color.FromArgb(40, 128, 128, 128)), Margin = new Thickness(0, 6, 0, 6) });
            panel.Children.Add(cbExMuted);
            panel.Children.Add(cbExRead);
            panel.Children.Add(cbExArchived);

            var dlg = new ContentDialog
            {
                Title = existing == null
                    ? AppResources.Get("CreateFolderBtn", "Create new folder")
                    : AppResources.Get("EditFolderTitle", "Edit folder"),
                Content = new ScrollViewer { Content = panel, MaxHeight = 360 },
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;

            var name = (nameBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name)) return;

            DialogFilter.Flags flags = 0;
            if (cbContacts.IsChecked == true) flags |= DialogFilter.Flags.contacts;
            if (cbNonContacts.IsChecked == true) flags |= DialogFilter.Flags.non_contacts;
            if (cbGroups.IsChecked == true) flags |= DialogFilter.Flags.groups;
            if (cbChannels.IsChecked == true) flags |= DialogFilter.Flags.broadcasts;
            if (cbBots.IsChecked == true) flags |= DialogFilter.Flags.bots;
            if (cbExMuted.IsChecked == true) flags |= DialogFilter.Flags.exclude_muted;
            if (cbExRead.IsChecked == true) flags |= DialogFilter.Flags.exclude_read;
            if (cbExArchived.IsChecked == true) flags |= DialogFilter.Flags.exclude_archived;

            bool hasAnyIncludeFlag = (flags & (DialogFilter.Flags.contacts | DialogFilter.Flags.non_contacts | DialogFilter.Flags.groups | DialogFilter.Flags.broadcasts | DialogFilter.Flags.bots)) != 0;
            bool hasExistingPeers = (existing?.include_peers?.Length ?? 0) > 0 || (existing?.pinned_peers?.Length ?? 0) > 0;
            if (!hasAnyIncludeFlag && !hasExistingPeers)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog
                {
                    Title = AppResources.Get("ChatFoldersCategory", "Chat Folders"),
                    Content = AppResources.Get("FolderEmptyRuleError", "Select at least one chat type for this folder."),
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                });
                return;
            }

            try
            {
                await svc.CreateOrUpdateDialogFilterAsync(existing?.id ?? 0, name, flags);
                RefreshFoldersListUi();
                RefreshHubSummaries(svc);
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog
                {
                    Title = AppResources.Get("ErrorTitle", "Error"),
                    Content = ex.Message,
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                });
            }
        }

        private async void PresetUnreadButton_Click(object sender, RoutedEventArgs e)
        {
            PresetUnreadButton.IsEnabled = false;
            try
            {
                var svc = TelegramAppService.Instance;
                var name = AppResources.Get("FolderPresetUnread", "Unread");
                var flags = DialogFilter.Flags.contacts | DialogFilter.Flags.non_contacts | DialogFilter.Flags.groups | DialogFilter.Flags.broadcasts | DialogFilter.Flags.bots | DialogFilter.Flags.exclude_read | DialogFilter.Flags.exclude_archived;
                await svc.CreateOrUpdateDialogFilterAsync(0, name, flags);
                RefreshFoldersListUi();
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
            finally
            {
                RefreshFoldersListUi();
            }
        }

        private async void PresetPersonalButton_Click(object sender, RoutedEventArgs e)
        {
            PresetPersonalButton.IsEnabled = false;
            try
            {
                var svc = TelegramAppService.Instance;
                var name = AppResources.Get("FolderPresetPersonal", "Personal");
                var flags = DialogFilter.Flags.contacts | DialogFilter.Flags.non_contacts | DialogFilter.Flags.exclude_archived;
                await svc.CreateOrUpdateDialogFilterAsync(0, name, flags);
                RefreshFoldersListUi();
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
            finally
            {
                RefreshFoldersListUi();
            }
        }

        private async void LoadPrivacyAndNotificationSettingsAsync()
        {
            _privacyLoading = true;
            try
            {
                var svc = TelegramAppService.Instance;
                var pairs = new (ComboBox box, InputPrivacyKey key)[]
                {
                    (PhonePrivacyComboBox, InputPrivacyKey.PhoneNumber),
                    (LastSeenComboBox, InputPrivacyKey.StatusTimestamp),
                    (ProfilePhotoComboBox, InputPrivacyKey.ProfilePhoto),
                    (ForwardsPrivacyComboBox, InputPrivacyKey.Forwards),
                    (CallsPrivacyComboBox, InputPrivacyKey.PhoneCall),
                    (InvitesPrivacyComboBox, InputPrivacyKey.ChatInvite)
                };

                foreach (var p in pairs)
                {
                    try
                    {
                        var mode = await svc.GetPrivacyModeAsync(p.key);
                        SelectComboByTag(p.box, mode);
                    }
                    catch { }
                }

                try { ArchiveMuteUnknownSwitch.IsOn = await svc.GetGlobalArchiveAndMuteAsync(); } catch { }

                if (svc.IsCurrentUserPremium)
                {
                    try
                    {
                        var gp = await svc.GetGlobalPrivacyFlagsAsync();
                        HideReadTimeSwitch.IsOn = gp.HasFlag(GlobalPrivacySettings.Flags.hide_read_marks);
                        RequirePremiumMsgSwitch.IsOn = gp.HasFlag(GlobalPrivacySettings.Flags.new_noncontact_peers_require_premium);
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                _privacyLoading = false;
            }
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            if (combo == null) return;
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Tag as string ?? string.Empty, tag ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
        }

        private void ProfileAvatar_Tapped(object sender, TappedRoutedEventArgs e)
        {
            ChangeAvatarButton_Click(sender, e);
        }

        private async void ChangeAvatarButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.Thumbnail,
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary
                };
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".png");

                svc.IsPickerOpen = true;
                var file = await picker.PickSingleFileAsync();
                await Task.Delay(80);
                if (file == null) return;

                ChangeAvatarButton.IsEnabled = false;
                using (var stream = await file.OpenStreamForReadAsync())
                {
                    await svc.UploadMyProfilePhotoAsync(stream, file.Name);
                }
                RefreshProfileHeaderUi(svc);
                await RefreshMyAvatarImageAsync(svc.CurrentUser);
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
            finally
            {
                svc.IsPickerOpen = false;
                ChangeAvatarButton.IsEnabled = true;
            }
        }

        private async void EditNameButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            var me = svc.CurrentUser;
            var firstBox = new TextBox { Header = AppResources.Get("FirstNameLabel", "First name"), Text = me?.first_name ?? string.Empty, Margin = new Thickness(0, 0, 0, 10) };
            var lastBox = new TextBox { Header = AppResources.Get("LastNameLabel", "Last name"), Text = me?.last_name ?? string.Empty };
            var panel = new StackPanel();
            panel.Children.Add(firstBox);
            panel.Children.Add(lastBox);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("EditName", "Edit name"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;

            var fn = (firstBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(fn)) return;
            try
            {
                await svc.UpdateProfileNameAsync(fn, lastBox.Text);
                RefreshProfileHeaderUi(svc);
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
        }

        private async void EditUsernameButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            var me = svc.CurrentUser;
            var box = new TextBox
            {
                Header = AppResources.Get("Username", "Username"),
                PlaceholderText = "username",
                Text = me?.MainUsername ?? string.Empty
            };

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("Username", "Username"),
                Content = box,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;

            try
            {
                await svc.UpdateUsernameAsync(box.Text);
                RefreshProfileHeaderUi(svc);
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("Username", "Username"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
        }

        private async void ShareMyQrButton_Click(object sender, RoutedEventArgs e)
        {
            var me = TelegramAppService.Instance.CurrentUser;
            var uname = me?.MainUsername;
            if (string.IsNullOrWhiteSpace(uname))
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog
                {
                    Title = AppResources.Get("QrCodeBtn", "QR Code"),
                    Content = AppResources.Get("QrNoUsernamePrompt", "Set a username first to share your profile QR code."),
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                });
                return;
            }

            await QrCardHelper.ShowQrCardDialogAsync(
                PeerUiHelper.GetTitle(me, 0),
                "@" + uname,
                "https://t.me/" + uname,
                "telegram_" + uname);
        }

        private async void RefreshCacheStatsAsync()
        {
            var (count, bytes) = await TelegramAppService.Instance.GetMediaCacheStatsAsync();
            var label = count > 0
                ? AppResources.Format("CachedFilesFmt", "{0} cached files · {1}", count, PeerUiHelper.FormatFileSize(bytes))
                : AppResources.Get("MediaCacheEmpty", "Media cache is empty");
            CacheStatsText.Text = label;
            HubDataSubText.Text = label;
        }

        private async void SaveBioButton_Click(object sender, RoutedEventArgs e)
        {
            SaveBioButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.UpdateBioAsync(BioTextBox.Text);
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("Bio", "Bio"), Content = AppResources.Get("BioUpdated", "Bio updated."), PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
            finally
            {
                SaveBioButton.IsEnabled = true;
            }
        }

        private void RefreshBirthdayUi()
        {
            if (_myBirthday == null || _myBirthday.day <= 0 || _myBirthday.month <= 0 || _myBirthday.month > 12)
            {
                BirthdaySubText.Text = AppResources.Get("BirthdayNotSet", "Not set");
                return;
            }
            var culture = AppResources.GetCurrentCulture();
            string monthName;
            try
            {
                string m = culture.DateTimeFormat.GetMonthName(_myBirthday.month);
                monthName = string.IsNullOrEmpty(m) ? _myBirthday.month.ToString(CultureInfo.InvariantCulture) : m;
            }
            catch { monthName = _myBirthday.month.ToString(CultureInfo.InvariantCulture); }
            BirthdaySubText.Text = (_myBirthday.flags.HasFlag(Birthday.Flags.has_year) && _myBirthday.year > 1900)
                ? string.Format(culture, "{0} {1} {2}", _myBirthday.day, monthName, _myBirthday.year)
                : string.Format(culture, "{0} {1}", _myBirthday.day, monthName);
        }

        private async void EditBirthdayButton_Click(object sender, RoutedEventArgs e)
        {
            var grid = new Grid { Margin = new Thickness(0, 4, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });

            var dayBox = new TextBox
            {
                Header = AppResources.Get("BirthdayDayLabel", "Day"),
                PlaceholderText = "15",
                MaxLength = 2,
                InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } },
                Text = (_myBirthday != null && _myBirthday.day > 0) ? _myBirthday.day.ToString(CultureInfo.InvariantCulture) : string.Empty
            };
            Grid.SetColumn(dayBox, 0);

            var monthBox = new TextBox
            {
                Header = AppResources.Get("BirthdayMonthLabel", "Month"),
                PlaceholderText = "05",
                MaxLength = 2,
                InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } },
                Text = (_myBirthday != null && _myBirthday.month > 0) ? _myBirthday.month.ToString(CultureInfo.InvariantCulture) : string.Empty
            };
            Grid.SetColumn(monthBox, 2);

            var yearBox = new TextBox
            {
                Header = AppResources.Get("BirthdayYearLabel", "Year"),
                PlaceholderText = "1998",
                MaxLength = 4,
                InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } },
                Text = (_myBirthday != null && _myBirthday.flags.HasFlag(Birthday.Flags.has_year) && _myBirthday.year > 0) ? _myBirthday.year.ToString(CultureInfo.InvariantCulture) : string.Empty
            };
            Grid.SetColumn(yearBox, 4);

            grid.Children.Add(dayBox);
            grid.Children.Add(monthBox);
            grid.Children.Add(yearBox);

            var wrap = new StackPanel();
            wrap.Children.Add(grid);
            bool clearRequested = false;
            ContentDialog dlg = null;
            if (_myBirthday != null && _myBirthday.day > 0)
            {
                var clrBtn = new Button
                {
                    Content = AppResources.Get("ClearBirthdayBtn", "Удалить дату рождения"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                clrBtn.Click += (s, a) =>
                {
                    clearRequested = true;
                    try { dlg?.Hide(); } catch { }
                };
                wrap.Children.Add(clrBtn);
            }

            dlg = new ContentDialog
            {
                Title = AppResources.Get("BirthdayLabel", "Birthday"),
                Content = wrap,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            var result = await UiDialogHelper.ShowSafeAsync(dlg);
            if (clearRequested)
            {
                try
                {
                    await TelegramAppService.Instance.UpdateBirthdayAsync(null);
                    _myBirthday = null;
                    RefreshBirthdayUi();
                }
                catch { }
                return;
            }
            if (result != ContentDialogResult.Primary) return;

            if (!int.TryParse((dayBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int day) || day < 1 || day > 31
                || !int.TryParse((monthBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int month) || month < 1 || month > 12)
            {
                return;
            }
            var bd = new Birthday { day = day, month = month };
            if (int.TryParse((yearBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int year) && year >= 1900 && year <= DateTime.UtcNow.Year)
            {
                bd.flags = Birthday.Flags.has_year;
                bd.year = year;
            }

            try
            {
                await TelegramAppService.Instance.UpdateBirthdayAsync(bd);
                _myBirthday = bd;
                RefreshBirthdayUi();
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
        }

        private void SavedMessagesShortcutButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (svc.CurrentUserId == 0) return;
            svc.SelectedPeer = new PeerUser { user_id = svc.CurrentUserId };
            svc.SelectedWith = svc.CurrentUser;
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(DialogDetailsView));
        }

        private async void RefreshDevicesSummaryAsync()
        {
            try
            {
                var svc = TelegramAppService.Instance;
                var auths = await svc.RefreshAuthorizationsAsync();
                if (auths == null || auths.Count == 0)
                    auths = svc.GetCachedAuthorizations();

                var unconfirmed = svc.GetUnconfirmedAuthorizations().Count;
                if (unconfirmed > 0)
                {
                    DevicesSummaryText.Text = unconfirmed == 1
                        ? AppResources.Get("PendingLoginsOne", "1 new login needs confirmation")
                        : AppResources.Format("PendingLoginsMany", "{0} new logins need confirmation", unconfirmed);
                    DevicesSummaryText.Foreground = PeerUiHelper.ErrorRedBrush;
                }
                else if (auths != null && auths.Count > 0)
                {
                    DevicesSummaryText.Text = auths.Count == 1
                        ? AppResources.Get("ConnectedDeviceOne", "1 connected device")
                        : AppResources.Format("ConnectedDevicesFmt", "{0} connected devices", auths.Count);
                    DevicesSummaryText.Foreground = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));
                }
            }
            catch { }
        }

        private async void PrivacyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || _privacyLoading) return;
            var combo = sender as ComboBox;
            var keyTag = combo?.Tag as string;
            var modeTag = (combo?.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrEmpty(keyTag) || string.IsNullOrEmpty(modeTag)) return;

            if (!Enum.TryParse(keyTag, out InputPrivacyKey key)) return;
            try
            {
                await TelegramAppService.Instance.SetPrivacyModeAsync(key, modeTag);
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("PrivacyTitle", "Privacy"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
        }

        private async void ArchiveMuteUnknownSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing || _privacyLoading) return;
            try
            {
                await TelegramAppService.Instance.SetGlobalArchiveAndMuteAsync(ArchiveMuteUnknownSwitch.IsOn);
            }
            catch { }
        }

        private async void ResetNotificationsButton_Click(object sender, RoutedEventArgs e)
        {
            var confirm = new ContentDialog
            {
                Title = AppResources.Get("ResetAllNotifications", "Reset all notifications"),
                Content = AppResources.Get("ResetNotificationsConfirm", "Reset all custom chat and channel notification exceptions to defaults?"),
                PrimaryButtonText = AppResources.Get("Ok", "OK"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(confirm) != ContentDialogResult.Primary) return;

            ResetNotificationsButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.ResetAllNotificationsAsync();
            }
            catch { }
            finally
            {
                ResetNotificationsButton.IsEnabled = true;
            }
        }

        private async void StickersManagerButton_Click(object sender, RoutedEventArgs e)
        {
            StickersManagerButton.IsEnabled = false;
            try
            {
                var svc = TelegramAppService.Instance;
                var sets = await svc.GetInstalledStickerSetsAsync();
                var panel = new StackPanel();
                bool openFeatured = false;
                ContentDialog dlg = null;

                var featuredBtn = new Button
                {
                    Content = AppResources.Get("FeaturedStickersLabel", "Популярные стикеры"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 0, 0, 12)
                };
                featuredBtn.Click += (s, a) =>
                {
                    openFeatured = true;
                    try { dlg?.Hide(); } catch { }
                };
                panel.Children.Add(featuredBtn);

                if (sets == null || sets.Length == 0)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = AppResources.Get("NoStickerPacks", "Наборы стикеров пока не добавлены."),
                        Opacity = 0.7,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                else
                {
                    foreach (var st in sets)
                    {
                        if (st == null) continue;
                        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                        var titleTb = new TextBlock { Text = st.title ?? st.short_name ?? "Stickers", FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                        Grid.SetColumn(titleTb, 0);

                        var captured = st;
                        var rmBtn = new Button { Content = AppResources.Get("Delete", "Удалить"), Padding = new Thickness(10, 4, 10, 4) };
                        rmBtn.Click += async (s, a) =>
                        {
                            rmBtn.IsEnabled = false;
                            try
                            {
                                await svc.RemoveStickerSetAsync(captured);
                                rmBtn.Content = AppResources.Get("RemovedLabel", "Удалён");
                            }
                            catch
                            {
                                rmBtn.IsEnabled = true;
                            }
                        };
                        Grid.SetColumn(rmBtn, 1);

                        row.Children.Add(titleTb);
                        row.Children.Add(rmBtn);
                        panel.Children.Add(row);
                    }
                }

                dlg = new ContentDialog
                {
                    Title = AppResources.Get("ManageStickersLabel", "Стикеры"),
                    Content = new ScrollViewer { Content = panel, MaxHeight = 320 },
                    PrimaryButtonText = AppResources.Get("Close", "Закрыть")
                };
                await UiDialogHelper.ShowSafeAsync(dlg);
                if (openFeatured)
                {
                    await UiDialogHelper.ShowFeaturedStickersDialogAsync();
                }
            }
            finally
            {
                StickersManagerButton.IsEnabled = true;
            }
        }

        private async void SettingsAddContactButton_Click(object sender, RoutedEventArgs e)
        {
            var phoneBox = new TextBox { Header = AppResources.Get("PhoneNumber", "Phone number"), PlaceholderText = "+...", InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.TelephoneNumber) } }, Margin = new Thickness(0, 0, 0, 8) };
            var firstBox = new TextBox { Header = AppResources.Get("FirstName", "First name"), Margin = new Thickness(0, 0, 0, 8) };
            var lastBox = new TextBox { Header = AppResources.Get("LastName", "Last name") };
            var stack = new StackPanel();
            stack.Children.Add(phoneBox);
            stack.Children.Add(firstBox);
            stack.Children.Add(lastBox);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("AddContactAction", "Add Contact"),
                Content = stack,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;
            if (string.IsNullOrWhiteSpace(phoneBox.Text) || string.IsNullOrWhiteSpace(firstBox.Text)) return;

            try
            {
                var imported = await TelegramAppService.Instance.ImportPhoneContactAsync(phoneBox.Text, firstBox.Text, lastBox.Text);
                if (imported == null)
                {
                    await UiDialogHelper.ShowSafeAsync(new ContentDialog
                    {
                        Title = AppResources.Get("AddContactAction", "Add Contact"),
                        Content = AppResources.Get("ContactNotRegistered", "This user is not registered on Telegram or could not be found."),
                        PrimaryButtonText = AppResources.Get("Ok", "OK")
                    });
                }
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
        }

        private async void BlockedUsersButton_Click(object sender, RoutedEventArgs e)
        {
            BlockedUsersButton.IsEnabled = false;
            try
            {
                var svc = TelegramAppService.Instance;
                var blocked = await svc.GetBlockedPeersAsync();
                if (blocked == null || blocked.Count == 0)
                {
                    await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("BlockedUsers", "Blocked users"), Content = AppResources.Get("NoBlockedUsers", "No blocked users."), PrimaryButtonText = AppResources.Get("Ok", "OK") });
                    return;
                }

                var panel = new StackPanel();
                foreach (var pb in blocked)
                {
                    if (pb?.peer_id == null) continue;
                    var pObj = svc.GetPeerObject(pb.peer_id);
                    var title = pObj != null ? PeerUiHelper.GetTitle(pObj, svc.CurrentUserId) : AppResources.Get("DeletedOrHiddenUser", "Контакт");

                    var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var nameTb = new TextBlock { Text = title, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(nameTb, 0);

                    var btn = new Button { Content = AppResources.Get("Unblock", "Unblock"), Padding = new Thickness(10, 4, 10, 4) };
                    var capturedPeer = pb.peer_id;
                    btn.Click += async (s, a) =>
                    {
                        btn.IsEnabled = false;
                        try
                        {
                            await svc.UnblockPeerAsync(capturedPeer);
                            btn.Content = AppResources.Get("Unblocked", "Unblocked");
                        }
                        catch
                        {
                            btn.IsEnabled = true;
                        }
                    };
                    Grid.SetColumn(btn, 1);

                    row.Children.Add(nameTb);
                    row.Children.Add(btn);
                    panel.Children.Add(row);
                }

                await UiDialogHelper.ShowSafeAsync(new ContentDialog
                {
                    Title = AppResources.Get("BlockedUsers", "Blocked users"),
                    Content = new ScrollViewer { Content = panel, MaxHeight = 320 },
                    PrimaryButtonText = AppResources.Get("Close", "Close")
                });
            }
            catch (Exception ex)
            {
                await UiDialogHelper.ShowSafeAsync(new ContentDialog { Title = AppResources.Get("BlockedUsers", "Blocked users"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") });
            }
            finally
            {
                BlockedUsersButton.IsEnabled = true;
            }
        }

        private async void ReconnectNowButton_Click(object sender, RoutedEventArgs e)
        {
            ReconnectNowButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.ForceRefreshAsync();
                TransportStatusText.Text = TelegramAppService.Instance.GetTransportInfo();
            }
            finally
            {
                ReconnectNowButton.IsEnabled = true;
            }
        }

        private async void ApplyProxyButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (_applyProxyAction != null)
            {
                ApplyProxyButton.IsEnabled = false;
                try
                {
                    await _applyProxyAction();
                }
                finally
                {
                    ApplyProxyButton.IsEnabled = true;
                }
            }
            TransportStatusText.Text = svc.GetTransportInfo();
            await UiDialogHelper.ShowSafeAsync(new ContentDialog
            {
                Title = AppResources.Get("ProxyTitle", "Proxy"),
                Content = AppResources.Get("ProxyApplied", "Proxy settings applied."),
                PrimaryButtonText = AppResources.Get("Ok", "OK")
            });
        }

        private void ShowTranslateOptionSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.TranslateMessagesEnabled = ShowTranslateOptionSwitch.IsOn;
        }

        private async void ClearCacheButton_Click(object sender, RoutedEventArgs e)
        {
            ClearCacheButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.ClearMediaCacheAsync();
                RefreshCacheStatsAsync();
            }
            finally
            {
                ClearCacheButton.IsEnabled = true;
            }
        }

        private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var tag = (ThemeComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "System";
            TelegramAppService.Instance.AppThemePreference = tag;
            if (Window.Current.Content is FrameworkElement root)
            {
                if (string.Equals(tag, "Dark", StringComparison.OrdinalIgnoreCase))
                    root.RequestedTheme = ElementTheme.Dark;
                else if (string.Equals(tag, "Light", StringComparison.OrdinalIgnoreCase))
                    root.RequestedTheme = ElementTheme.Light;
                else
                    root.RequestedTheme = ElementTheme.Default;
            }
        }

        private void NotificationsSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.NotificationsEnabled = NotificationsSwitch.IsOn;
            if (NotificationsSwitch.IsOn)
                _ = App.RegisterBackgroundTasksAsync(forceReregister: true);
        }

        private void SoundsSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.SoundsEnabled = SoundsSwitch.IsOn;
        }

        private void InAppSoundsSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.InAppSoundsEnabled = InAppSoundsSwitch.IsOn;
        }

        private void VibrationSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            var svc = TelegramAppService.Instance;
            svc.VibrationEnabled = VibrationSwitch.IsOn;
            if (VibrationSwitch.IsOn)
                svc.VibrateNotification(180, ignoreCooldown: true);
        }

        private void TestNotificationButton_Click(object sender, RoutedEventArgs e)
        {
            TelegramAppService.Instance.SendTestNotification();
        }

        private void NotificationSoundComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var tag = (NotificationSoundComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrEmpty(tag)) return;
            var svc = TelegramAppService.Instance;
            svc.NotificationSoundFile = tag;
            svc.PlaySoundPreview(tag);
        }

        private void AutoPlayGifsSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.AutoPlayGifs = AutoPlayGifsSwitch.IsOn;
        }

        private void OpenStorageManagerButton_Click(object sender, RoutedEventArgs e)
        {
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(StorageView));
        }

        private async void HideReadTimeSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing || _privacyLoading) return;
            try
            {
                await TelegramAppService.Instance.SetGlobalPrivacyFlagAsync(
                    GlobalPrivacySettings.Flags.hide_read_marks, HideReadTimeSwitch.IsOn);
            }
            catch { }
        }

        private async void RequirePremiumMsgSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing || _privacyLoading) return;
            try
            {
                await TelegramAppService.Instance.SetGlobalPrivacyFlagAsync(
                    GlobalPrivacySettings.Flags.new_noncontact_peers_require_premium, RequirePremiumMsgSwitch.IsOn);
            }
            catch { }
        }

        private async void EmojiStatusButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (!svc.IsCurrentUserPremium) return;
            EmojiStatusButton.IsEnabled = false;
            try
            {
                var suggested = await svc.GetSuggestedEmojiStatusesAsync();
                var currentId = svc.GetMyEmojiStatusDocId();

                var dlg = new ContentDialog
                {
                    Title = AppResources.Get("EmojiStatusLabel", "Emoji Status"),
                    PrimaryButtonText = AppResources.Get("ClearEmojiStatus", "Clear status"),
                    SecondaryButtonText = AppResources.Get("Close", "Close")
                };

                if (suggested == null || suggested.Count == 0)
                {
                    dlg.Content = new TextBlock
                    {
                        Text = AppResources.Get("EmojiStatusNone", "No status"),
                        TextWrapping = TextWrapping.Wrap
                    };
                }
                else
                {
                    var panel = new StackPanel();
                    Grid rowGrid = null;
                    int col = 0;
                    var accent = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 25, 137, 205));
                    var subtle = PeerUiHelper.GetThemeBrush("AppDividerBrush", Color.FromArgb(255, 120, 120, 120));

                    foreach (var item in suggested)
                    {
                        if (rowGrid == null || col >= 4)
                        {
                            rowGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                            for (int c = 0; c < 4; c++)
                                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                            panel.Children.Add(rowGrid);
                            col = 0;
                        }

                        var capturedId = item.docId;
                        bool isCurrent = currentId.HasValue && currentId.Value == capturedId;
                        object tileContent = item.thumb != null
                            ? (object)new Image { Source = item.thumb, Width = 34, Height = 34, Stretch = Stretch.Uniform }
                            : new TextBlock
                            {
                                Text = string.IsNullOrEmpty(item.alt) ? "★" : item.alt,
                                FontSize = 22,
                                HorizontalAlignment = HorizontalAlignment.Center,
                                VerticalAlignment = VerticalAlignment.Center
                            };

                        var tileBtn = new Button
                        {
                            Content = tileContent,
                            Height = 52,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            Margin = new Thickness(3, 0, 3, 0),
                            Padding = new Thickness(4),
                            Background = new SolidColorBrush(Colors.Transparent),
                            BorderBrush = isCurrent ? accent : subtle,
                            BorderThickness = new Thickness(isCurrent ? 2 : 1)
                        };
                        tileBtn.Click += async (s, a) =>
                        {
                            tileBtn.IsEnabled = false;
                            try
                            {
                                await svc.SetMyEmojiStatusAsync(capturedId);
                                UpdateEmojiStatusSummary(svc);
                                dlg.Hide();
                            }
                            catch
                            {
                                tileBtn.IsEnabled = true;
                            }
                        };
                        Grid.SetColumn(tileBtn, col);
                        rowGrid.Children.Add(tileBtn);
                        col++;
                    }

                    dlg.Content = new ScrollViewer { Content = panel, MaxHeight = 320 };
                }

                if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
                {
                    await svc.SetMyEmojiStatusAsync(null);
                    UpdateEmojiStatusSummary(svc);
                }
            }
            catch { }
            finally
            {
                EmojiStatusButton.IsEnabled = true;
            }
        }

        private void PreviewSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.ShowNotificationPreview = PreviewSwitch.IsOn;
        }

        private void SendByEnterSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.SendByEnter = SendByEnterSwitch.IsOn;
        }

        private void SmartRepliesSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.SmartRepliesEnabled = SmartRepliesSwitch.IsOn;
        }

        private void AiAssistantEnabledSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.AiAssistantEnabled = AiAssistantEnabledSwitch.IsOn;
        }

        private void VoiceDictationEnabledSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.VoiceDictationEnabled = VoiceDictationEnabledSwitch.IsOn;
        }

        private void VoiceDictationLangComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var tag = (VoiceDictationLangComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (!string.IsNullOrWhiteSpace(tag))
                TelegramAppService.Instance.VoiceDictationLanguage = tag;
        }

        private void WakeScreenOnPushSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.WakeScreenOnPush = WakeScreenOnPushSwitch.IsOn;
        }

        private void KeepAliveBgSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.KeepAliveExtendedSession = KeepAliveBgSwitch.IsOn;
        }

        private void PowerSavingAnimationsSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            bool pause = PowerSavingAnimationsSwitch.IsOn;
            TelegramAppService.Instance.PowerSavingAnimations = pause;
            if (pause)
                Controls.AnimatedStickerControl.PauseAll();
            else
                Controls.AnimatedStickerControl.ResumeAll();
        }

        private void ResumeWhereLeftOffSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.ResumeWhereLeftOff = ResumeWhereLeftOffSwitch.IsOn;
        }

        private void ConfirmStickersSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.ConfirmStickerSend = ConfirmStickersSwitch.IsOn;
        }

        private void DoubleTapReactionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var tag = (DoubleTapReactionComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            TelegramAppService.Instance.DoubleTapReactionEmoji = string.IsNullOrWhiteSpace(tag) ? "❤️" : tag.Trim();
        }

        private async void QuickRepliesManageButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            var box = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 140,
                MaxHeight = 260,
                Text = string.Join("\n", svc.GetQuickReplyTemplates()),
                PlaceholderText = AppResources.Get("QuickRepliesHint", "One quick reply phrase per line")
            };
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("QuickRepliesMenu", "Quick reply templates"),
                Content = box,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                var lines = (box.Text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                svc.SaveQuickReplyTemplates(lines);
            }
        }

        private async void AiSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            await AiAssistantHelper.ShowAiSettingsDialogAsync();
        }

        private void WarnWeakNetworkSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.WarnWeakNetworkEnabled = WarnWeakNetworkSwitch.IsOn;
            NetworkQualityMonitor.Instance.RefreshNow();
        }

        private void VoiceWarnWeakNetworkSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.VoiceWarnWeakNetworkEnabled = VoiceWarnWeakNetworkSwitch.IsOn;
        }

        private void AutoDataSaverCellularSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.AutoDataSaverCellular = AutoDataSaverCellularSwitch.IsOn;
        }

        private void AutoDownloadPhotosSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.AutoDownloadPhotos = AutoDownloadPhotosSwitch.IsOn;
        }

        private void AutoDownloadVoiceSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.AutoDownloadVoice = AutoDownloadVoiceSwitch.IsOn;
        }

        private void SaveToGallerySwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.SavePhotosToGallery = SaveToGallerySwitch.IsOn;
        }

        private void ContactSortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var tag = (ContactSortComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            TelegramAppService.Instance.ContactSortByOnline = string.Equals(tag, "Online", StringComparison.OrdinalIgnoreCase);
        }

        private void FontSizeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var tag = (FontSizeComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (double.TryParse(tag, NumberStyles.Any, CultureInfo.InvariantCulture, out double size))
                TelegramAppService.Instance.MessageFontSize = size;
        }

        private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var item = LanguageComboBox.SelectedItem as ComboBoxItem;
            var tag = item != null ? (item.Tag as string ?? string.Empty) : string.Empty;
            TelegramAppService.Instance.LanguageOverride = tag;
            try
            {
                ApplicationLanguages.PrimaryLanguageOverride = tag;
                AppResources.Reset();
                _lastLocEpoch = Loc.CurrentCultureEpoch;
                Loc.RefreshTree(this);
                _initializing = true;
                RefreshSoundOptionLabels();
                RefreshPasscodeUi(TelegramAppService.Instance);
                _initializing = false;
                HubAboutSubText.Text = AppResources.Format("VersionFormat", "Version {0}", "1.0.1.0");
                AboutVersionText.Text = AppResources.Format("VersionFormat", "Version {0}", "1.0.1.0");
                if (!string.IsNullOrEmpty(_activeCategory))
                    HeaderTitle.Text = GetCategoryHeaderTitle(_activeCategory).ToUpper();
                else
                    HeaderTitle.Text = AppResources.Get("Settings", "Settings").ToUpper();
                RefreshProfileHeaderUi(TelegramAppService.Instance);
                RefreshBirthdayUi();
                RefreshCacheStatsAsync();
                RefreshDevicesSummaryAsync();
                RefreshFoldersListUi();
                TransportStatusText.Text = TelegramAppService.Instance.GetTransportInfo();
            }
            catch { }
        }

        private void DevicesButton_Click(object sender, RoutedEventArgs e)
        {
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(DevicesView));
        }

        private async void LogOutButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("LogOut", "Log Out"),
                Content = AppResources.Get("LogOutConfirmation", "Are you sure you want to log out?"),
                PrimaryButtonText = AppResources.Get("LogOut", "Log Out"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                await TelegramAppService.Instance.LogOutAsync();
                if (TelegramAppService.Instance.IsAuthorized)
                    MetroAnimationHelper.NavigateTurnstile(Frame, typeof(ShellView), clearBackStack: true);
                else
                    MetroAnimationHelper.NavigateTurnstile(Frame, typeof(StartupView), clearBackStack: true);
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_openedDirectlyToSection && !string.IsNullOrEmpty(_activeCategory))
            {
                ShowHub(animateBack: true);
                return;
            }
            MetroAnimationHelper.GoBackTurnstile(Frame);
        }
    }
}
