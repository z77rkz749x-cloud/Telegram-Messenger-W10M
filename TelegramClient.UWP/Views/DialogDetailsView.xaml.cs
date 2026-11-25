using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Telegram.Api.TL;
using Telegram.Logs;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;

namespace TelegramClient.UWP.Views
{
    public sealed partial class DialogDetailsView : Page
    {
        private readonly ObservableCollection<MessageItem> _messages = new ObservableCollection<MessageItem>();
        private TLPeerBase _peer;
        private TLObject _with;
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
            _with = svc.SelectedWith;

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
            bool isSaved = _peer is TLPeerUser && _peer.Id.Value == selfId;
            var title = PeerUiHelper.GetTitle(_with, selfId);
            PeerTitleText.Text = title;
            PeerInitialsText.Text = PeerUiHelper.GetInitials(title, isSaved);
            PeerAvatarEllipse.Fill = PeerUiHelper.GetAvatarBrush(_peer != null ? _peer.Id.Value : 0, isSaved);

            if (isSaved)
            {
                PeerSubtitleText.Text = string.Empty;
            }
            else if (_with is TLUserBase u)
            {
                PeerSubtitleText.Text = PeerUiHelper.FormatUserStatus(u);
            }
            else if (_with is TLChannel ch)
            {
                PeerSubtitleText.Text = ch.IsMegaGroup ? "supergroup" : "channel";
            }
            else if (_with is TLChat c)
            {
                PeerSubtitleText.Text = c.ParticipantsCount != null ? c.ParticipantsCount.Value + " members" : "group";
            }

