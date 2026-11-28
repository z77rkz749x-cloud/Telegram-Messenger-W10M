using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TL;
using WTelegram;
using TelegramClient.UWP.Resources;
using Windows.Storage;

namespace TelegramClient.UWP.Services
{
    public enum SecretChatState : byte
    {
        Waiting = 0,
        Active = 1,
        Discarded = 2
    }

    public sealed class SecretChatStoredMessage
    {
        public int LocalId { get; set; }
        public long RandomId { get; set; }
        public long FromUserId { get; set; }
        public bool IsOut { get; set; }
        public bool IsService { get; set; }
        public string Text { get; set; }
        public long DateUtcTicks { get; set; }
        public int TtlSeconds { get; set; }
        public long ExpireAtUtcTicks { get; set; }
        public uint ServiceActionCtor { get; set; }
        public int ServiceIntParam { get; set; }
    }

    public sealed class SecretChatRecord
    {
        public int ChatId { get; set; }
        public long AccessHash { get; set; }
        public long AdminId { get; set; }
        public long ParticipantId { get; set; }
        public long PartnerUserId { get; set; }
        public SecretChatState State { get; set; }
        public byte[] MyDhSecret { get; set; }
        public byte[] AuthKey { get; set; }
        public long KeyFingerprint { get; set; }
        public int TtlSeconds { get; set; }
        public int InSeqNo { get; set; }
        public int OutSeqNo { get; set; }
        public int Layer { get; set; } = SecretChatCrypto.CurrentSecretLayer;
        public int NextLocalMsgId { get; set; } = 1;
        public int ReadInboxMaxId { get; set; }
        public int ReadOutboxMaxId { get; set; }
        public int UnreadCount { get; set; }
        public long CreatedUtcTicks { get; set; }
        public List<SecretChatStoredMessage> Messages { get; } = new List<SecretChatStoredMessage>();
    }

    public sealed class SecretChatManager
    {
        public const long SecretChatPeerOffset = 2000000000L;
        private const string FileMagic = "TGSC1";

        private readonly object _lock = new object();
        private readonly Dictionary<int, SecretChatRecord> _chats = new Dictionary<int, SecretChatRecord>();
        private int _loadedSlot = -1;

        public static bool IsSecretChatPeer(Peer peer)
            => peer is PeerChat pc && pc.chat_id >= SecretChatPeerOffset;

        public static Peer MakeSecretPeer(int secretChatId)
            => new PeerChat { chat_id = SecretChatPeerOffset + unchecked((uint)secretChatId) };

        public static int GetSecretChatId(Peer peer)
            => peer is PeerChat pc && pc.chat_id >= SecretChatPeerOffset
                ? unchecked((int)(uint)(pc.chat_id - SecretChatPeerOffset))
                : 0;

        public static string GetStorePath(int slot)
            => Path.Combine(ApplicationData.Current.LocalFolder.Path, "secret_chats_slot" + slot.ToString(CultureInfo.InvariantCulture) + ".bin");

        public void EnsureLoadedForSlot(int slot)
        {
            lock (_lock)
            {
                if (_loadedSlot == slot) return;
                LoadSlotLocked(slot);
            }
        }

        public void ReloadForSlot(int slot)
        {
            lock (_lock)
            {
                LoadSlotLocked(slot);
            }
        }

        public void DeleteSlotFile(int slot)
        {
            lock (_lock)
            {
                _chats.Clear();
                _loadedSlot = slot;
                try
                {
                    string path = GetStorePath(slot);
                    if (File.Exists(path)) File.Delete(path);
                }
                catch { }
            }
        }

        public IList<SecretChatRecord> GetAllRecordsSnapshot(int slot)
        {
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                PruneAllExpiredLocked();
                return _chats.Values.ToList();
            }
        }

