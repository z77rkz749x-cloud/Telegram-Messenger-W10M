using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using TL;
using TelegramClient.UWP.Resources;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace TelegramClient.UWP.Models
{
    public class NotifyBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void RaisePropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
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

        public static SolidColorBrush GetAvatarBrush(long id, bool isSavedMessages = false)
        {
            if (isSavedMessages)
            {
                return new SolidColorBrush(Color.FromArgb(255, 44, 165, 224));
            }
            var mix = unchecked((uint)(id ^ (id >> 32)));
            var idx = (int)(mix % (uint)Palette.Length);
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

        public static string GetTitle(IPeerInfo with, long selfId)
        {
            if (with is User user)
            {
                if (user.id == selfId || user.flags.HasFlag(User.Flags.self))
                {
                    return AppResources.Get("SavedMessages", "Saved Messages");
                }
                var full = string.Concat(user.first_name ?? string.Empty, " ", user.last_name ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(full)) return full;
                if (!string.IsNullOrWhiteSpace(user.username)) return "@" + user.username;
                return "User " + user.id;
            }

            if (with is UserEmpty ue)
            {
                return ue.id == selfId ? AppResources.Get("SavedMessages", "Saved Messages") : ("User " + ue.id);
            }

            if (with is ChatBase chat)
            {
                return !string.IsNullOrWhiteSpace(chat.Title) ? chat.Title : (chat.IsChannel ? "Channel" : "Chat");
            }

            return "Telegram";
        }

        public static long GetPhotoId(IPeerInfo with)
        {
            if (with is User user && user.photo != null) return user.photo.photo_id;
            if (with is ChatBase chat && chat.Photo != null) return chat.Photo.photo_id;
            return 0;
        }

        public static string FormatMessagePreview(MessageBase msgBase)
        {
            if (msgBase == null) return string.Empty;

            if (msgBase is MessageService service)
            {
                return FormatServiceAction(service.action);
            }

            if (!(msgBase is Message msg)) return string.Empty;

            var text = msg.message ?? string.Empty;
            if (msg.media != null)
            {
                string mediaTag = FormatMediaTag(msg.media);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return mediaTag;
                }
                return string.Format("[{0}] {1}", mediaTag, text.Replace("\r\n", " ").Replace("\n", " "));
            }

            return text.Replace("\r\n", " ").Replace("\n", " ");
        }

        public static string FormatMediaTag(MessageMedia media)
        {
            if (media is MessageMediaPhoto) return AppResources.Get("Photo", "Photo");
            if (media is MessageMediaDocument docMedia)
            {
                if (docMedia.document is Document doc && doc.attributes != null)
                {
                    if (doc.attributes.OfType<DocumentAttributeSticker>().Any())
                        return "Sticker";
                    if (doc.attributes.OfType<DocumentAttributeAnimated>().Any())
                        return "GIF";
                    var audio = doc.attributes.OfType<DocumentAttributeAudio>().FirstOrDefault();
                    if (audio != null)
                        return audio.flags.HasFlag(DocumentAttributeAudio.Flags.voice) ? "Voice message" : "Audio";
                    if (doc.attributes.OfType<DocumentAttributeVideo>().Any())
                        return "Video";
                    var fnAttr = doc.attributes.OfType<DocumentAttributeFilename>().FirstOrDefault();
                    if (fnAttr != null && !string.IsNullOrWhiteSpace(fnAttr.file_name))
                        return fnAttr.file_name;
                }
                return "Document";
            }
            if (media is MessageMediaGeo || media is MessageMediaVenue || media is MessageMediaGeoLive) return "Location";
            if (media is MessageMediaContact) return "Contact";
            if (media is MessageMediaWebPage) return "Web link";
            if (media is MessageMediaPoll) return "Poll";
            if (media is MessageMediaDice dice) return string.IsNullOrEmpty(dice.emoticon) ? "Dice" : dice.emoticon;
            if (media is MessageMediaGame) return "Game";
            if (media is MessageMediaInvoice) return "Invoice";
            if (media is MessageMediaStory) return "Story";
            if (media is MessageMediaUnsupported) return "Unsupported media";
            return "Media";
        }

        public static string FormatServiceAction(MessageAction action)
        {
            if (action is MessageActionChatCreate) return "Group created";
            if (action is MessageActionChatEditTitle) return "Title changed";
            if (action is MessageActionChatEditPhoto) return "Photo updated";
            if (action is MessageActionChatDeletePhoto) return "Photo removed";
            if (action is MessageActionChatAddUser) return "User added";
            if (action is MessageActionChatDeleteUser) return "User left";
            if (action is MessageActionChatJoinedByLink || action is MessageActionChatJoinedByRequest) return "Joined via invite link";
            if (action is MessageActionChannelCreate) return "Channel created";
            if (action is MessageActionPinMessage) return "Pinned message";
            if (action is MessageActionPhoneCall) return "Phone call";
            if (action is MessageActionGroupCall) return "Group call";
            if (action is MessageActionHistoryClear) return "History cleared";
            if (action is MessageActionContactSignUp) return "Joined Telegram";
            return "Service message";
        }

        public static string FormatShortTime(DateTime dtUtc)
        {
            if (dtUtc == default(DateTime)) return string.Empty;
            try
            {
                var dt = dtUtc.Kind == DateTimeKind.Utc ? dtUtc.ToLocalTime() : dtUtc;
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

        public static string FormatBubbleTime(DateTime dtUtc)
        {
            if (dtUtc == default(DateTime)) return string.Empty;
            try
            {
                var dt = dtUtc.Kind == DateTimeKind.Utc ? dtUtc.ToLocalTime() : dtUtc;
                return dt.ToString("HH:mm");
            }
            catch
            {
                return string.Empty;
            }
        }

        public static string FormatUserStatus(UserBase userBase)
        {
            if (userBase == null) return string.Empty;
            if (userBase is User user)
            {
                if (user.IsBot) return "bot";
                var st = user.status;
                if (st is UserStatusOnline) return AppResources.Get("Online", "online");
                if (st is UserStatusOffline offline && offline.was_online != default(DateTime))
                {
                    var dt = offline.was_online.Kind == DateTimeKind.Utc ? offline.was_online.ToLocalTime() : offline.was_online;
                    if (dt.Date == DateTime.Now.Date) return "last seen at " + dt.ToString("HH:mm");
                    if (dt.Date == DateTime.Now.Date.AddDays(-1)) return "last seen yesterday at " + dt.ToString("HH:mm");
                    return "last seen " + dt.ToString("dd.MM.yyyy HH:mm");
                }
                if (st is UserStatusRecently) return "last seen recently";
                if (st is UserStatusLastWeek) return "last seen within a week";
                if (st is UserStatusLastMonth) return "last seen within a month";
            }
            return AppResources.Get("Offline", "offline");
        }
    }

    public class DialogItem : NotifyBase
    {
        public Dialog RawDialog { get; set; }
        public Peer Peer { get; set; }
        public IPeerInfo With { get; set; }

        public string Title { get; set; }
        public string SenderPrefix { get; set; }
        public Visibility SenderPrefixVisibility => string.IsNullOrEmpty(SenderPrefix) ? Visibility.Collapsed : Visibility.Visible;
        public string Preview { get; set; }
        public string TimeText { get; set; }
        public int UnreadCount { get; set; }
        public Visibility UnreadVisibility => UnreadCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        public bool IsMuted { get; set; }
        public Visibility MutedVisibility => IsMuted ? Visibility.Visible : Visibility.Collapsed;
        public bool IsPinned { get; set; }
        public Visibility PinnedVisibility => IsPinned ? Visibility.Visible : Visibility.Collapsed;
        public string StatusGlyph { get; set; }
        public Visibility StatusGlyphVisibility => string.IsNullOrEmpty(StatusGlyph) ? Visibility.Collapsed : Visibility.Visible;
        public string Initials { get; set; }
        public SolidColorBrush AvatarBrush { get; set; }
        public long PhotoId { get; set; }

        private ImageSource _avatarImage;
        public ImageSource AvatarImage
        {
            get => _avatarImage;
            set
            {
                _avatarImage = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(InitialsVisibility));
            }
        }

        public Visibility InitialsVisibility => _avatarImage == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public class ContactItem : NotifyBase
    {
        public UserBase User { get; set; }
        public long UserId { get; set; }
        public string FullName { get; set; }
        public string StatusText { get; set; }
        public string Username { get; set; }
        public string Initials { get; set; }
        public SolidColorBrush AvatarBrush { get; set; }
        public long PhotoId { get; set; }

        private ImageSource _avatarImage;
        public ImageSource AvatarImage
        {
            get => _avatarImage;
            set
            {
                _avatarImage = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(InitialsVisibility));
            }
        }

        public Visibility InitialsVisibility => _avatarImage == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public class MessageItem : NotifyBase
    {
        public MessageBase RawMessage { get; set; }
        public int MessageId { get; set; }
        public bool IsOut { get; set; }
        public bool IsService { get; set; }

        public string SenderName { get; set; }
        public Visibility SenderVisibility { get; set; }
        public SolidColorBrush SenderBrush { get; set; }

        public string ReplySender { get; set; }
        public string ReplyText { get; set; }
        public Visibility ReplyVisibility => string.IsNullOrEmpty(ReplyText) ? Visibility.Collapsed : Visibility.Visible;

        private string _text;
        public string Text
        {
            get => _text;
            set
            {
                _text = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(TextVisibility));
            }
        }

        public Visibility TextVisibility => string.IsNullOrWhiteSpace(_text) ? Visibility.Collapsed : Visibility.Visible;

        private string _timeText;
        public string TimeText
        {
            get => _timeText;
            set { _timeText = value; RaisePropertyChanged(); }
        }

        private string _statusGlyph;
        public string StatusGlyph
        {
            get => _statusGlyph;
            set
            {
                _statusGlyph = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(StatusVisibility));
            }
        }

        public Visibility StatusVisibility => IsOut && !IsService ? Visibility.Visible : Visibility.Collapsed;

        public Photo PhotoMedia { get; set; }
        public int PhotoSizeBytes { get; set; }
        public bool IsPhoto => PhotoMedia != null || _mediaImage != null;

        private ImageSource _mediaImage;
        public ImageSource MediaImage
        {
            get => _mediaImage;
            set
            {
                _mediaImage = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(MediaImageVisibility));
            }
        }

        public Visibility MediaImageVisibility => _mediaImage != null ? Visibility.Visible : Visibility.Collapsed;

        public string MediaLabel { get; set; }
        public Visibility MediaLabelVisibility => !string.IsNullOrEmpty(MediaLabel) && _mediaImage == null ? Visibility.Visible : Visibility.Collapsed;

        public Visibility IncomingVisibility => !IsService && !IsOut ? Visibility.Visible : Visibility.Collapsed;
        public Visibility OutgoingVisibility => !IsService && IsOut ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ServiceVisibility => IsService ? Visibility.Visible : Visibility.Collapsed;
    }
}