            var photoLoc = PeerUiHelper.GetSmallPhoto(_with);
            if (photoLoc != null)
            {
                var bmp = await svc.LoadPhotoAsync(photoLoc);
                if (bmp != null)
                {
                    PeerAvatarBrush.ImageSource = bmp;
                    PeerInitialsText.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void LoadCachedHistory()
        {
            if (_peer == null || TelegramAppService.Instance.CacheService == null) return;
            var history = TelegramAppService.Instance.CacheService.GetHistory(_peer, 60);
            PopulateHistory(history);
        }

        private async void FetchRemoteHistoryAsync()
        {
            if (_peer == null) return;
            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var svc = TelegramAppService.Instance;
                var msgs = await svc.GetHistoryAsync(_peer, 0, 50);
                if (msgs != null)
                {
                    var tcsSync = new TaskCompletionSource<bool>();
                    svc.CacheService.SyncPeerMessages(_peer, msgs, false, false, _ => tcsSync.TrySetResult(true));
                    await tcsSync.Task;

                    var updatedHistory = svc.CacheService.GetHistory(_peer, 60);
                    PopulateHistory(updatedHistory);

                    var latest = updatedHistory != null ? updatedHistory.FirstOrDefault(m => m.Id != null && m.Id.Value > 0) : null;
                    if (latest != null)
                    {
                        svc.ReadHistoryAsync(_peer, latest.Id.Value);
                    }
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

        private void PopulateHistory(IList<TLMessageBase> raw)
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

        private MessageItem BuildMessageItem(TLMessageBase mBase)
        {
            if (mBase is TLMessageService srv)
            {
                return new MessageItem
                {
                    RawMessage = srv,
                    MessageId = srv.Index,
                    IsService = true,
                    IsOut = false,
                    Text = PeerUiHelper.FormatServiceAction(srv.Action)
                };
            }

            var mc = mBase as TLMessageCommon;
            bool isOut = mc != null && mc.Out != null && mc.Out.Value;
            string senderName = string.Empty;
            bool showSender = !isOut && (_peer is TLPeerChat || (_peer is TLPeerChannel && _with is TLChannel c && c.IsMegaGroup));
            if (showSender && mc != null && mc.From != null)
            {
                senderName = PeerUiHelper.GetTitle(mc.From, TelegramAppService.Instance.CurrentUserId);
            }

            string text = string.Empty;
            string mediaLabel = string.Empty;
            TLFileLocation photoLoc = null;
            int photoBytes = 0;

            var msg = mBase as TLMessage;
            if (msg != null)
            {
                text = msg.Message != null ? msg.Message.ToString() : string.Empty;
                if (msg.Media is TLMessageMediaPhoto mp && mp.Photo is TLPhoto tp && tp.Sizes != null)
                {
                    var chosen = tp.Sizes.OfType<TLPhotoSize>().OrderBy(s => Math.Abs((s.W != null ? s.W.Value : 0) - 600)).FirstOrDefault();
                    if (chosen != null)
                    {
                        photoLoc = chosen.Location as TLFileLocation;
                        photoBytes = chosen.Size != null ? chosen.Size.Value : 0;
                    }
                    if (mp is IMediaCaption cap && cap.Caption != null && !string.IsNullOrEmpty(cap.Caption.ToString()) && string.IsNullOrEmpty(text))
                    {
                        text = cap.Caption.ToString();
                    }
                    mediaLabel = AppResources.Get("Photo", "Photo");
                }
                else if (msg.Media != null && !(msg.Media is TLMessageMediaEmpty))
                {
                    mediaLabel = PeerUiHelper.FormatMediaTag(msg.Media);
                }
            }

            string replySender = null;
            string replyText = null;
            if (mBase.Reply != null)
            {
                var rmc = mBase.Reply as TLMessageCommon;
                replySender = rmc != null && rmc.From != null ? PeerUiHelper.GetTitle(rmc.From, TelegramAppService.Instance.CurrentUserId) : "Reply";
                replyText = PeerUiHelper.FormatMessagePreview(mBase.Reply);
            }

            string glyph = string.Empty;
            if (isOut && mc != null)
            {
                if (mc.Status == MessageStatus.Sending) glyph = "\u23F0";
                else if (mc.Status == MessageStatus.Failed) glyph = "!";
                else glyph = (mc.Unread != null && mc.Unread.Value) ? "\u2713" : "\u2713\u2713";
            }

            return new MessageItem
            {
                RawMessage = mBase,
                MessageId = mBase.Index,
                IsOut = isOut,
                IsService = false,
                SenderName = senderName,
                SenderVisibility = string.IsNullOrEmpty(senderName) ? Visibility.Collapsed : Visibility.Visible,
                ReplySender = replySender,
                ReplyText = replyText,
                Text = text,
                MediaLabel = mediaLabel,
                PhotoLocation = photoLoc,
                PhotoSizeBytes = photoBytes,
                TimeText = mc != null && mc.Date != null ? PeerUiHelper.FormatBubbleTime(mc.Date.Value) : string.Empty,
                StatusGlyph = glyph
            };
        }

        private async void LoadMessagePhotoAsync(MessageItem item)
        {
            if (item == null || item.PhotoLocation == null) return;
            var bmp = await TelegramAppService.Instance.LoadPhotoAsync(item.PhotoLocation, item.PhotoSizeBytes);
            if (bmp != null)
            {
                item.MediaImage = bmp;
            }
        }

        private void OnLiveMessageReceived(object sender, TLMessageBase m)
        {
            var mc = m as TLMessageCommon;
            if (mc == null || _peer == null) return;

            bool belongs = false;
            if (_peer is TLPeerUser && mc.ToId is TLPeerUser)
            {
                var uid = _peer.Id.Value;
                belongs = (mc.Out != null && mc.Out.Value && mc.ToId.Id.Value == uid)
                       || ((mc.Out == null || !mc.Out.Value) && mc.FromId != null && mc.FromId.Value == uid);
            }
            else if (mc.ToId != null && mc.ToId.GetType() == _peer.GetType() && mc.ToId.Id.Value == _peer.Id.Value)
            {
                belongs = true;
            }

            if (!belongs) return;

            var existing = _messages.FirstOrDefault(x => (x.MessageId > 0 && x.MessageId == m.Index)
                                                      || (x.RawMessage != null && x.RawMessage.RandomIndex != 0 && x.RawMessage.RandomIndex == m.RandomIndex));
            if (existing != null)
            {
                existing.RawMessage = m;
                existing.MessageId = m.Index;
                existing.StatusGlyph = (mc.Unread != null && mc.Unread.Value) ? "\u2713" : "\u2713\u2713";
                return;
            }

            var item = BuildMessageItem(m);
            _messages.Add(item);
            LoadMessagePhotoAsync(item);
            ScrollToBottom();

            if ((mc.Out == null || !mc.Out.Value) && m.Index > 0)
            {
                TelegramAppService.Instance.ReadHistoryAsync(_peer, m.Index);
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

            var replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? new TLInt(_replyTarget.MessageId) : null;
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
                    optimistic.MessageId = sent.Index;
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
                var replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? new TLInt(_replyTarget.MessageId) : null;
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

                await TelegramAppService.Instance.SendPhotoAsync(_peer, bytes, caption, replyId);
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
