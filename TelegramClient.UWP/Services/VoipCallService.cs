using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Security;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Utils;
using TL;
using Windows.System.Display;
using Windows.UI.Xaml;
using WTelegram;

namespace TelegramClient.UWP.Services
{
    public enum VoipCallState
    {
        Idle,
        Requesting,
        Waiting,
        IncomingRinging,
        ExchangingKeys,
        Connecting,
        Active,
        Ended
    }

    public sealed class VoipCallService
    {
        private static readonly Lazy<VoipCallService> _lazy = new Lazy<VoipCallService>(() => new VoipCallService());
        public static VoipCallService Instance => _lazy.Value;

        private static readonly string[] EmojiSecret =
        {
            "😉", "😍", "😛", "😭", "😱", "😡", "😎", "😴", "😵", "😈", "😬", "😇", "😏", "👮", "👷", "💂", "👶", "👨", "👩", "👴", "👵", "😻", "😽", "🙀", "👺", "🙈", "🙉", "🙊", "💀", "👽", "💩", "🔥", "💥",
            "💤", "👂", "👀", "👃", "👅", "👄", "👍", "👎", "👌", "👊", "✌", "✋", "👐", "👆", "👇", "👉", "👈", "🙏", "👏", "💪", "🚶", "🏃", "💃", "👫", "👪", "👬", "👭", "💅", "🎩", "👑", "👒", "👟", "👞",
            "👠", "👕", "👗", "👖", "👙", "👜", "👓", "🎀", "💄", "💛", "💙", "💜", "💚", "💍", "💎", "🐶", "🐺", "🐱", "🐭", "🐹", "🐰", "🐸", "🐯", "🐨", "🐻", "🐷", "🐮", "🐗", "🐴", "🐑", "🐘", "🐼", "🐧",
            "🐥", "🐔", "🐍", "🐢", "🐛", "🐝", "🐜", "🐞", "🐌", "🐙", "🐚", "🐟", "🐬", "🐋", "🐐", "🐊", "🐫", "🍀", "🌹", "🌻", "🍁", "🌾", "🍄", "🌵", "🌴", "🌳", "🌞", "🌚", "🌙", "🌎", "🌋", "⚡", "☔", "❄",
            "⛄", "🌀", "🌈", "🌊", "🎓", "🎆", "🎃", "👻", "🎅", "🎄", "🎁", "🎈", "🔮", "🎥", "📷", "💿", "💻", "☎", "📡", "📺", "📻", "🔉", "🔔", "⏳", "⏰", "⌚", "🔒", "🔑", "🔎", "💡", "🔦", "🔌", "🔋", "🚿",
            "🚽", "🔧", "🔨", "🚪", "🚬", "💣", "🔫", "🔪", "💊", "💉", "💰", "💵", "💳", "✉", "📫", "📦", "📅", "📁", "✂", "📌", "📎", "✒", "✏", "📐", "📚", "🔬", "🔭", "🎨", "🎬", "🎤", "🎧", "🎵", "🎹", "🎻", "🎺",
            "🎸", "👾", "🎮", "🃏", "🎲", "🎯", "🏈", "🏀", "⚽", "⚾", "🎾", "🎱", "🏉", "🎳", "🏁", "🏇", "🏆", "🏊", "🏄", "☕", "🍼", "🍺", "🍷", "🍴", "🍕", "🍔", "🍟", "🍗", "🍱", "🍚", "🍜", "🍡", "🍳", "🍞", "🍩",
            "🍦", "🎂", "🍰", "🍪", "🍫", "🍭", "🍯", "🍎", "🍏", "🍊", "🍋", "🍒", "🍇", "🍉", "🍓", "🍑", "🍌", "🍐", "🍍", "🍆", "🍅", "🌽", "🏡", "🏥", "🏦", "⛪", "🏰", "⛺", "🏭", "🗻", "🗽", "🎠", "🎡", "⛲", "🎢",
            "🚢", "🚤", "⚓", "🚀", "✈", "🚁", "🚂", "🚋", "🚎", "🚌", "🚙", "🚗", "🚕", "🚛", "🚨", "🚔", "🚒", "🚑", "🚲", "🚠", "🚜", "🚦", "⚠", "🚧", "⛽", "🎰", "🗿", "🎪", "🎭", "🇯🇵", "🇰🇷", "🇩🇪", "🇨🇳", "🇺🇸", "🇫🇷", "🇪🇸",
            "🇮🇹", "🇷🇺", "🇬🇧", "1⃣", "2⃣", "3⃣", "4⃣", "5⃣", "6⃣", "7⃣", "8⃣", "9⃣", "0⃣", "🔟", "❗", "❓", "♥", "♦", "💯", "🔗", "🔱", "🔴", "🔵", "🔶", "🔷"
        };

