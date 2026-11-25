using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using Telegram.Api.TL;
using Telegram.Logs;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Services;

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
            var with = svc.SelectedWith;
            var title = PeerUiHelper.GetTitle(with, svc.CurrentUserId);

            DisplayNameText.Text = title;
            AvatarInitials.Text = PeerUiHelper.GetInitials(title);
            AvatarEllipse.Fill = PeerUiHelper.GetAvatarBrush(peer != null ? peer.Id.Value : 0);

            if (with is TLUserBase u)
            {
                SubtitleText.Text = PeerUiHelper.FormatUserStatus(u);
                if (u is TLUser tu && !TLString.IsNullOrEmpty(tu.UserName))
                {
                    UsernameText.Text = "@" + tu.UserName;
                    UsernameText.Visibility = Visibility.Visible;
                }
                if (!TLString.IsNullOrEmpty(u.Phone))
                {
                    PhoneText.Text = "+" + u.Phone;
                    PhoneText.Visibility = Visibility.Visible;
                }
            }
            else if (with is TLChannel ch)
            {
                SubtitleText.Text = ch.IsMegaGroup ? "Supergroup" : "Channel";
                if (!TLString.IsNullOrEmpty(ch.UserName))
                {
                    UsernameText.Text = "@" + ch.UserName;
                    UsernameText.Visibility = Visibility.Visible;
                }
                if (!TLString.IsNullOrEmpty(ch.About))
                {
                    AboutText.Text = ch.About.ToString();
                    AboutText.Visibility = Visibility.Visible;
                }
            }
            else if (with is TLChat c)
            {
                SubtitleText.Text = c.ParticipantsCount != null ? c.ParticipantsCount.Value + " members" : "Group";
            }

            if (peer != null && svc.CacheService != null)
            {
                var d = svc.CacheService.GetDialog(peer);
                if (d != null && d.NotifySettings is TLPeerNotifySettings48 ns)
                {
                    _suppressMuteEvent = true;
                    MuteToggle.IsOn = ns.MuteUntil != null && ns.MuteUntil.Value > 0;
                    _suppressMuteEvent = false;
                }
            }

            var loc = PeerUiHelper.GetSmallPhoto(with);
            if (loc != null)
            {
                var bmp = await svc.LoadPhotoAsync(loc);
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