        public SecretChatRecord GetRecord(int slot, int chatId)
        {
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (_chats.TryGetValue(chatId, out var rec))
                {
                    PruneExpiredLocked(rec);
                    return rec;
                }
                return null;
            }
        }

        public void RegisterOutgoingRequest(int slot, EncryptedChatWaiting waiting, byte[] mySecret256, long selfId)
        {
            if (waiting == null) return;
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                var rec = new SecretChatRecord
                {
                    ChatId = waiting.id,
                    AccessHash = waiting.access_hash,
                    AdminId = waiting.admin_id,
                    ParticipantId = waiting.participant_id,
                    PartnerUserId = waiting.admin_id == selfId ? waiting.participant_id : waiting.admin_id,
                    State = SecretChatState.Waiting,
                    MyDhSecret = mySecret256,
                    CreatedUtcTicks = (waiting.date != default ? waiting.date.ToUniversalTime() : DateTime.UtcNow).Ticks
                };
                rec.Messages.Add(new SecretChatStoredMessage
                {
                    LocalId = rec.NextLocalMsgId++,
                    RandomId = waiting.id,
                    FromUserId = selfId,
                    IsOut = true,
                    IsService = true,
                    Text = AppResources.Get("SecretChatWaitingStatus", "Waiting for partner to accept..."),
                    DateUtcTicks = DateTime.UtcNow.Ticks
                });
                _chats[rec.ChatId] = rec;
                SaveSlotLocked(slot);
            }
        }

        public SecretChatRecord AcceptIncomingRequest(int slot, EncryptedChatRequested req, byte[] gB, byte[] authKey256, long fingerprint, long selfId)
        {
            if (req == null) return null;
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (!_chats.TryGetValue(req.id, out var rec))
                {
                    rec = new SecretChatRecord { ChatId = req.id };
                    _chats[req.id] = rec;
                }
                rec.AccessHash = req.access_hash;
                rec.AdminId = req.admin_id;
                rec.ParticipantId = req.participant_id;
                rec.PartnerUserId = req.admin_id == selfId ? req.participant_id : req.admin_id;
                rec.State = SecretChatState.Active;
                rec.MyDhSecret = null;
                rec.AuthKey = authKey256;
                rec.KeyFingerprint = fingerprint;
                if (rec.CreatedUtcTicks == 0)
                    rec.CreatedUtcTicks = (req.date != default ? req.date.ToUniversalTime() : DateTime.UtcNow).Ticks;
                if (rec.Messages.Count == 0)
                {
                    rec.Messages.Add(new SecretChatStoredMessage
                    {
                        LocalId = rec.NextLocalMsgId++,
                        RandomId = req.id,
                        FromUserId = rec.PartnerUserId,
                        IsOut = false,
                        IsService = true,
                        Text = AppResources.Get("SecretChatEncryptedStatus", "End-to-end encrypted secret chat"),
                        DateUtcTicks = DateTime.UtcNow.Ticks
                    });
                }
                SaveSlotLocked(slot);
                return rec;
            }
        }

        public (SecretChatRecord rec, bool becameActive) HandleChatActivated(int slot, EncryptedChat ec, byte[] pBytes, long selfId)
        {
            if (ec == null) return (null, false);
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (!_chats.TryGetValue(ec.id, out var rec))
                    return (null, false);

                bool becameActive = false;
                rec.AccessHash = ec.access_hash;
                rec.AdminId = ec.admin_id;
                rec.ParticipantId = ec.participant_id;
                rec.PartnerUserId = ec.admin_id == selfId ? ec.participant_id : ec.admin_id;

                if (rec.State != SecretChatState.Active && rec.MyDhSecret != null && ec.g_a_or_b != null)
                {
                    var (key, fp) = SecretChatCrypto.ComputeSharedKeyAndFingerprint(ec.g_a_or_b, rec.MyDhSecret, pBytes);
                    if (ec.key_fingerprint != 0 && fp != ec.key_fingerprint)
                        throw new InvalidOperationException("Secret chat key fingerprint mismatch.");
                    rec.AuthKey = key;
                    rec.KeyFingerprint = fp;
                    rec.MyDhSecret = null;
                    rec.State = SecretChatState.Active;
                    becameActive = true;
                    rec.Messages.Add(new SecretChatStoredMessage
                    {
                        LocalId = rec.NextLocalMsgId++,
                        RandomId = ec.id,
                        FromUserId = selfId,
                        IsOut = true,
                        IsService = true,
                        Text = AppResources.Get("SecretChatEncryptedStatus", "End-to-end encrypted secret chat"),
                        DateUtcTicks = DateTime.UtcNow.Ticks
                    });
                }
                SaveSlotLocked(slot);
                return (rec, becameActive);
            }
        }

        public void HandleChatDiscarded(int slot, int chatId, bool deleteHistory)
        {
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (!_chats.TryGetValue(chatId, out var rec)) return;
                rec.State = SecretChatState.Discarded;
                rec.MyDhSecret = null;
                if (deleteHistory)
                    rec.Messages.Clear();
                else
                {
                    rec.Messages.Add(new SecretChatStoredMessage
                    {
                        LocalId = rec.NextLocalMsgId++,
                        RandomId = DateTime.UtcNow.Ticks,
                        FromUserId = rec.PartnerUserId,
                        IsOut = false,
                        IsService = true,
                        Text = AppResources.Get("SecretChatDiscardedStatus", "Secret chat closed"),
                        DateUtcTicks = DateTime.UtcNow.Ticks
                    });
                }
                SaveSlotLocked(slot);
            }
        }

        public void RemoveChat(int slot, int chatId)
        {
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (_chats.Remove(chatId))
                    SaveSlotLocked(slot);
            }
        }

        public void ClearMessages(int slot, int chatId)
        {
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (_chats.TryGetValue(chatId, out var rec))
                {
                    rec.Messages.Clear();
                    rec.UnreadCount = 0;
                    SaveSlotLocked(slot);
                }
            }
        }

        public (byte[] encryptedPayload, long randomId, SecretChatStoredMessage stored) PrepareOutgoingText(int slot, int chatId, string text, long selfId)
        {
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (!_chats.TryGetValue(chatId, out var rec) || rec.State != SecretChatState.Active || rec.AuthKey == null)
                    throw new InvalidOperationException("Secret chat is not active.");

                bool isAdmin = rec.AdminId == selfId;
                int inSeq = rec.InSeqNo * 2 + (isAdmin ? 0 : 1);
                int outSeq = rec.OutSeqNo * 2 + (isAdmin ? 1 : 0);
                rec.OutSeqNo++;

                long rnd = Helpers.RandomLong();
                var inner = SecretChatCrypto.PackTextMessage(rnd, rec.TtlSeconds, text ?? string.Empty, inSeq, outSeq);
                var encrypted = SecretChatCrypto.EncryptPayload(rec.AuthKey, rec.KeyFingerprint, isAdmin, inner);

                long nowTicks = DateTime.UtcNow.Ticks;
                var stored = new SecretChatStoredMessage
                {
                    LocalId = rec.NextLocalMsgId++,
                    RandomId = rnd,
                    FromUserId = selfId,
                    IsOut = true,
                    IsService = false,
                    Text = text ?? string.Empty,
                    DateUtcTicks = nowTicks,
                    TtlSeconds = rec.TtlSeconds,
                    ExpireAtUtcTicks = rec.TtlSeconds > 0 ? DateTime.UtcNow.AddSeconds(rec.TtlSeconds).Ticks : 0
                };
                rec.Messages.Add(stored);
                TrimMessagesLocked(rec);
                SaveSlotLocked(slot);
                return (encrypted, rnd, stored);
            }
        }

        public (byte[] encryptedPayload, long randomId) PrepareOutgoingService(int slot, int chatId, uint actionCtor, int intParam, long selfId, string localServiceText = null)
        {
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (!_chats.TryGetValue(chatId, out var rec) || rec.State != SecretChatState.Active || rec.AuthKey == null)
                    return (null, 0);

                bool isAdmin = rec.AdminId == selfId;
                int inSeq = rec.InSeqNo * 2 + (isAdmin ? 0 : 1);
                int outSeq = rec.OutSeqNo * 2 + (isAdmin ? 1 : 0);
                rec.OutSeqNo++;

                if (actionCtor == SecretChatCrypto.ActionSetMessageTtl)
                    rec.TtlSeconds = Math.Max(0, intParam);

                long rnd = Helpers.RandomLong();
                var inner = SecretChatCrypto.PackServiceAction(rnd, actionCtor, intParam, inSeq, outSeq);
                var encrypted = SecretChatCrypto.EncryptPayload(rec.AuthKey, rec.KeyFingerprint, isAdmin, inner);

                if (!string.IsNullOrEmpty(localServiceText))
                {
                    rec.Messages.Add(new SecretChatStoredMessage
                    {
                        LocalId = rec.NextLocalMsgId++,
                        RandomId = rnd,
                        FromUserId = selfId,
                        IsOut = true,
                        IsService = true,
                        Text = localServiceText,
                        DateUtcTicks = DateTime.UtcNow.Ticks,
                        ServiceActionCtor = actionCtor,
                        ServiceIntParam = intParam
                    });
                    TrimMessagesLocked(rec);
                }
                SaveSlotLocked(slot);
                return (encrypted, rnd);
            }
        }

        public MessageBase HandleIncomingEncryptedMessage(int slot, EncryptedMessageBase encMsg, long selfId)
        {
            if (encMsg == null) return null;
            int chatId = encMsg is EncryptedMessage em ? em.chat_id : (encMsg is EncryptedMessageService es ? es.chat_id : 0);
            byte[] bytes = encMsg is EncryptedMessage em2 ? em2.bytes : (encMsg is EncryptedMessageService es2 ? es2.bytes : null);
            DateTime msgDate = encMsg is EncryptedMessage em3 ? em3.date : (encMsg is EncryptedMessageService es3 ? es3.date : DateTime.UtcNow);
            if (chatId == 0 || bytes == null || bytes.Length < 40) return null;

            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (!_chats.TryGetValue(chatId, out var rec) || rec.State != SecretChatState.Active || rec.AuthKey == null)
                    return null;

                bool senderIsAdmin = rec.AdminId != selfId;
                var inner = SecretChatCrypto.DecryptPayload(rec.AuthKey, rec.KeyFingerprint, senderIsAdmin, bytes);
                if (inner == null) return null;
                var pkt = SecretChatCrypto.UnpackDecryptedPayload(inner);
                if (pkt == null) return null;

                rec.InSeqNo++;
                if (pkt.Layer > rec.Layer) rec.Layer = pkt.Layer;

                if (pkt.IsService)
                {
                    string svcText = null;
                    if (pkt.ServiceActionCtor == SecretChatCrypto.ActionSetMessageTtl)
                    {
                        rec.TtlSeconds = Math.Max(0, pkt.ServiceIntParam);
                        svcText = rec.TtlSeconds > 0
                            ? AppResources.Format("AutoDeleteSetFmt", "Auto-delete timer set to {0}", FormatTtlLabel(rec.TtlSeconds))
                            : AppResources.Get("AutoDeleteOffMsg", "Auto-delete disabled");
                    }
                    else if (pkt.ServiceActionCtor == SecretChatCrypto.ActionFlushHistory)
                    {
                        rec.Messages.Clear();
                        rec.UnreadCount = 0;
                        SaveSlotLocked(slot);
                        return null;
                    }
                    else
                    {
                        SaveSlotLocked(slot);
                        return null;
                    }

                    var svcStored = new SecretChatStoredMessage
                    {
                        LocalId = rec.NextLocalMsgId++,
                        RandomId = pkt.RandomId,
                        FromUserId = rec.PartnerUserId,
                        IsOut = false,
                        IsService = true,
                        Text = svcText,
                        DateUtcTicks = (msgDate != default ? msgDate.ToUniversalTime() : DateTime.UtcNow).Ticks,
                        ServiceActionCtor = pkt.ServiceActionCtor,
                        ServiceIntParam = pkt.ServiceIntParam
                    };
                    rec.Messages.Add(svcStored);
                    TrimMessagesLocked(rec);
                    SaveSlotLocked(slot);
                    return BuildTlMessage(rec, svcStored, selfId);
                }

                // Deduplicate by RandomId if already stored
                if (pkt.RandomId != 0 && rec.Messages.Any(m => m.RandomId == pkt.RandomId && !m.IsOut))
                    return null;

                int effTtl = pkt.TtlSeconds > 0 ? pkt.TtlSeconds : 0;
                var stored = new SecretChatStoredMessage
                {
                    LocalId = rec.NextLocalMsgId++,
                    RandomId = pkt.RandomId,
                    FromUserId = rec.PartnerUserId,
                    IsOut = false,
                    IsService = false,
                    Text = pkt.Text ?? string.Empty,
                    DateUtcTicks = (msgDate != default ? msgDate.ToUniversalTime() : DateTime.UtcNow).Ticks,
                    TtlSeconds = effTtl
                };
                rec.Messages.Add(stored);
                rec.UnreadCount++;
                TrimMessagesLocked(rec);
                SaveSlotLocked(slot);
                return BuildTlMessage(rec, stored, selfId);
            }
        }

        public bool MarkOutboxRead(int slot, int chatId, DateTime maxDate)
        {
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (!_chats.TryGetValue(chatId, out var rec)) return false;
                long maxTicks = (maxDate != default ? maxDate.ToUniversalTime() : DateTime.UtcNow).Ticks;
                bool changed = false;
                foreach (var m in rec.Messages)
                {
                    if (m.IsOut && m.DateUtcTicks <= maxTicks && m.LocalId > rec.ReadOutboxMaxId)
                    {
                        rec.ReadOutboxMaxId = m.LocalId;
                        changed = true;
                    }
                }
                if (changed) SaveSlotLocked(slot);
                return changed;
            }
        }

        public void MarkInboxRead(int slot, int chatId, int maxLocalId)
        {
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (!_chats.TryGetValue(chatId, out var rec)) return;
                if (maxLocalId > rec.ReadInboxMaxId) rec.ReadInboxMaxId = maxLocalId;
                rec.UnreadCount = 0;

                long nowTicks = DateTime.UtcNow.Ticks;
                foreach (var m in rec.Messages)
                {
                    if (!m.IsOut && m.TtlSeconds > 0 && m.ExpireAtUtcTicks == 0 && m.LocalId <= maxLocalId)
                        m.ExpireAtUtcTicks = DateTime.UtcNow.AddSeconds(m.TtlSeconds).Ticks;
                }
                PruneExpiredLocked(rec);
                SaveSlotLocked(slot);
            }
        }

        public IList<MessageBase> GetHistory(int slot, int chatId, long selfId)
        {
            lock (_lock)
            {
                if (_loadedSlot != slot) LoadSlotLocked(slot);
                if (!_chats.TryGetValue(chatId, out var rec)) return new List<MessageBase>();
                if (PruneExpiredLocked(rec)) SaveSlotLocked(slot);
                var list = new List<MessageBase>(rec.Messages.Count);
                for (int i = rec.Messages.Count - 1; i >= 0; i--)
                    list.Add(BuildTlMessage(rec, rec.Messages[i], selfId));
                return list;
            }
        }

        public (Chat syntheticChat, Dialog syntheticDialog, IList<MessageBase> recentMsgs) BuildUiModels(
            SecretChatRecord rec,
            string partnerTitle,
            long selfId)
        {
            var peer = MakeSecretPeer(rec.ChatId);
            var chat = new Chat
            {
                id = SecretChatPeerOffset + unchecked((uint)rec.ChatId),
                title = "\U0001F512 " + (string.IsNullOrWhiteSpace(partnerTitle) ? AppResources.Get("SecretChatNoun", "Secret Chat") : partnerTitle),
                participants_count = 2,
                flags = rec.State == SecretChatState.Active ? (Chat.Flags)0 : Chat.Flags.deactivated
            };

            MessageBase topTl = null;
            int topId = 0;
            if (rec.Messages.Count > 0)
            {
                var last = rec.Messages[rec.Messages.Count - 1];
                topId = last.LocalId;
                topTl = BuildTlMessage(rec, last, selfId);
            }

            var dlg = new Dialog
            {
                peer = peer,
                top_message = topId,
                unread_count = rec.UnreadCount,
                read_inbox_max_id = rec.ReadInboxMaxId,
                read_outbox_max_id = rec.ReadOutboxMaxId
            };
            var list = topTl != null ? new MessageBase[] { topTl } : Array.Empty<MessageBase>();
            return (chat, dlg, list);
        }

        public static MessageBase BuildTlMessage(SecretChatRecord rec, SecretChatStoredMessage m, long selfId)
        {
            var peer = MakeSecretPeer(rec.ChatId);
            var fromPeer = new PeerUser { user_id = m.FromUserId != 0 ? m.FromUserId : (m.IsOut ? selfId : rec.PartnerUserId) };
            var dt = m.DateUtcTicks > 0 ? new DateTime(m.DateUtcTicks, DateTimeKind.Utc) : DateTime.UtcNow;

            if (m.IsService)
            {
                return new MessageService
                {
                    id = m.LocalId,
                    peer_id = peer,
                    from_id = fromPeer,
                    date = dt,
                    flags = m.IsOut ? MessageService.Flags.out_ : (MessageService.Flags)0,
                    action = new MessageActionCustomAction { message = m.Text ?? string.Empty }
                };
            }

            var flags = (m.IsOut ? Message.Flags.out_ : (Message.Flags)0) | Message.Flags.has_from_id;
            if (m.TtlSeconds > 0) flags |= Message.Flags.has_ttl_period;
            return new Message
            {
                id = m.LocalId,
                peer_id = peer,
                from_id = fromPeer,
                date = dt,
                message = m.Text ?? string.Empty,
                ttl_period = m.TtlSeconds,
                flags = flags
            };
        }

        private static string FormatTtlLabel(int sec)
        {
            if (sec >= 86400) return (sec / 86400).ToString(CultureInfo.InvariantCulture) + "d";
            if (sec >= 3600) return (sec / 3600).ToString(CultureInfo.InvariantCulture) + "h";
            if (sec >= 60) return (sec / 60).ToString(CultureInfo.InvariantCulture) + "m";
            return sec.ToString(CultureInfo.InvariantCulture) + "s";
        }

        private static void TrimMessagesLocked(SecretChatRecord rec)
        {
            if (rec.Messages.Count > 200)
                rec.Messages.RemoveRange(0, rec.Messages.Count - 200);
        }

        private void PruneAllExpiredLocked()
        {
            bool any = false;
            foreach (var rec in _chats.Values)
            {
                if (PruneExpiredLocked(rec)) any = true;
            }
            if (any && _loadedSlot >= 0) SaveSlotLocked(_loadedSlot);
        }

        private static bool PruneExpiredLocked(SecretChatRecord rec)
        {
            long now = DateTime.UtcNow.Ticks;
            int removed = rec.Messages.RemoveAll(m => m.ExpireAtUtcTicks > 0 && now >= m.ExpireAtUtcTicks);
            return removed > 0;
        }

        private void LoadSlotLocked(int slot)
        {
            _chats.Clear();
            _loadedSlot = slot;
            string path = GetStorePath(slot);
            if (!File.Exists(path)) return;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var br = new BinaryReader(fs))
                {
                    if (br.ReadString() != FileMagic) return;
                    int count = br.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        var rec = new SecretChatRecord
                        {
                            ChatId = br.ReadInt32(),
                            AccessHash = br.ReadInt64(),
                            AdminId = br.ReadInt64(),
                            ParticipantId = br.ReadInt64(),
                            PartnerUserId = br.ReadInt64(),
                            State = (SecretChatState)br.ReadByte(),
                            MyDhSecret = ReadNullableBytes(br),
                            AuthKey = ReadNullableBytes(br),
                            KeyFingerprint = br.ReadInt64(),
                            TtlSeconds = br.ReadInt32(),
                            InSeqNo = br.ReadInt32(),
                            OutSeqNo = br.ReadInt32(),
                            Layer = br.ReadInt32(),
                            NextLocalMsgId = br.ReadInt32(),
                            ReadInboxMaxId = br.ReadInt32(),
                            ReadOutboxMaxId = br.ReadInt32(),
                            UnreadCount = br.ReadInt32(),
                            CreatedUtcTicks = br.ReadInt64()
                        };
                        int msgCount = br.ReadInt32();
                        for (int m = 0; m < msgCount; m++)
                        {
                            rec.Messages.Add(new SecretChatStoredMessage
                            {
                                LocalId = br.ReadInt32(),
                                RandomId = br.ReadInt64(),
                                FromUserId = br.ReadInt64(),
                                IsOut = br.ReadBoolean(),
                                IsService = br.ReadBoolean(),
                                Text = br.ReadString(),
                                DateUtcTicks = br.ReadInt64(),
                                TtlSeconds = br.ReadInt32(),
                                ExpireAtUtcTicks = br.ReadInt64(),
                                ServiceActionCtor = br.ReadUInt32(),
                                ServiceIntParam = br.ReadInt32()
                            });
                        }
                        PruneExpiredLocked(rec);
                        _chats[rec.ChatId] = rec;
                    }
                }
            }
            catch { }
        }

        private void SaveSlotLocked(int slot)
        {
            string path = GetStorePath(slot);
            try
            {
                using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var bw = new BinaryWriter(fs))
                {
                    bw.Write(FileMagic);
                    bw.Write(_chats.Count);
                    foreach (var rec in _chats.Values)
                    {
                        bw.Write(rec.ChatId);
                        bw.Write(rec.AccessHash);
                        bw.Write(rec.AdminId);
                        bw.Write(rec.ParticipantId);
                        bw.Write(rec.PartnerUserId);
                        bw.Write((byte)rec.State);
                        WriteNullableBytes(bw, rec.MyDhSecret);
                        WriteNullableBytes(bw, rec.AuthKey);
                        bw.Write(rec.KeyFingerprint);
                        bw.Write(rec.TtlSeconds);
                        bw.Write(rec.InSeqNo);
                        bw.Write(rec.OutSeqNo);
                        bw.Write(rec.Layer);
                        bw.Write(rec.NextLocalMsgId);
                        bw.Write(rec.ReadInboxMaxId);
                        bw.Write(rec.ReadOutboxMaxId);
                        bw.Write(rec.UnreadCount);
                        bw.Write(rec.CreatedUtcTicks);
                        bw.Write(rec.Messages.Count);
                        foreach (var m in rec.Messages)
                        {
                            bw.Write(m.LocalId);
                            bw.Write(m.RandomId);
                            bw.Write(m.FromUserId);
                            bw.Write(m.IsOut);
                            bw.Write(m.IsService);
                            bw.Write(m.Text ?? string.Empty);
                            bw.Write(m.DateUtcTicks);
                            bw.Write(m.TtlSeconds);
                            bw.Write(m.ExpireAtUtcTicks);
                            bw.Write(m.ServiceActionCtor);
                            bw.Write(m.ServiceIntParam);
                        }
                    }
                    bw.Flush();
                }
            }
            catch { }
        }

        private static byte[] ReadNullableBytes(BinaryReader br)
        {
            int len = br.ReadInt32();
            return len <= 0 ? null : br.ReadBytes(len);
        }

        private static void WriteNullableBytes(BinaryWriter bw, byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                bw.Write(0);
                return;
            }
            bw.Write(data.Length);
            bw.Write(data);
        }
    }
}