        private readonly object _callLock = new object();
        private readonly SecureRandom _rng = new SecureRandom();
        private readonly Random _rand = new Random();

        private VoipAudioEngine _engine;
        private DisplayRequest _displayRequest;
        private bool _displayActive;

        private byte[] _dhP;
        private int _dhG;
        private int _dhVersion;

        private long _callId;
        private long _accessHash;
        private bool _isOutgoing;
        private User _peerUser;
        private long _peerUserId;
        private BigInteger _dhSecret;
        private BigInteger _dhPrime;
        private byte[] _gABytes;
        private byte[] _gAHash;
        private byte[] _encryptionKey;
        private long _keyFingerprint;
        private bool _isMuted;
        private bool _isSpeaker;

        public VoipCallState State { get; private set; } = VoipCallState.Idle;
        public string StatusText { get; private set; } = string.Empty;
        public string[] KeyEmojis { get; private set; } = Array.Empty<string>();
        public DateTime ConnectedAtUtc { get; private set; }
        public User PeerUser => _peerUser;
        public long PeerUserId => _peerUserId;
        public long CurrentCallId => _callId;
        public bool IsMuted => _isMuted;
        public bool IsSpeaker => _isSpeaker;
        public bool IsCallVisible => State != VoipCallState.Idle;

        public event EventHandler StateChanged;
        public event EventHandler<(string soundFile, bool loop)> ToneRequested;

        private static PhoneCallProtocol CreateSupportedProtocol()
        {
            return new PhoneCallProtocol
            {
                flags = PhoneCallProtocol.Flags.udp_p2p | PhoneCallProtocol.Flags.udp_reflector,
                udp_p2p = true,
                udp_reflector = true,
                min_layer = 65,
                max_layer = 92,
                library_versions = new[] { "2.4.4" }
            };
        }

