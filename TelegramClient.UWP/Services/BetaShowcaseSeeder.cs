#if TELEGRAM_BETA
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using TL;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Utils;
using TelegramClient.UWP.Views;
using Windows.UI.Xaml.Controls;

namespace TelegramClient.UWP.Services
{
    public partial class TelegramAppService
    {
        public bool IsBetaShowcaseActive { get; internal set; }

        public void ActivateBetaShowcase()
        {
            BetaShowcaseSeeder.SeedInto(this);
        }

        internal void ApplyBetaSeedState(
            User me,
            IEnumerable<User> users,
            IEnumerable<ChatBase> chats,
            IEnumerable<DialogFilterBase> filters,
            IEnumerable<Dialog> dialogs,
            Dictionary<string, Dictionary<int, MessageBase>> messagesByPeer)
        {
            lock (_cacheLock)
            {
                _users.Clear();
                _cachedContacts.Clear();
                foreach (var u in users)
                {
                    if (u == null) continue;
                    _users[u.id] = u;
                    if (u.id != me.id) _cachedContacts.Add(u);
                }

                _chats.Clear();
                foreach (var c in chats)
                {
                    if (c != null) _chats[c.ID] = c;
                }

                _dialogFilters.Clear();
                _dialogFilters.AddRange(filters);

                _dialogs.Clear();
                _dialogs.AddRange(dialogs);

                _messagesByPeer.Clear();
                foreach (var kv in messagesByPeer)
                    _messagesByPeer[kv.Key] = kv.Value;

                CurrentUserId = me.id;
                CacheCurrentUserProfile(me);
            }
            UpdateTileAndBadge();
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
        }
    }

    /// <summary>
    /// Isolated Russian showcase seeder compiled ONLY under TELEGRAM_BETA for Beta builds and screenshots.
    /// Does not modify any live account data or run in standard Telegram Messenger builds.
    /// </summary>
    public static class BetaShowcaseSeeder
    {
        private static readonly Dictionary<int, string> PretranslatedByMsgId = new Dictionary<int, string>();
        private static StickerSet[] s_betaStickerSets;
        private static readonly Dictionary<long, Document[]> s_betaStickersBySet = new Dictionary<long, Document[]>();

        public static string GetPretranslatedText(Message msg)
        {
            if (msg == null) return null;
            return PretranslatedByMsgId.TryGetValue(msg.id, out var txt) ? txt : null;
        }

        public static StickerSet[] GetBetaStickerSets()
        {
            EnsureBetaStickersBuilt();
            return s_betaStickerSets;
        }

        public static Messages_StickerSet GetBetaStickerSet(StickerSet set)
        {
            EnsureBetaStickersBuilt();
            if (set == null || !s_betaStickersBySet.TryGetValue(set.id, out var docs))
                docs = s_betaStickersBySet.Values.FirstOrDefault() ?? Array.Empty<Document>();
            return new Messages_StickerSet { set = set, documents = docs.Cast<DocumentBase>().ToArray() };
        }

        public static List<SavedReactionTag> GetBetaSavedReactionTags()
        {
            return new List<SavedReactionTag>
            {
                new SavedReactionTag { reaction = new ReactionEmoji { emoticon = "🔥" }, title = "Идеи", count = 3, flags = SavedReactionTag.Flags.has_title },
                new SavedReactionTag { reaction = new ReactionEmoji { emoticon = "📌" }, title = "Задачи", count = 2, flags = SavedReactionTag.Flags.has_title },
                new SavedReactionTag { reaction = new ReactionEmoji { emoticon = "⭐" }, title = "Важное", count = 2, flags = SavedReactionTag.Flags.has_title }
            };
        }

        public static string GetBetaTranslation(int msgId)
        {
            if (PretranslatedByMsgId.TryGetValue(msgId, out var existing)) return existing;
            return "Перевод: классический интерфейс Metro работает плавно и без задержек.";
        }

        public static List<MessageBase> SearchBetaMessagesByTag(Reaction reaction, Dictionary<string, Dictionary<int, MessageBase>> byPeer, long selfId)
        {
            string key = TelegramAppService.GetPeerKey(new PeerUser { user_id = selfId });
            if (byPeer != null && byPeer.TryGetValue(key, out var map))
            {
                string emo = (reaction as ReactionEmoji)?.emoticon ?? "🔥";
                if (emo == "🔥") return map.Values.Where(m => m.ID == 101 || m.ID == 102).ToList();
                if (emo == "📌") return map.Values.Where(m => m.ID == 103).ToList();
                return map.Values.ToList();
            }
            return new List<MessageBase>();
        }

        public static void ActivateAndNavigate(Frame frame)
        {
            var svc = TelegramAppService.Instance;
            svc.LanguageOverride = "ru-RU";
            AppResources.SetLanguageOverride("ru-RU");
            svc.ActivateBetaShowcase();
            if (frame != null)
                frame.Navigate(typeof(ShellView));
        }

