using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TL;
using WTelegram;
using Windows.ApplicationModel.Background;
using Windows.ApplicationModel.Resources.Core;
using Windows.Data.Xml.Dom;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.Networking.Connectivity;
using Windows.Networking.Sockets;
using Windows.Storage;
using Windows.UI.Notifications;

namespace Telegram.Background.UWP
{
    public sealed class TelegramPushTask : IBackgroundTask
    {
        private const int ApiId = 26694252;
        private const string ApiHash = "838f24f914941e5f40df36369b0c1fab";

        static TelegramPushTask()
        {
            WTelegram.Helpers.Log = (_, __) => { };
        }

        public void Run(IBackgroundTaskInstance taskInstance)
        {
            if (taskInstance == null) return;
            var deferral = taskInstance.GetDeferral();
            var cts = new CancellationTokenSource();
            taskInstance.Canceled += (_, __) =>
            {
                try { cts.Cancel(); } catch { }
            };
            RunInternalAsync(taskInstance, deferral, cts);
        }

        private async void RunInternalAsync(IBackgroundTaskInstance taskInstance, BackgroundTaskDeferral deferral, CancellationTokenSource cts)
        {
            try
            {
                try { cts.CancelAfter(24000); } catch { }
                bool isSocketWake = taskInstance.TriggerDetails is SocketActivityTriggerDetails;
                bool isPushWake = taskInstance.TriggerDetails is Windows.Networking.PushNotifications.RawNotification;

                var settings = ApplicationData.Current.LocalSettings.Values;
                if (!GetBool(settings, "IsAuthorized", false)) return;

                int activeSlot = GetInt(settings, "ActiveAccountSlot", 0);
                if (activeSlot < 0 || activeSlot > 2) activeSlot = 0;
                string sessionFileName = activeSlot == 0
                    ? "WTelegram.session"
                    : ("WTelegram_acc" + activeSlot.ToString(CultureInfo.InvariantCulture) + ".session");
                string sessionPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, sessionFileName);
                if (!File.Exists(sessionPath)) return;

                Guid socketTaskId = isSocketWake ? taskInstance.Task.TaskId : ResolveSocketTaskId(settings);

                if (taskInstance.TriggerDetails is ToastNotificationActionTriggerDetail toastDetail)
                {
                    await HandleToastActionAsync(toastDetail, settings, sessionPath, socketTaskId, cts.Token).ConfigureAwait(false);
                    return;
                }

                if (!GetBool(settings, "NotificationsEnabled", true)) return;

                // Avoid fighting active foreground process holding session sync (allow immediate wake for push / brokered socket)
                long fgTicks = GetLong(settings, "FgHeartbeatTicks", 0L);
                long maxFgAge = isPushWake ? TimeSpan.FromSeconds(4).Ticks : TimeSpan.FromSeconds(8).Ticks;
                if (!isSocketWake && fgTicks > 0 && (DateTime.UtcNow.Ticks - fgTicks) < maxFgAge)
                    return;

                if (isSocketWake)
                    CleanupBrokerSockets();

                var profile = NetworkInformation.GetInternetConnectionProfile();
                if (profile == null || profile.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.InternetAccess)
                    return;

                await SyncAndNotifyAsync(settings, sessionPath, socketTaskId, isPushWake || isSocketWake, cts.Token).ConfigureAwait(false);
            }
            catch
            {
            }
            finally
            {
                try { cts.Dispose(); } catch { }
                try { deferral.Complete(); } catch { }
            }
        }

        private static Guid ResolveSocketTaskId(IDictionary<string, object> settings)
        {
            string raw = GetString(settings, "SocketTaskId", string.Empty);
            if (Guid.TryParse(raw, out Guid parsed))
                return parsed;
            try
            {
                foreach (var kv in BackgroundTaskRegistration.AllTasks)
                {
                    if (string.Equals(kv.Value?.Name, "TelegramPushSocketTask", StringComparison.Ordinal))
                    {
                        settings["SocketTaskId"] = kv.Value.TaskId.ToString();
                        return kv.Value.TaskId;
                    }
                }
            }
            catch { }
            return Guid.Empty;
        }

        private static void CleanupBrokerSockets()
        {
            try
            {
                var all = SocketActivityInformation.AllSockets;
                if (all == null) return;
                foreach (var kv in all)
                {
                    try { kv.Value?.StreamSocket?.Dispose(); } catch { }
                }
            }
            catch { }
        }

        private static async Task<Client> TryCreateAndConnectClientAsync(
            IDictionary<string, object> settings,
            string sessionPath,
            int maxRetries,
            CancellationToken ct,
            Guid socketTaskId = default(Guid))
        {
            string langOverride = GetString(settings, "LanguageOverride", string.Empty);
            string langCode = !string.IsNullOrEmpty(langOverride)
                ? langOverride.Split('-')[0]
                : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            if (string.IsNullOrWhiteSpace(langCode)) langCode = "en";

            bool socksEnabled = GetBool(settings, "ProxyEnabled", false);
            string socksHost = GetString(settings, "ProxyHost", string.Empty);
            int socksPort = GetInt(settings, "ProxyPort", 1080);
            string socksUser = GetString(settings, "ProxyUser", string.Empty);
            string socksPass = GetString(settings, "ProxyPass", string.Empty);
            Client.ConfigureSocks5Proxy(
                socksEnabled && !string.IsNullOrWhiteSpace(socksHost) && socksPort > 0,
                socksHost.Trim(),
                socksPort > 0 ? socksPort : 1080,
                socksUser,
                socksPass);

            string mtProxy = GetString(settings, "MtProxyUrl", string.Empty).Trim();

            Client client = null;
            for (int attempt = 0; attempt < maxRetries; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    client = new Client(what => what switch
                    {
                        "api_id" => ApiId.ToString(CultureInfo.InvariantCulture),
                        "api_hash" => ApiHash,
                        "session_pathname" => sessionPath,
                        "device_model" => "Lumia Windows 10 Mobile",
                        "system_version" => "Windows 10 Mobile",
                        "app_version" => "1.0.1.0",
                        "lang_code" => langCode,
                        "system_lang_code" => langCode,
                        "lang_pack" => string.Empty,
                        _ => null
                    });
                    client.MaxAutoReconnects = 2;
                    if (socketTaskId != Guid.Empty)
                        client.SocketBrokerTaskId = socketTaskId;
                    if (!string.IsNullOrEmpty(mtProxy))
                        client.MTProxyUrl = mtProxy;
                    break;
                }
                catch (IOException) when (attempt + 1 < maxRetries)
                {
                    client = null;
                    await Task.Delay(260, ct).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException) when (attempt + 1 < maxRetries)
                {
                    client = null;
                    await Task.Delay(260, ct).ConfigureAwait(false);
                }
            }

            if (client == null) return null;