        public async Task StartOutgoingCallAsync(User targetUser)
        {
            if (targetUser == null || targetUser.id == 0) return;
            var svc = TelegramAppService.Instance;
            if (!svc.IsAuthorized) return;

            lock (_callLock)
            {
                if (State != VoipCallState.Idle) return;
                ResetCallStateLocked();
                _isOutgoing = true;
                _peerUser = targetUser;
                _peerUserId = targetUser.id;
                State = VoipCallState.Requesting;
                StatusText = AppResources.Get("CallCalling", "Calling...");
            }
            AcquireDisplay();
            NotifyStateChanged();

            try
            {
                await svc.EnsureConnectedAsync().ConfigureAwait(false);
                var client = svc.Client;
                if (client == null) throw new InvalidOperationException("Not connected");

                var (p, g, randBytes) = await FetchDhParametersAsync(client).ConfigureAwait(false);
                var pInt = FromBigEndianUnsigned(p);
                var aBytes = GenerateRandom256(randBytes);
                var aInt = FromBigEndianUnsigned(aBytes);
                var gaInt = BigInteger.ModPow(g, aInt, pInt);
                var ga256 = ToBigEndian256(gaInt);
                var gaHash = Sha256(ga256);

                lock (_callLock)
                {
                    if (State != VoipCallState.Requesting) return;
                    _dhPrime = pInt;
                    _dhSecret = aInt;
                    _gABytes = ga256;
                    _gAHash = gaHash;
                }

                var inputUser = svc.ToInputUser(targetUser);
                int rndId = _rand.Next(1, int.MaxValue);
                var res = await client.Phone_RequestCall(inputUser, rndId, gaHash, CreateSupportedProtocol()).ConfigureAwait(false);
                if (res?.users != null)
                    svc.CacheUsersAndChats(res.users, null);

                var pc = res?.phone_call;
                if (pc == null || pc is PhoneCallDiscarded)
                {
                    await EndCallLocallyAsync(AppResources.Get("CallFailed", "Call failed"), "voip_failed.mp3").ConfigureAwait(false);
                    return;
                }

                lock (_callLock)
                {
                    _callId = pc.ID;
                    _accessHash = pc.AccessHash;
                    State = VoipCallState.Waiting;
                    StatusText = AppResources.Get("CallCalling", "Calling...");
                }
                NotifyStateChanged();

                if (pc is PhoneCallWaiting pw && pw.receive_date != default(DateTime))
                {
                    lock (_callLock) StatusText = AppResources.Get("CallRinging", "Ringing...");
                    ToneRequested?.Invoke(this, ("voip_ringback.mp3", true));
                    NotifyStateChanged();
                }
                else
                {
                    ToneRequested?.Invoke(this, ("voip_ringback.mp3", true));
                }
            }
            catch (Exception ex)
            {
                Log.Write("StartOutgoingCallAsync error: " + ex.Message);
                var reason = ex.Message != null && ex.Message.IndexOf("USER_PRIVACY", StringComparison.OrdinalIgnoreCase) >= 0
                    ? AppResources.Get("CallPrivacyRestricted", "This user restricts voice calls")
                    : ex.Message;
                await EndCallLocallyAsync(string.IsNullOrEmpty(reason) ? AppResources.Get("CallFailed", "Call failed") : reason, "voip_failed.mp3").ConfigureAwait(false);
            }
        }

