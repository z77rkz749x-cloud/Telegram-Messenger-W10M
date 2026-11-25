using System;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public sealed partial class PeerDetailsView : Page
    {
        private bool _suppressMuteEvent;

        public PeerDetailsView()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);

            var svc = TelegramAppService.Instance;
            var peer = svc.SelectedPeer;
            var with = svc.SelectedWith ?? svc.GetPeerObject(peer);
            var title = PeerUiHelper.GetTitle(with, svc.CurrentUserId);

            DisplayNameText.Text = title;
            AvatarInitials.Text = PeerUiHelper.GetInitials(title);
            AvatarEllipse.Fill = PeerUiHelper.GetAvatarBrush(peer != null ? peer.ID : 0);

            if (with is User u)
            {
                SubtitleText.Text = PeerUiHelper.FormatUserStatus(u);
                var uname = u.MainUsername;
                if (!string.IsNullOrEmpty(uname))
                {
                    UsernameText.Text = "@" + uname;
                    UsernameText.Visibility = Visibility.Visible;
                }
                if (!string.IsNullOrEmpty(u.phone))
                {
                    PhoneText.Text = "+" + u.phone;
                    PhoneText.Visibility = Visibility.Visible;
                }
            }
            else if (with is Channel ch)
            {
                SubtitleText.Text = ch.flags.HasFlag(Channel.Flags.megagroup) ? "Supergroup" : "Channel";
                var uname = ch.MainUsername;
                if (!string.IsNullOrEmpty(uname))
                {
                    UsernameText.Text = "@" + uname;
                    UsernameText.Visibility = Visibility.Visible;
                }
            }
            else if (with is Chat c)
            {
                SubtitleText.Text = c.participants_count > 0 ? c.participants_count + " members" : "Group";
            }

            if (peer != null)
            {
                var d = svc.GetDialog(peer);
                if (d != null && d.notify_settings != null)
                {
                    var ns = d.notify_settings;
                    bool muted = (ns.flags.HasFlag(PeerNotifySettings.Flags.has_silent) && ns.silent)
                        || (ns.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until) && ns.mute_until > DateTime.UtcNow);
                    _suppressMuteEvent = true;
                    MuteToggle.IsOn = muted;
                    _suppressMuteEvent = false;
                }
            }

            var photoId = PeerUiHelper.GetPhotoId(with);
            if (photoId != 0 && with != null)
            {
                var bmp = await svc.LoadProfilePhotoAsync(with, photoId);
                if (bmp != null)
                {
                    AvatarImageBrush.ImageSource = bmp;
                    AvatarInitials.Visibility = Visibility.Collapsed;
                }
            }
        }

        private async void MuteToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressMuteEvent || TelegramAppService.Instance.SelectedPeer == null) return;
            try
            {
                await TelegramAppService.Instance.SetMutePeerAsync(TelegramAppService.Instance.SelectedPeer, MuteToggle.IsOn);
            }
            catch (Exception ex)
            {
                Log.Write("PeerDetails MuteToggle error: " + ex);
            }
        }

        private void OpenChatButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }
    }
}