            try
            {
                using (var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connCts.CancelAfter(12000);
                    try
                    {
                        await client.ConnectAsync(quickResume: true).ConfigureAwait(false);
                    }
                    catch
                    {
                        CleanupBrokerSockets();
                        await client.ConnectAsync(quickResume: false).ConfigureAwait(false);
                    }
                }
                if (client.UserId == 0)
                {
                    await DisposeClientSafeAsync(client).ConfigureAwait(false);
                    return null;
                }
                return client;
            }
            catch
            {
                await DisposeClientSafeAsync(client).ConfigureAwait(false);
                return null;
            }
        }

        private static async Task DisposeClientSafeAsync(Client client)
        {
            if (client == null) return;
            try { await client.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        private static async Task ReleaseClientAfterTaskAsync(Client client, IDictionary<string, object> settings, Guid socketTaskId)
        {
            if (client == null) return;
            bool handedToBroker = false;
            try
            {
                long latestFg = GetLong(settings, "FgHeartbeatTicks", 0L);
                bool fgActive = latestFg > 0 && (DateTime.UtcNow.Ticks - latestFg) < TimeSpan.FromSeconds(12).Ticks;
                if (socketTaskId != Guid.Empty && GetBool(settings, "NotificationsEnabled", true) && !fgActive)
                {
                    try { await Task.WhenAny(client.Updates_GetState(), Task.Delay(1200)).ConfigureAwait(false); } catch { }
                    handedToBroker = await client.TransferMainSocketToBrokerAsync("TgPushSocket", 180).ConfigureAwait(false);
                }
            }
            catch
            {
                handedToBroker = false;
            }
            if (!handedToBroker)
                await DisposeClientSafeAsync(client).ConfigureAwait(false);
        }

        private static async Task HandleToastActionAsync(
            ToastNotificationActionTriggerDetail detail,
            IDictionary<string, object> settings,
            string sessionPath,
            Guid socketTaskId,
            CancellationToken ct)
        {
            var args = ParseQueryString(detail.Argument);
            args.TryGetValue("action", out string action);
            args.TryGetValue("peer", out string peerKey);
            args.TryGetValue("msgId", out string msgIdStr);
            int.TryParse(msgIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int msgId);

            string replyText = string.Empty;
            if (detail.UserInput != null && detail.UserInput.TryGetValue("tbReply", out object rawObj) && rawObj is string rawStr)
                replyText = rawStr.Trim();

            Client client = await TryCreateAndConnectClientAsync(settings, sessionPath, 4, ct, socketTaskId).ConfigureAwait(false);
            if (client == null)
            {
                // Foreground process currently holds the session lock; queue command for foreground loop.
                settings["PendingBgToastAction"] = detail.Argument + (string.IsNullOrEmpty(replyText) ? string.Empty : "&replyText=" + Uri.EscapeDataString(replyText));
                return;
            }

            try
            {
                if (string.Equals(action, "call_decline", StringComparison.OrdinalIgnoreCase))
                {
                    args.TryGetValue("callId", out string callIdStr);
                    args.TryGetValue("accessHash", out string accessHashStr);
                    long.TryParse(callIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long callId);
                    long.TryParse(accessHashStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long accessHash);
                    try { ToastNotificationManager.History.Remove("call_" + callId.ToString(CultureInfo.InvariantCulture), "calls"); } catch { }
                    if (callId != 0)
                    {
                        await client.Phone_DiscardCall(
                            new InputPhoneCall { id = callId, access_hash = accessHash },
                            0,
                            new PhoneCallDiscardReasonHangup(),
                            0).ConfigureAwait(false);
                    }
                    return;
                }

                if (string.IsNullOrEmpty(peerKey)) return;

                var dialogsRes = await client.Messages_GetDialogs(offset_date: default, offset_id: 0, offset_peer: InputPeer.Self, limit: 40).ConfigureAwait(false);
                var users = new Dictionary<long, User>();
                var chats = new Dictionary<long, ChatBase>();
                if (dialogsRes is Messages_Dialogs md)
                {
                    if (md.users != null) foreach (var kv in md.users) if (kv.Value != null) users[kv.Key] = kv.Value;
                    if (md.chats != null) foreach (var kv in md.chats) if (kv.Value != null) chats[kv.Key] = kv.Value;
                }

                InputPeer targetInputPeer = ResolveInputPeer(peerKey, users, chats);
                if (targetInputPeer == null && peerKey.StartsWith("u:", StringComparison.Ordinal))
                {
                    var contacts = await client.Contacts_GetContacts().ConfigureAwait(false);
                    if (contacts?.users != null)
                        foreach (var kv in contacts.users) if (kv.Value != null) users[kv.Key] = kv.Value;
                    targetInputPeer = ResolveInputPeer(peerKey, users, chats);
                }
                if (targetInputPeer == null) return;

                if (string.Equals(action, "markread", StringComparison.OrdinalIgnoreCase))
                {
                    int readId = msgId > 0 ? msgId : int.MaxValue;
                    try
                    {
                        if (targetInputPeer is InputPeerChannel ipcRead)
                            await client.Channels_ReadHistory(new InputChannel(ipcRead.channel_id, ipcRead.access_hash), readId).ConfigureAwait(false);
                        else
                            await client.Messages_ReadHistory(targetInputPeer, readId).ConfigureAwait(false);
                    }
                    catch { }
                    try { ToastNotificationManager.History.RemoveGroup(ClampToastKey(peerKey)); } catch { }
                    try
                    {
                        var freshDialogs = await client.Messages_GetDialogs(offset_date: default, offset_id: 0, offset_peer: InputPeer.Self, limit: 40).ConfigureAwait(false) as Messages_Dialogs;
                        if (freshDialogs != null)
                        {
                            CollectUsersChats(freshDialogs.users, freshDialogs.chats, users, chats);
                            string langOverride = GetString(settings, "LanguageOverride", string.Empty);
                            var mutedPeers = LoadPeerSet(settings, "MutedPeerKeys");
                            var unmutedPeers = LoadPeerSet(settings, "UnmutedPeerKeys");
                            UpdateBadgeAndTile(freshDialogs, users, chats, client.UserId, langOverride, settings, mutedPeers, unmutedPeers);
                        }
                    }
                    catch { }
                    return;
                }

                if (string.Equals(action, "mute", StringComparison.OrdinalIgnoreCase))
                {
                    var notifySettings = new InputPeerNotifySettings
                    {
                        flags = InputPeerNotifySettings.Flags.has_mute_until | InputPeerNotifySettings.Flags.has_silent | InputPeerNotifySettings.Flags.has_show_previews,
                        mute_until = DateTime.UtcNow.AddHours(8),
                        silent = true,
                        show_previews = false
                    };
                    await client.Account_UpdateNotifySettings(new InputNotifyPeer { peer = targetInputPeer }, notifySettings).ConfigureAwait(false);
                    try { ToastNotificationManager.History.RemoveGroup(ClampToastKey(peerKey)); } catch { }
                    return;
                }

                if (string.Equals(action, "reply", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(replyText))
                {
                    var sent = await client.SendMessageAsync(targetInputPeer, replyText, reply_to_msg_id: msgId).ConfigureAwait(false);
                    int readId = sent != null ? Math.Max(sent.id, msgId) : msgId;
                    if (readId > 0)
                    {
                        try
                        {
                            if (targetInputPeer is InputPeerChannel ipc)
                                await client.Channels_ReadHistory(new InputChannel(ipc.channel_id, ipc.access_hash), readId).ConfigureAwait(false);
                            else
                                await client.Messages_ReadHistory(targetInputPeer, readId).ConfigureAwait(false);
                        }
                        catch { }
                    }
                    try { ToastNotificationManager.History.RemoveGroup(ClampToastKey(peerKey)); } catch { }
                }
            }
            finally
            {
                await ReleaseClientAfterTaskAsync(client, settings, socketTaskId).ConfigureAwait(false);
            }
        }

        private static async Task SyncAndNotifyAsync(IDictionary<string, object> settings, string sessionPath, Guid socketTaskId, bool isPushWake, CancellationToken ct)
        {
            var client = await TryCreateAndConnectClientAsync(settings, sessionPath, 6, ct, socketTaskId).ConfigureAwait(false);
            if (client == null) return;

            try
            {
                long selfId = client.UserId;
                var users = new Dictionary<long, User>();
                var chats = new Dictionary<long, ChatBase>();
                var freshIncoming = new List<Message>();
                var phoneCalls = new List<PhoneCallBase>();
                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                bool gotDiffEmpty = false;

                int pts = GetInt(settings, "SyncPts", 0);
                int qts = GetInt(settings, "SyncQts", 0);
                long dateTicks = GetLong(settings, "SyncDateTicks", 0L);
                DateTime stateDate = dateTicks > 0 ? new DateTime(dateTicks, DateTimeKind.Utc) : default(DateTime);

                if (pts > 0 && stateDate != default(DateTime))
                {
                    try
                    {
                        for (int page = 0; page < 4; page++)
                        {
                            var diffBase = await client.Updates_GetDifference(pts, stateDate, qts).ConfigureAwait(false);
                            if (diffBase is Updates_DifferenceEmpty empty)
                            {
                                stateDate = empty.date;
                                if (page == 0) gotDiffEmpty = true;
                                break;
                            }
                            else if (diffBase is Updates_Difference diff)
                            {
                                CollectUsersChats(diff.users, diff.chats, users, chats);
                                CollectIncomingFromDiff(diff.new_messages, diff.other_updates, seenKeys, freshIncoming, phoneCalls);
                                if (diff.state != null)
                                {
                                    pts = diff.state.pts;
                                    qts = diff.state.qts;
                                    stateDate = diff.state.date;
                                }
                                break;
                            }
                            else if (diffBase is Updates_DifferenceSlice slice)
                            {
                                CollectUsersChats(slice.users, slice.chats, users, chats);
                                CollectIncomingFromDiff(slice.new_messages, slice.other_updates, seenKeys, freshIncoming, phoneCalls);
                                if (slice.intermediate_state != null)
                                {
                                    pts = slice.intermediate_state.pts;
                                    qts = slice.intermediate_state.qts;
                                    stateDate = slice.intermediate_state.date;
                                }
                            }
                            else if (diffBase is Updates_DifferenceTooLong tooLong)
                            {
                                pts = tooLong.pts;
                                var st = await client.Updates_GetState().ConfigureAwait(false);
                                if (st != null)
                                {
                                    pts = st.pts;
                                    qts = st.qts;
                                    stateDate = st.date;
                                }
                                break;
                            }
                            else
                            {
                                var st = await client.Updates_GetState().ConfigureAwait(false);
                                if (st != null)
                                {
                                    pts = st.pts;
                                    qts = st.qts;
                                    stateDate = st.date;
                                }
                                break;
                            }
                        }
                    }
                    catch { }
                }
                else
                {
                    try
                    {
                        var st = await client.Updates_GetState().ConfigureAwait(false);
                        if (st != null)
                        {
                            pts = st.pts;
                            qts = st.qts;
                            stateDate = st.date;
                        }
                    }
                    catch { }
                }

                if (pts > 0) settings["SyncPts"] = pts;
                if (qts >= 0) settings["SyncQts"] = qts;
                if (stateDate != default(DateTime)) settings["SyncDateTicks"] = stateDate.Ticks;

                bool soundsEnabled = GetBool(settings, "SoundsEnabled", true);
                bool vibrateEnabled = GetBool(settings, "VibrationEnabled", true);
                string langOverride = GetString(settings, "LanguageOverride", string.Empty);

                foreach (var pc in phoneCalls)
                {
                    if (pc == null) continue;
                    long callId = pc.ID;
                    if (pc is PhoneCallDiscarded || pc is PhoneCallAccepted || pc is PhoneCall)
                    {
                        try { ToastNotificationManager.History.Remove("call_" + callId.ToString(CultureInfo.InvariantCulture), "calls"); } catch { }
                    }
                    else if ((pc is PhoneCallRequested || (pc is PhoneCallWaiting pw && pw.AdminId != selfId))
                        && (pc.Date == default(DateTime) || pc.Date.ToUniversalTime() >= DateTime.UtcNow.AddSeconds(-45)))
                    {
                        if (pc is PhoneCallRequested pcr && pcr.g_a_hash != null && pcr.g_a_hash.Length == 32)
                        {
                            try
                            {
                                settings["PendingIncomingCall"] = string.Concat(
                                    callId.ToString(CultureInfo.InvariantCulture), "|",
                                    pc.AccessHash.ToString(CultureInfo.InvariantCulture), "|",
                                    pc.AdminId.ToString(CultureInfo.InvariantCulture), "|",
                                    Convert.ToBase64String(pcr.g_a_hash));
                                try { await client.Phone_ReceivedCall(new InputPhoneCall { id = callId, access_hash = pc.AccessHash }).ConfigureAwait(false); } catch { }
                            }
                            catch { }
                        }
                        if (ShowIncomingCallToast(callId, pc.AccessHash, pc.AdminId, users, selfId, soundsEnabled, langOverride) && vibrateEnabled)
                            TryVibrate(420);
                    }
                }

                // Always inspect dialogs so channels, bots, and 777000 notify even when GetDifference is empty
                if (!users.ContainsKey(777000L))
                    users[777000L] = new User { id = 777000L, first_name = "Telegram" };

                PersistServiceNotificationsToSlot(settings, freshIncoming);

                int dlgLimit = (gotDiffEmpty && isPushWake) ? 20 : 35;
                var dlgRes = await client.Messages_GetDialogs(offset_date: default, offset_id: 0, offset_peer: InputPeer.Self, limit: dlgLimit, folder_id: 0).ConfigureAwait(false);
                if (dlgRes is Messages_Dialogs md)
                {
                    CollectUsersChats(md.users, md.chats, users, chats);
                    var allDialogs = new List<Dialog>();
                    if (md.dialogs != null)
                        allDialogs.AddRange(md.dialogs.OfType<Dialog>());

                    var msgByPeerTop = new Dictionary<string, Message>();
                    if (md.messages != null)
                    {
                        foreach (var mb in md.messages)
                        {
                            if (mb is Message m && m.Peer != null)
                                msgByPeerTop[GetPeerKey(m.Peer) + "#" + m.id.ToString(CultureInfo.InvariantCulture)] = m;
                        }
                    }

                    bool hasUnreadArchive = md.dialogs != null && md.dialogs.OfType<DialogFolder>()
                        .Any(df => df.folder != null && df.folder.id == 1 && df.unread_unmuted_messages_count > 0);
                    if (hasUnreadArchive)
                    {
                        try
                        {
                            var archRes = await client.Messages_GetDialogs(offset_date: default, offset_id: 0, offset_peer: InputPeer.Self, limit: 15, folder_id: 1).ConfigureAwait(false);
                            if (archRes is Messages_Dialogs amd)
                            {
                                CollectUsersChats(amd.users, amd.chats, users, chats);
                                if (amd.dialogs != null) allDialogs.AddRange(amd.dialogs.OfType<Dialog>());
                                if (amd.messages != null)
                                {
                                    foreach (var mb in amd.messages)
                                    {
                                        if (mb is Message m && m.Peer != null)
                                            msgByPeerTop[GetPeerKey(m.Peer) + "#" + m.id.ToString(CultureInfo.InvariantCulture)] = m;
                                    }
                                }
                            }
                        }
                        catch { }
                    }

                    var lastNotifiedMap = LoadLastNotifiedMap(settings);
                    var mutedPeers = LoadPeerSet(settings, "MutedPeerKeys");
                    var unmutedPeers = LoadPeerSet(settings, "UnmutedPeerKeys");
                    var dlgByPeer = new Dictionary<string, Dialog>(StringComparer.Ordinal);
                    foreach (var d in allDialogs)
                    {
                        if (d.peer == null) continue;
                        string pk = GetPeerKey(d.peer);
                        dlgByPeer[pk] = d;
                        bool isMuted = IsPeerMutedEffective(d.peer, d, chats, mutedPeers, unmutedPeers, settings);
                        if (isMuted)
                        {
                            mutedPeers.Add(pk);
                            unmutedPeers.Remove(pk);
                            continue;
                        }
                        else
                        {
                            mutedPeers.Remove(pk);
                            unmutedPeers.Add(pk);
                        }
                        if (d.unread_count > 0 && d.top_message > d.read_inbox_max_id)
                        {
                            int prevNotified = lastNotifiedMap.TryGetValue(pk, out int val) ? val : 0;
                            if (d.top_message > prevNotified
                                && msgByPeerTop.TryGetValue(pk + "#" + d.top_message.ToString(CultureInfo.InvariantCulture), out var topM)
                                && !topM.flags.HasFlag(Message.Flags.out_)
                                && (prevNotified > 0 || topM.Date == default(DateTime) || topM.Date.ToUniversalTime() >= DateTime.UtcNow.AddMinutes(-30)))
                            {
                                string dedupKey = pk + "#" + topM.id.ToString(CultureInfo.InvariantCulture);
                                if (seenKeys.Add(dedupKey))
                                    freshIncoming.Add(topM);
                            }
                        }
                    }

                    bool showPreview = GetBool(settings, "ShowNotificationPreview", true);
                    bool wakeOnPush = GetBool(settings, "WakeScreenOnPush", true);
                    string soundFile = SanitizeSoundChoice(GetString(settings, "NotificationSoundFile", "Default.wav"));
                    var shownSvcIds = LoadSvcHashSet(settings);

                    var toShow = freshIncoming
                        .Where(m =>
                        {
                            if (m == null || m.Peer == null) return false;
                            if (m.flags.HasFlag(Message.Flags.out_)) return false;
                            if (m.Peer is PeerUser spu && spu.user_id == selfId && !m.flags.HasFlag(Message.Flags.from_scheduled))
                                return false;
                            string pk = GetPeerKey(m.Peer);
                            dlgByPeer.TryGetValue(pk, out var dlg);
                            return !IsPeerMutedEffective(m.Peer, dlg, chats, mutedPeers, unmutedPeers, settings);
                        })
                        .Where(m => m.id < 0
                            ? !shownSvcIds.Contains(m.id.ToString(CultureInfo.InvariantCulture))
                            : (!lastNotifiedMap.TryGetValue(GetPeerKey(m.Peer), out int lastId) || m.id > lastId))
                        .OrderBy(m => m.Date)
                        .ThenBy(m => m.id)
                        .ToList();

                    bool anyShown = false;
                    bool svcSetChanged = false;
                    int startIdx = Math.Max(0, toShow.Count - 5);
                    for (int i = startIdx; i < toShow.Count; i++)
                    {
                        var m = toShow[i];
                        string pk = GetPeerKey(m.Peer);
                        bool msgSilent = m.flags.HasFlag(Message.Flags.silent);
                        bool msgLoud = soundsEnabled && !msgSilent;
                        bool msgWake = wakeOnPush && !msgSilent;
                        if (ShowBackgroundToast(m, pk, users, chats, selfId, showPreview, msgLoud, soundFile, langOverride, msgWake))
                        {
                            anyShown = true;
                            if (m.id < 0)
                            {
                                if (shownSvcIds.Add(m.id.ToString(CultureInfo.InvariantCulture)))
                                    svcSetChanged = true;
                            }
                            else if (!lastNotifiedMap.TryGetValue(pk, out int cur) || m.id > cur)
                            {
                                lastNotifiedMap[pk] = m.id;
                            }
                        }
                    }

                    if (anyShown && vibrateEnabled)
                        TryVibrate(280);

                    // Only advance backlog beyond the 5-toast cap if notifications succeeded
                    if (anyShown)
                    {
                        for (int i = 0; i < startIdx; i++)
                        {
                            var m = toShow[i];
                            string pk = GetPeerKey(m.Peer);
                            if (m.id < 0)
                            {
                                if (shownSvcIds.Add(m.id.ToString(CultureInfo.InvariantCulture)))
                                    svcSetChanged = true;
                            }
                            else if (!lastNotifiedMap.TryGetValue(pk, out int cur) || m.id > cur)
                            {
                                lastNotifiedMap[pk] = m.id;
                            }
                        }
                        SaveLastNotifiedMap(settings, lastNotifiedMap);
                        if (svcSetChanged)
                            SaveSvcHashSet(settings, shownSvcIds);
                    }

                    UpdateBadgeAndTile(md, users, chats, selfId, langOverride, settings, mutedPeers, unmutedPeers);
                }
            }
            finally
            {
                await ReleaseClientAfterTaskAsync(client, settings, socketTaskId).ConfigureAwait(false);
            }
        }

        private static void CollectUsersChats(
            IDictionary<long, User> srcUsers,
            IDictionary<long, ChatBase> srcChats,
            Dictionary<long, User> dstUsers,
            Dictionary<long, ChatBase> dstChats)
        {
            if (srcUsers != null)
            {
                foreach (var kv in srcUsers)
                    if (kv.Value != null) dstUsers[kv.Key] = kv.Value;
            }
            if (srcChats != null)
            {
                foreach (var kv in srcChats)
                    if (kv.Value != null) dstChats[kv.Key] = kv.Value;
            }
        }

        private static void CollectIncomingFromDiff(
            MessageBase[] directMessages,
            Update[] updates,
            HashSet<string> seenKeys,
            List<Message> dest,
            List<PhoneCallBase> phoneCalls)
        {
            if (directMessages != null)
            {
                foreach (var mb in directMessages)
                {
                    if (mb is Message m && m.Peer != null && !m.flags.HasFlag(Message.Flags.out_))
                    {
                        string k = GetPeerKey(m.Peer) + "#" + m.id.ToString(CultureInfo.InvariantCulture);
                        if (seenKeys.Add(k)) dest.Add(m);
                    }
                }
            }
            if (updates != null)
            {
                foreach (var upd in updates)
                {
                    if (upd is UpdateNewMessage unm && unm.message is Message m && m.Peer != null && !m.flags.HasFlag(Message.Flags.out_))
                    {
                        string k = GetPeerKey(m.Peer) + "#" + m.id.ToString(CultureInfo.InvariantCulture);
                        if (seenKeys.Add(k)) dest.Add(m);
                    }
                    else if (upd is UpdateNewChannelMessage uncm && uncm.message is Message cm && cm.Peer != null && !cm.flags.HasFlag(Message.Flags.out_))
                    {
                        string k = GetPeerKey(cm.Peer) + "#" + cm.id.ToString(CultureInfo.InvariantCulture);
                        if (seenKeys.Add(k)) dest.Add(cm);
                    }
                    else if (upd is UpdateServiceNotification usn && (!string.IsNullOrWhiteSpace(usn.message) || usn.media != null))
                    {
                        DateTime svcDate = usn.inbox_date != default(DateTime) ? usn.inbox_date : DateTime.UtcNow;
                        string rawText = !string.IsNullOrWhiteSpace(usn.message) ? usn.message : "[Telegram Notification]";
                        string sig = (usn.type ?? string.Empty) + "|" + svcDate.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) + "|" + rawText;
                        unchecked
                        {
                            uint h = 2166136261u;
                            for (int i = 0; i < sig.Length; i++)
                                h = (h ^ sig[i]) * 16777619u;
                            int negId = -(100000 + (int)(h % 80000000u));
                            var svcMsg = new Message
                            {
                                id = negId,
                                from_id = new PeerUser { user_id = 777000L },
                                peer_id = new PeerUser { user_id = 777000L },
                                date = svcDate,
                                message = rawText,
                                media = usn.media,
                                entities = usn.entities
                            };
                            string sk = "u:777000#" + negId.ToString(CultureInfo.InvariantCulture);
                            if (seenKeys.Add(sk)) dest.Add(svcMsg);
                        }
                    }
                    else if (upd is UpdatePhoneCall upc && upc.phone_call != null)
                    {
                        phoneCalls.Add(upc.phone_call);
                    }
                }
            }
        }

        private static void PersistServiceNotificationsToSlot(IDictionary<string, object> settings, List<Message> incoming)
        {
            if (incoming == null || incoming.Count == 0) return;
            var svcList = incoming.Where(m => m != null && m.id < 0 && m.Peer is PeerUser pu && pu.user_id == 777000L).ToList();
            if (svcList.Count == 0) return;
            try
            {
                int slot = GetInt(settings, "ActiveAccountSlot", 0);
                if (slot < 0 || slot > 2) slot = 0;
                string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "svc777000_slot" + slot.ToString(CultureInfo.InvariantCulture) + ".bin");
                var existingIds = new HashSet<int>();
                var lines = new List<string>();
                if (File.Exists(path))
                {
                    foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        lines.Add(line);
                        int p = line.IndexOf('|');
                        if (p > 0 && int.TryParse(line.Substring(0, p), NumberStyles.Integer, CultureInfo.InvariantCulture, out int eid))
                            existingIds.Add(eid);
                    }
                }
                bool changed = false;
                foreach (var m in svcList)
                {
                    if (!existingIds.Add(m.id)) continue;
                    string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(m.message ?? string.Empty));
                    long ticks = m.Date != default(DateTime) ? m.Date.ToUniversalTime().Ticks : DateTime.UtcNow.Ticks;
                    lines.Add(m.id.ToString(CultureInfo.InvariantCulture) + "|" + ticks.ToString(CultureInfo.InvariantCulture) + "|" + b64);
                    changed = true;
                }
                if (changed)
                {
                    if (lines.Count > 80) lines = lines.Skip(lines.Count - 80).ToList();
                    File.WriteAllLines(path, lines, Encoding.UTF8);
                }
            }
            catch { }
        }

        private static HashSet<string> LoadSvcHashSet(IDictionary<string, object> settings)
        {
            return LoadPeerSet(settings, "LastSvcMsgHashes");
        }

        private static void SaveSvcHashSet(IDictionary<string, object> settings, HashSet<string> hashes)
        {
            if (hashes == null) return;
            settings["LastSvcMsgHashes"] = string.Join(",", hashes.Reverse().Take(60));
        }

        private static HashSet<string> LoadPeerSet(IDictionary<string, object> settings, string key)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            string raw = GetString(settings, key, string.Empty);
            if (!string.IsNullOrEmpty(raw))
            {
                foreach (var item in raw.Split(','))
                {
                    if (!string.IsNullOrEmpty(item)) set.Add(item);
                }
            }
            return set;
        }

        private static bool IsPeerMutedEffective(
            Peer peer,
            Dialog dlg,
            Dictionary<long, ChatBase> chats,
            HashSet<string> mutedSet,
            HashSet<string> unmutedSet,
            IDictionary<string, object> settings)
        {
            if (peer == null) return false;
            if (peer is PeerUser offPu && offPu.user_id == 777000L) return false;
            if (dlg?.notify_settings != null)
            {
                bool hasExplicitMute = dlg.notify_settings.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until)
                    || dlg.notify_settings.flags.HasFlag(PeerNotifySettings.Flags.has_silent);
                if (hasExplicitMute) return IsMutedDialog(dlg);
            }
            string pk = GetPeerKey(peer);
            if (mutedSet != null && mutedSet.Contains(pk)) return true;
            if (unmutedSet != null && unmutedSet.Contains(pk)) return false;

            if (peer is PeerUser) return GetBool(settings, "NotifyUsersMuted", false);
            if (peer is PeerChat) return GetBool(settings, "NotifyChatsMuted", false);
            if (peer is PeerChannel pch)
            {
                bool chatsMuted = GetBool(settings, "NotifyChatsMuted", false);
                bool bcastMuted = GetBool(settings, "NotifyBroadcastsMuted", false);
                if (chats != null && chats.TryGetValue(pch.channel_id, out var chObj) && chObj is Channel ch)
                    return ch.flags.HasFlag(Channel.Flags.megagroup) ? chatsMuted : bcastMuted;
                return bcastMuted;
            }
            return false;
        }

        private static bool IsMutedDialog(Dialog d)
        {
            if (d?.notify_settings == null) return false;
            if (d.notify_settings.flags.HasFlag(PeerNotifySettings.Flags.has_silent) && d.notify_settings.silent)
                return true;
            if (d.notify_settings.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until) && d.notify_settings.mute_until > DateTime.UtcNow)
                return true;
            return false;
        }

        private static string SanitizeSoundChoice(string s)
        {
            switch ((s ?? string.Empty).Trim())
            {
                case "System":
                case "Sound1.wav":
                case "Sound2.wav":
                case "Sound3.wav":
                case "Sound4.wav":
                case "Sound5.wav":
                case "Sound6.wav":
                    return s.Trim();
                default:
                    return "Default.wav";
            }
        }

        private static void TryVibrate(int ms)
        {
            try
            {
                if (!ApiInformation.IsTypePresent("Windows.Phone.Devices.Notification.VibrationDevice"))
                    return;
#if HAS_WINDOWS_MOBILE
                TriggerVibrateNative(ms);
#else
                var vibType = Type.GetType("Windows.Phone.Devices.Notification.VibrationDevice, Windows.Phone.Devices.Notification, ContentType=WindowsRuntime")
                    ?? Type.GetType("Windows.Phone.Devices.Notification.VibrationDevice, Windows, ContentType=WindowsRuntime");
                var getDef = vibType?.GetRuntimeMethod("GetDefault", new Type[0]);
                var dev = getDef?.Invoke(null, null);
                var vibMeth = vibType?.GetRuntimeMethod("Vibrate", new[] { typeof(TimeSpan) });
                vibMeth?.Invoke(dev, new object[] { TimeSpan.FromMilliseconds(Math.Max(50, Math.Min(1500, ms))) });
#endif
            }
            catch { }
        }

