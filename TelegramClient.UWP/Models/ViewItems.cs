using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using TL;
using TelegramClient.UWP.Resources;
using Windows.Storage;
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

    public enum MessageMediaKind
    {
        None = 0,
        Photo,
        Sticker,
        Video,
        Gif,
        RoundVideo,
        Voice,
        Audio,
        Document,
        WebPage,
        Poll,
        Todo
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
            Color.FromArgb(255, 16, 132, 199),
            Color.FromArgb(255, 225, 102, 147)
        };

        private static readonly SolidColorBrush[] PaletteBrushes = Palette.Select(c => new SolidColorBrush(c)).ToArray();
        public static readonly SolidColorBrush TelegramAccentBrush = new SolidColorBrush(Color.FromArgb(255, 25, 137, 205));
        public static readonly SolidColorBrush MutedBadgeBrush = new SolidColorBrush(Color.FromArgb(255, 120, 120, 125));
        public static readonly SolidColorBrush TransparentBrush = new SolidColorBrush(Colors.Transparent);
        public static readonly SolidColorBrush ErrorRedBrush = new SolidColorBrush(Color.FromArgb(255, 229, 57, 53));

        public static Brush GetThemeBrush(string key, Color fallback)
        {
            try
            {
                if (Application.Current != null)
                {
                    bool isLight = false;
                    if (Window.Current?.Content is FrameworkElement root && root.RequestedTheme != ElementTheme.Default)
                        isLight = root.RequestedTheme == ElementTheme.Light;
                    else
                        isLight = Application.Current.RequestedTheme == ApplicationTheme.Light;

                    string dictKey = isLight ? "Light" : "Default";
                    if (Application.Current.Resources.ThemeDictionaries != null
                        && Application.Current.Resources.ThemeDictionaries.TryGetValue(dictKey, out var tdObj)
                        && tdObj is ResourceDictionary td
                        && td.TryGetValue(key, out var val)
                        && val is Brush tb)
                    {
                        return tb;
                    }

                    if (Application.Current.Resources.ContainsKey(key) && Application.Current.Resources[key] is Brush b)
                        return b;
                }
            }
            catch { }
            return new SolidColorBrush(fallback);
        }

        public static SolidColorBrush GetAvatarBrush(long id, bool isSavedMessages = false)
        {
            if (isSavedMessages)
                return PaletteBrushes[5];

            var mix = unchecked((uint)(id ^ (id >> 32)));
            var idx = (int)(mix % (uint)PaletteBrushes.Length);
            return PaletteBrushes[idx];
        }

        public static string GetInitials(string name, bool isSavedMessages = false)
        {
            if (isSavedMessages) return string.Empty;
            if (string.IsNullOrWhiteSpace(name)) return "T";
            var parts = name.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                return string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[1][0]));
            return char.ToUpperInvariant(parts[0][0]).ToString();
        }

        public static string GetTitle(IPeerInfo with, long selfId)
        {
            if (with is User user)
            {
                if (user.id == selfId || user.flags.HasFlag(User.Flags.self))
                    return AppResources.Get("SavedMessages", "Избранное");
                return GetAccountDisplayName(user);
            }

            if (with is UserEmpty ue)
                return ue.id == selfId ? AppResources.Get("SavedMessages", "Избранное") : AppResources.Get("DeletedOrHiddenUser", "Контакт");

            if (with is ChatBase chat)
                return !string.IsNullOrWhiteSpace(chat.Title) ? chat.Title : (chat.IsChannel ? AppResources.Get("Channel", "Канал") : AppResources.Get("ChatTitle", "Группа"));

            return "Telegram Messenger";
        }

        public static string GetAccountDisplayName(User user, string savedFirst = null, string savedLast = null, string savedUser = null, string savedPhone = null)
        {
            if (user != null)
            {
                var full = string.Concat(user.first_name ?? string.Empty, " ", user.last_name ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(full)) return full;
                var un = user.MainUsername;
                if (!string.IsNullOrWhiteSpace(un)) return "@" + un;
                if (!string.IsNullOrWhiteSpace(user.phone)) return "+" + user.phone;
            }
            var cachedFull = string.Concat(savedFirst ?? string.Empty, " ", savedLast ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(cachedFull)) return cachedFull;
            if (!string.IsNullOrWhiteSpace(savedUser)) return "@" + savedUser.TrimStart('@');
            if (!string.IsNullOrWhiteSpace(savedPhone)) return "+" + savedPhone.TrimStart('+');
            return AppResources.Get("AccountDefault", "Аккаунт");
        }

        public static bool IsRawGeneratedFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return true;
            string stem = System.IO.Path.GetFileNameWithoutExtension(fileName) ?? string.Empty;
            if (fileName.StartsWith("doc_", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("document_", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("file_", StringComparison.OrdinalIgnoreCase)
                || fileName.StartsWith("image_", StringComparison.OrdinalIgnoreCase))
            {
                string rest = stem.Contains('_') ? stem.Substring(stem.IndexOf('_') + 1) : string.Empty;
                if (string.IsNullOrEmpty(rest) || rest.All(char.IsDigit))
                    return true;
            }
            return stem.Length >= 8 && stem.All(char.IsDigit);
        }

        public static string InferExtensionFromDocument(Document doc, string fallbackHint = null)
        {
            if (doc != null)
            {
                var origFn = doc.attributes?.OfType<DocumentAttributeFilename>().FirstOrDefault()?.file_name;
                string origExt = !string.IsNullOrWhiteSpace(origFn) ? System.IO.Path.GetExtension(origFn) : null;
                if (!string.IsNullOrWhiteSpace(origExt) && origExt.Length <= 12)
                    return origExt.ToLowerInvariant();

                string mime = (doc.mime_type ?? string.Empty).Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(mime))
                {
                    switch (mime)
                    {
                        case "audio/mpeg":
                        case "audio/mp3": return ".mp3";
                        case "audio/mp4":
                        case "audio/aac":
                        case "audio/x-m4a": return ".m4a";
                        case "audio/ogg":
                        case "application/ogg": return ".ogg";
                        case "audio/opus": return ".opus";
                        case "audio/wav":
                        case "audio/x-wav":
                        case "audio/vnd.wave": return ".wav";
                        case "audio/flac":
                        case "audio/x-flac": return ".flac";
                        case "video/mp4": return ".mp4";
                        case "video/quicktime": return ".mov";
                        case "video/webm": return ".webm";
                        case "video/x-matroska": return ".mkv";
                        case "video/x-msvideo": return ".avi";
                        case "image/jpeg":
                        case "image/jpg": return ".jpg";
                        case "image/png": return ".png";
                        case "image/webp": return ".webp";
                        case "image/gif": return ".gif";
                        case "image/bmp": return ".bmp";
                        case "application/pdf": return ".pdf";
                        case "application/zip":
                        case "application/x-zip-compressed": return ".zip";
                        case "application/x-rar-compressed":
                        case "application/vnd.rar": return ".rar";
                        case "application/x-7z-compressed": return ".7z";
                        case "application/x-tar": return ".tar";
                        case "application/gzip": return ".gz";
                        case "application/vnd.android.package-archive": return ".apk";
                        case "text/plain": return ".txt";
                        case "text/html": return ".html";
                        case "application/json": return ".json";
                        case "application/xml":
                        case "text/xml": return ".xml";
                        case "application/msword": return ".doc";
                        case "application/vnd.openxmlformats-officedocument.wordprocessingml.document": return ".docx";
                        case "application/vnd.ms-excel": return ".xls";
                        case "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet": return ".xlsx";
                        case "application/vnd.ms-powerpoint": return ".ppt";
                        case "application/vnd.openxmlformats-officedocument.presentationml.presentation": return ".pptx";
                        case "application/x-tgsticker": return ".tgs";
                    }
                }

                var audio = doc.attributes?.OfType<DocumentAttributeAudio>().FirstOrDefault();
                if (audio != null)
                    return audio.flags.HasFlag(DocumentAttributeAudio.Flags.voice) ? ".ogg" : ".mp3";
                if (doc.attributes?.OfType<DocumentAttributeVideo>().Any() == true)
                    return ".mp4";
                if (doc.attributes?.OfType<DocumentAttributeSticker>().Any() == true)
                    return ".webp";
            }

            string hintExt = (!string.IsNullOrWhiteSpace(fallbackHint) && fallbackHint.StartsWith(".", StringComparison.Ordinal))
                ? fallbackHint
                : (!string.IsNullOrWhiteSpace(fallbackHint) ? System.IO.Path.GetExtension(fallbackHint) : null);
            if (!string.IsNullOrWhiteSpace(hintExt) && !hintExt.Equals(".bin", StringComparison.OrdinalIgnoreCase))
                return hintExt.ToLowerInvariant();

            return ".bin";
        }

        public static string SanitizeFileName(string name, int maxStemLen = 80)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var chars = name.Trim().Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
            string s = new string(chars).Trim(' ', '.');
            if (string.IsNullOrEmpty(s)) return string.Empty;
            string ext = System.IO.Path.GetExtension(s);
            string stem = System.IO.Path.GetFileNameWithoutExtension(s);
            if (stem.Length > maxStemLen)
                s = stem.Substring(0, maxStemLen).TrimEnd(' ', '.') + ext;
            return s;
        }

        public static string GetRealDocumentFileName(Document doc, string fallbackHint = null)
        {
            string ext = InferExtensionFromDocument(doc, fallbackHint);
            string dateTag = doc != null && doc.date > DateTime.MinValue.AddYears(1)
                ? doc.date.ToLocalTime().ToString("yyyy-MM-dd_HH-mm", CultureInfo.InvariantCulture)
                : DateTime.Now.ToString("yyyy-MM-dd_HH-mm", CultureInfo.InvariantCulture);

            var origFn = doc?.attributes?.OfType<DocumentAttributeFilename>().FirstOrDefault()?.file_name;
            string candidate = null;
            if (!string.IsNullOrWhiteSpace(origFn) && !IsRawGeneratedFileName(origFn))
                candidate = SanitizeFileName(origFn);

            if (string.IsNullOrEmpty(candidate))
            {
                var audio = doc?.attributes?.OfType<DocumentAttributeAudio>().FirstOrDefault();
                if (audio != null)
                {
                    string perf = (audio.performer ?? string.Empty).Trim();
                    string title = (audio.title ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(perf) && !string.IsNullOrEmpty(title))
                        candidate = SanitizeFileName(perf + " - " + title);
                    else if (!string.IsNullOrEmpty(title))
                        candidate = SanitizeFileName(title);
                    else if (!string.IsNullOrEmpty(perf))
                        candidate = SanitizeFileName(perf);
                    else if (audio.flags.HasFlag(DocumentAttributeAudio.Flags.voice))
                        candidate = "Voice_" + dateTag;
                    else
                        candidate = "Audio_" + dateTag;
                }
                else if (doc?.attributes?.OfType<DocumentAttributeVideo>().Any() == true)
                    candidate = "Video_" + dateTag;
                else if (doc?.attributes?.OfType<DocumentAttributeAnimated>().Any() == true)
                    candidate = "Animation_" + dateTag;
                else if (!string.IsNullOrWhiteSpace(fallbackHint) && !fallbackHint.StartsWith(".", StringComparison.Ordinal) && !IsRawGeneratedFileName(fallbackHint))
                    candidate = SanitizeFileName(fallbackHint);
                else if (!string.IsNullOrWhiteSpace(origFn))
                    candidate = SanitizeFileName(origFn);
                else
                    candidate = "File_" + dateTag;
            }

            if (string.IsNullOrEmpty(candidate))
                candidate = "File_" + dateTag;

            if (!string.IsNullOrEmpty(ext) && string.IsNullOrEmpty(System.IO.Path.GetExtension(candidate)))
                candidate += ext;
            else if (!string.IsNullOrEmpty(ext) && ext != ".bin"
                     && string.Equals(System.IO.Path.GetExtension(candidate), ".bin", StringComparison.OrdinalIgnoreCase))
                candidate = System.IO.Path.GetFileNameWithoutExtension(candidate) + ext;

            return candidate;
        }

        public static string GetFriendlyDocumentTitle(Document doc, string fallbackLabel = null)
        {
            var fn = doc?.attributes?.OfType<DocumentAttributeFilename>().FirstOrDefault()?.file_name;
            if (!string.IsNullOrWhiteSpace(fn))
            {
                if (!IsRawGeneratedFileName(fn))
                    return fn;
            }

            var audio = doc?.attributes?.OfType<DocumentAttributeAudio>().FirstOrDefault();
            if (audio != null)
            {
                string perf = (audio.performer ?? string.Empty).Trim();
                string title = (audio.title ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(perf) && !string.IsNullOrEmpty(title))
                    return perf + " — " + title;
                if (!string.IsNullOrEmpty(title))
                    return title;
                if (!string.IsNullOrEmpty(perf))
                    return perf;
            }

            string ext = string.Empty;
            if (!string.IsNullOrWhiteSpace(fn))
                ext = (System.IO.Path.GetExtension(fn) ?? string.Empty).TrimStart('.').ToUpperInvariant();
            string mime = (doc?.mime_type ?? string.Empty).ToLowerInvariant();
            if (string.IsNullOrEmpty(ext))
            {
                if (mime.Contains("pdf")) ext = "PDF";
                else if (mime.Contains("zip")) ext = "ZIP";
                else if (mime.Contains("png")) ext = "PNG";
                else if (mime.Contains("jpeg") || mime.Contains("jpg")) ext = "JPG";
                else if (mime.Contains("webp")) ext = "WEBP";
                else if (mime.Contains("mp4")) ext = "MP4";
                else if (mime.Contains("mpeg") || mime.Contains("mp3")) ext = "MP3";
            }

            if (!string.IsNullOrEmpty(fallbackLabel))
                return string.IsNullOrEmpty(ext) ? fallbackLabel : (fallbackLabel + " " + ext);
            if (mime.StartsWith("image/", StringComparison.Ordinal))
                return string.IsNullOrEmpty(ext) ? AppResources.Get("MediaPhoto", "Изображение") : (AppResources.Get("MediaPhoto", "Изображение") + " " + ext);
            if (mime.StartsWith("video/", StringComparison.Ordinal))
                return string.IsNullOrEmpty(ext) ? AppResources.Get("MediaVideo", "Видео") : (AppResources.Get("MediaVideo", "Видео") + " " + ext);
            if (mime.StartsWith("audio/", StringComparison.Ordinal))
                return string.IsNullOrEmpty(ext) ? AppResources.Get("MediaAudio", "Аудио") : (AppResources.Get("MediaAudio", "Аудио") + " " + ext);

            string baseDoc = AppResources.Get("MediaDocument", "Файл");
            return string.IsNullOrEmpty(ext) ? baseDoc : (baseDoc + " " + ext);
        }

        public static long GetPhotoId(IPeerInfo with)
        {
            if (with is User user && user.photo != null) return user.photo.photo_id;
            if (with is ChatBase chat && chat.Photo != null) return chat.Photo.photo_id;
            return 0;
        }

        public static bool IsBroadcastChannel(IPeerInfo with)
        {
            return with is Channel ch && ch.flags.HasFlag(Channel.Flags.broadcast);
        }

        public static bool IsMegagroup(IPeerInfo with)
        {
            return with is Channel ch && ch.flags.HasFlag(Channel.Flags.megagroup);
        }

        public static bool IsGroup(IPeerInfo with)
        {
            if (with is Chat sc && sc.id >= 2000000000L)
                return false;
            return with is Chat || with is ChatForbidden || IsMegagroup(with);
        }

        public static bool IsVerified(IPeerInfo with)
        {
            if (with is User u) return u.flags.HasFlag(User.Flags.verified);
            if (with is Channel ch) return ch.flags.HasFlag(Channel.Flags.verified);
            return false;
        }

        public static bool IsOnline(IPeerInfo with)
        {
            if (with is User u && !u.IsBot && !u.flags.HasFlag(User.Flags.self))
                return u.status is UserStatusOnline;
            return false;
        }

        public static bool NeedJoinPeer(IPeerInfo with)
        {
            if (with is Channel ch) return ch.flags.HasFlag(Channel.Flags.left);
            return false;
        }

        public static bool CanSendMessages(IPeerInfo with, Peer peer = null)
        {
            if (with == null)
                return !(peer is PeerChannel);

            if (with is ChatForbidden || with is ChannelForbidden)
                return false;

            if (with is User u)
                return !u.flags.HasFlag(User.Flags.deleted);

            if (with is Chat c)
            {
                if (c.flags.HasFlag(Chat.Flags.left) || c.flags.HasFlag(Chat.Flags.deactivated))
                    return false;
                if (c.flags.HasFlag(Chat.Flags.creator))
                    return true;
                if (c.admin_rights != null && c.admin_rights.flags != 0)
                    return true;
                if (c.default_banned_rights != null && c.default_banned_rights.flags.HasFlag(ChatBannedRights.Flags.send_messages))
                    return false;
                return true;
            }

            if (with is Channel ch)
            {
                if (ch.flags.HasFlag(Channel.Flags.left))
                    return false;

                if (ch.flags.HasFlag(Channel.Flags.broadcast))
                    return ch.flags.HasFlag(Channel.Flags.creator)
                        || (ch.admin_rights != null && ch.admin_rights.flags.HasFlag(ChatAdminRights.Flags.post_messages));

                if (ch.flags.HasFlag(Channel.Flags.creator))
                    return true;
                if (ch.admin_rights != null && ch.admin_rights.flags != 0)
                    return true;
                if (ch.banned_rights != null && ch.banned_rights.flags.HasFlag(ChatBannedRights.Flags.send_messages)
                    && (ch.banned_rights.until_date == default(DateTime) || ch.banned_rights.until_date > DateTime.UtcNow))
                    return false;
                if (ch.default_banned_rights != null && ch.default_banned_rights.flags.HasFlag(ChatBannedRights.Flags.send_messages))
                    return false;
                return true;
            }

            return true;
        }

        public static string FormatMessagePreview(
            MessageBase msgBase,
            Func<long, string> resolveUser = null,
            Func<long, string> resolveChat = null,
            long selfId = 0)
        {
            if (msgBase == null) return string.Empty;

            if (msgBase is MessageService service)
            {
                string actorName = null;
                if (service.From is PeerUser pu && resolveUser != null)
                    actorName = resolveUser(pu.user_id);
                else if (service.From is PeerChannel pch && resolveChat != null)
                    actorName = resolveChat(pch.channel_id);
                else if (service.From is PeerChat pc && resolveChat != null)
                    actorName = resolveChat(pc.chat_id);

                bool isOut = service.flags.HasFlag(MessageService.Flags.out_);
                bool isChannel = service.Peer is PeerChannel;
                return FormatServiceAction(service.action, resolveUser, actorName, resolveChat, isOut, isChannel);
            }

            if (!(msgBase is Message msg)) return string.Empty;

            var text = msg.message ?? string.Empty;
            if (msg.media != null)
            {
                string mediaTag = FormatMediaTag(msg.media);
                if (string.IsNullOrWhiteSpace(text))
                    return mediaTag;
                return string.Format("{0} · {1}", mediaTag, text.Replace("\r\n", " ").Replace("\n", " "));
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
                    var st = doc.attributes.OfType<DocumentAttributeSticker>().FirstOrDefault();
                    if (st != null)
                        return string.IsNullOrEmpty(st.alt) ? AppResources.Get("Sticker", "Sticker") : (st.alt + " " + AppResources.Get("Sticker", "Sticker"));
                    if (doc.attributes.OfType<DocumentAttributeAnimated>().Any())
                        return AppResources.Get("GIF", "GIF");
                    var vid = doc.attributes.OfType<DocumentAttributeVideo>().FirstOrDefault();
                    if (vid != null)
                        return vid.flags.HasFlag(DocumentAttributeVideo.Flags.round_message) ? AppResources.Get("VideoMessage", "Video message") : AppResources.Get("Video", "Video");
                    var audio = doc.attributes.OfType<DocumentAttributeAudio>().FirstOrDefault();
                    if (audio != null)
                        return audio.flags.HasFlag(DocumentAttributeAudio.Flags.voice) ? AppResources.Get("VoiceMessage", "Voice message") : AppResources.Get("Audio", "Audio");
                    var fnAttr = doc.attributes.OfType<DocumentAttributeFilename>().FirstOrDefault();
                    if (fnAttr != null && !string.IsNullOrWhiteSpace(fnAttr.file_name))
                        return fnAttr.file_name;
                }
                return AppResources.Get("Document", "Document");
            }
            if (media is MessageMediaGeo || media is MessageMediaVenue || media is MessageMediaGeoLive) return AppResources.Get("Location", "Location");
            if (media is MessageMediaContact mc) return string.IsNullOrWhiteSpace(mc.first_name) ? AppResources.Get("Contact", "Contact") : (AppResources.Get("Contact", "Contact") + " · " + mc.first_name);
            if (media is MessageMediaWebPage wp && wp.webpage is WebPage w && !string.IsNullOrEmpty(w.title))
                return w.title;
            if (media is MessageMediaWebPage) return AppResources.Get("Link", "Link");
            if (media is MessageMediaPoll poll && poll.poll?.question != null && !string.IsNullOrEmpty(poll.poll.question.text))
                return AppResources.Get("Poll", "Poll") + " · " + poll.poll.question.text;
            if (media is MessageMediaPoll) return AppResources.Get("Poll", "Poll");
            if (media is MessageMediaToDo mtd && mtd.todo?.title != null && !string.IsNullOrEmpty(mtd.todo.title.text))
                return AppResources.Get("ChecklistMenu", "Checklist") + " · " + mtd.todo.title.text;
            if (media is MessageMediaToDo) return AppResources.Get("ChecklistMenu", "Checklist");
            if (media is MessageMediaDice dice) return string.IsNullOrEmpty(dice.emoticon) ? "🎲" : dice.emoticon;
            if (media is MessageMediaGame mg && mg.game != null) return mg.game.title ?? AppResources.Get("Media", "Media");
            if (media is MessageMediaInvoice mi) return mi.title ?? AppResources.Get("Media", "Media");
            if (media is MessageMediaStory) return AppResources.Get("Media", "Media");
            if (media is MessageMediaUnsupported) return AppResources.Get("Media", "Media");
            return AppResources.Get("Media", "Media");
        }

        public static ObservableCollection<WaveformBarItem> DecodeWaveformBars(byte[] raw, int targetBars = 24)
        {
            var bars = new ObservableCollection<WaveformBarItem>();
            if (raw != null && raw.Length >= 4)
            {
                int total5Bit = (raw.Length * 8) / 5;
                if (total5Bit > 0)
                {
                    var vals = new int[total5Bit];
                    for (int i = 0; i < total5Bit; i++)
                    {
                        int bitOff = i * 5;
                        int bi = bitOff >> 3;
                        int bb = bitOff & 7;
                        int v = (raw[bi] >> bb) & 0x1F;
                        if (bb > 3 && bi + 1 < raw.Length)
                            v |= (raw[bi + 1] << (8 - bb)) & 0x1F;
                        vals[i] = v;
                    }
                    for (int b = 0; b < targetBars; b++)
                    {
                        int idx = (int)((long)b * total5Bit / targetBars);
                        double ratio = vals[Math.Min(idx, total5Bit - 1)] / 31.0;
                        bars.Add(new WaveformBarItem { BarHeight = 4.0 + Math.Round(ratio * 18.0) });
                    }
                    return bars;
                }
            }

            // Fallback calm voice curve when no waveform bytes stored
            double[] pattern = { 0.3, 0.55, 0.8, 0.45, 0.9, 0.65, 0.4, 0.75, 0.95, 0.6, 0.5, 0.85, 0.7, 0.4, 0.9, 0.6, 0.5, 0.75, 0.85, 0.45, 0.65, 0.55, 0.4, 0.3 };
            for (int b = 0; b < targetBars; b++)
                bars.Add(new WaveformBarItem { BarHeight = 4.0 + Math.Round(pattern[b % pattern.Length] * 16.0) });
            return bars;
        }

        public static string FormatServiceAction(
            MessageAction action,
            Func<long, string> resolveUser = null,
            string actorName = null,
            Func<long, string> resolveChat = null,
            bool isOut = false,
            bool isChannel = false)
        {
            string who = string.IsNullOrWhiteSpace(actorName) ? AppResources.Get("UserDefault", "User") : actorName;
            if (action is MessageActionChatCreate cc) return AppResources.Format("ServiceChatCreate", "{0} created \"{1}\"", who, cc.title ?? AppResources.Get("GroupDefault", "group"));
            if (action is MessageActionChatEditTitle et) return AppResources.Format("ServiceEditTitle", "{0} changed title to \"{1}\"", who, et.title ?? "");
            if (action is MessageActionChatEditPhoto) return AppResources.Format("ServiceEditPhoto", "{0} updated chat photo", who);
            if (action is MessageActionChatDeletePhoto) return AppResources.Format("ServiceDeletePhoto", "{0} removed chat photo", who);
            if (action is MessageActionChatAddUser au)
            {
                if (au.users != null && au.users.Length > 0 && resolveUser != null)
                {
                    var names = string.Join(", ", au.users.Select(id => resolveUser(id) ?? ("User " + id)));
                    return string.IsNullOrEmpty(actorName)
                        ? AppResources.Format("ServiceJoinedFmt", "{0} joined", names)
                        : AppResources.Format("ServiceAddedFmt", "{0} added {1}", who, names);
                }
                return AppResources.Get("ServiceUserJoined", "User joined");
            }
            if (action is MessageActionChatDeleteUser du)
            {
                var leftName = (resolveUser != null ? resolveUser(du.user_id) : null) ?? AppResources.Get("UserDefault", "User");
                return AppResources.Format("ServiceLeftFmt", "{0} left the group", leftName);
            }
            if (action is MessageActionChatJoinedByLink || action is MessageActionChatJoinedByRequest)
                return string.IsNullOrEmpty(actorName)
                    ? AppResources.Get("ServiceJoinedLink", "Joined via invite link")
                    : AppResources.Format("ServiceUserJoinedLinkFmt", "{0} joined via invite link", who);
            if (action is MessageActionChangeCommunity chgComm)
            {
                if (chgComm.flags.HasFlag(MessageActionChangeCommunity.Flags.has_community_id) && chgComm.community_id != 0)
                {
                    var commTitle = resolveChat?.Invoke(chgComm.community_id);
                    if (!string.IsNullOrWhiteSpace(commTitle))
                    {
                        return isChannel
                            ? AppResources.Format("ServiceChannelAddedToCommunityFmt", "Channel added to community «{0}»", commTitle)
                            : AppResources.Format("ServiceGroupAddedToCommunityFmt", "Group added to community «{0}»", commTitle);
                    }
                    return isChannel
                        ? AppResources.Get("ServiceChannelAddedToCommunity", "Channel added to community")
                        : AppResources.Get("ServiceGroupAddedToCommunity", "Group added to community");
                }
                return isChannel
                    ? AppResources.Get("ServiceChannelRemovedFromCommunity", "Channel removed from community")
                    : AppResources.Get("ServiceGroupRemovedFromCommunity", "Group removed from community");
            }
            if (action is MessageActionChatJoinedViaCommunity jvc)
            {
                var commTitle = resolveChat?.Invoke(jvc.community_id);
                return !string.IsNullOrWhiteSpace(commTitle)
                    ? AppResources.Format("ServiceJoinedViaCommunityFmt", "{0} joined via community «{1}»", who, commTitle)
                    : AppResources.Format("ServiceJoinedFmt", "{0} joined", who);
            }
            if (action is MessageActionChannelCreate chc) return AppResources.Format("ServiceChannelCreate", "Channel \"{0}\" created", chc.title ?? "");
            if (action is MessageActionChatMigrateTo || action is MessageActionChannelMigrateFrom)
                return AppResources.Get("ServiceGroupUpgraded", "Group upgraded to supergroup");
            if (action is MessageActionPinMessage)
                return string.IsNullOrEmpty(actorName)
                    ? AppResources.Get("ServicePinned", "Pinned message")
                    : AppResources.Format("ServiceUserPinnedFmt", "{0} pinned a message", who);
            if (action is MessageActionPhoneCall pc)
            {
                string label;
                if (pc.reason is PhoneCallDiscardReasonMissed)
                    label = isOut ? AppResources.Get("CallCancelled", "Cancelled call") : AppResources.Get("CallMissed", "Missed call");
                else if (pc.reason is PhoneCallDiscardReasonBusy)
                    label = isOut ? AppResources.Get("CallBusy", "Line busy") : AppResources.Get("CallDeclined", "Declined call");
                else
                    label = isOut ? AppResources.Get("CallOutgoing", "Outgoing call") : AppResources.Get("CallIncoming", "Incoming call");

                if (pc.flags.HasFlag(MessageActionPhoneCall.Flags.has_duration) && pc.duration > 0)
                    return label + " · " + FormatDuration(pc.duration);
                return label;
            }
            if (action is MessageActionGroupCall gc)
            {
                return gc.flags.HasFlag(MessageActionGroupCall.Flags.has_duration) && gc.duration > 0
                    ? AppResources.Format("ServiceVoiceChatEndedFmt", "Voice chat ended · {0}", FormatDuration(gc.duration))
                    : AppResources.Get("ServiceVoiceChatStarted", "Voice chat started");
            }
            if (action is MessageActionGroupCallScheduled)
                return AppResources.Get("ServiceVoiceChatScheduled", "Voice chat scheduled");
            if (action is MessageActionInviteToGroupCall igc)
            {
                if (igc.users != null && igc.users.Length > 0 && resolveUser != null)
                {
                    var names = string.Join(", ", igc.users.Select(id => resolveUser(id) ?? ("User " + id)));
                    return AppResources.Format("ServiceInvitedToVoiceChatFmt", "{0} invited {1} to voice chat", who, names);
                }
                return AppResources.Get("ServiceGroupCall", "Group call");
            }
            if (action is MessageActionConferenceCall ccCall)
            {
                return ccCall.flags.HasFlag(MessageActionConferenceCall.Flags.has_duration) && ccCall.duration > 0
                    ? AppResources.Get("ServiceConferenceCall", "Conference call") + " · " + FormatDuration(ccCall.duration)
                    : AppResources.Get("ServiceConferenceCall", "Conference call");
            }
            if (action is MessageActionSetMessagesTTL ttl)
            {
                return ttl.period > 0
                    ? AppResources.Format("ServiceAutoDeleteSetFmt", "Auto-delete timer set to {0}", FormatTtlPeriodLabel(ttl.period))
                    : AppResources.Get("ServiceAutoDeleteOff", "Auto-delete timer disabled");
            }
            if (action is MessageActionScreenshotTaken)
                return AppResources.Format("ServiceScreenshotFmt", "{0} took a screenshot", who);
            if (action is MessageActionCustomAction ca && !string.IsNullOrWhiteSpace(ca.message))
                return ca.message;
            if (action is MessageActionCustomAction)
                return AppResources.Get("ServiceNotification", "Notification");
            if (action is MessageActionTopicCreate tc)
                return AppResources.Format("ServiceTopicCreatedFmt", "Topic «{0}» created", tc.title ?? "");
            if (action is MessageActionTopicEdit te)
            {
                return !string.IsNullOrEmpty(te.title)
                    ? AppResources.Format("ServiceTopicEditedFmt", "Topic renamed to «{0}»", te.title)
                    : AppResources.Get("ServiceTopicUpdated", "Topic updated");
            }
            if (action is MessageActionBoostApply)
                return AppResources.Format("ServiceBoostedFmt", "{0} boosted the chat", who);
            if (action is MessageActionGiftPremium || action is MessageActionGiftStars || action is MessageActionStarGift
                || action is MessageActionStarGiftUnique || action is MessageActionGiftCode || action is MessageActionPrizeStars || action is MessageActionGiftTon)
                return AppResources.Format("ServiceSentGiftFmt", "{0} sent a gift", who);
            if (action is MessageActionGiveawayLaunch)
                return AppResources.Get("ServiceGiveawayStarted", "Giveaway started");
            if (action is MessageActionGiveawayResults gr)
                return AppResources.Format("ServiceGiveawayResultsFmt", "Giveaway winners selected: {0}", gr.winners_count);
            if (action is MessageActionTodoCompletions || action is MessageActionTodoAppendTasks)
                return AppResources.Format("ServiceChecklistUpdatedFmt", "{0} updated checklist", who);
            if (action is MessageActionPollAppendAnswer || action is MessageActionPollDeleteAnswer)
                return AppResources.Get("Poll", "Poll");
            if (action is MessageActionSetChatTheme || action is MessageActionSetChatWallPaper)
                return AppResources.Get("ServiceChatAppearanceUpdated", "Chat appearance updated");
            if (action is MessageActionNoForwardsToggle nft)
                return nft.new_value ? AppResources.Get("ServiceSavingRestricted", "Saving content restricted") : AppResources.Get("ServiceSavingAllowed", "Saving content enabled");
            if (action is MessageActionNoForwardsRequest)
                return AppResources.Get("ServiceSavingRestricted", "Saving content updated");
            if (action is MessageActionNewCreatorPending || action is MessageActionChangeCreator)
                return AppResources.Get("ServiceAdminUpdated", "Ownership updated");
            if (action is MessageActionGameScore gs)
                return AppResources.Format("ServiceGameScoreFmt", "{0} scored {1}", who, gs.score);
            if (action is MessageActionPaymentSent || action is MessageActionPaymentSentMe || action is MessageActionPaymentRefunded
                || action is MessageActionPaidMessagesRefunded || action is MessageActionPaidMessagesPrice)
                return AppResources.Get("ServicePayment", "Payment update");
            if (action is MessageActionBotAllowed || action is MessageActionWebViewDataSent || action is MessageActionWebViewDataSentMe
                || action is MessageActionManagedBotCreated)
                return AppResources.Get("ServiceBotConnected", "Bot updated");
            if (action is MessageActionHistoryClear) return AppResources.Get("ServiceHistoryCleared", "History cleared");
            if (action is MessageActionContactSignUp) return AppResources.Format("ServiceContactSignUp", "{0} joined Telegram", who);
            return AppResources.Get("ServiceNotification", "Notification");
        }

        private static string FormatTtlPeriodLabel(int periodSeconds)
        {
            if (periodSeconds <= 0) return string.Empty;
            if (periodSeconds < 3600) return Math.Max(1, periodSeconds / 60).ToString(CultureInfo.InvariantCulture) + "m";
            if (periodSeconds < 86400) return Math.Max(1, periodSeconds / 3600).ToString(CultureInfo.InvariantCulture) + "h";
            return AppResources.Format("DaysCountFmt", "{0} days", Math.Max(1, periodSeconds / 86400));
        }

        public static string FormatFileSize(long bytes, bool showZero = false)
        {
            string uB = AppResources.Get("UnitBytes", "Б");
            if (bytes <= 0) return showZero ? ("0 " + uB) : string.Empty;
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " " + uB;
            if (bytes < 1024 * 1024)
            {
                double kb = bytes / 1024.0;
                return kb.ToString(kb >= 100.0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + AppResources.Get("UnitKB", "КБ");
            }
            if (bytes < 1024L * 1024 * 1024)
            {
                double mb = bytes / (1024.0 * 1024.0);
                return mb.ToString("0.0", CultureInfo.InvariantCulture) + " " + AppResources.Get("UnitMB", "МБ");
            }
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " " + AppResources.Get("UnitGB", "ГБ");
        }

        public static string FormatDuration(double totalSeconds)
        {
            if (totalSeconds <= 0) return "0:00";
            int secs = (int)Math.Round(totalSeconds);
            int mins = secs / 60;
            int rem = secs % 60;
            if (mins >= 60)
            {
                int hrs = mins / 60;
                mins %= 60;
                return string.Format(CultureInfo.InvariantCulture, "{0}:{1:D2}:{2:D2}", hrs, mins, rem);
            }
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:D2}", mins, rem);
        }

        public static string FormatViews(int views)
        {
            if (views <= 0) return string.Empty;
            if (views >= 1000000) return (views / 1000000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M";
            if (views >= 1000) return (views / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            return views.ToString(CultureInfo.InvariantCulture);
        }

        public static bool TryGetPhotoDimensions(Photo photo, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (photo?.sizes == null) return false;
            foreach (var sz in photo.sizes)
            {
                int w = 0, h = 0;
                if (sz is PhotoSize ps) { w = ps.w; h = ps.h; }
                else if (sz is PhotoSizeProgressive psp) { w = psp.w; h = psp.h; }
                else if (sz is PhotoCachedSize pcs) { w = pcs.w; h = pcs.h; }
                if (w > width && h > 0)
                {
                    width = w;
                    height = h;
                }
            }
            return width > 0 && height > 0;
        }

        public static void ComputeChatPhotoBox(int pw, int ph, bool isChannelPost, out double boxW, out double boxH)
        {
            double maxW = isChannelPost ? 236.0 : 204.0;
            double maxH = isChannelPost ? 224.0 : 216.0;
            double minW = isChannelPost ? 96.0 : 84.0;
            double minH = isChannelPost ? 72.0 : 64.0;
            if (pw <= 0 || ph <= 0)
            {
                boxW = isChannelPost ? 216.0 : 188.0;
                boxH = isChannelPost ? 152.0 : 140.0;
                return;
            }
            double scale = Math.Min(1.0, Math.Min(maxW / pw, maxH / ph));
            boxW = Math.Max(minW, Math.Round(pw * scale));
            boxH = Math.Max(minH, Math.Round(ph * scale));
        }

        public static string FormatDateHeader(DateTime dtUtc)
        {
            if (dtUtc == default(DateTime)) return string.Empty;
            try
            {
                var dt = dtUtc.Kind == DateTimeKind.Utc ? dtUtc.ToLocalTime() : dtUtc;
                var today = DateTime.Now.Date;
                if (dt.Date == today) return AppResources.Get("Today", "Today");
                if (dt.Date == today.AddDays(-1)) return AppResources.Get("Yesterday", "Yesterday");
                var culture = AppResources.GetCurrentCulture();
                if (dt.Year == today.Year) return dt.ToString("d MMMM", culture);
                return dt.ToString("d MMMM yyyy", culture);
            }
            catch
            {
                return string.Empty;
            }
        }

        public static string FormatShortTime(DateTime dtUtc)
        {
            if (dtUtc == default(DateTime)) return string.Empty;
            try
            {
                var dt = dtUtc.Kind == DateTimeKind.Utc ? dtUtc.ToLocalTime() : dtUtc;
                var now = DateTime.Now;
                var culture = AppResources.GetCurrentCulture();
                if (dt.Date == now.Date) return dt.ToString("HH:mm", CultureInfo.InvariantCulture);
                if ((now.Date - dt.Date).TotalDays < 7) return dt.ToString("ddd", culture);
                return dt.ToString("dd.MM.yy", CultureInfo.InvariantCulture);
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
                if (user.IsBot) return AppResources.Get("Bot", "Bot").ToLowerInvariant();
                var st = user.status;
                if (st is UserStatusOnline) return AppResources.Get("OnlineLower", "online");
                if (st is UserStatusOffline offline && offline.was_online != default(DateTime))
                {
                    var dt = offline.was_online.Kind == DateTimeKind.Utc ? offline.was_online.ToLocalTime() : offline.was_online;
                    if (dt.Date == DateTime.Now.Date) return AppResources.Format("LastSeenTodayTime", "last seen today at {0}", dt.ToString("HH:mm"));
                    if (dt.Date == DateTime.Now.Date.AddDays(-1)) return AppResources.Format("LastSeenYesterdayTime", "last seen yesterday at {0}", dt.ToString("HH:mm"));
                    return AppResources.Format("LastSeenDateTime", "last seen {0}", dt.ToString("dd.MM.yyyy HH:mm"));
                }
                if (st is UserStatusRecently) return AppResources.Get("LastSeenRecently", "last seen recently");
                if (st is UserStatusLastWeek) return AppResources.Get("LastSeenWithinWeek", "last seen within a week");
                if (st is UserStatusLastMonth) return AppResources.Get("LastSeenWithinMonth", "last seen within a month");
            }
            return AppResources.Get("Offline", "offline");
        }
    }

    public class DialogItem : NotifyBase
    {
        public Dialog RawDialog { get; set; }
        public Peer Peer { get; set; }
        public IPeerInfo With { get; set; }

        private string _title;
        public string Title
        {
            get => _title;
            set { if (_title != value) { _title = value; RaisePropertyChanged(); } }
        }

        private string _senderPrefix;
        public string SenderPrefix
        {
            get => _senderPrefix;
            set
            {
                if (_senderPrefix != value)
                {
                    _senderPrefix = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(SenderPrefixVisibility));
                    RaisePropertyChanged(nameof(EffectiveSenderPrefixVisibility));
                }
            }
        }
        public Visibility SenderPrefixVisibility => string.IsNullOrEmpty(_senderPrefix) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility EffectiveSenderPrefixVisibility => !string.IsNullOrEmpty(_typingText) || (string.IsNullOrEmpty(_senderPrefix) && !HasDraft)
            ? Visibility.Collapsed : Visibility.Visible;

        private string _preview;
        public string Preview
        {
            get => _preview;
            set
            {
                if (_preview != value)
                {
                    _preview = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(DisplayPreview));
                }
            }
        }

        private string _draftText;
        public string DraftText
        {
            get => _draftText;
            set
            {
                if (!string.Equals(_draftText, value, StringComparison.Ordinal))
                {
                    _draftText = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(HasDraft));
                    RaisePropertyChanged(nameof(EffectiveSenderPrefix));
                    RaisePropertyChanged(nameof(EffectiveSenderPrefixBrush));
                    RaisePropertyChanged(nameof(EffectiveSenderPrefixVisibility));
                    RaisePropertyChanged(nameof(DisplayPreview));
                    RaisePropertyChanged(nameof(DisplayPreviewBrush));
                }
            }
        }

        public bool HasDraft => !string.IsNullOrWhiteSpace(_draftText);
        public string EffectiveSenderPrefix => !string.IsNullOrEmpty(_typingText)
            ? string.Empty
            : (HasDraft ? AppResources.Get("DraftPrefix", "Draft:") : _senderPrefix);
        public Brush EffectiveSenderPrefixBrush => HasDraft
            ? PeerUiHelper.ErrorRedBrush
            : PeerUiHelper.TelegramAccentBrush;

        private string _typingText;
        public string TypingText
        {
            get => _typingText;
            set
            {
                if (_typingText != value)
                {
                    _typingText = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(DisplayPreview));
                    RaisePropertyChanged(nameof(DisplayPreviewBrush));
                    RaisePropertyChanged(nameof(EffectiveSenderPrefix));
                    RaisePropertyChanged(nameof(EffectiveSenderPrefixVisibility));
                }
            }
        }

        public string DisplayPreview => !string.IsNullOrEmpty(_typingText)
            ? _typingText
            : (HasDraft ? _draftText.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim() : _preview);
        public Brush DisplayPreviewBrush => !string.IsNullOrEmpty(_typingText)
            ? PeerUiHelper.TelegramAccentBrush
            : PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));

        private string _timeText;
        public string TimeText
        {
            get => _timeText;
            set { if (_timeText != value) { _timeText = value; RaisePropertyChanged(); } }
        }

        private int _unreadCount;
        public int UnreadCount
        {
            get => _unreadCount;
            set
            {
                if (_unreadCount != value)
                {
                    _unreadCount = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(UnreadText));
                    RaisePropertyChanged(nameof(UnreadVisibility));
                    RaisePropertyChanged(nameof(PinnedVisibility));
                }
            }
        }
        public string UnreadText => _unreadCount <= 0
            ? string.Empty
            : (_unreadCount > 999 ? string.Format(CultureInfo.InvariantCulture, "{0:0.#}K", _unreadCount / 1000.0) : _unreadCount.ToString(CultureInfo.InvariantCulture));
        public Visibility UnreadVisibility => _unreadCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        private bool _isMuted;
        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (_isMuted != value)
                {
                    _isMuted = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(MutedVisibility));
                    RaisePropertyChanged(nameof(BadgeBrush));
                }
            }
        }
        public Visibility MutedVisibility => _isMuted ? Visibility.Visible : Visibility.Collapsed;

        private bool _isPinned;
        public bool IsPinned
        {
            get => _isPinned;
            set
            {
                if (_isPinned != value)
                {
                    _isPinned = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(PinnedVisibility));
                    RaisePropertyChanged(nameof(RowBackground));
                }
            }
        }
        public Visibility PinnedVisibility => _isPinned && _unreadCount == 0 ? Visibility.Visible : Visibility.Collapsed;

        public bool IsChannel { get; set; }
        public bool IsGroup { get; set; }
        public bool IsVerified { get; set; }
        public bool IsSavedMessages { get; set; }

        private bool _isOnline;
        public bool IsOnline
        {
            get => _isOnline;
            set
            {
                if (_isOnline != value)
                {
                    _isOnline = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(OnlineDotVisibility));
                }
            }
        }

        public Brush RowBackground => _isPinned
            ? PeerUiHelper.GetThemeBrush("PinnedRowBrush", Color.FromArgb(255, 21, 21, 21))
            : PeerUiHelper.TransparentBrush;

        public Visibility ChannelIconVisibility => IsChannel ? Visibility.Visible : Visibility.Collapsed;
        public Visibility GroupIconVisibility => IsGroup ? Visibility.Visible : Visibility.Collapsed;
        public Visibility VerifiedVisibility => IsVerified ? Visibility.Visible : Visibility.Collapsed;
        public Visibility OnlineDotVisibility => _isOnline ? Visibility.Visible : Visibility.Collapsed;

        public Brush BadgeBrush => _isMuted
            ? PeerUiHelper.MutedBadgeBrush
            : PeerUiHelper.TelegramAccentBrush;

        private string _statusGlyph;
        public string StatusGlyph
        {
            get => _statusGlyph;
            set
            {
                if (_statusGlyph != value)
                {
                    _statusGlyph = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(StatusGlyphVisibility));
                }
            }
        }
        public Visibility StatusGlyphVisibility => string.IsNullOrEmpty(_statusGlyph) ? Visibility.Collapsed : Visibility.Visible;

        public string Initials { get; set; }
        public SolidColorBrush AvatarBrush { get; set; }
        public long PhotoId { get; set; }

        private ImageSource _avatarImage;
        public ImageSource AvatarImage
        {
            get => _avatarImage;
            set
            {
                if (_avatarImage != value)
                {
                    _avatarImage = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(AvatarImageVisibility));
                    RaisePropertyChanged(nameof(InitialsVisibility));
                    RaisePropertyChanged(nameof(LettersVisibility));
                }
            }
        }

        public Visibility AvatarImageVisibility => _avatarImage != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility InitialsVisibility => _avatarImage == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LettersVisibility => _avatarImage == null && !IsSavedMessages ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SavedIconVisibility => IsSavedMessages ? Visibility.Visible : Visibility.Collapsed;
    }

    public class ContactItem : NotifyBase
    {
        public UserBase User { get; set; }
        public long UserId { get; set; }
        public string FullName { get; set; }
        public string StatusText { get; set; }
        public string Username { get; set; }
        public bool IsOnline { get; set; }
        public bool IsVerified { get; set; }
        public Visibility OnlineDotVisibility => IsOnline ? Visibility.Visible : Visibility.Collapsed;
        public Visibility VerifiedVisibility => IsVerified ? Visibility.Visible : Visibility.Collapsed;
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
                RaisePropertyChanged(nameof(AvatarImageVisibility));
                RaisePropertyChanged(nameof(InitialsVisibility));
            }
        }

        public Visibility AvatarImageVisibility => _avatarImage != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility InitialsVisibility => _avatarImage == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public class PollOptionItem : NotifyBase
    {
        public string OptionId { get; set; }
        public string Text { get; set; }
        public string PercentText { get; set; }
        public double ProgressRatio { get; set; }
        public bool IsChosen { get; set; }
        public string ChosenGlyph => IsChosen ? "\uE73E " : string.Empty;
        public bool CanVote { get; set; }
        public int MessageId { get; set; }
    }

    public class MessageItem : NotifyBase
    {
        public MessageBase RawMessage { get; set; }
        public int MessageId { get; set; }
        public DateTime OptimisticUtc { get; set; }
        public bool IsOut { get; set; }
        public bool IsService { get; set; }
        public bool IsDateSeparator { get; set; }
        public bool IsChannelPost { get; set; }
        public MessageMediaKind MediaKind { get; set; }

        public string DateSeparatorText { get; set; }
        public Visibility DateSeparatorVisibility => IsDateSeparator ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ServiceVisibility => IsService && !IsDateSeparator ? Visibility.Visible : Visibility.Collapsed;

        // Service card community / photo preview
        public long ServiceCommunityId { get; set; }
        public Peer ServiceTargetPeer { get; set; }
        private bool _hasServiceCardImage;
        public bool HasServiceCardImage
        {
            get => _hasServiceCardImage;
            set
            {
                if (_hasServiceCardImage != value)
                {
                    _hasServiceCardImage = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(ServiceCardImageVisibility));
                    RaisePropertyChanged(nameof(ServiceInitialsVisibility));
                    RaisePropertyChanged(nameof(ServiceImageLoadedVisibility));
                }
            }
        }
        public Visibility ServiceCardImageVisibility => IsService && _hasServiceCardImage ? Visibility.Visible : Visibility.Collapsed;
        private string _serviceInitials;
        public string ServiceInitials
        {
            get => _serviceInitials;
            set { if (!string.Equals(_serviceInitials, value, StringComparison.Ordinal)) { _serviceInitials = value; RaisePropertyChanged(); } }
        }
        public SolidColorBrush ServiceAvatarBrush { get; set; }
        private ImageSource _serviceImage;
        public ImageSource ServiceImage
        {
            get => _serviceImage;
            set
            {
                if (_serviceImage != value)
                {
                    _serviceImage = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(ServiceInitialsVisibility));
                    RaisePropertyChanged(nameof(ServiceImageLoadedVisibility));
                }
            }
        }
        public Visibility ServiceInitialsVisibility => IsService && _hasServiceCardImage && _serviceImage == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ServiceImageLoadedVisibility => IsService && _hasServiceCardImage && _serviceImage != null ? Visibility.Visible : Visibility.Collapsed;

        public bool IsSticker => MediaKind == MessageMediaKind.Sticker && !IsService && !IsDateSeparator;
        public Visibility StickerOnlyVisibility => IsSticker ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BubbleVisibility => !IsService && !IsDateSeparator && !IsSticker ? Visibility.Visible : Visibility.Collapsed;

        public HorizontalAlignment BubbleAlignment => IsChannelPost
            ? HorizontalAlignment.Stretch
            : (IsOut ? HorizontalAlignment.Right : HorizontalAlignment.Left);

        public HorizontalAlignment StickerAlignment => IsOut ? HorizontalAlignment.Right : HorizontalAlignment.Left;

        private bool _isGroupedWithPrevious;
        public bool IsGroupedWithPrevious
        {
            get => _isGroupedWithPrevious;
            set
            {
                if (_isGroupedWithPrevious != value)
                {
                    _isGroupedWithPrevious = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(BubbleMargin));
                    RaisePropertyChanged(nameof(TailInVisibility));
                    RaisePropertyChanged(nameof(TailOutVisibility));
                }
            }
        }

        public Thickness BubbleMargin
        {
            get
            {
                double top = _isGroupedWithPrevious ? 1 : 5;
                if (IsChannelPost) return new Thickness(10, top, 10, 3);
                if (IsOut) return new Thickness(48, top, _isGroupedWithPrevious ? 14 : 6, 1);
                return new Thickness(_isGroupedWithPrevious ? 14 : 6, top, 48, 1);
            }
        }

        public Visibility TailInVisibility => !IsOut && !IsChannelPost && !_isGroupedWithPrevious && BubbleVisibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TailOutVisibility => IsOut && !IsChannelPost && !_isGroupedWithPrevious && BubbleVisibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

        public Brush BubbleBackground { get; set; }
        public Brush BubbleBorder { get; set; }
        public Brush TextForeground { get; set; }
        public Brush MetaForeground { get; set; }

        private bool _isFailed;
        public bool IsFailed
        {
            get => _isFailed;
            set
            {
                _isFailed = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(FailedVisibility));
                RaisePropertyChanged(nameof(StatusBrush));
            }
        }

        public Visibility FailedVisibility => _isFailed ? Visibility.Visible : Visibility.Collapsed;
        public string FailedText { get; set; } = AppResources.Get("TapToRetry", "Tap to retry");
        public Brush StatusBrush => _isFailed
            ? PeerUiHelper.ErrorRedBrush
            : PeerUiHelper.TelegramAccentBrush;

        public string SenderName { get; set; }
        public Visibility SenderVisibility { get; set; }
        public SolidColorBrush SenderBrush { get; set; }

        public string SenderRank { get; set; }
        public Visibility SenderRankVisibility => !string.IsNullOrWhiteSpace(SenderRank) ? Visibility.Visible : Visibility.Collapsed;

        private bool _isBookmarked;
        public bool IsBookmarked
        {
            get => _isBookmarked;
            set
            {
                if (_isBookmarked != value)
                {
                    _isBookmarked = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(BookmarkBadgeVisibility));
                }
            }
        }
        public Visibility BookmarkBadgeVisibility => _isBookmarked ? Visibility.Visible : Visibility.Collapsed;

        public string InteractiveActionKind { get; set; }
        public Peer StoryPeer { get; set; }
        public int StoryId { get; set; }
        public double GeoLat { get; set; }
        public double GeoLon { get; set; }
        public long ContactUserId { get; set; }
        public string PhotoPixelSummary { get; set; }

        public string ForwardedFrom { get; set; }
        public Visibility ForwardVisibility => string.IsNullOrEmpty(ForwardedFrom) ? Visibility.Collapsed : Visibility.Visible;

        private int _replyToMessageId;
        public int ReplyToMessageId
        {
            get => _replyToMessageId;
            set { if (_replyToMessageId != value) { _replyToMessageId = value; RaisePropertyChanged(); } }
        }
        private string _replySender;
        public string ReplySender
        {
            get => _replySender;
            set { if (!string.Equals(_replySender, value, StringComparison.Ordinal)) { _replySender = value; RaisePropertyChanged(); } }
        }
        private string _replyText;
        public string ReplyText
        {
            get => _replyText;
            set
            {
                if (!string.Equals(_replyText, value, StringComparison.Ordinal))
                {
                    _replyText = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(ReplyVisibility));
                }
            }
        }
        public Visibility ReplyVisibility => string.IsNullOrEmpty(_replyText) ? Visibility.Collapsed : Visibility.Visible;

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

        private string _editedText;
        public string EditedText
        {
            get => _editedText;
            set { _editedText = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(EditedVisibility)); }
        }
        public Visibility EditedVisibility => string.IsNullOrEmpty(_editedText) ? Visibility.Collapsed : Visibility.Visible;

        private string _viewsText;
        public string ViewsText
        {
            get => _viewsText;
            set
            {
                if (!string.Equals(_viewsText, value, StringComparison.Ordinal))
                {
                    _viewsText = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(ViewsVisibility));
                }
            }
        }
        public Visibility ViewsVisibility => string.IsNullOrEmpty(_viewsText) ? Visibility.Collapsed : Visibility.Visible;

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

        public Visibility StatusVisibility => IsOut && !IsChannelPost && !IsService ? Visibility.Visible : Visibility.Collapsed;

        // Photo
        public Photo PhotoMedia { get; set; }
        public int PhotoSizeBytes { get; set; }
        public bool IsPhoto => PhotoMedia != null;
        public double PhotoDisplayWidth { get; set; } = 188;
        public double PhotoDisplayHeight { get; set; } = 140;
        public double PhotoDisplayMaxWidth { get; set; } = 236;
        public double PhotoDisplayMaxHeight { get; set; } = 224;
        public double PhotoPlaceholderWidth { get; set; } = 188;
        public double PhotoPlaceholderHeight { get; set; } = 140;
        public double StickerDisplayWidth { get; set; } = 170;
        public double StickerDisplayHeight { get; set; } = 170;

        // Inline Translation & Message Effects
        private string _translatedText;
        public string TranslatedText
        {
            get => _translatedText;
            set
            {
                if (_translatedText != value)
                {
                    _translatedText = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(TranslatedVisibility));
                }
            }
        }
        public Visibility TranslatedVisibility => !string.IsNullOrWhiteSpace(_translatedText) ? Visibility.Visible : Visibility.Collapsed;

        public long EffectId { get; set; }
        private string _effectEmoticon;
        public string EffectEmoticon
        {
            get => _effectEmoticon;
            set
            {
                if (_effectEmoticon != value)
                {
                    _effectEmoticon = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(EffectBadgeVisibility));
                }
            }
        }
        public Visibility EffectBadgeVisibility => !string.IsNullOrEmpty(_effectEmoticon) ? Visibility.Visible : Visibility.Collapsed;

        // Document / Video / Sticker / Voice / Audio
        public Document DocumentMedia { get; set; }
        public string DocumentFileName { get; set; }
        public string DocumentSizeText { get; set; }
        public string DurationText { get; set; }
        public string AudioTitle { get; set; }
        public string AudioSubtitle { get; set; }

        private string _playbackSpeedLabel = "1x";
        public string PlaybackSpeedLabel
        {
            get => _playbackSpeedLabel;
            set
            {
                if (!string.Equals(_playbackSpeedLabel, value, StringComparison.Ordinal))
                {
                    _playbackSpeedLabel = value;
                    RaisePropertyChanged();
                }
            }
        }
        public string StickerEmoji { get; set; }
        public string LocalMediaPath { get; set; }

        private ImageSource _mediaImage;
        public ImageSource MediaImage
        {
            get => _mediaImage;
            set
            {
                _mediaImage = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(PhotoImageVisibility));
                RaisePropertyChanged(nameof(StickerImageVisibility));
                RaisePropertyChanged(nameof(StickerFallbackVisibility));
                RaisePropertyChanged(nameof(VideoThumbVisibility));
                RaisePropertyChanged(nameof(RoundThumbVisibility));
                RaisePropertyChanged(nameof(RectVideoThumbVisibility));
            }
        }

        private bool _isDownloading;
        public bool IsDownloading
        {
            get => _isDownloading;
            set
            {
                _isDownloading = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(DownloadVisibility));
            }
        }
        public Visibility DownloadVisibility => _isDownloading ? Visibility.Visible : Visibility.Collapsed;

        private double _downloadProgress;
        public double DownloadProgress
        {
            get => _downloadProgress;
            set { _downloadProgress = value; RaisePropertyChanged(); }
        }

        private bool _isPlaying;
        public bool IsPlaying
        {
            get => _isPlaying;
            set
            {
                _isPlaying = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(PlayGlyph));
            }
        }
        private MessageEntity[] _entities;
        public MessageEntity[] Entities
        {
            get => _entities;
            set { _entities = value; RaisePropertyChanged(); }
        }

        public bool HasSpoilers { get; set; }

        private bool _spoilersRevealed;
        public bool SpoilersRevealed
        {
            get => _spoilersRevealed;
            set { if (_spoilersRevealed != value) { _spoilersRevealed = value; RaisePropertyChanged(); } }
        }

        private ObservableCollection<ReactionChipItem> _reactions;
        public ObservableCollection<ReactionChipItem> Reactions
        {
            get => _reactions;
            set
            {
                _reactions = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(ReactionsVisibility));
            }
        }
        public Visibility ReactionsVisibility => _reactions != null && _reactions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        public ObservableCollection<WaveformBarItem> WaveformBars { get; set; }
        public Visibility WaveformVisibility => MediaKind == MessageMediaKind.Voice && WaveformBars != null && WaveformBars.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        private ObservableCollection<TimestampChipItem> _timestampChips;
        public ObservableCollection<TimestampChipItem> TimestampChips
        {
            get => _timestampChips;
            set
            {
                _timestampChips = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(TimestampChipsVisibility));
            }
        }
        public Visibility TimestampChipsVisibility => _timestampChips != null && _timestampChips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        public double MessageFontSize { get; set; } = 15.0;
        public long GroupedId { get; set; }
        public System.Collections.Generic.List<int> AlbumMessageIds { get; set; }
        public System.Collections.Generic.List<AlbumPhotoSlot> FullAlbumSlots { get; set; }
        public ObservableCollection<AlbumPhotoSlot> AlbumItems { get; set; }
        public Visibility AlbumGridVisibility => AlbumItems != null && AlbumItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        private Uri _inlineVideoUri;
        public Uri InlineVideoUri
        {
            get => _inlineVideoUri;
            set
            {
                if (_inlineVideoUri != value)
                {
                    _inlineVideoUri = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(InlineGifPlayerVisibility));
                    RaisePropertyChanged(nameof(PlayOverlayVisibility));
                }
            }
        }
        public Visibility InlineGifPlayerVisibility => MediaKind == MessageMediaKind.Gif && _inlineVideoUri != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlayOverlayVisibility => InlineGifPlayerVisibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        public bool ShowTranscribeButton { get; set; }
        public Visibility TranscribeButtonVisibility => ShowTranscribeButton && MediaKind == MessageMediaKind.Voice ? Visibility.Visible : Visibility.Collapsed;

        private string _transcribedText;
        public string TranscribedText
        {
            get => _transcribedText;
            set
            {
                if (_transcribedText != value)
                {
                    _transcribedText = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(TranscribedVisibility));
                }
            }
        }
        public Visibility TranscribedVisibility => !string.IsNullOrWhiteSpace(_transcribedText) ? Visibility.Visible : Visibility.Collapsed;

        public string PlayGlyph => _isPlaying ? "\uE769" : "\uE768";

        public Visibility PhotoCardVisibility => MediaKind == MessageMediaKind.Photo && AlbumGridVisibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PhotoLoadingVisibility => PhotoCardVisibility == Visibility.Visible && _mediaImage == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PhotoImageVisibility => PhotoCardVisibility == Visibility.Visible && _mediaImage != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StickerImageVisibility => IsSticker && _mediaImage != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StickerFallbackVisibility => IsSticker && _mediaImage == null ? Visibility.Visible : Visibility.Collapsed;

        public Visibility VideoCardVisibility => (MediaKind == MessageMediaKind.Video || MediaKind == MessageMediaKind.Gif || MediaKind == MessageMediaKind.RoundVideo)
            ? Visibility.Visible : Visibility.Collapsed;
        public bool IsRoundVideo => MediaKind == MessageMediaKind.RoundVideo;
        public Visibility VideoThumbVisibility => VideoCardVisibility == Visibility.Visible && _mediaImage != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RoundThumbVisibility => VideoCardVisibility == Visibility.Visible && IsRoundVideo && _mediaImage != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RectVideoThumbVisibility => VideoCardVisibility == Visibility.Visible && !IsRoundVideo && _mediaImage != null ? Visibility.Visible : Visibility.Collapsed;
        public double VideoFrameWidth => MediaKind == MessageMediaKind.RoundVideo ? 180.0 : 212.0;
        public double VideoFrameHeight => MediaKind == MessageMediaKind.RoundVideo ? 180.0 : 146.0;
        public CornerRadius VideoFrameCorner => MediaKind == MessageMediaKind.RoundVideo ? new CornerRadius(90) : new CornerRadius(2);

        public int TtlSeconds { get; set; }
        public string TtlBadgeText => TtlSeconds == 0x7FFFFFFF
            ? AppResources.Get("ViewOnceShort", "1x")
            : (TtlSeconds > 0 ? TtlSeconds.ToString(CultureInfo.InvariantCulture) + "s" : string.Empty);
        public Visibility TtlBadgeVisibility => TtlSeconds > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Bot inline keyboard buttons
        public ObservableCollection<InlineBotButtonRowItem> InlineButtonRows { get; set; }
        public Visibility InlineButtonsVisibility => InlineButtonRows != null && InlineButtonRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        public Visibility AudioCardVisibility => (MediaKind == MessageMediaKind.Voice || MediaKind == MessageMediaKind.Audio)
            ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DocCardVisibility => MediaKind == MessageMediaKind.Document ? Visibility.Visible : Visibility.Collapsed;

        // WebPage preview
        public string WebPageUrl { get; set; }
        public string WebPageSiteName { get; set; }
        public string WebPageTitle { get; set; }
        public string WebPageDescription { get; set; }
        public Visibility WebPageVisibility => !string.IsNullOrEmpty(WebPageUrl)
            && (!string.IsNullOrEmpty(WebPageTitle) || !string.IsNullOrEmpty(WebPageDescription) || !string.IsNullOrEmpty(WebPageSiteName))
            ? Visibility.Visible : Visibility.Collapsed;

        // Poll
        public string PollQuestion { get; set; }
        public string PollMetaText { get; set; }
        public string PollSolution { get; set; }
        public Visibility PollSolutionVisibility => !string.IsNullOrWhiteSpace(PollSolution) ? Visibility.Visible : Visibility.Collapsed;
        public ObservableCollection<PollOptionItem> PollOptions { get; set; }
        public Visibility PollVisibility => PollOptions != null && PollOptions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Checklist (To-Do)
        public string TodoTitle { get; set; }
        public ObservableCollection<TodoRowItem> TodoItems { get; set; }
        public Visibility TodoCardVisibility => TodoItems != null && TodoItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Multi-Select state for batch Forward / Copy / Delete
        private bool _isMultiSelected;
        public bool IsMultiSelected
        {
            get => _isMultiSelected;
            set
            {
                if (_isMultiSelected != value)
                {
                    _isMultiSelected = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(MultiSelectBadgeVisibility));
                    RaisePropertyChanged(nameof(MultiSelectOverlayBrush));
                }
            }
        }
        public Visibility MultiSelectBadgeVisibility => _isMultiSelected ? Visibility.Visible : Visibility.Collapsed;
        public Brush MultiSelectOverlayBrush => _isMultiSelected
            ? new SolidColorBrush(Color.FromArgb(44, 36, 161, 222))
            : new SolidColorBrush(Colors.Transparent);
    }

    public class InlineBotButtonItem : NotifyBase
    {
        public int MessageId { get; set; }
        public string Text { get; set; }
        public KeyboardInlineButton RawButton { get; set; }
    }

    public class InlineBotButtonRowItem
    {
        public ObservableCollection<InlineBotButtonItem> Buttons { get; } = new ObservableCollection<InlineBotButtonItem>();
    }

    public class ReplyKeyboardButtonRowItem
    {
        public ObservableCollection<string> Buttons { get; } = new ObservableCollection<string>();
    }

    public class AlbumPhotoSlot : NotifyBase
    {
        public int MessageId { get; set; }
        public Photo Photo { get; set; }
        public string OverlayText { get; set; }
        public Visibility OverlayVisibility => !string.IsNullOrEmpty(OverlayText) ? Visibility.Visible : Visibility.Collapsed;

        private ImageSource _thumbnail;
        public ImageSource Thumbnail
        {
            get => _thumbnail;
            set
            {
                if (_thumbnail != value)
                {
                    _thumbnail = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(LoadingVisibility));
                }
            }
        }
        public Visibility LoadingVisibility => _thumbnail == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public class TodoRowItem : NotifyBase
    {
        public int MessageId { get; set; }
        public int ItemId { get; set; }
        public string Title { get; set; }
        public bool CanToggle { get; set; }

        private bool _isCompleted;
        public bool IsCompleted
        {
            get => _isCompleted;
            set
            {
                if (_isCompleted != value)
                {
                    _isCompleted = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(CheckGlyph));
                    RaisePropertyChanged(nameof(RowOpacity));
                }
            }
        }

        public string CheckGlyph => _isCompleted ? "\uE73A" : "\uE739";
        public double RowOpacity => _isCompleted ? 0.6 : 1.0;
    }

    public class PendingPhotoAttachment : NotifyBase
    {
        public Windows.Storage.StorageFile File { get; set; }
        public byte[] JpegBytes { get; set; }

        private ImageSource _preview;
        public ImageSource Preview
        {
            get => _preview;
            set
            {
                if (!ReferenceEquals(_preview, value))
                {
                    _preview = value;
                    RaisePropertyChanged();
                }
            }
        }
    }

    public class NewsFeedItem : NotifyBase
    {
        public Peer ChannelPeer { get; set; }
        public Channel Channel { get; set; }
        public int MessageId { get; set; }
        public long GroupedId { get; set; }
        public System.Collections.Generic.List<int> AlbumMessageIds { get; set; }
        public System.Collections.Generic.List<AlbumPhotoSlot> FullAlbumSlots { get; set; }
        public Message RawMessage { get; set; }

        public string ChannelTitle { get; set; }
        public string Initials { get; set; }
        public SolidColorBrush AvatarBrush { get; set; }
        public long ChannelPhotoId { get; set; }
        public bool IsVerified { get; set; }
        public Visibility VerifiedVisibility => IsVerified ? Visibility.Visible : Visibility.Collapsed;
        public string TimeText { get; set; }
        public string Text { get; set; }
        public Visibility TextVisibility => string.IsNullOrWhiteSpace(Text) ? Visibility.Collapsed : Visibility.Visible;
        public Photo PrimaryPhoto { get; set; }

        private ImageSource _channelAvatar;
        public ImageSource ChannelAvatar
        {
            get => _channelAvatar;
            set
            {
                _channelAvatar = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(ChannelAvatarVisibility));
                RaisePropertyChanged(nameof(InitialsVisibility));
            }
        }
        public Visibility ChannelAvatarVisibility => _channelAvatar != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility InitialsVisibility => _channelAvatar == null ? Visibility.Visible : Visibility.Collapsed;

        private ImageSource _postImage;
        public ImageSource PostImage
        {
            get => _postImage;
            set
            {
                _postImage = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(PostImageVisibility));
            }
        }
        public ObservableCollection<AlbumPhotoSlot> AlbumItems { get; set; }
        public Visibility AlbumVisibility => AlbumItems != null && AlbumItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PostImageVisibility => PrimaryPhoto != null && AlbumVisibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

        private string _viewsText;
        public string ViewsText
        {
            get => _viewsText;
            set
            {
                if (!string.Equals(_viewsText, value, StringComparison.Ordinal))
                {
                    _viewsText = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(ViewsVisibility));
                }
            }
        }
        public Visibility ViewsVisibility => string.IsNullOrEmpty(_viewsText) ? Visibility.Collapsed : Visibility.Visible;
        public string MediaBadgeText { get; set; }
        public Visibility MediaBadgeVisibility => string.IsNullOrEmpty(MediaBadgeText) ? Visibility.Collapsed : Visibility.Visible;
        public double PostImageMaxWidth { get; set; } = 216;
        public double PostImageMaxHeight { get; set; } = 152;
        public HorizontalAlignment PostImageAlignment { get; set; } = HorizontalAlignment.Left;
    }

    public class WaveformBarItem
    {
        public double BarHeight { get; set; }
    }

    public class EmojiPickerItem
    {
        public string EmojiString { get; set; }
        public string Hex { get; set; }
        public ImageSource Bitmap => TelegramClient.UWP.Utils.EmojiHelper.GetEmojiBitmap(Hex, jumbo: false);
    }

    public class ReactionChipItem
    {
        private static readonly SolidColorBrush ChosenBgBrush = new SolidColorBrush(Color.FromArgb(90, 25, 137, 205));
        private static readonly SolidColorBrush UnchosenBgBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
        private static readonly SolidColorBrush ChosenBorderBrush = new SolidColorBrush(Color.FromArgb(255, 25, 137, 205));
        private static readonly SolidColorBrush UnchosenBorderBrush = new SolidColorBrush(Color.FromArgb(90, 128, 128, 128));

        public int MessageId { get; set; }
        public string Emoji { get; set; }
        public int Count { get; set; }
        public bool IsChosen { get; set; }
        public string DisplayText => Count > 1 ? string.Format("{0} {1}", Emoji, Count) : Emoji;
        public string CountLabel => Count > 1 ? Count.ToString(CultureInfo.InvariantCulture) : string.Empty;
        public Visibility CountVisibility => Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        public ImageSource EmojiBitmap => TelegramClient.UWP.Utils.EmojiHelper.GetEmojiBitmapForString(Emoji, jumbo: false);
        public Visibility EmojiImageVisibility => EmojiBitmap != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EmojiFallbackVisibility => EmojiBitmap == null ? Visibility.Visible : Visibility.Collapsed;
        public Brush ChipBackground => IsChosen ? ChosenBgBrush : UnchosenBgBrush;
        public Brush ChipBorder => IsChosen ? ChosenBorderBrush : UnchosenBorderBrush;
    }

    public class FolderTabItem : NotifyBase
    {
        private static readonly SolidColorBrush SelectedTitleBrush = new SolidColorBrush(Colors.White);
        private static readonly SolidColorBrush UnselectedTitleBrush = new SolidColorBrush(Color.FromArgb(165, 255, 255, 255));

        public int FilterId { get; set; }
        public bool IsAllChats { get; set; }
        public bool IsNewsFeed { get; set; }
        public bool IsContacts { get; set; }
        public DialogFilterBase Filter { get; set; }
        public string Title { get; set; }
        public ObservableCollection<DialogItem> FolderDialogs { get; } = new ObservableCollection<DialogItem>();

        private int _unreadBadge;
        public int UnreadBadge
        {
            get => _unreadBadge;
            set { if (_unreadBadge != value) { _unreadBadge = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(UnreadText)); RaisePropertyChanged(nameof(BadgeVisibility)); } }
        }
        public string UnreadText => _unreadBadge > 99 ? "99+" : _unreadBadge.ToString(CultureInfo.InvariantCulture);
        public Visibility BadgeVisibility => _unreadBadge > 0 ? Visibility.Visible : Visibility.Collapsed;

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(TitleForeground));
                    RaisePropertyChanged(nameof(IndicatorVisibility));
                }
            }
        }

        public Brush TitleForeground => _isSelected ? SelectedTitleBrush : UnselectedTitleBrush;
        public Visibility IndicatorVisibility => _isSelected ? Visibility.Visible : Visibility.Collapsed;
    }

    public class DeviceSessionItem
    {
        public long Hash { get; set; }
        public Authorization RawAuth { get; set; }
        public bool IsCurrent { get; set; }
        public bool IsUnconfirmed { get; set; }
        public string PlatformGlyph { get; set; }
        public string DeviceTitle { get; set; }
        public string AppSubtitle { get; set; }
        public string LocationLine { get; set; }
        public Visibility ConfirmVisibility => IsUnconfirmed && !IsCurrent ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TerminateVisibility => !IsCurrent ? Visibility.Visible : Visibility.Collapsed;
    }

    public class StickerPickerItem : NotifyBase
    {
        public Document Document { get; set; }
        public string Emoji { get; set; }

        private ImageSource _imageSource;
        public ImageSource ImageSource
        {
            get => _imageSource;
            set
            {
                _imageSource = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(FallbackVisibility));
            }
        }

        public Visibility FallbackVisibility => _imageSource == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public class StickerPackTabItem : NotifyBase
    {
        public StickerSet StickerSet { get; set; }
        public string Title { get; set; }
        public bool IsEmojiTab { get; set; }
    }

    public class SharedPhotoItem : NotifyBase
    {
        public int MessageId { get; set; }
        public Photo Photo { get; set; }

        private ImageSource _thumbnail;
        public ImageSource Thumbnail
        {
            get => _thumbnail;
            set { _thumbnail = value; RaisePropertyChanged(); }
        }
    }

    public class ForumTopicChipItem : NotifyBase
    {
        public int TopicId { get; set; }
        public string Title { get; set; }
        public int UnreadCount { get; set; }
        public string DisplayLabel => UnreadCount > 0
            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} · {1}", Title, UnreadCount)
            : Title;

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(ChipBackground));
                    RaisePropertyChanged(nameof(ChipForeground));
                }
            }
        }

        public Brush ChipBackground => _isSelected
            ? (Brush)PeerUiHelper.TelegramAccentBrush
            : PeerUiHelper.GetThemeBrush("AppChromeBrush", Color.FromArgb(255, 42, 42, 42));

        public Brush ChipForeground => _isSelected
            ? (Brush)new SolidColorBrush(Colors.White)
            : PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
    }

    public sealed class TimestampChipItem
    {
        public int MessageId { get; set; }
        public string Label { get; set; }
        public int Seconds { get; set; }
    }

    public class SharedMediaItem : NotifyBase
    {
        public int MessageId { get; set; }
        public Message RawMessage { get; set; }
        public Photo Photo { get; set; }
        public Document Document { get; set; }
        public Peer Peer { get; set; }
        public ChatBase Chat { get; set; }
        public string TabKind { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string DateText { get; set; }
        public string Url { get; set; }
        public string DurationText { get; set; }

        private ImageSource _thumbnail;
        public ImageSource Thumbnail
        {
            get => _thumbnail;
            set { _thumbnail = value; RaisePropertyChanged(); }
        }
    }

    public class MemberItem : NotifyBase
    {
        public UserBase User { get; set; }
        public long UserId { get; set; }
        public string FullName { get; set; }
        public string RoleOrStatus { get; set; }
        public string RawRank { get; set; }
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
                RaisePropertyChanged(nameof(AvatarImageVisibility));
                RaisePropertyChanged(nameof(InitialsVisibility));
            }
        }

        public Visibility AvatarImageVisibility => _avatarImage != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility InitialsVisibility => _avatarImage == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public class SavedReactionTagItem : NotifyBase
    {
        public Reaction Reaction { get; set; }
        public string Emoticon { get; set; }
        public string Title { get; set; }
        public int Count { get; set; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(ChipBackground));
                    RaisePropertyChanged(nameof(ChipForeground));
                }
            }
        }

        public string DisplayLabel => !string.IsNullOrWhiteSpace(Title)
            ? string.Format(CultureInfo.InvariantCulture, "{0} {1} · {2}", Emoticon, Title, Count)
            : string.Format(CultureInfo.InvariantCulture, "{0} {1}", Emoticon, Count);

        public Brush ChipBackground => _isSelected
            ? new SolidColorBrush(Color.FromArgb(255, 0, 136, 204))
            : PeerUiHelper.GetThemeBrush("AppChromeBrush", Color.FromArgb(255, 40, 40, 40));

        public Brush ChipForeground => _isSelected
            ? new SolidColorBrush(Colors.White)
            : PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
    }

    public class GifPickerItem : NotifyBase
    {
        public Document SavedDoc { get; set; }
        public long InlineQueryId { get; set; }
        public string InlineResultId { get; set; }
        public string ThumbUrl { get; set; }

        private ImageSource _previewImage;
        public ImageSource PreviewImage
        {
            get => _previewImage;
            set
            {
                _previewImage = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(FallbackVisibility));
            }
        }

        public Visibility FallbackVisibility => _previewImage == null ? Visibility.Visible : Visibility.Collapsed;
    }
}
