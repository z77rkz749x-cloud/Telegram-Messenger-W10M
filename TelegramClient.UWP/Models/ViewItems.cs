using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Telegram.Api.TL;
using TelegramClient.UWP.Resources;

namespace TelegramClient.UWP.Models
{
    public class NotifyBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void RaisePropertyChanged([CallerMemberName] string propertyName = null)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public static class PeerUiHelper
    {
        private static readonly Color[] Palette =
        {
            Color.FromArgb(255, 229, 103, 97),
            Color.FromArgb(255, 240, 152, 68),
            Color.FromArgb(255, 146, 114, 217),
            Color.FromArgb(255, 92, 188, 100),
            Color.FromArgb(255, 65, 168, 222),
            Color.FromArgb(255, 44, 165, 224),
            Color.FromArgb(255, 225, 102, 147)
        };

        public static SolidColorBrush GetAvatarBrush(int id, bool isSavedMessages = false)
        {
            if (isSavedMessages)
            {
                return new SolidColorBrush(Color.FromArgb(255, 44, 165, 224));
            }
            var idx = Math.Abs(id) % Palette.Length;
            return new SolidColorBrush(Palette[idx]);
        }

        public static string GetInitials(string name, bool isSavedMessages = false)
        {
            if (isSavedMessages) return "\uE8F1";
            if (string.IsNullOrWhiteSpace(name)) return "?";
            var parts = name.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                return string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[1][0]));
            }
            return char.ToUpperInvariant(parts[0][0]).ToString();
        }

        public static string GetTitle(TLObject with, int selfId)
        {
            var user = with as TLUserBase;
            if (user != null)
            {
                if (user.Index == selfId || user.IsSelf)
                {
                    return AppResources.Get("SavedMessages", "Saved Messages");
                }
                return !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName : ("User " + user.Index);
            }

            var chat = with as TLChat;
            if (chat != null) return chat.Title != null ? chat.Title.ToString() : "Chat";

            var ch = with as TLChannel;
            if (ch != null) return ch.Title != null ? ch.Title.ToString() : "Channel";

            var cf = with as TLChatForbidden;
            if (cf != null) return cf.Title != null ? cf.Title.ToString() : "Chat";

            var chf = with as TLChannelForbidden;
            if (chf != null) return chf.Title != null ? chf.Title.ToString() : "Channel";

            var ec = with as TLEncryptedChatBase;
            if (ec != null) return AppResources.Get("SecretChat", "Secret chat");

            return "Telegram";
        }

        public static TLFileLocation GetSmallPhoto(TLObject with)
        {
            var user = with as TLUserBase;
            if (user != null)
            {
                var p = user.Photo as TLPhotoCommon;
                return p != null ? p.PhotoSmall as TLFileLocation : null;
            }
            var chat = with as TLChat;
            if (chat != null)
            {
                var p = chat.Photo as TLPhotoCommon;
                return p != null ? p.PhotoSmall as TLFileLocation : null;
            }
            var ch = with as TLChannel;
            if (ch != null)
            {
                var p = ch.Photo as TLPhotoCommon;
                return p != null ? p.PhotoSmall as TLFileLocation : null;
            }
            var chf = with as TLChannelForbidden;
            if (chf != null)
            {
                var p = chf.Photo as TLPhotoCommon;
                return p != null ? p.PhotoSmall as TLFileLocation : null;
            }
            return null;
        }

        public static string FormatMessagePreview(TLMessageBase msgBase)
        {
            if (msgBase == null) return string.Empty;

            var service = msgBase as TLMessageService;
            if (service != null)
            {
                return FormatServiceAction(service.Action);
            }

            var msg = msgBase as TLMessage;
            if (msg == null) return string.Empty;

            var text = msg.Message != null ? msg.Message.ToString() : string.Empty;
            if (msg.Media != null && !(msg.Media is TLMessageMediaEmpty))
            {
                string mediaTag = FormatMediaTag(msg.Media);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return mediaTag;
                }
                return string.Format("[{0}] {1}", mediaTag, text);
            }

            return text.Replace("\r\n", " ").Replace("\n", " ");
        }

        public static string FormatMediaTag(TLMessageMediaBase media)
        {
            if (media is TLMessageMediaPhoto) return AppResources.Get("Photo", "Photo");
            if (media is TLMessageMediaDocument)
            {
                var docMedia = (TLMessageMediaDocument)media;
                var doc = docMedia.Document as TLDocument;
                if (doc != null)
                {
                    var fnAttr = doc.Attributes != null ? doc.Attributes.OfType<TLDocumentAttributeFileName>().FirstOrDefault() : null;
                    if (doc.Attributes != null && doc.Attributes.OfType<TLDocumentAttributeSticker>().Any())
                        return "Sticker";
                    if (doc.Attributes != null && doc.Attributes.OfType<TLDocumentAttributeAnimated>().Any())
                        return "GIF";
                    if (doc.Attributes != null && doc.Attributes.OfType<TLDocumentAttributeAudio>().Any())
                        return doc.Attributes.OfType<TLDocumentAttributeAudio46>().Any(a => a.Voice) ? "Voice message" : "Audio";
                    if (doc.Attributes != null && doc.Attributes.OfType<TLDocumentAttributeVideo>().Any())
                        return "Video";
                    if (fnAttr != null && fnAttr.FileName != null)
                        return fnAttr.FileName.ToString();
                }
                return "Document";
            }
            if (media is TLMessageMediaGeo || media is TLMessageMediaVenue) return "Location";
            if (media is TLMessageMediaContact) return "Contact";
            if (media is TLMessageMediaWebPage) return "Web link";
            if (media is TLMessageMediaGame) return "Game";
            if (media is TLMessageMediaInvoice) return "Invoice";
            if (media is TLMessageMediaUnsupported) return "Unsupported media";
            return "Media";
        }

        public static string FormatServiceAction(TLMessageActionBase action)
        {
            if (action is TLMessageActionChatCreate) return "Group created";
            if (action is TLMessageActionChatEditTitle) return "Title changed";
            if (action is TLMessageActionChatEditPhoto) return "Photo updated";
            if (action is TLMessageActionChatDeletePhoto) return "Photo removed";
            if (action is TLMessageActionChatAddUserBase) return "User added";
            if (action is TLMessageActionChatDeleteUser) return "User left";
            if (action is TLMessageActionChatJoinedByLink) return "Joined via invite link";
            if (action is TLMessageActionChannelCreate) return "Channel created";
            if (action is TLMessageActionPinMessage) return "Pinned message";
            if (action is TLMessageActionPhoneCall) return "Phone call";
            if (action is TLMessageActionClearHistory) return "History cleared";
            return "Service message";
        }

        public static string FormatShortTime(int dateUnix)
        {
            if (dateUnix <= 0) return string.Empty;
            try
            {
                var dt = Telegram.Api.Helpers.Utils.UnixTimestampToDateTime(dateUnix);
                var now = DateTime.Now;
                if (dt.Date == now.Date) return dt.ToString("HH:mm");
                if ((now.Date - dt.Date).TotalDays < 7) return dt.ToString("ddd");
                return dt.ToString("dd.MM.yy");
            }
            catch
            {
                return string.Empty;
            }
        }

        public static string FormatBubbleTime(int dateUnix)
        {
            if (dateUnix <= 0) return string.Empty;
            try
            {
                return Telegram.Api.Helpers.Utils.UnixTimestampToDateTime(dateUnix).ToString("HH:mm");
            }
            catch
            {
                return string.Empty;
            }
        }

        public static string FormatUserStatus(TLUserBase user)
        {
            if (user == null) return string.Empty;
            if (user.IsBot) return "bot";
            var st = user.Status;
            if (st is TLUserStatusOnline) return AppResources.Get("Online", "online");
            var offline = st as TLUserStatusOffline;
            if (offline != null && offline.WasOnline != null)
            {
                var dt = Telegram.Api.Helpers.Utils.UnixTimestampToDateTime(offline.WasOnline.Value);
                if (dt.Date == DateTime.Now.Date) return "last seen at " + dt.ToString("HH:mm");
                if (dt.Date == DateTime.Now.Date.AddDays(-1)) return "last seen yesterday at " + dt.ToString("HH:mm");
                return "last seen " + dt.ToString("dd.MM.yyyy HH:mm");
            }
            if (st is TLUserStatusRecently) return "last seen recently";
            if (st is TLUserStatusLastWeek) return "last seen within a week";
            if (st is TLUserStatusLastMonth) return "last seen within a month";
            return AppResources.Get("Offline", "offline");
        }
    }

    public class DialogItem : NotifyBase
    {
        public TLDialog RawDialog { get; set; }
        public TLPeerBase Peer { get; set; }
        public TLObject With { get; set; }

        public string Title { get; set; }
        public string SenderPrefix { get; set; }
        public Visibility SenderPrefixVisibility
        {
            get { return string.IsNullOrEmpty(SenderPrefix) ? Visibility.Collapsed : Visibility.Visible; }
        }
        public string Preview { get; set; }
        public string TimeText { get; set; }
        public int UnreadCount { get; set; }
        public Visibility UnreadVisibility
        {
            get { return UnreadCount > 0 ? Visibility.Visible : Visibility.Collapsed; }
        }
        public bool IsMuted { get; set; }
        public Visibility MutedVisibility
        {
            get { return IsMuted ? Visibility.Visible : Visibility.Collapsed; }
        }
        public bool IsPinned { get; set; }
        public Visibility PinnedVisibility
        {
            get { return IsPinned ? Visibility.Visible : Visibility.Collapsed; }
        }
        public string StatusGlyph { get; set; }
        public Visibility StatusGlyphVisibility
        {
            get { return string.IsNullOrEmpty(StatusGlyph) ? Visibility.Collapsed : Visibility.Visible; }
        }
        public string Initials { get; set; }
        public SolidColorBrush AvatarBrush { get; set; }
        public TLFileLocation PhotoLocation { get; set; }

        private ImageSource _avatarImage;
        public ImageSource AvatarImage
        {
            get { return _avatarImage; }
            set
            {
                _avatarImage = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(InitialsVisibility));
            }
        }

        public Visibility InitialsVisibility
        {
            get { return _avatarImage == null ? Visibility.Visible : Visibility.Collapsed; }
        }
    }

    public class ContactItem : NotifyBase
    {
        public TLUserBase User { get; set; }
        public int UserId { get; set; }
        public string FullName { get; set; }
        public string StatusText { get; set; }
        public string Username { get; set; }
        public string Initials { get; set; }
        public SolidColorBrush AvatarBrush { get; set; }
        public TLFileLocation PhotoLocation { get; set; }

        private ImageSource _avatarImage;
        public ImageSource AvatarImage
        {
            get { return _avatarImage; }
            set
            {
                _avatarImage = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(InitialsVisibility));
            }
        }

        public Visibility InitialsVisibility
        {
            get { return _avatarImage == null ? Visibility.Visible : Visibility.Collapsed; }
        }
    }

    public class MessageItem : NotifyBase
    {
        public TLMessageBase RawMessage { get; set; }
        public int MessageId { get; set; }
        public bool IsOut { get; set; }
        public bool IsService { get; set; }

        public string SenderName { get; set; }
        public Visibility SenderVisibility { get; set; }
        public SolidColorBrush SenderBrush { get; set; }

        public string ReplySender { get; set; }
        public string ReplyText { get; set; }
        public Visibility ReplyVisibility
        {
            get { return string.IsNullOrEmpty(ReplyText) ? Visibility.Collapsed : Visibility.Visible; }
        }

        private string _text;
        public string Text
        {
            get { return _text; }
            set
            {
                _text = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(TextVisibility));
            }
        }

        public Visibility TextVisibility
        {
            get { return string.IsNullOrWhiteSpace(_text) ? Visibility.Collapsed : Visibility.Visible; }
        }

        private string _timeText;
        public string TimeText
        {
            get { return _timeText; }
            set { _timeText = value; RaisePropertyChanged(); }
        }

        private string _statusGlyph;
        public string StatusGlyph
        {
            get { return _statusGlyph; }
            set
            {
                _statusGlyph = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(StatusVisibility));
            }
        }

        public Visibility StatusVisibility
        {
            get { return IsOut && !IsService ? Visibility.Visible : Visibility.Collapsed; }
        }

        public TLFileLocation PhotoLocation { get; set; }
        public int PhotoSizeBytes { get; set; }
        public bool IsPhoto
        {
            get { return PhotoLocation != null || _mediaImage != null; }
        }

        private ImageSource _mediaImage;
        public ImageSource MediaImage
        {
            get { return _mediaImage; }
            set
            {
                _mediaImage = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(MediaImageVisibility));
            }
        }

        public Visibility MediaImageVisibility
        {
            get { return _mediaImage != null ? Visibility.Visible : Visibility.Collapsed; }
        }

        public string MediaLabel { get; set; }
        public Visibility MediaLabelVisibility
        {
            get { return !string.IsNullOrEmpty(MediaLabel) && _mediaImage == null ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility IncomingVisibility
        {
            get { return !IsService && !IsOut ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility OutgoingVisibility
        {
            get { return !IsService && IsOut ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility ServiceVisibility
        {
            get { return IsService ? Visibility.Visible : Visibility.Collapsed; }
        }
    }
}