#if HAS_WINDOWS_MOBILE
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TriggerVibrateNative(int ms)
        {
            Windows.Phone.Devices.Notification.VibrationDevice.GetDefault()?.Vibrate(TimeSpan.FromMilliseconds(Math.Max(50, Math.Min(1500, ms))));
        }
#endif

        private static readonly bool HasToastPriorityApi =
            ApiInformation.IsPropertyPresent("Windows.UI.Notifications.ToastNotification", "Priority");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TrySetToastHighPriority(ToastNotification toast)
        {
            if (!HasToastPriorityApi || toast == null) return;
            try { toast.Priority = ToastNotificationPriority.High; } catch { }
        }

        private static bool ShowIncomingCallToast(
            long callId,
            long accessHash,
            long callerId,
            Dictionary<long, User> users,
            long selfId,
            bool soundsEnabled,
            string langOverride)
        {
            string title = "Telegram Messenger";
            string body = GetLoc("IncomingCall", "Incoming Telegram call", langOverride);
            string peerKey = "u:" + callerId.ToString(CultureInfo.InvariantCulture);
            try
            {
                User caller = callerId != 0 && users != null && users.TryGetValue(callerId, out var u) ? u : null;
                title = caller != null ? GetPeerTitle(caller, selfId, langOverride) : "Telegram Messenger";
                string avatarUri = GetCachedAvatarUri(caller);
                string imgXml = !string.IsNullOrEmpty(avatarUri)
                    ? "<image placement='appLogoOverride' hint-crop='circle' src='" + EscapeXml(avatarUri) + "'/>"
                    : string.Empty;
                string answerText = GetLoc("AnswerCall", "Answer", langOverride);
                string declineText = GetLoc("DeclineCall", "Decline", langOverride);
                bool supportsCustomAudio = true;
                try { supportsCustomAudio = ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 2); } catch { supportsCustomAudio = false; }
                string audioXml = !soundsEnabled
                    ? "<audio silent='true'/>"
                    : (supportsCustomAudio
                        ? "<audio src='ms-appx:///Assets/Sounds/voip_call.mp3' loop='true'/>"
                        : "<audio src='ms-winsoundevent:Notification.Looping.Call' loop='true'/>");

                string callArgs = "callId=" + callId.ToString(CultureInfo.InvariantCulture) + "&amp;accessHash=" + accessHash.ToString(CultureInfo.InvariantCulture) + "&amp;peer=" + EscapeXml(peerKey);
                string xml =
                    "<toast scenario='incomingCall' duration='long' launch='action=call_open&amp;" + callArgs + "'>" +
                    "<visual><binding template='ToastGeneric'>" +
                    imgXml +
                    "<text>" + EscapeXml(title) + "</text>" +
                    "<text>" + EscapeXml(body) + "</text>" +
                    "</binding></visual>" +
                    audioXml +
                    "<actions>" +
                    "<action content='" + EscapeXml(answerText) + "' arguments='action=call_answer&amp;" + callArgs + "' activationType='foreground'/>" +
                    "<action content='" + EscapeXml(declineText) + "' arguments='action=call_decline&amp;" + callArgs + "' activationType='background'/>" +
                    "</actions>" +
                    "</toast>";

                var doc = new XmlDocument();
                doc.LoadXml(xml);
                var callToast = new ToastNotification(doc)
                {
                    Group = "calls",
                    Tag = "call_" + callId.ToString(CultureInfo.InvariantCulture),
                    SuppressPopup = false
                };
                TrySetToastHighPriority(callToast);
                ToastNotificationManager.CreateToastNotifier().Show(callToast);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool ShowBackgroundToast(
            Message msg,
            string peerKey,
            Dictionary<long, User> users,
            Dictionary<long, ChatBase> chats,
            long selfId,
            bool showPreview,
            bool soundsEnabled,
            string soundFile,
            string langOverride,
            bool wakeScreen = true)
        {
            string title = "Telegram Messenger";
            string body = GetLoc("NewMessage", "New message", langOverride);
            string wakeAttr = wakeScreen ? " scenario='reminder'" : string.Empty;
            try
            {
                IPeerInfo chatObj = GetPeerInfo(msg.Peer, users, chats);
                title = GetPeerTitle(chatObj, selfId, langOverride);
                body = showPreview ? FormatMessagePreview(msg, langOverride, users, chats, selfId) : GetLoc("NewMessage", "New message", langOverride);
                if (string.IsNullOrWhiteSpace(body)) body = GetLoc("NewMessage", "New message", langOverride);

                if (showPreview && IsGroup(chatObj) && msg.from_id != null)
                {
                    if (GetPeerInfo(msg.from_id, users, chats) is User su && !string.IsNullOrEmpty(su.first_name))
                        body = su.first_name + ": " + body;
                }

                string avatarUri = GetCachedAvatarUri(chatObj);
                string imgXml = !string.IsNullOrEmpty(avatarUri)
                    ? "<image placement='appLogoOverride' hint-crop='circle' src='" + EscapeXml(avatarUri) + "'/>"
                    : string.Empty;

                bool canReply = CanQuickReply(chatObj, msg.Peer);
                string replyPh = GetLoc("YourMessage", "Reply...", langOverride);
                string replyLabel = GetLoc("Send", "Send", langOverride);
                string markReadLabel = GetLoc("MarkAsReadAction", "Mark as read", langOverride);
                string muteLabel = GetLoc("Mute", "Mute", langOverride);
                string actionsXml;
                if (canReply)
                {
                    actionsXml = "<actions>" +
                        "<input id='tbReply' type='text' placeHolderContent='" + EscapeXml(replyPh) + "'/>" +
                        "<action content='" + EscapeXml(replyLabel) + "' arguments='action=reply&amp;peer=" + EscapeXml(peerKey) + "&amp;msgId=" + msg.id.ToString(CultureInfo.InvariantCulture) + "' activationType='background' hint-inputId='tbReply'/>" +
                        "<action content='" + EscapeXml(markReadLabel) + "' arguments='action=markread&amp;peer=" + EscapeXml(peerKey) + "&amp;msgId=" + msg.id.ToString(CultureInfo.InvariantCulture) + "' activationType='background'/>" +
                        "<action content='" + EscapeXml(muteLabel) + "' arguments='action=mute&amp;peer=" + EscapeXml(peerKey) + "' activationType='background'/>" +
                        "</actions>";
                }
                else
                {
                    actionsXml = "<actions>" +
                        "<action content='" + EscapeXml(markReadLabel) + "' arguments='action=markread&amp;peer=" + EscapeXml(peerKey) + "&amp;msgId=" + msg.id.ToString(CultureInfo.InvariantCulture) + "' activationType='background'/>" +
                        "<action content='" + EscapeXml(muteLabel) + "' arguments='action=mute&amp;peer=" + EscapeXml(peerKey) + "' activationType='background'/>" +
                        "</actions>";
                }

                bool supportsCustomAudio = true;
                try { supportsCustomAudio = ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 2); } catch { supportsCustomAudio = false; }

                string audioXml;
                if (!soundsEnabled)
                    audioXml = "<audio silent='true'/>";
                else if (string.Equals(soundFile, "System", StringComparison.OrdinalIgnoreCase) || !supportsCustomAudio)
                    audioXml = "<audio src='ms-winsoundevent:Notification.IM'/>";
                else
                    audioXml = "<audio src='ms-appx:///Assets/Sounds/" + EscapeXml(soundFile) + "'/>";

                string xml =
                    "<toast" + wakeAttr + " launch='action=open&amp;peer=" + EscapeXml(peerKey) + "'>" +
                    "<visual><binding template='ToastGeneric'>" +
                    imgXml +
                    "<text>" + EscapeXml(title) + "</text>" +
                    "<text>" + EscapeXml(body) + "</text>" +
                    "</binding></visual>" +
                    audioXml +
                    actionsXml +
                    "</toast>";

                var doc = new XmlDocument();
                doc.LoadXml(xml);
                var toast = new ToastNotification(doc)
                {
                    Group = ClampToastKey(peerKey),
                    Tag = (msg.id & 0x7FFFFFFF).ToString(CultureInfo.InvariantCulture),
                    SuppressPopup = false
                };
                TrySetToastHighPriority(toast);
                ToastNotificationManager.CreateToastNotifier().Show(toast);
                return true;
            }
            catch
            {
                try
                {
                    string fallbackXml =
                        "<toast" + wakeAttr + " launch='action=open&amp;peer=" + EscapeXml(peerKey) + "'>" +
                        "<visual><binding template='ToastGeneric'>" +
                        "<text>" + EscapeXml(title ?? "Telegram Messenger") + "</text>" +
                        "<text>" + EscapeXml(body ?? "New message") + "</text>" +
                        "</binding></visual>" +
                        (soundsEnabled ? "<audio src='ms-winsoundevent:Notification.IM'/>" : "<audio silent='true'/>") +
                        "</toast>";
                    var fdoc = new XmlDocument();
                    fdoc.LoadXml(fallbackXml);
                    var ftoast = new ToastNotification(fdoc)
                    {
                        Group = ClampToastKey(peerKey),
                        Tag = (msg.id & 0x7FFFFFFF).ToString(CultureInfo.InvariantCulture),
                        SuppressPopup = false
                    };
                    TrySetToastHighPriority(ftoast);
                    ToastNotificationManager.CreateToastNotifier().Show(ftoast);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static void UpdateBadgeAndTile(
            Messages_Dialogs md,
            Dictionary<long, User> users,
            Dictionary<long, ChatBase> chats,
            long selfId,
            string langOverride,
            IDictionary<string, object> settings,
            HashSet<string> mutedPeers,
            HashSet<string> unmutedPeers)
        {
            try
            {
                if (md?.dialogs == null) return;
                int totalUnread = 0;
                var msgMap = new Dictionary<string, MessageBase>();
                if (md.messages != null)
                {
                    foreach (var mb in md.messages)
                        if (mb?.Peer != null) msgMap[GetPeerKey(mb.Peer) + "#" + mb.ID.ToString(CultureInfo.InvariantCulture)] = mb;
                }

                var unread = new List<(Dialog dlg, IPeerInfo with, MessageBase topMsg, bool muted, DateTime dt)>();
                foreach (var d in md.dialogs.OfType<Dialog>())
                {
                    if (d.peer == null || d.unread_count <= 0) continue;
                    string pk = GetPeerKey(d.peer);
                    bool muted = IsPeerMutedEffective(d.peer, d, chats, mutedPeers, unmutedPeers, settings);
                    if (!muted)
                        totalUnread += d.unread_count;
                    IPeerInfo with = GetPeerInfo(d.peer, users, chats);
                    msgMap.TryGetValue(pk + "#" + d.top_message.ToString(CultureInfo.InvariantCulture), out var topMsg);
                    unread.Add((d, with, topMsg, muted, topMsg != null ? topMsg.Date : DateTime.MinValue));
                }

                var badgeUpdater = BadgeUpdateManager.CreateBadgeUpdaterForApplication();
                if (totalUnread > 0)
                {
                    var badgeXml = BadgeUpdateManager.GetTemplateContent(BadgeTemplateType.BadgeNumber);
                    var badgeElem = (XmlElement)badgeXml.SelectSingleNode("/badge");
                    if (badgeElem != null)
                    {
                        badgeElem.SetAttribute("value", totalUnread.ToString(CultureInfo.InvariantCulture));
                        badgeUpdater.Update(new BadgeNotification(badgeXml));
                    }
                }
                else
                {
                    badgeUpdater.Clear();
                }

                var tileUpdater = TileUpdateManager.CreateTileUpdaterForApplication();
                tileUpdater.EnableNotificationQueue(true);
                tileUpdater.Clear();
                if (unread.Count == 0) return;

                var ordered = unread
                    .OrderBy(x => x.muted ? 1 : 0)
                    .ThenByDescending(x => x.dt)
                    .Take(5)
                    .ToList();

                string smallCount = totalUnread > 99 ? "99+" : totalUnread.ToString(CultureInfo.InvariantCulture);
                string smallLabel = GetLoc("TileNewShort", "new", langOverride);

                var largeSb = new StringBuilder();
                int rows = Math.Min(4, ordered.Count);
                for (int r = 0; r < rows; r++)
                {
                    var it = ordered[r];
                    string rTitle = GetPeerTitle(it.with, selfId, langOverride);
                    string rPrev = FormatMessagePreview(it.topMsg, langOverride, users, chats, selfId);
                    if (string.IsNullOrWhiteSpace(rPrev)) rPrev = GetLoc("NewMessage", "New message", langOverride);
                    string rAv = GetCachedAvatarUri(it.with);
                    largeSb.Append("<group>");
                    if (!string.IsNullOrEmpty(rAv))
                        largeSb.Append("<subgroup hint-weight='18'><image src='").Append(EscapeXml(rAv)).Append("' hint-crop='circle' hint-removeMargin='true'/></subgroup>");
                    largeSb.Append("<subgroup><text hint-style='base' hint-maxLines='1'>").Append(EscapeXml(rTitle)).Append("</text>")
                           .Append("<text hint-style='caption' hint-maxLines='1'>").Append(EscapeXml(rPrev)).Append("</text></subgroup></group>");
                }
                largeSb.Append("<text hint-style='captionSubtle' hint-maxLines='1'>")
                       .Append(EscapeXml(string.Format(CultureInfo.CurrentCulture, GetLoc("TileDigestFmt", "{0} unread in {1} chats", langOverride), totalUnread, unread.Count)))
                       .Append("</text>");
                string largeXml = largeSb.ToString();

                for (int i = ordered.Count - 1; i >= 0; i--)
                {
                    var entry = ordered[i];
                    string title = GetPeerTitle(entry.with, selfId, langOverride);
                    string preview = FormatMessagePreview(entry.topMsg, langOverride, users, chats, selfId);
                    if (string.IsNullOrWhiteSpace(preview)) preview = GetLoc("NewMessage", "New message", langOverride);
                    string timeStr = entry.dt != DateTime.MinValue ? entry.dt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture) : string.Empty;
                    string unreadLabel = string.Format(CultureInfo.CurrentCulture, GetLoc("TileUnreadFmt", "{0} unread", langOverride), entry.dlg.unread_count);
                    string metaLine = string.IsNullOrEmpty(timeStr) ? unreadLabel : (timeStr + " · " + unreadLabel);
                    string avatarUri = GetCachedAvatarUri(entry.with);

                    string wideGroup = !string.IsNullOrEmpty(avatarUri)
                        ? "<group><subgroup hint-weight='24'><image src='" + EscapeXml(avatarUri) + "' hint-crop='circle' hint-removeMargin='true'/></subgroup>" +
                          "<subgroup><text hint-style='base' hint-maxLines='1'>" + EscapeXml(title) + "</text>" +
                          "<text hint-style='caption' hint-wrap='true' hint-maxLines='2'>" + EscapeXml(preview) + "</text>" +
                          "<text hint-style='captionSubtle' hint-maxLines='1'>" + EscapeXml(metaLine) + "</text></subgroup></group>"
                        : "<text hint-style='subtitle' hint-maxLines='1'>" + EscapeXml(title) + "</text>" +
                          "<text hint-style='caption' hint-wrap='true' hint-maxLines='2'>" + EscapeXml(preview) + "</text>" +
                          "<text hint-style='captionSubtle' hint-maxLines='1'>" + EscapeXml(metaLine) + "</text>";

                    string xml =
                        "<tile><visual>" +
                        "<binding template='TileSmall' branding='none' hint-textStacking='center'>" +
                        "<text hint-style='subtitle' hint-align='center'>" + EscapeXml(smallCount) + "</text>" +
                        "</binding>" +
                        "<binding template='TileMedium' branding='nameAndLogo' hint-displayName='Telegram Messenger'>" +
                        "<text hint-style='body' hint-maxLines='1'>" + EscapeXml(title) + "</text>" +
                        "<text hint-style='caption' hint-wrap='true' hint-maxLines='3'>" + EscapeXml(preview) + "</text>" +
                        "</binding>" +
                        "<binding template='TileWide' branding='nameAndLogo' hint-displayName='Telegram Messenger'>" +
                        wideGroup +
                        "</binding>" +
                        "<binding template='TileLarge' branding='nameAndLogo' hint-displayName='Telegram Messenger'>" +
                        largeXml +
                        "</binding>" +
                        "</visual></tile>";

                    var doc = new XmlDocument();
                    doc.LoadXml(xml);
                    tileUpdater.Update(new TileNotification(doc) { Tag = "t" + i.ToString(CultureInfo.InvariantCulture) });
                }
            }
            catch { }
        }

        private static string GetCachedAvatarUri(IPeerInfo peerInfo)
        {
            if (peerInfo == null) return null;
            try
            {
                long photoId = 0;
                if (peerInfo is User u && u.photo != null) photoId = u.photo.photo_id;
                else if (peerInfo is ChatBase cb && cb.Photo != null) photoId = cb.Photo.photo_id;
                if (photoId == 0) return null;

                string fileName = string.Format(CultureInfo.InvariantCulture, "av_{0}_{1}.jpg", peerInfo.ID, photoId);
                string localDest = Path.Combine(ApplicationData.Current.LocalFolder.Path, "tile_avatars", fileName);
                if (File.Exists(localDest))
                    return "ms-appdata:///local/tile_avatars/" + fileName;

                string srcPath = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "media_cache", fileName);
                if (File.Exists(srcPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(localDest));
                    File.Copy(srcPath, localDest, true);
                    return "ms-appdata:///local/tile_avatars/" + fileName;
                }
            }
            catch { }
            return null;
        }

        private static InputPeer ResolveInputPeer(string peerKey, Dictionary<long, User> users, Dictionary<long, ChatBase> chats)
        {
            if (string.IsNullOrEmpty(peerKey)) return null;
            if (peerKey.StartsWith("u:", StringComparison.Ordinal) && long.TryParse(peerKey.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out long uid))
                return users.TryGetValue(uid, out var u) ? new InputPeerUser(u.id, u.access_hash) : null;
            if (peerKey.StartsWith("c:", StringComparison.Ordinal) && long.TryParse(peerKey.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out long cid))
                return new InputPeerChat(cid);
            if (peerKey.StartsWith("ch:", StringComparison.Ordinal) && long.TryParse(peerKey.Substring(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out long chid))
                return chats.TryGetValue(chid, out var cb) && cb is Channel ch ? new InputPeerChannel(ch.id, ch.access_hash) : null;
            return null;
        }

        private static IPeerInfo GetPeerInfo(Peer peer, Dictionary<long, User> users, Dictionary<long, ChatBase> chats)
        {
            if (peer is PeerUser pu) return users.TryGetValue(pu.user_id, out var u) ? u : null;
            if (peer is PeerChat pc) return chats.TryGetValue(pc.chat_id, out var c) ? c : null;
            if (peer is PeerChannel pch) return chats.TryGetValue(pch.channel_id, out var ch) ? ch : null;
            return null;
        }

        private static string GetPeerTitle(IPeerInfo with, long selfId, string langOverride)
        {
            if (with is User user)
            {
                if (user.id == selfId || user.flags.HasFlag(User.Flags.self))
                    return GetLoc("SavedMessages", "Saved Messages", langOverride);
                string full = string.Concat(user.first_name ?? string.Empty, " ", user.last_name ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(full)) return full;
                if (!string.IsNullOrWhiteSpace(user.username)) return "@" + user.username;
                return GetLoc("DeletedOrHiddenUser", "Контакт", langOverride);
            }
            if (with is ChatBase chat && !string.IsNullOrWhiteSpace(chat.Title))
                return chat.Title;
            return "Telegram Messenger";
        }

        private static bool IsGroup(IPeerInfo with)
        {
            return with is Chat || with is ChatForbidden || (with is Channel ch && ch.flags.HasFlag(Channel.Flags.megagroup));
        }

        private static bool CanQuickReply(IPeerInfo with, Peer peer)
        {
            if (with == null) return !(peer is PeerChannel);
            if (with is ChatForbidden || with is ChannelForbidden) return false;
            if (with is User u) return !u.flags.HasFlag(User.Flags.deleted);
            if (with is Channel ch)
            {
                if (ch.flags.HasFlag(Channel.Flags.left)) return false;
                if (ch.flags.HasFlag(Channel.Flags.broadcast))
                    return ch.flags.HasFlag(Channel.Flags.creator) || (ch.admin_rights != null && ch.admin_rights.flags.HasFlag(ChatAdminRights.Flags.post_messages));
            }
            return true;
        }

        private static string FormatMessagePreview(
            MessageBase msgBase,
            string langOverride,
            Dictionary<long, User> users = null,
            Dictionary<long, ChatBase> chats = null,
            long selfId = 0)
        {
            if (msgBase is MessageService srv)
                return FormatServiceActionBg(srv, langOverride, users, chats, selfId);
            if (msgBase is not Message m) return string.Empty;
            string text = m.message ?? string.Empty;
            if (m.media == null) return text.Replace("\r\n", " ").Replace("\n", " ");

            string tag = m.media switch
            {
                MessageMediaPhoto => GetLoc("Photo", "Photo", langOverride),
                MessageMediaDocument => GetLoc("Media", "Media", langOverride),
                MessageMediaPoll => GetLoc("Poll", "Poll", langOverride),
                MessageMediaGeo => GetLoc("Location", "Location", langOverride),
                MessageMediaContact => GetLoc("Contact", "Contact", langOverride),
                _ => string.Empty
            };
            if (string.IsNullOrWhiteSpace(text)) return tag;
            return string.IsNullOrEmpty(tag) ? text : (tag + " · " + text.Replace("\r\n", " ").Replace("\n", " "));
        }

        private static string FormatServiceActionBg(
            MessageService srv,
            string langOverride,
            Dictionary<long, User> users,
            Dictionary<long, ChatBase> chats,
            long selfId)
        {
            var action = srv?.action;
            bool isChannel = srv?.Peer is PeerChannel;
            bool isOut = srv != null && srv.flags.HasFlag(MessageService.Flags.out_);
            string actor = GetLoc("UserDefault", "User", langOverride);
            if (srv?.From is PeerUser pu && users != null && users.TryGetValue(pu.user_id, out var u))
                actor = GetPeerTitle(u, selfId, langOverride);
            else if (srv?.From is PeerChannel pch && chats != null && chats.TryGetValue(pch.channel_id, out var ch))
                actor = ch.Title ?? actor;

            if (action is MessageActionChangeCommunity chgComm)
            {
                if (chgComm.flags.HasFlag(MessageActionChangeCommunity.Flags.has_community_id) && chgComm.community_id != 0)
                {
                    string commTitle = chats != null && chats.TryGetValue(chgComm.community_id, out var cc) ? cc.Title : null;
                    if (!string.IsNullOrWhiteSpace(commTitle))
                    {
                        return string.Format(CultureInfo.CurrentCulture,
                            isChannel
                                ? GetLoc("ServiceChannelAddedToCommunityFmt", "Channel added to community «{0}»", langOverride)
                                : GetLoc("ServiceGroupAddedToCommunityFmt", "Group added to community «{0}»", langOverride),
                            commTitle);
                    }
                    return isChannel
                        ? GetLoc("ServiceChannelAddedToCommunity", "Channel added to community", langOverride)
                        : GetLoc("ServiceGroupAddedToCommunity", "Group added to community", langOverride);
                }
                return isChannel
                    ? GetLoc("ServiceChannelRemovedFromCommunity", "Channel removed from community", langOverride)
                    : GetLoc("ServiceGroupRemovedFromCommunity", "Group removed from community", langOverride);
            }
            if (action is MessageActionChatJoinedViaCommunity jvc)
            {
                string commTitle = chats != null && chats.TryGetValue(jvc.community_id, out var cc) ? cc.Title : null;
                if (!string.IsNullOrWhiteSpace(commTitle))
                    return string.Format(CultureInfo.CurrentCulture, GetLoc("ServiceJoinedViaCommunityFmt", "{0} joined via community «{1}»", langOverride), actor, commTitle);
                return GetLoc("ServiceUserJoined", "User joined", langOverride);
            }
            if (action is MessageActionPhoneCall pc)
            {
                if (pc.reason is PhoneCallDiscardReasonMissed)
                    return isOut ? GetLoc("CallCancelled", "Cancelled call", langOverride) : GetLoc("CallMissed", "Missed call", langOverride);
                if (pc.reason is PhoneCallDiscardReasonBusy)
                    return isOut ? GetLoc("CallBusy", "Line busy", langOverride) : GetLoc("CallDeclined", "Declined call", langOverride);
                return isOut ? GetLoc("CallOutgoing", "Outgoing call", langOverride) : GetLoc("CallIncoming", "Incoming call", langOverride);
            }
            if (action is MessageActionGroupCall) return GetLoc("ServiceGroupCall", "Group call", langOverride);
            if (action is MessageActionPinMessage) return GetLoc("ServicePinned", "Pinned message", langOverride);
            if (action is MessageActionCustomAction ca && !string.IsNullOrWhiteSpace(ca.message)) return ca.message;
            if (action is MessageActionContactSignUp) return string.Format(CultureInfo.CurrentCulture, GetLoc("ServiceContactSignUp", "{0} joined Telegram", langOverride), actor);
            if (action is MessageActionScreenshotTaken) return string.Format(CultureInfo.CurrentCulture, GetLoc("ServiceScreenshotFmt", "{0} took a screenshot", langOverride), actor);
            if (action is MessageActionGiftPremium || action is MessageActionGiftStars || action is MessageActionStarGift || action is MessageActionStarGiftUnique)
                return string.Format(CultureInfo.CurrentCulture, GetLoc("ServiceSentGiftFmt", "{0} sent a gift", langOverride), actor);
            return GetLoc("ServiceNotification", "Notification", langOverride);
        }

        private static string GetPeerKey(Peer peer)
        {
            if (peer is PeerUser pu) return "u:" + pu.user_id.ToString(CultureInfo.InvariantCulture);
            if (peer is PeerChat pc) return "c:" + pc.chat_id.ToString(CultureInfo.InvariantCulture);
            if (peer is PeerChannel pch) return "ch:" + pch.channel_id.ToString(CultureInfo.InvariantCulture);
            return string.Empty;
        }

        private static string ClampToastKey(string s)
        {
            if (string.IsNullOrEmpty(s)) return "tg";
            if (s.Length <= 16) return s;
            unchecked
            {
                uint h = 2166136261u;
                for (int i = 0; i < s.Length; i++)
                    h = (h ^ s[i]) * 16777619u;
                return "h" + h.ToString("X8", CultureInfo.InvariantCulture);
            }
        }

        private static Dictionary<string, int> LoadLastNotifiedMap(IDictionary<string, object> settings)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            string raw = GetString(settings, "LastNotifiedTopMsg", string.Empty);
            if (string.IsNullOrEmpty(raw)) return map;
            foreach (var part in raw.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && int.TryParse(part.Substring(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
                    map[part.Substring(0, eq)] = id;
            }
            return map;
        }

        private static void SaveLastNotifiedMap(IDictionary<string, object> settings, Dictionary<string, int> map)
        {
            var sb = new StringBuilder();
            int count = 0;
            foreach (var kv in map.OrderByDescending(x => x.Value))
            {
                if (count++ >= 80) break;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(kv.Key).Append('=').Append(kv.Value.ToString(CultureInfo.InvariantCulture));
            }
            settings["LastNotifiedTopMsg"] = sb.ToString();
        }

        private static string GetLoc(string key, string fallback, string langOverride)
        {
            try
            {
                var map = ResourceManager.Current.MainResourceMap.GetSubtree("Resources");
                if (map != null)
                {
                    var ctx = ResourceContext.GetForViewIndependentUse();
                    if (!string.IsNullOrWhiteSpace(langOverride))
                        ctx.Languages = new[] { langOverride };
                    var candidate = map.GetValue(key, ctx);
                    if (candidate != null && !string.IsNullOrEmpty(candidate.ValueAsString))
                        return candidate.ValueAsString;
                }
            }
            catch { }
            return fallback;
        }

        private static Dictionary<string, string> ParseQueryString(string raw)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return dict;
            string cleaned = raw.TrimStart('?');
            try
            {
                var decoder = new WwwFormUrlDecoder(cleaned);
                foreach (var e in decoder)
                    dict[e.Name] = e.Value;
            }
            catch
            {
                foreach (var part in cleaned.Split('&'))
                {
                    var kv = part.Split(new[] { '=' }, 2);
                    if (kv.Length == 2)
                        dict[Uri.UnescapeDataString(kv[0])] = Uri.UnescapeDataString(kv[1]);
                }
            }
            return dict;
        }

        private static bool GetBool(IDictionary<string, object> s, string k, bool def)
        {
            if (s == null || !s.TryGetValue(k, out object v) || v == null) return def;
            try { return Convert.ToBoolean(v, CultureInfo.InvariantCulture); } catch { return def; }
        }

        private static int GetInt(IDictionary<string, object> s, string k, int def)
        {
            if (s == null || !s.TryGetValue(k, out object v) || v == null) return def;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return def; }
        }

        private static long GetLong(IDictionary<string, object> s, string k, long def)
        {
            if (s == null || !s.TryGetValue(k, out object v) || v == null) return def;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return def; }
        }

        private static string GetString(IDictionary<string, object> s, string k, string def)
        {
            if (s == null || !s.TryGetValue(k, out object v) || v == null) return def;
            return v.ToString() ?? def;
        }

        private static string EscapeXml(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
        }
    }
}