        public void HandlePhoneCallUpdate(PhoneCallBase pc)
        {
            if (pc == null) return;
            var svc = TelegramAppService.Instance;

            if (pc is PhoneCallRequested req)
            {
                if (req.Date != default(DateTime) && req.Date.ToUniversalTime() < DateTime.UtcNow.AddSeconds(-45))
                    return;

                bool rejectBusy = false;
                lock (_callLock)
                {
                    if (State != VoipCallState.Idle && _callId != req.id)
                        rejectBusy = true;
                    else if (_callId == req.id)
                        return;
                    else
                    {
                        ResetCallStateLocked();
                        _isOutgoing = false;
                        _callId = req.id;
                        _accessHash = req.access_hash;
                        _peerUserId = req.admin_id;
                        _peerUser = svc.GetUser(req.admin_id);
                        _gAHash = req.g_a_hash;
                        State = VoipCallState.IncomingRinging;
                        StatusText = AppResources.Get("CallIncoming", "Incoming call");
                    }
                }

                if (rejectBusy)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await svc.Client.Phone_DiscardCall(
                                new InputPhoneCall { id = req.id, access_hash = req.access_hash },
                                0, new PhoneCallDiscardReasonBusy(), 0).ConfigureAwait(false);
                        }
                        catch { }
                    });
                    return;
                }

                SaveIncomingCallMeta(req.id, req.access_hash, req.admin_id, req.g_a_hash);
                _ = Task.Run(async () =>
                {
                    try { await svc.Client.Phone_ReceivedCall(new InputPhoneCall { id = req.id, access_hash = req.access_hash }).ConfigureAwait(false); } catch { }
                });

                AcquireDisplay();
                if (Execute.IsForegroundApp)
                {
                    ToneRequested?.Invoke(this, ("voip_call.mp3", true));
                    svc.VibrateNotification(450, ignoreCooldown: true);
                }
                NotifyStateChanged();
                return;
            }

            if (pc is PhoneCallWaiting pw)
            {
                lock (_callLock)
                {
                    if (_callId != pw.id) return;
                    if (_isOutgoing && pw.receive_date != default(DateTime))
                    {
                        StatusText = AppResources.Get("CallRinging", "Ringing...");
                        NotifyStateChanged();
                    }
                }
                return;
            }

            if (pc is PhoneCallAccepted accepted)
            {
                bool shouldConfirm;
                lock (_callLock)
                {
                    shouldConfirm = _isOutgoing && _callId == accepted.id && State == VoipCallState.Waiting;
                }
                if (shouldConfirm)
                    _ = CompleteOutgoingConfirmAsync(accepted);
                return;
            }

            if (pc is PhoneCall readyCall)
            {
                bool shouldStartCallee;
                lock (_callLock)
                {
                    shouldStartCallee = !_isOutgoing && _callId == readyCall.id && State == VoipCallState.ExchangingKeys;
                }
                if (shouldStartCallee)
                    _ = CompleteCalleeStartAsync(readyCall);
                return;
            }

            if (pc is PhoneCallDiscarded disc)
            {
                bool matches;
                lock (_callLock) matches = (_callId == disc.id);
                if (matches)
                {
                    string status;
                    string tone;
                    if (disc.reason is PhoneCallDiscardReasonBusy)
                    {
                        status = AppResources.Get("CallBusy", "Line busy");
                        tone = "voip_busy.mp3";
                    }
                    else if (disc.reason is PhoneCallDiscardReasonMissed)
                    {
                        status = AppResources.Get("CallDeclined", "Declined call");
                        tone = "voip_end.mp3";
                    }
                    else
                    {
                        status = AppResources.Get("CallEnded", "Call ended");
                        tone = "voip_end.mp3";
                    }
                    svc.DismissCallNotification(disc.id);
                    _ = EndCallLocallyAsync(status, tone);
                }
            }
        }

        public async Task AcceptIncomingCallAsync()
        {
            long callId, accessHash;
            lock (_callLock)
            {
                if (State != VoipCallState.IncomingRinging || _callId == 0) return;
                callId = _callId;
                accessHash = _accessHash;
                State = VoipCallState.ExchangingKeys;
                StatusText = AppResources.Get("CallExchangingKeys", "Exchanging encryption keys...");
            }

            TelegramAppService.Instance.DismissCallNotification(callId);
            ToneRequested?.Invoke(this, ("voip_connecting.mp3", true));
            NotifyStateChanged();

            try
            {
                var svc = TelegramAppService.Instance;
                await svc.EnsureConnectedAsync().ConfigureAwait(false);
                var client = svc.Client ?? throw new InvalidOperationException("Not connected");

                var (p, g, randBytes) = await FetchDhParametersAsync(client).ConfigureAwait(false);
                var pInt = FromBigEndianUnsigned(p);
                var bBytes = GenerateRandom256(randBytes);
                var bInt = FromBigEndianUnsigned(bBytes);
                var gb256 = ToBigEndian256(BigInteger.ModPow(g, bInt, pInt));

                lock (_callLock)
                {
                    if (_callId != callId) return;
                    _dhPrime = pInt;
                    _dhSecret = bInt;
                }

                var res = await client.Phone_AcceptCall(
                    new InputPhoneCall { id = callId, access_hash = accessHash },
                    gb256,
                    CreateSupportedProtocol()).ConfigureAwait(false);

                if (res?.users != null)
                    svc.CacheUsersAndChats(res.users, null);
                if (res?.phone_call is PhoneCall ready)
                    await CompleteCalleeStartAsync(ready).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Write("AcceptIncomingCallAsync error: " + ex.Message);
                await EndCallLocallyAsync(AppResources.Get("CallFailed", "Call failed"), "voip_failed.mp3").ConfigureAwait(false);
            }
        }

        public async Task ActivateFromToastAsync(long callId, long accessHash, long callerId, bool autoAnswer)
        {
            var svc = TelegramAppService.Instance;
            if (callerId != 0 && _peerUser == null)
            {
                try
                {
                    await svc.EnsureConnectedAsync().ConfigureAwait(false);
                    if (svc.GetUser(callerId) == null)
                        await svc.GetDialogsAsync(30).ConfigureAwait(false);
                }
                catch { }
            }

            bool needLoadState;
            lock (_callLock) needLoadState = (_callId != callId || State == VoipCallState.Idle);

            if (needLoadState)
            {
                byte[] gaHash = LoadIncomingCallGaHash(callId);
                lock (_callLock)
                {
                    ResetCallStateLocked();
                    _isOutgoing = false;
                    _callId = callId;
                    _accessHash = accessHash;
                    _peerUserId = callerId;
                    _peerUser = callerId != 0 ? svc.GetUser(callerId) : null;
                    _gAHash = gaHash;
                    State = VoipCallState.IncomingRinging;
                    StatusText = AppResources.Get("CallIncoming", "Incoming call");
                }
                AcquireDisplay();
                NotifyStateChanged();
            }

            if (autoAnswer)
                await AcceptIncomingCallAsync().ConfigureAwait(false);
            else
                ToneRequested?.Invoke(this, ("voip_call.mp3", true));
        }

        private async Task CompleteOutgoingConfirmAsync(PhoneCallAccepted accepted)
        {
            lock (_callLock)
            {
                if (_callId != accepted.id) return;
                State = VoipCallState.ExchangingKeys;
                StatusText = AppResources.Get("CallExchangingKeys", "Exchanging encryption keys...");
            }
            ToneRequested?.Invoke(this, ("voip_connecting.mp3", true));
            NotifyStateChanged();

            try
            {
                var client = TelegramAppService.Instance.Client ?? throw new InvalidOperationException("Not connected");
                var gbInt = FromBigEndianUnsigned(accepted.g_b);
                if (gbInt <= BigInteger.One || gbInt >= _dhPrime - BigInteger.One)
                    throw new InvalidOperationException("Invalid DH g_b");

                var key256 = ToBigEndian256(BigInteger.ModPow(gbInt, _dhSecret, _dhPrime));
                var fp = ComputeKeyFingerprint(key256);
                var emojis = ComputeEmojiFingerprint(key256, _gABytes);

                lock (_callLock)
                {
                    if (_callId != accepted.id) return;
                    _encryptionKey = key256;
                    _keyFingerprint = fp;
                    KeyEmojis = emojis;
                    State = VoipCallState.Connecting;
                    StatusText = AppResources.Get("CallConnecting", "Connecting...");
                }
                NotifyStateChanged();

                var res = await client.Phone_ConfirmCall(
                    new InputPhoneCall { id = _callId, access_hash = _accessHash },
                    _gABytes,
                    fp,
                    CreateSupportedProtocol()).ConfigureAwait(false);

                if (res?.phone_call is PhoneCall activeCall)
                    await StartAudioEngineAsync(activeCall, isOutgoing: true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Write("CompleteOutgoingConfirmAsync error: " + ex.Message);
                await EndCallLocallyAsync(AppResources.Get("CallFailed", "Call failed"), "voip_failed.mp3").ConfigureAwait(false);
            }
        }

        private async Task CompleteCalleeStartAsync(PhoneCall ready)
        {
            try
            {
                var ga256 = Pad256(ready.g_a_or_b);
                if (_gAHash != null && _gAHash.Length == 32)
                {
                    var hRaw = Sha256(ready.g_a_or_b);
                    var hPad = Sha256(ga256);
                    if (!BytesEqual(hRaw, _gAHash) && !BytesEqual(hPad, _gAHash))
                        throw new InvalidOperationException("Key verification hash mismatch");
                }

                var gaInt = FromBigEndianUnsigned(ga256);
                if (gaInt <= BigInteger.One || gaInt >= _dhPrime - BigInteger.One)
                    throw new InvalidOperationException("Invalid DH g_a");

                var key256 = ToBigEndian256(BigInteger.ModPow(gaInt, _dhSecret, _dhPrime));
                var fp = ComputeKeyFingerprint(key256);
                if (ready.key_fingerprint != 0 && fp != ready.key_fingerprint)
                    throw new InvalidOperationException("Key fingerprint mismatch");

                var emojis = ComputeEmojiFingerprint(key256, ga256);

                lock (_callLock)
                {
                    if (_callId != ready.id) return;
                    _gABytes = ga256;
                    _encryptionKey = key256;
                    _keyFingerprint = fp;
                    KeyEmojis = emojis;
                    State = VoipCallState.Connecting;
                    StatusText = AppResources.Get("CallConnecting", "Connecting...");
                }
                NotifyStateChanged();

                await StartAudioEngineAsync(ready, isOutgoing: false).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Write("CompleteCalleeStartAsync error: " + ex.Message);
                await EndCallLocallyAsync(AppResources.Get("CallFailed", "Call failed"), "voip_failed.mp3").ConfigureAwait(false);
            }
        }

        private async Task StartAudioEngineAsync(PhoneCall activeCall, bool isOutgoing)
        {
            VoipAudioEngine newEngine = null;
            byte[] keyCopy;
            lock (_callLock)
            {
                if (_callId != activeCall.id) return;
                _engine?.Dispose();
                keyCopy = _encryptionKey;
                int maxLayer = activeCall.protocol?.max_layer ?? 92;
                newEngine = new VoipAudioEngine(activeCall.connections, keyCopy, isOutgoing, maxLayer);
                newEngine.IsMuted = _isMuted;
                newEngine.SpeakerBoost = _isSpeaker;
                newEngine.Established += OnEngineEstablished;
                _engine = newEngine;
            }

            if (activeCall.connections == null || !activeCall.connections.OfType<PhoneConnection>().Any())
            {
                await HangupAsync(new PhoneCallDiscardReasonDisconnect()).ConfigureAwait(false);
                return;
            }

            await newEngine.StartAsync().ConfigureAwait(false);
        }

        private void OnEngineEstablished(object sender, EventArgs e)
        {
            lock (_callLock)
            {
                if (!ReferenceEquals(sender, _engine)) return;
                if (State == VoipCallState.Active) return;
                State = VoipCallState.Active;
                ConnectedAtUtc = DateTime.UtcNow;
                StatusText = "00:00";
            }
            ToneRequested?.Invoke(this, (null, false));
            NotifyStateChanged();
        }

        public async Task HangupAsync(PhoneCallDiscardReason reason = null)
        {
            long callId, accessHash, connId;
            int duration = 0;
            bool hadActiveCall;
            bool wasIncomingRinging;

            lock (_callLock)
            {
                hadActiveCall = _callId != 0;
                callId = _callId;
                accessHash = _accessHash;
                connId = _engine != null ? _engine.PreferredConnectionId : 0;
                wasIncomingRinging = State == VoipCallState.IncomingRinging;
                if (State == VoipCallState.Active && ConnectedAtUtc != default(DateTime))
                    duration = Math.Max(1, (int)(DateTime.UtcNow - ConnectedAtUtc).TotalSeconds);
            }

            TelegramAppService.Instance.DismissCallNotification(callId);
            var endReason = reason ?? (wasIncomingRinging ? (PhoneCallDiscardReason)new PhoneCallDiscardReasonBusy() : new PhoneCallDiscardReasonHangup());
            await EndCallLocallyAsync(AppResources.Get("CallEnded", "Call ended"), "voip_end.mp3").ConfigureAwait(false);

            if (hadActiveCall)
            {
                try
                {
                    var client = TelegramAppService.Instance.Client;
                    if (client != null)
                    {
                        await client.Phone_DiscardCall(
                            new InputPhoneCall { id = callId, access_hash = accessHash },
                            duration,
                            endReason,
                            connId).ConfigureAwait(false);
                    }
                }
                catch { }
            }
        }

        private async Task EndCallLocallyAsync(string endText, string endSound)
        {
            long endedId;
            lock (_callLock)
            {
                if (State == VoipCallState.Idle) return;
                endedId = _callId;
                try { _engine?.Dispose(); } catch { }
                _engine = null;
                State = VoipCallState.Ended;
                StatusText = endText ?? AppResources.Get("CallEnded", "Call ended");
            }

            ClearIncomingCallMeta(endedId);
            ToneRequested?.Invoke(this, (endSound, false));
            NotifyStateChanged();

            await Task.Delay(1200).ConfigureAwait(false);

            lock (_callLock)
            {
                if (State == VoipCallState.Ended && _callId == endedId)
                    ResetCallStateLocked();
                else
                    return;
            }
            ReleaseDisplay();
            NotifyStateChanged();
        }

        public void ToggleMute()
        {
            lock (_callLock)
            {
                _isMuted = !_isMuted;
                if (_engine != null) _engine.IsMuted = _isMuted;
            }
            NotifyStateChanged();
        }

        public void ToggleSpeaker()
        {
            lock (_callLock)
            {
                _isSpeaker = !_isSpeaker;
                if (_engine != null) _engine.SpeakerBoost = _isSpeaker;
            }
            NotifyStateChanged();
        }

        private void ResetCallStateLocked()
        {
            _callId = 0;
            _accessHash = 0;
            _isOutgoing = false;
            _peerUser = null;
            _peerUserId = 0;
            _dhSecret = BigInteger.Zero;
            _dhPrime = BigInteger.Zero;
            _gABytes = null;
            _gAHash = null;
            _encryptionKey = null;
            _keyFingerprint = 0;
            _isMuted = false;
            _isSpeaker = false;
            ConnectedAtUtc = default(DateTime);
            KeyEmojis = Array.Empty<string>();
            StatusText = string.Empty;
            State = VoipCallState.Idle;
        }

        private async Task<(byte[] p, int g, byte[] random)> FetchDhParametersAsync(Client client)
        {
            var res = await client.Messages_GetDhConfig(_dhVersion, 256).ConfigureAwait(false);
            if (res is Messages_DhConfig cfg)
            {
                var pInt = FromBigEndianUnsigned(cfg.p);
                Encryption.CheckGoodPrime(pInt, cfg.g);
                _dhP = cfg.p;
                _dhG = cfg.g;
                _dhVersion = cfg.version;
                return (cfg.p, cfg.g, cfg.random);
            }
            if (res is Messages_DhConfigNotModified notMod && _dhP != null)
            {
                return (_dhP, _dhG, notMod.random);
            }
            var fullRes = await client.Messages_GetDhConfig(0, 256).ConfigureAwait(false);
            if (fullRes is Messages_DhConfig fullCfg)
            {
                var pInt = FromBigEndianUnsigned(fullCfg.p);
                Encryption.CheckGoodPrime(pInt, fullCfg.g);
                _dhP = fullCfg.p;
                _dhG = fullCfg.g;
                _dhVersion = fullCfg.version;
                return (fullCfg.p, fullCfg.g, fullCfg.random);
            }
            throw new InvalidOperationException("Failed to fetch DH parameters");
        }

        private byte[] GenerateRandom256(byte[] serverRandom)
        {
            var buf = new byte[256];
            _rng.NextBytes(buf);
            if (serverRandom != null)
            {
                int n = Math.Min(256, serverRandom.Length);
                for (int i = 0; i < n; i++)
                    buf[i] ^= serverRandom[i];
            }
            return buf;
        }

        private static string[] ComputeEmojiFingerprint(byte[] key256, byte[] ga256)
        {
            var d = new Sha256Digest();
            d.BlockUpdate(key256, 0, key256.Length);
            d.BlockUpdate(ga256, 0, ga256.Length);
            var hash = new byte[32];
            d.DoFinal(hash, 0);

            var emojis = new string[4];
            for (int part = 0; part < 4; part++)
            {
                int o = part * 8;
                ulong val = ((ulong)(hash[o] & 0x7F) << 56)
                    | ((ulong)hash[o + 1] << 48)
                    | ((ulong)hash[o + 2] << 40)
                    | ((ulong)hash[o + 3] << 32)
                    | ((ulong)hash[o + 4] << 24)
                    | ((ulong)hash[o + 5] << 16)
                    | ((ulong)hash[o + 6] << 8)
                    | hash[o + 7];
                emojis[part] = EmojiSecret[(int)(val % (ulong)EmojiSecret.Length)];
            }
            return emojis;
        }

        private static long ComputeKeyFingerprint(byte[] key256)
        {
            var d = new Sha1Digest();
            d.BlockUpdate(key256, 0, key256.Length);
            var h = new byte[20];
            d.DoFinal(h, 0);
            return unchecked((long)(
                (ulong)h[12]
                | ((ulong)h[13] << 8)
                | ((ulong)h[14] << 16)
                | ((ulong)h[15] << 24)
                | ((ulong)h[16] << 32)
                | ((ulong)h[17] << 40)
                | ((ulong)h[18] << 48)
                | ((ulong)h[19] << 56)));
        }

        private static byte[] Sha256(byte[] data)
        {
            var d = new Sha256Digest();
            d.BlockUpdate(data, 0, data.Length);
            var h = new byte[32];
            d.DoFinal(h, 0);
            return h;
        }

        private static BigInteger FromBigEndianUnsigned(byte[] be)
        {
            if (be == null || be.Length == 0) return BigInteger.Zero;
            var le = new byte[be.Length + 1];
            for (int i = 0; i < be.Length; i++)
                le[i] = be[be.Length - 1 - i];
            return new BigInteger(le);
        }

        private static byte[] ToBigEndian256(BigInteger val)
        {
            var le = val.ToByteArray();
            var be = new byte[256];
            int copy = Math.Min(256, le.Length);
            for (int i = 0; i < copy; i++)
                be[255 - i] = le[i];
            return be;
        }

        private static byte[] Pad256(byte[] raw)
        {
            if (raw == null) return new byte[256];
            if (raw.Length == 256) return raw;
            var dst = new byte[256];
            int copy = Math.Min(256, raw.Length);
            Buffer.BlockCopy(raw, raw.Length - copy, dst, 256 - copy, copy);
            return dst;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
                diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static void SaveIncomingCallMeta(long callId, long accessHash, long adminId, byte[] gaHash)
        {
            if (callId == 0 || gaHash == null) return;
            try
            {
                SettingsHelper.SetValue("PendingIncomingCall", string.Concat(
                    callId.ToString(CultureInfo.InvariantCulture), "|",
                    accessHash.ToString(CultureInfo.InvariantCulture), "|",
                    adminId.ToString(CultureInfo.InvariantCulture), "|",
                    Convert.ToBase64String(gaHash)));
            }
            catch { }
        }

        private static byte[] LoadIncomingCallGaHash(long callId)
        {
            try
            {
                var raw = SettingsHelper.GetValue<string>("PendingIncomingCall");
                if (string.IsNullOrEmpty(raw)) return null;
                var parts = raw.Split('|');
                if (parts.Length >= 4 && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long savedId) && savedId == callId)
                    return Convert.FromBase64String(parts[3]);
            }
            catch { }
            return null;
        }

        private static void ClearIncomingCallMeta(long callId)
        {
            try
            {
                var raw = SettingsHelper.GetValue<string>("PendingIncomingCall");
                if (string.IsNullOrEmpty(raw)) return;
                if (callId == 0 || raw.StartsWith(callId.ToString(CultureInfo.InvariantCulture) + "|", StringComparison.Ordinal))
                    SettingsHelper.RemoveValue("PendingIncomingCall");
            }
            catch { }
        }

        private void AcquireDisplay()
        {
            Execute.BeginOnUIThread(() =>
            {
                try
                {
                    if (_displayRequest == null)
                        _displayRequest = new DisplayRequest();
                    if (!_displayActive)
                    {
                        _displayRequest.RequestActive();
                        _displayActive = true;
                    }
                }
                catch { }
            });
        }

        private void ReleaseDisplay()
        {
            Execute.BeginOnUIThread(() =>
            {
                try
                {
                    if (_displayRequest != null && _displayActive)
                    {
                        _displayRequest.RequestRelease();
                        _displayActive = false;
                    }
                }
                catch { }
            });
        }

        private void NotifyStateChanged()
        {
            Execute.BeginOnUIThread(() => StateChanged?.Invoke(this, EventArgs.Empty));
        }
    }
}
