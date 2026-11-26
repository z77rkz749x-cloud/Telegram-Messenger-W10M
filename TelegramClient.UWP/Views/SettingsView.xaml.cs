using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.Globalization;
using Windows.Storage.Pickers;
using Windows.UI;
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

        public SettingsView()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);

            _initializing = true;
            var svc = TelegramAppService.Instance;

            Loc.RefreshTree(this);
            AboutVersionText.Text = AppResources.Format("VersionFormat", "Version {0}", "3.9.2.0");
            RefreshProfileHeaderUi(svc);

            SelectComboByTag(ThemeComboBox, svc.AppThemePreference ?? "System");
            NotificationsSwitch.IsOn = svc.NotificationsEnabled;
            LiveTileSwitch.IsOn = svc.LiveTileEnabled;
            SoundsSwitch.IsOn = svc.SoundsEnabled;
            InAppSoundsSwitch.IsOn = svc.InAppSoundsEnabled;
            VibrationSwitch.IsOn = svc.VibrationEnabled;
            LiteModeSwitch.IsOn = svc.LiteModeEnabled;
            UpdateMemoryUsageText();
            RefreshSoundOptionLabels();
            SelectComboByTag(NotificationSoundComboBox, svc.NotificationSoundFile ?? "Default.wav");
            if (NotificationSoundComboBox.SelectedIndex < 0) NotificationSoundComboBox.SelectedIndex = 1;
            PreviewSwitch.IsOn = svc.ShowNotificationPreview;
            SendByEnterSwitch.IsOn = svc.SendByEnter;
            AutoDownloadPhotosSwitch.IsOn = svc.AutoDownloadPhotos;
            AutoDownloadVoiceSwitch.IsOn = svc.AutoDownloadVoice;
            SaveToGallerySwitch.IsOn = svc.SavePhotosToGallery;
            AutoPlayGifsSwitch.IsOn = svc.AutoPlayGifs;
            SelectComboByTag(ContactSortComboBox, svc.ContactSortByOnline ? "Online" : "Name");
            TransportStatusText.Text = svc.GetTransportInfo();

            int targetFont = (int)Math.Round(svc.MessageFontSize);
            SelectComboByTag(FontSizeComboBox, targetFont.ToString(CultureInfo.InvariantCulture));
            if (FontSizeComboBox.SelectedIndex < 0) FontSizeComboBox.SelectedIndex = 1;

            SelectComboByTag(LanguageComboBox, svc.LanguageOverride ?? string.Empty);
            if (LanguageComboBox.SelectedIndex < 0) LanguageComboBox.SelectedIndex = 0;

            MtProxyBox.Text = svc.MtProxyUrl ?? string.Empty;
            var s5 = svc.GetSocks5Config();
            Socks5Switch.IsOn = s5.enabled;
            ProxyHostBox.Text = s5.host ?? string.Empty;
            ProxyPortBox.Text = s5.port.ToString(CultureInfo.InvariantCulture);
            ProxyUserBox.Text = s5.username ?? string.Empty;
            ProxyPassBox.Password = s5.password ?? string.Empty;

            _initializing = false;

            RefreshCacheStatsAsync();
            RefreshDevicesSummaryAsync();
            LoadPrivacyAndNotificationSettingsAsync();

            var me = svc.CurrentUser;
            if (me != null)
            {
                try
                {
                    await RefreshMyAvatarImageAsync(me);
                    var fullMe = await svc.GetFullUserAsync(me);
                    if (fullMe?.full_user != null && !string.IsNullOrEmpty(fullMe.full_user.about))
                        BioTextBox.Text = fullMe.full_user.about;
                }
                catch { }
            }
        }

        private async System.Threading.Tasks.Task RefreshMyAvatarImageAsync(User me)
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
                    return;
                }
            }
            ProfileAvatarBrush.ImageSource = null;
            ProfileInitials.Visibility = Visibility.Visible;
        }

        private void RefreshProfileHeaderUi(TelegramAppService svc)
        {
            ProfileAvatarBrush.ImageSource = null;
            ProfileInitials.Visibility = Visibility.Visible;

            var me = svc.CurrentUser;
            if (me != null)
            {
                var displayName = PeerUiHelper.GetTitle(me, -1);
                ProfileNameText.Text = displayName;
                ProfileInitials.Text = PeerUiHelper.GetInitials(displayName);
                var sub = !string.IsNullOrEmpty(me.phone) ? ("+" + me.phone) : string.Empty;
                var uname = me.MainUsername;
                if (!string.IsNullOrEmpty(uname))
                    sub = string.IsNullOrEmpty(sub) ? ("@" + uname) : (sub + " • @" + uname);
                ProfileSubText.Text = sub;
            }
            else
            {
                ProfileNameText.Text = AppResources.Get("AccountDefault", "Account");
                ProfileInitials.Text = "T";
            }

            bool isPrem = svc.IsCurrentUserPremium;
            PremiumStarBadge.Visibility = isPrem ? Visibility.Visible : Visibility.Collapsed;
            PremiumSectionPanel.Visibility = isPrem ? Visibility.Visible : Visibility.Collapsed;
            PremiumDivider.Visibility = isPrem ? Visibility.Visible : Visibility.Collapsed;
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
                {
                    item.Content = AppResources.Get("SoundSystemDefault", "System default");
                }
                else if (string.Equals(tag, "Default.wav", StringComparison.OrdinalIgnoreCase))
                {
                    item.Content = AppResources.Get("SoundDefault", "Default · Telegram");
                }
                else if (tag.StartsWith("Sound", StringComparison.OrdinalIgnoreCase) && tag.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    var numStr = tag.Substring(5, tag.Length - 9);
                    if (int.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
                        item.Content = AppResources.Format("SoundOptionFmt", "Alert {0}", num);
                }
            }
        }

        private void UpdateMemoryUsageText()
        {
            try
            {
                var used = Windows.System.MemoryManager.AppMemoryUsage;
                var limit = Windows.System.MemoryManager.AppMemoryUsageLimit;
                MemoryUsageText.Text = AppResources.Format(
                    "MemoryUsageFmt",
                    "Memory usage: {0} / {1}",
                    PeerUiHelper.FormatFileSize((long)used),
                    PeerUiHelper.FormatFileSize((long)limit));
            }
            catch
            {
                MemoryUsageText.Text = string.Empty;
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
                try { ContactJoinedSwitch.IsOn = await svc.GetContactJoinedNotifyAsync(); } catch { }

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
                await System.Threading.Tasks.Task.Delay(80);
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
                var err = new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(err);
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
                var err = new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(err);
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
                var err = new ContentDialog { Title = AppResources.Get("Username", "Username"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(err);
            }
        }

        private async void RefreshCacheStatsAsync()
        {
            var (count, bytes) = await TelegramAppService.Instance.GetMediaCacheStatsAsync();
            CacheStatsText.Text = count > 0
                ? AppResources.Format("CachedFilesFmt", "{0} cached files · {1}", count, PeerUiHelper.FormatFileSize(bytes))
                : AppResources.Get("MediaCacheEmpty", "Media cache is empty");
        }

        private async void SaveBioButton_Click(object sender, RoutedEventArgs e)
        {
            SaveBioButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.UpdateBioAsync(BioTextBox.Text);
                var dlg = new ContentDialog { Title = AppResources.Get("Bio", "Bio"), Content = AppResources.Get("BioUpdated", "Bio updated."), PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            catch (Exception ex)
            {
                var dlg = new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            finally
            {
                SaveBioButton.IsEnabled = true;
            }
        }

        private void SavedMessagesShortcutButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (svc.CurrentUserId == 0) return;
            svc.SelectedPeer = new PeerUser { user_id = svc.CurrentUserId };
            svc.SelectedWith = svc.CurrentUser;
            Frame.Navigate(typeof(DialogDetailsView));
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
                var dlg = new ContentDialog { Title = AppResources.Get("PrivacyTitle", "Privacy"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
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

        private async void ContactJoinedSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing || _privacyLoading) return;
            try
            {
                await TelegramAppService.Instance.SetContactJoinedNotifyAsync(ContactJoinedSwitch.IsOn);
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
                if (sets == null || sets.Length == 0)
                {
                    await UiDialogHelper.ShowSafeAsync(new ContentDialog
                    {
                        Title = AppResources.Get("ManageStickersLabel", "Sticker packs"),
                        Content = AppResources.Get("NoStickerPacks", "No sticker packs installed."),
                        PrimaryButtonText = AppResources.Get("Ok", "OK")
                    });
                    return;
                }

                var panel = new StackPanel();
                foreach (var st in sets)
                {
                    if (st == null) continue;
                    var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var titleTb = new TextBlock { Text = st.title ?? st.short_name ?? "Stickers", FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                    Grid.SetColumn(titleTb, 0);

                    var captured = st;
                    var rmBtn = new Button { Content = AppResources.Get("Delete", "Delete"), Padding = new Thickness(10, 4, 10, 4) };
                    rmBtn.Click += async (s, a) =>
                    {
                        rmBtn.IsEnabled = false;
                        try
                        {
                            await svc.RemoveStickerSetAsync(captured);
                            rmBtn.Content = AppResources.Get("RemovedLabel", "Removed");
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

                await UiDialogHelper.ShowSafeAsync(new ContentDialog
                {
                    Title = AppResources.Get("ManageStickersLabel", "Sticker packs"),
                    Content = new ScrollViewer { Content = panel, MaxHeight = 320 },
                    PrimaryButtonText = AppResources.Get("Close", "Close")
                });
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
                    var emptyDlg = new ContentDialog { Title = AppResources.Get("BlockedUsers", "Blocked users"), Content = AppResources.Get("NoBlockedUsers", "No blocked users."), PrimaryButtonText = AppResources.Get("Ok", "OK") };
                    await UiDialogHelper.ShowSafeAsync(emptyDlg);
                    return;
                }

                var panel = new StackPanel();
                foreach (var pb in blocked)
                {
                    if (pb?.peer_id == null) continue;
                    var pObj = svc.GetPeerObject(pb.peer_id);
                    var title = pObj != null ? PeerUiHelper.GetTitle(pObj, svc.CurrentUserId) : ("Peer " + pb.peer_id.ID);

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
            svc.SetMtProxyUrl(MtProxyBox.Text);

            if (!int.TryParse(ProxyPortBox.Text, out int port) || port <= 0) port = 1080;
            svc.SetSocks5Proxy(Socks5Switch.IsOn, ProxyHostBox.Text, port, ProxyUserBox.Text, ProxyPassBox.Password);
            TransportStatusText.Text = svc.GetTransportInfo();
            await UiDialogHelper.ShowSafeAsync(new ContentDialog
            {
                Title = AppResources.Get("ProxyTitle", "Proxy"),
                Content = AppResources.Get("ProxyApplied", "Proxy settings applied."),
                PrimaryButtonText = AppResources.Get("Ok", "OK")
            });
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

        private void LiveTileSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.LiveTileEnabled = LiveTileSwitch.IsOn;
            if (LiveTileSwitch.IsOn)
                TelegramAppService.Instance.UpdateTileAndBadge();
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

        private void LiteModeSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.LiteModeEnabled = LiteModeSwitch.IsOn;
            UpdateMemoryUsageText();
        }

        private async void OptimizeNowButton_Click(object sender, RoutedEventArgs e)
        {
            OptimizeNowButton.IsEnabled = false;
            try
            {
                var (used, limit) = await TelegramAppService.Instance.OptimizePerformanceNowAsync();
                MemoryUsageText.Text = AppResources.Format(
                    "MemoryUsageFmt",
                    "Memory usage: {0} / {1}",
                    PeerUiHelper.FormatFileSize((long)used),
                    PeerUiHelper.FormatFileSize((long)limit));
                RefreshCacheStatsAsync();
            }
            catch { }
            finally
            {
                OptimizeNowButton.IsEnabled = true;
            }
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
            Frame.Navigate(typeof(StorageView));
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
                Loc.RefreshTree(this);
                _initializing = true;
                RefreshSoundOptionLabels();
                _initializing = false;
                AboutVersionText.Text = AppResources.Format("VersionFormat", "Version {0}", "3.9.2.0");
                RefreshProfileHeaderUi(TelegramAppService.Instance);
                UpdateMemoryUsageText();
                RefreshCacheStatsAsync();
                RefreshDevicesSummaryAsync();
                TransportStatusText.Text = TelegramAppService.Instance.GetTransportInfo();
            }
            catch { }
        }

        private void DevicesButton_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(DevicesView));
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
                Frame.Navigate(typeof(StartupView));
                Frame.BackStack.Clear();
                App.UpdateBackButtonVisibility(Frame);
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }
    }
}