        private static void EnsureBetaStickersBuilt()
        {
            if (s_betaStickerSets != null) return;
            var s1 = new StickerSet { id = 90001, access_hash = -1, title = "Живые звёзды", short_name = "beta_stars", count = 3 };
            var s2 = new StickerSet { id = 90002, access_hash = -1, title = "Полёт", short_name = "beta_flight", count = 2 };
            s_betaStickerSets = new[] { s1, s2 };

            var d0 = MakeBetaTgsDoc(-1, "⭐");
            var d1 = MakeBetaTgsDoc(-2, "✈");
            var d2 = MakeBetaTgsDoc(-3, "❤");
            s_betaStickersBySet[90001] = new[] { d0, d2, d1 };
            s_betaStickersBySet[90002] = new[] { d1, d0 };
        }

        private static Document MakeBetaTgsDoc(long id, string altEmoji)
        {
            return new Document
            {
                id = id,
                access_hash = -1,
                mime_type = "application/x-tgsticker",
                size = 2048,
                date = DateTime.UtcNow,
                attributes = new DocumentAttribute[]
                {
                    new DocumentAttributeSticker { alt = altEmoji },
                    new DocumentAttributeImageSize { w = 512, h = 512 }
                }
            };
        }

        internal static void SeedInto(TelegramAppService svc)
        {
            if (svc == null) return;
            EnsureBetaStickersBuilt();
            PretranslatedByMsgId.Clear();

            svc.IsBetaShowcaseActive = true;
            const long selfId = 777001;
            var now = DateTime.UtcNow;

            var me = new User
            {
                id = selfId,
                first_name = "Алексей",
                last_name = "Соколов",
                username = "a_sokolov",
                phone = "79994502819",
                flags = User.Flags.self | User.Flags.has_first_name | User.Flags.has_last_name | User.Flags.has_username | User.Flags.has_phone
            };
            var maria = new User
            {
                id = 777002,
                first_name = "Мария",
                last_name = "Волкова",
                username = "m_volkova",
                status = new UserStatusOnline { expires = now.AddMinutes(15) },
                flags = User.Flags.has_first_name | User.Flags.has_last_name | User.Flags.has_username | User.Flags.has_status | User.Flags.contact | User.Flags.mutual_contact
            };
            var dmitry = new User
            {
                id = 777003,
                first_name = "Дмитрий",
                last_name = "Орлов",
                status = new UserStatusOffline { was_online = now.AddMinutes(-14) },
                flags = User.Flags.has_first_name | User.Flags.has_last_name | User.Flags.has_status | User.Flags.contact
            };
            var kate = new User
            {
                id = 777004,
                first_name = "Екатерина",
                last_name = "Смирнова",
                status = new UserStatusOnline { expires = now.AddMinutes(8) },
                flags = User.Flags.has_first_name | User.Flags.has_last_name | User.Flags.has_status | User.Flags.contact
            };

            var teamChat = new Chat
            {
                id = 880001,
                title = "Команда разработки",
                participants_count = 6,
                date = now.AddHours(-2)
            };
            var techChannel = new Channel
            {
                id = 880002,
                title = "Новости технологий",
                username = "tech_news_ru",
                flags = Channel.Flags.broadcast | Channel.Flags.has_username
            };
            var designChannel = new Channel
            {
                id = 880003,
                title = "Дизайн и интерфейс",
                username = "metro_design",
                flags = Channel.Flags.broadcast | Channel.Flags.has_username
            };

            // Seed folders
            var filters = new List<DialogFilterBase>
            {
                new DialogFilter { id = 2, title = new TextWithEntities { text = "Личные" }, flags = DialogFilter.Flags.contacts | DialogFilter.Flags.non_contacts, pinned_peers = Array.Empty<InputPeer>(), include_peers = Array.Empty<InputPeer>(), exclude_peers = Array.Empty<InputPeer>() },
                new DialogFilter { id = 3, title = new TextWithEntities { text = "Группы" }, flags = DialogFilter.Flags.groups, pinned_peers = Array.Empty<InputPeer>(), include_peers = Array.Empty<InputPeer>(), exclude_peers = Array.Empty<InputPeer>() },
                new DialogFilter { id = 4, title = new TextWithEntities { text = "Каналы" }, flags = DialogFilter.Flags.broadcasts, pinned_peers = Array.Empty<InputPeer>(), include_peers = Array.Empty<InputPeer>(), exclude_peers = Array.Empty<InputPeer>() }
            };

            // Seed Saved Messages
            var savedPeer = new PeerUser { user_id = selfId };
            var savedMsgs = new Dictionary<int, MessageBase>
            {
                [101] = new Message
                {
                    id = 101,
                    peer_id = savedPeer,
                    date = now.AddMinutes(-45),
                    message = "Список идей на релиз: живые стикеры, теги в Избранном и мгновенные уведомления.",
                    flags = Message.Flags.out_
                },
                [102] = new Message
                {
                    id = 102,
                    peer_id = savedPeer,
                    date = now.AddMinutes(-20),
                    message = "Windows 10 Mobile feels super crisp with native animations and translated messages!",
                    flags = Message.Flags.out_
                },
                [103] = new Message
                {
                    id = 103,
                    peer_id = savedPeer,
                    date = now.AddMinutes(-5),
                    message = "Сборка 3.9.4.0 готова к публикации!",
                    flags = Message.Flags.out_,
                    flags2 = Message.Flags2.has_effect,
                    effect = 5046509860389126442
                }
            };
            PretranslatedByMsgId[102] = "Windows 10 Mobile работает плавно благодаря живым анимациям и встроенному переводу сообщений.";

            // Seed chat with Maria (with animated .tgs sticker + translation + effect)
            var mariaPeer = new PeerUser { user_id = 777002 };
            var mariaMsgs = new Dictionary<int, MessageBase>
            {
                [201] = new Message
                {
                    id = 201,
                    peer_id = mariaPeer,
                    from_id = mariaPeer,
                    date = now.AddMinutes(-28),
                    message = "Привет! Как продвигается обновление клиента для Lumia?",
                    flags = Message.Flags.has_from_id
                },
                [202] = new Message
                {
                    id = 202,
                    peer_id = mariaPeer,
                    date = now.AddMinutes(-22),
                    message = "Всё летает! Сделал перевод прямо в чате, облачные GIF и живые анимированные стикеры.",
                    flags = Message.Flags.out_,
                    flags2 = Message.Flags2.has_effect,
                    effect = 5104858069142078462
                },
                [203] = new Message
                {
                    id = 203,
                    peer_id = mariaPeer,
                    from_id = mariaPeer,
                    date = now.AddMinutes(-8),
                    media = new MessageMediaDocument { document = MakeBetaTgsDoc(-1, "⭐"), flags = MessageMediaDocument.Flags.has_document },
                    flags = Message.Flags.has_from_id | Message.Flags.has_media
                },
                [204] = new Message
                {
                    id = 204,
                    peer_id = mariaPeer,
                    from_id = mariaPeer,
                    date = now.AddMinutes(-2),
                    message = "Огонь! И на плитке уведомления теперь считаются идеально.",
                    flags = Message.Flags.has_from_id
                }
            };

            var teamPeer = new PeerChat { chat_id = 880001 };
            var katePeer = new PeerUser { user_id = 777004 };
            var teamMsgs = new Dictionary<int, MessageBase>
            {
                [301] = new Message
                {
                    id = 301,
                    peer_id = teamPeer,
                    from_id = katePeer,
                    date = now.AddMinutes(-12),
                    message = "Коллеги, проверили входящие звонки и пуши — звук и вибрация приходят мгновенно.",
                    flags = Message.Flags.has_from_id
                }
            };

            var techPeer = new PeerChannel { channel_id = 880002 };
            var techMsgs = new Dictionary<int, MessageBase>
            {
                [401] = new Message
                {
                    id = 401,
                    peer_id = techPeer,
                    date = now.AddMinutes(-35),
                    message = "Краткий обзор обновлений мобильных платформ и новых возможностей общения.",
                    views = 1420,
                    flags = Message.Flags.post | Message.Flags.has_views
                }
            };

            var designPeer = new PeerChannel { channel_id = 880003 };
            var designMsgs = new Dictionary<int, MessageBase>
            {
                [501] = new Message
                {
                    id = 501,
                    peer_id = designPeer,
                    date = now.AddMinutes(-18),
                    message = "Классическая типографика и плавные переходы возвращаются в современный вид.",
                    views = 890,
                    flags = Message.Flags.post | Message.Flags.has_views
                }
            };

            var dialogs = new List<Dialog>
            {
                new Dialog { peer = savedPeer, top_message = 103, unread_count = 0, flags = Dialog.Flags.pinned },
                new Dialog { peer = mariaPeer, top_message = 204, unread_count = 2, read_inbox_max_id = 202 },
                new Dialog { peer = teamPeer, top_message = 301, unread_count = 1, read_inbox_max_id = 300 },
                new Dialog { peer = designPeer, top_message = 501, unread_count = 1, read_inbox_max_id = 500 },
                new Dialog
                {
                    peer = techPeer,
                    top_message = 401,
                    unread_count = 1840,
                    read_inbox_max_id = 0,
                    notify_settings = new PeerNotifySettings
                    {
                        flags = PeerNotifySettings.Flags.has_silent | PeerNotifySettings.Flags.has_mute_until,
                        silent = true,
                        mute_until = DateTime.MaxValue
                    }
                }
            };

            svc.ApplyBetaSeedState(me, new[] { me, maria, dmitry, kate }, new ChatBase[] { teamChat, techChannel, designChannel }, filters, dialogs,
                new Dictionary<string, Dictionary<int, MessageBase>>
                {
                    [TelegramAppService.GetPeerKey(savedPeer)] = savedMsgs,
                    [TelegramAppService.GetPeerKey(mariaPeer)] = mariaMsgs,
                    [TelegramAppService.GetPeerKey(teamPeer)] = teamMsgs,
                    [TelegramAppService.GetPeerKey(techPeer)] = techMsgs,
                    [TelegramAppService.GetPeerKey(designPeer)] = designMsgs
                });
        }
    }
}
#endif
