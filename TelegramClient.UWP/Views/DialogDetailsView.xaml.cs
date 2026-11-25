using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public sealed partial class DialogDetailsView : Page
    {
        private readonly ObservableCollection<MessageItem> _messages = new ObservableCollection<MessageItem>();
        private Peer _peer;
        private IPeerInfo _with;
        private MessageItem _replyTarget;

        public DialogDetailsView()
        {
            InitializeComponent();
            MessagesListView.ItemsSource = _messages;
            MessageBoxInput.PlaceholderText = AppResources.Get("YourMessage", "Type your message");
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.UpdateBackButtonVisibility(Frame);
            App.ActivePageBackHandler = () =>
            {
                if (PhotoViewerOverlay.Visibility == Visibility.Visible)
                {
                    PhotoViewerOverlay.Visibility = Visibility.Collapsed;
                    return true;
                }
                return false;
            };

            var svc = TelegramAppService.Instance;
            _peer = svc.SelectedPeer;
            _with = svc.SelectedWith ?? svc.GetPeerObject(_peer);

            var inputPane = InputPane.GetForCurrentView();
            inputPane.Showing += InputPane_Showing;
            inputPane.Hiding += InputPane_Hiding;

            svc.MessageReceived += OnLiveMessageReceived;

            BindHeader();
            LoadCachedHistory();
            FetchRemoteHistoryAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            App.ActivePageBackHandler = null;
            var inputPane = InputPane.GetForCurrentView();
            inputPane.Showing -= InputPane_Showing;
            inputPane.Hiding -= InputPane_Hiding;
            TelegramAppService.Instance.MessageReceived -= OnLiveMessageReceived;
        }

        private void InputPane_Showing(InputPane sender, InputPaneVisibilityEventArgs args)
        {
            args.EnsuredFocusedElementInView = true;
            KeyboardSpacer.Height = args.OccludedRect.Height;
            ScrollToBottom();
        }

        private void InputPane_Hiding(InputPane sender, InputPaneVisibilityEventArgs args)
        {
            KeyboardSpacer.Height = 0;
        }

        private async void BindHeader()
        {
            var svc = TelegramAppService.Instance;
            var selfId = svc.CurrentUserId;
            bool isSaved = _peer is PeerUser && _peer.ID == selfId;
            var title = PeerUiHelper.GetTitle(_with, selfId);
            PeerTitleText.Text = title;
            PeerInitialsText.Text = PeerUiHelper.GetInitials(title, isSaved);
            PeerAvatarEllipse.Fill = PeerUiHelper.GetAvatarBrush(_peer != null ? _peer.ID : 0, isSaved);

            if (isSaved)
            {
                PeerSubtitleText.Text = string.Empty;
            }
            else if (_with is UserBase u)
            {
                PeerSubtitleText.Text = PeerUiHelper.FormatUserStatus(u);
            }
            else if (_with is Channel ch)
            {
                PeerSubtitleText.Text = ch.flags.HasFlag(Channel.Flags.megagroup)
                    ? (ch.participants_count > 0 ? ch.participants_count + " members" : "supergroup")
                    : "channel";
            }
            else if (_with is Chat c)
            {
                PeerSubtitleText.Text = c.participants_count > 0 ? c.participants_count + " members" : "group";
            }

            var photoId = PeerUiHelper.GetPhotoId(_with);
            if (photoId != 0 && _with != null)
            {
                var bmp = await svc.LoadProfilePhotoAsync(_with, photoId);
                if (bmp != null)
                {
                    PeerAvatarBrush.ImageSource = bmp;
                    PeerInitialsText.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void LoadCachedHistory()
        {
            if (_peer == null) return;
            var history = TelegramAppService.Instance.GetCachedHistory(_peer);
            PopulateHistory(history);
        }

        private async void FetchRemoteHistoryAsync()
        {
            if (_peer == null) return;
            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var svc = TelegramAppService.Instance;
                await svc.GetHistoryAsync(_peer, 0, 50);

                var updatedHistory = svc.GetCachedHistory(_peer);
                PopulateHistory(updatedHistory);

                var latest = updatedHistory != null ? updatedHistory.FirstOrDefault(m => m.ID > 0) : null;
                if (latest != null)
                {
                    svc.ReadHistoryAsync(_peer, latest.ID);
                }
            }
            catch (Exception ex)
            {
                Log.Write("DialogDetailsView.FetchRemoteHistoryAsync error: " + ex);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void PopulateHistory(IList<MessageBase> raw)
        {
            _messages.Clear();
            if (raw == null || raw.Count == 0) return;

            var ordered = raw.Reverse().ToList();
            foreach (var m in ordered)
            {
                var item = BuildMessageItem(m);
                _messages.Add(item);
                LoadMessagePhotoAsync(item);
            }
            ScrollToBottom();
        }

        private MessageItem BuildMessageItem(MessageBase mBase)
        {
            var svc = TelegramAppService.Instance;
            if (mBase is MessageService srv)
            {
                return new MessageItem
                {
                    RawMessage = srv,
                    MessageId = srv.ID,
                    IsService = true,
                    IsOut = false,
                    Text = PeerUiHelper.FormatServiceAction(srv.action)
                };
            }

            var msg = mBase as Message;
            bool isOut = msg != null && msg.flags.HasFlag(Message.Flags.out_);
            string senderName = string.Empty;
            bool showSender = !isOut && (_peer is PeerChat || (_peer is PeerChannel && _with is Channel ch && ch.flags.HasFlag(Channel.Flags.megagroup)));
            if (showSender && msg != null && msg.From != null)
            {
                var fromObj = svc.GetPeerObject(msg.From);
                senderName = fromObj != null ? PeerUiHelper.GetTitle(fromObj, svc.CurrentUserId) : ("User " + msg.From.ID);
            }

            string text = msg != null ? (msg.message ?? string.Empty) : string.Empty;
            string mediaLabel = string.Empty;
            Photo photoMedia = null;
            int photoBytes = 0;

            if (msg != null && msg.media != null)
            {
                if (msg.media is MessageMediaPhoto mp && mp.photo is Photo tp)
                {
                    photoMedia = tp;
                    photoBytes = tp.LargestPhotoSize != null ? tp.LargestPhotoSize.FileSize : 0;
                    mediaLabel = AppResources.Get("Photo", "Photo");
                }
                else
                {
                    mediaLabel = PeerUiHelper.FormatMediaTag(msg.media);
                }
            }

            string replySender = null;
            string replyText = null;
            var replyMsgId = msg?.ReplyHeader != null ? msg.ReplyHeader.reply_to_msg_id : 0;
            if (replyMsgId > 0)
            {
                var replied = svc.GetCachedMessage(_peer, replyMsgId);
                if (replied != null)
                {
                    var rFrom = replied.From != null ? svc.GetPeerObject(replied.From) : null;
                    replySender = rFrom != null ? PeerUiHelper.GetTitle(rFrom, svc.CurrentUserId) : "Reply";
                    replyText = PeerUiHelper.FormatMessagePreview(replied);
                }
            }

            string glyph = string.Empty;
            if (isOut && msg != null)
            {
                var dlg = svc.GetDialog(_peer);
                glyph = (dlg != null && msg.ID <= dlg.read_outbox_max_id) ? "\u2713\u2713" : "\u2713";
            }

            return new MessageItem
            {
                RawMessage = mBase,
                MessageId = mBase != null ? mBase.ID : 0,
                IsOut = isOut,
                IsService = false,
                SenderName = senderName,
                SenderVisibility = string.IsNullOrEmpty(senderName) ? Visibility.Collapsed : Visibility.Visible,
                ReplySender = replySender,
                ReplyText = replyText,
                Text = text,
                MediaLabel = mediaLabel,
                PhotoMedia = photoMedia,
                PhotoSizeBytes = photoBytes,
                TimeText = mBase != null ? PeerUiHelper.FormatBubbleTime(mBase.Date) : string.Empty,
                StatusGlyph = glyph
            };
        }

        private async void LoadMessagePhotoAsync(MessageItem item)
        {
            if (item == null || item.PhotoMedia == null) return;
            var bmp = await TelegramAppService.Instance.LoadPhotoAsync(item.PhotoMedia);
            if (bmp != null)
            {
                item.MediaImage = bmp;
            }
        }

        private void OnLiveMessageReceived(object sender, MessageBase m)
        {
            if (m?.Peer == null || _peer == null) return;
            if (TelegramAppService.GetPeerKey(m.Peer) != TelegramAppService.GetPeerKey(_peer)) return;

            var msg = m as Message;
            bool isOut = msg != null && msg.flags.HasFlag(Message.Flags.out_);

            var existing = _messages.FirstOrDefault(x => x.MessageId > 0 && x.MessageId == m.ID);
            if (existing != null)
            {
                existing.RawMessage = m;
                if (msg != null && existing.Text != msg.message)
                {
                    existing.Text = msg.message ?? string.Empty;
                }
                if (isOut)
                {
                    var dlg = TelegramAppService.Instance.GetDialog(_peer);
                    existing.StatusGlyph = (dlg != null && m.ID <= dlg.read_outbox_max_id) ? "\u2713\u2713" : "\u2713";
                }
                return;
            }

            var item = BuildMessageItem(m);
            _messages.Add(item);
            LoadMessagePhotoAsync(item);
            ScrollToBottom();

            if (!isOut && m.ID > 0)
            {
                TelegramAppService.Instance.ReadHistoryAsync(_peer, m.ID);
            }
        }

        private void ScrollToBottom()
        {
            if (_messages.Count > 0)
            {
                MessagesListView.ScrollIntoView(_messages[_messages.Count - 1]);
            }
        }

        private void MessageBoxInput_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                SendCurrentText();
            }
        }

        private void SendButton_Click(object sender, RoutedEventArgs e)
        {
            SendCurrentText();
        }

        private async void SendCurrentText()
        {
            var text = (MessageBoxInput.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(text) || _peer == null) return;

            int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
            var replyRef = _replyTarget;
            ClearReply();
            MessageBoxInput.Text = string.Empty;

            var optimistic = new MessageItem
            {
                MessageId = 0,
                IsOut = true,
                Text = text,
                ReplySender = replyRef != null ? (string.IsNullOrEmpty(replyRef.SenderName) ? PeerTitleText.Text : replyRef.SenderName) : null,
                ReplyText = replyRef != null ? replyRef.Text : null,
                TimeText = DateTime.Now.ToString("HH:mm"),
                StatusGlyph = "\u23F0"
            };
            _messages.Add(optimistic);
            ScrollToBottom();

            try
            {
                var sent = await TelegramAppService.Instance.SendTextMessageAsync(_peer, text, replyId);
                if (sent != null)
                {
                    optimistic.RawMessage = sent;
                    optimistic.MessageId = sent.ID;
                    optimistic.StatusGlyph = "\u2713";
                }
            }
            catch (Exception ex)
            {
                optimistic.StatusGlyph = "!";
                Log.Write("SendTextMessageAsync error: " + ex);
            }
        }

        private async void AttachButton_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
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

                StorageFile file = await picker.PickSingleFileAsync();
                if (file == null) return;

                byte[] bytes;
                using (var stream = await file.OpenStreamForReadAsync())
                using (var ms = new MemoryStream())
                {
                    await stream.CopyToAsync(ms);
                    bytes = ms.ToArray();
                }

                var caption = (MessageBoxInput.Text ?? string.Empty).Trim();
                MessageBoxInput.Text = string.Empty;
                int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
                ClearReply();

                var optimistic = new MessageItem
                {
                    IsOut = true,
                    Text = caption,
                    MediaLabel = "Uploading photo...",
                    TimeText = DateTime.Now.ToString("HH:mm"),
                    StatusGlyph = "\u23F0"
                };
                _messages.Add(optimistic);
                ScrollToBottom();

                var sent = await TelegramAppService.Instance.SendPhotoAsync(_peer, bytes, caption, replyId);
                if (sent != null)
                {
                    optimistic.RawMessage = sent;
                    optimistic.MessageId = sent.ID;
                }
                optimistic.StatusGlyph = "\u2713";
                FetchRemoteHistoryAsync();
            }
            catch (Exception ex)
            {
                Log.Write("AttachButton_Click error: " + ex);
            }
        }

        private void MessageRow_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                ShowMessageContextMenu(sender as FrameworkElement);
            }
        }

        private void MessageRow_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            ShowMessageContextMenu(sender as FrameworkElement);
        }

        private void ShowMessageContextMenu(FrameworkElement anchor)
        {
            var item = anchor != null ? anchor.DataContext as MessageItem : null;
            if (item == null || item.IsService) return;

            var menu = new MenuFlyout();

            if (item.MessageId > 0)
            {
                var replyItem = new MenuFlyoutItem { Text = AppResources.Get("Reply", "Reply") };
                replyItem.Click += (s, a) =>
                {
                    _replyTarget = item;
                    ReplyBannerTitle.Text = string.IsNullOrEmpty(item.SenderName) ? PeerTitleText.Text : item.SenderName;
                    ReplyBannerBody.Text = !string.IsNullOrEmpty(item.Text) ? item.Text : (item.MediaLabel ?? "Message");
                    ReplyBanner.Visibility = Visibility.Visible;
                    MessageBoxInput.Focus(FocusState.Programmatic);
                };
                menu.Items.Add(replyItem);
            }

            if (!string.IsNullOrEmpty(item.Text))
            {
                var copyItem = new MenuFlyoutItem { Text = AppResources.Get("Copy", "Copy") };
                copyItem.Click += (s, a) =>
                {
                    var pkg = new DataPackage();
                    pkg.SetText(item.Text);
                    Clipboard.SetContent(pkg);
                };
                menu.Items.Add(copyItem);
            }

            if (item.MessageId > 0)
            {
                var delItem = new MenuFlyoutItem { Text = AppResources.Get("Delete", "Delete") };
                delItem.Click += async (s, a) =>
                {
                    try
                    {
                        await TelegramAppService.Instance.DeleteMessagesAsync(_peer, item.MessageId, true);
                        _messages.Remove(item);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("DeleteMessagesAsync error: " + ex);
                    }
                };
                menu.Items.Add(delItem);
            }

            if (menu.Items.Count > 0)
            {
                FlyoutBase.SetAttachedFlyout(anchor, menu);
                menu.ShowAt(anchor);
            }
        }

        private void CancelReplyButton_Click(object sender, RoutedEventArgs e)
        {
            ClearReply();
        }

        private void ClearReply()
        {
            _replyTarget = null;
            ReplyBanner.Visibility = Visibility.Collapsed;
        }

        private void MessageImage_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var img = sender as Image;
            if (img != null && img.Source != null)
            {
                FullScreenPhotoImage.Source = img.Source;
                PhotoViewerOverlay.Visibility = Visibility.Visible;
            }
        }

        private void ClosePhotoViewer_Click(object sender, RoutedEventArgs e)
        {
            PhotoViewerOverlay.Visibility = Visibility.Collapsed;
        }

        private void HeaderPeer_Tapped(object sender, TappedRoutedEventArgs e)
        {
            Frame.Navigate(typeof(PeerDetailsView));
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }

        private void RefreshChatButton_Click(object sender, RoutedEventArgs e)
        {
            FetchRemoteHistoryAsync();
        }
    }
}
