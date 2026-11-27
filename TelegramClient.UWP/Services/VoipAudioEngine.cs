using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Concentus.Enums;
using Concentus.Structs;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Security;
using TelegramClient.UWP.Utils;
using TL;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Media.Render;
using Windows.Networking;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;
using WTelegram;
using Buffer = System.Buffer;

namespace TelegramClient.UWP.Services
{
    public sealed class VoipAudioEngine : IDisposable
    {
        private const byte PktInit = 1;
        private const byte PktInitAck = 2;
        private const byte PktStreamState = 3;
        private const byte PktStreamData = 4;
        private const byte PktPing = 6;
        private const byte PktPong = 7;
        private const byte PktStreamDataX2 = 8;
        private const byte PktStreamDataX3 = 9;
        private const byte PktNop = 14;

        private const byte StreamDataFlagLen16 = 0x40;
        private const int StreamDataXFlagFragmented = 1 << 14;
        private const int StreamDataXFlagExtraFec = 1 << 13;

        private const byte XpFlagHasExtra = 1;
        private const byte XpFlagHasRecvTs = 2;

        private const int ProtocolVersion = 9;
        private const int MinProtocolVersion = 3;
        private const uint CodecOpus = 0x4F505553; // FOURCC('O','P','U','S')
        private const int SampleRate = 48000;
        private const int OutFrameSamples = 960; // 20ms at 48kHz

        [ComImport]
        [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private unsafe interface IMemoryBufferByteAccess
        {
            void GetBuffer(out byte* buffer, out uint capacity);
        }

        private sealed class EndpointEntry
        {
            public long Id;
            public string Host;
            public string Port;
            public byte[] PeerTag;
            public bool IsTcp;
            public long LastPongMs;
            public long LastPingSentMs;
            public IOutputStream UdpStream;
            public StreamSocket TcpSocket;
            public Encryption.AesCtr TcpSendCtr;
            public Encryption.AesCtr TcpRecvCtr;
            public bool TcpReady;
        }

        private readonly List<EndpointEntry> _udpEndpoints = new List<EndpointEntry>();
        private readonly List<EndpointEntry> _tcpEndpoints = new List<EndpointEntry>();
        private readonly byte[] _encryptionKey;
        private readonly bool _isOutgoing;
        private readonly int _maxLayer;
        private readonly SecureRandom _rng = new SecureRandom();
        private readonly object _seqLock = new object();
        private readonly List<uint> _recentIncoming = new List<uint>();

        private readonly ConcurrentQueue<short[]> _encodeQueue = new ConcurrentQueue<short[]>();
        private readonly object _playbackLock = new object();
        private readonly Queue<float> _playbackSamples = new Queue<float>(48000);

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly List<float> _micAccum = new List<float>(4096);
        private readonly short[] _decodePcmBuf = new short[5760];
        private readonly byte[] _opusEncodeBuf = new byte[1275];

        private DatagramSocket _udpSocket;
        private AudioGraph _audioGraph;
        private AudioDeviceInputNode _micNode;
        private AudioFrameOutputNode _micOutNode;
        private AudioDeviceOutputNode _speakerNode;
        private AudioFrameInputNode _speakerInNode;
        private OpusEncoder _opusEncoder;
        private OpusDecoder _opusDecoder;

        private EndpointEntry _activeUdpEndpoint;
        private EndpointEntry _activeTcpEndpoint;
        private long _startTickMs;
        private uint _outSeq = 1;
        private uint _lastRemoteSeq;
        private uint _audioPtsOut;
        private int _peerVersion;
        private int _unackCount;
        private volatile bool _receivedInit;
        private volatile bool _receivedInitAck;
        private volatile bool _establishedFired;
        private volatile bool _disposed;
        private volatile bool _isMuted;
        private volatile bool _speakerBoost;
        private uint _micSampleRate = SampleRate;
        private uint _micChannels = 1;
        private double _micResamplePos;

        public event EventHandler Established;

        public long PreferredConnectionId
        {
            get
            {
                var ep = _activeUdpEndpoint ?? _activeTcpEndpoint;
                return ep != null ? ep.Id : 0;
            }
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                _isMuted = value;
                SendStreamStateSafe(!value);
            }
        }

        public bool SpeakerBoost
        {
            get => _speakerBoost;
            set
            {
                _speakerBoost = value;
                TrySetMobileAudioRoute(value);
            }
        }

        public VoipAudioEngine(PhoneConnectionBase[] connections, byte[] encryptionKey, bool isOutgoing, int maxLayer)
        {
            _encryptionKey = encryptionKey ?? throw new ArgumentNullException(nameof(encryptionKey));
            _isOutgoing = isOutgoing;
            _maxLayer = maxLayer > 0 ? maxLayer : 92;
            _startTickMs = Environment.TickCount;

            if (connections != null)
            {
                foreach (var c in connections)
                {
                    if (!(c is PhoneConnection pc)) continue;
                    string host = !string.IsNullOrWhiteSpace(pc.ip) ? pc.ip : pc.ipv6;
                    if (string.IsNullOrWhiteSpace(host) || pc.port <= 0 || pc.peer_tag == null || pc.peer_tag.Length != 16)
                        continue;

                    string portStr = pc.port.ToString(CultureInfo.InvariantCulture);
                    if (pc.flags.HasFlag(PhoneConnection.Flags.tcp))
                    {
                        _tcpEndpoints.Add(new EndpointEntry { Id = pc.id, Host = host, Port = portStr, PeerTag = pc.peer_tag, IsTcp = true });
                    }
                    else
                    {
                        _udpEndpoints.Add(new EndpointEntry { Id = pc.id, Host = host, Port = portStr, PeerTag = pc.peer_tag, IsTcp = false });
                        _tcpEndpoints.Add(new EndpointEntry { Id = pc.id, Host = host, Port = portStr, PeerTag = pc.peer_tag, IsTcp = true });
                    }
                }
            }
        }

        public async Task StartAsync()
        {
            if (_disposed) return;

            _opusEncoder = OpusEncoder.Create(SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
            _opusEncoder.Bitrate = 28000;
            _opusEncoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
            _opusDecoder = OpusDecoder.Create(SampleRate, 1);

            var uiTcs = new TaskCompletionSource<bool>();
            Execute.BeginOnUIThread(async () =>
            {
                try { await StartAudioGraphAsync(); }
                catch { }
                finally { uiTcs.TrySetResult(true); }
            });
            await uiTcs.Task.ConfigureAwait(false);
            await StartNetworkAsync().ConfigureAwait(false);

            _ = Task.Run(() => ControlLoopAsync(_cts.Token));
            _ = Task.Run(() => EncodeSendLoopAsync(_cts.Token));
        }

        private async Task StartAudioGraphAsync()
        {
            try
            {
                var settings = new AudioGraphSettings(AudioRenderCategory.Communications)
                {
                    QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency
                };
                var res = await AudioGraph.CreateAsync(settings);
                if (res.Status != AudioGraphCreationStatus.Success)
                {
                    Log.Write("VoIP AudioGraph.CreateAsync failed: " + res.Status);
                    return;
                }

                _audioGraph = res.Graph;

                var outRes = await _audioGraph.CreateDeviceOutputNodeAsync();
                if (outRes.Status == AudioDeviceNodeCreationStatus.Success)
                {
                    _speakerNode = outRes.DeviceOutputNode;
                    var pcmProps = AudioEncodingProperties.CreatePcm(SampleRate, 1, 32);
                    pcmProps.Subtype = MediaEncodingSubtypes.Float;
                    _speakerInNode = _audioGraph.CreateFrameInputNode(pcmProps);
                    _speakerInNode.AddOutgoingConnection(_speakerNode);
                    _speakerInNode.QuantumStarted += OnSpeakerQuantumStarted;
                    _speakerInNode.Start();
                }

                try
                {
                    var inRes = await _audioGraph.CreateDeviceInputNodeAsync(MediaCategory.Communications);
                    if (inRes.Status == AudioDeviceNodeCreationStatus.Success)
                    {
                        _micNode = inRes.DeviceInputNode;
                        try
                        {
                            var inProps = AudioEncodingProperties.CreatePcm(SampleRate, 1, 32);
                            inProps.Subtype = MediaEncodingSubtypes.Float;
                            _micOutNode = _audioGraph.CreateFrameOutputNode(inProps);
                            _micSampleRate = SampleRate;
                            _micChannels = 1;
                        }
                        catch
                        {
                            var nativeProps = _micNode.EncodingProperties;
                            _micOutNode = _audioGraph.CreateFrameOutputNode(nativeProps);
                            _micSampleRate = nativeProps.SampleRate > 0 ? nativeProps.SampleRate : SampleRate;
                            _micChannels = nativeProps.ChannelCount > 0 ? nativeProps.ChannelCount : 1;
                        }
                        _micNode.AddOutgoingConnection(_micOutNode);
                        _audioGraph.QuantumProcessed += OnAudioQuantumProcessed;
                        _micOutNode.Start();
                    }
                    else
                    {
                        Log.Write("VoIP mic input unavailable: " + inRes.Status);
                    }
                }
                catch (Exception micEx)
                {
                    Log.Write("VoIP mic init warning: " + micEx.Message);
                }

                _audioGraph.Start();
            }
            catch (Exception ex)
            {
                Log.Write("VoIP StartAudioGraphAsync error: " + ex.Message);
            }
        }

        private unsafe void OnAudioQuantumProcessed(AudioGraph sender, object args)
        {
            if (_disposed || _micOutNode == null) return;
            try
            {
                using (var frame = _micOutNode.GetFrame())
                using (var buffer = frame.LockBuffer(AudioBufferAccessMode.Read))
                using (var reference = buffer.CreateReference())
                {
                    if (!(reference is IMemoryBufferByteAccess byteAccess)) return;
                    byteAccess.GetBuffer(out byte* rawPtr, out uint cap);
                    int sampleCount = (int)(cap / 4);
                    if (sampleCount <= 0) return;

                    float* fPtr = (float*)rawPtr;
                    int ch = (int)Math.Max(1u, _micChannels);
                    int frames = sampleCount / ch;
                    if (_micSampleRate == SampleRate && ch == 1)
                    {
                        for (int i = 0; i < frames; i++)
                            _micAccum.Add(fPtr[i]);
                    }
                    else if (frames > 0)
                    {
                        double step = (double)_micSampleRate / SampleRate;
                        double pos = _micResamplePos;
                        while (pos < frames)
                        {
                            int idx0 = (int)pos;
                            int idx1 = Math.Min(frames - 1, idx0 + 1);
                            float frac = (float)(pos - idx0);
                            float s0 = 0f, s1 = 0f;
                            for (int c = 0; c < ch; c++)
                            {
                                s0 += fPtr[idx0 * ch + c];
                                s1 += fPtr[idx1 * ch + c];
                            }
                            s0 /= ch;
                            s1 /= ch;
                            _micAccum.Add(s0 + (s1 - s0) * frac);
                            pos += step;
                        }
                        _micResamplePos = pos - frames;
                    }

                    while (_micAccum.Count >= OutFrameSamples)
                    {
                        var pcm = new short[OutFrameSamples];
                        bool muted = _isMuted;
                        for (int i = 0; i < OutFrameSamples; i++)
                        {
                            float s = muted ? 0f : _micAccum[i];
                            if (s > 1f) s = 1f;
                            else if (s < -1f) s = -1f;
                            pcm[i] = (short)(s * 32767f);
                        }
                        _micAccum.RemoveRange(0, OutFrameSamples);
                        if (_encodeQueue.Count < 16)
                            _encodeQueue.Enqueue(pcm);
                    }
                }
            }
            catch { }
        }

        private unsafe void OnSpeakerQuantumStarted(AudioFrameInputNode sender, FrameInputNodeQuantumStartedEventArgs args)
        {
            if (_disposed || sender == null) return;
            int required = args.RequiredSamples;
            if (required <= 0) return;

            try
            {
                var frame = new AudioFrame((uint)(required * 4));
                using (var buffer = frame.LockBuffer(AudioBufferAccessMode.Write))
                using (var reference = buffer.CreateReference())
                {
                    if (!(reference is IMemoryBufferByteAccess byteAccess)) return;
                    byteAccess.GetBuffer(out byte* rawPtr, out uint cap);
                    int count = Math.Min(required, (int)(cap / 4));
                    float* fPtr = (float*)rawPtr;
                    float gain = _speakerBoost ? 1.85f : 1.0f;

                    lock (_playbackLock)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            if (_playbackSamples.Count > 0)
                            {
                                float val = _playbackSamples.Dequeue() * gain;
                                if (val > 1f) val = 1f;
                                else if (val < -1f) val = -1f;
                                fPtr[i] = val;
                            }
                            else
                            {
                                fPtr[i] = 0f;
                            }
                        }
                    }
                }
                sender.AddFrame(frame);
            }
            catch { }
        }

        private async Task StartNetworkAsync()
        {
            try
            {
                _udpSocket = new DatagramSocket();
                _udpSocket.MessageReceived += OnUdpMessageReceived;
                await _udpSocket.BindServiceNameAsync(string.Empty);

                foreach (var ep in _udpEndpoints)
                {
                    try
                    {
                        ep.UdpStream = await _udpSocket.GetOutputStreamAsync(new HostName(ep.Host), ep.Port);
                        if (_activeUdpEndpoint == null)
                            _activeUdpEndpoint = ep;
                    }
                    catch { }
                }

                await SendAllUdpPingsAsync().ConfigureAwait(false);
                SendInitPacket();
            }
            catch (Exception ex)
            {
                Log.Write("VoIP StartNetworkAsync error: " + ex.Message);
            }
        }

        private async Task ControlLoopAsync(CancellationToken ct)
        {
            int iter = 0;
            while (!ct.IsCancellationRequested && !_disposed)
            {
                try
                {
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    iter++;

                    if (!_receivedInitAck)
                    {
                        await SendAllUdpPingsAsync().ConfigureAwait(false);
                        SendInitPacket();
                        if (iter == 6 && _activeUdpEndpoint?.LastPongMs == 0 && _tcpEndpoints.Count > 0)
                            _ = EnsureTcpFallbackAsync();
                    }
                    else if (iter % 4 == 0)
                    {
                        SendEmptyPacket(PktNop);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch { }
            }
        }

        private async Task EnsureTcpFallbackAsync()
        {
            if (_disposed || _activeTcpEndpoint != null || _tcpEndpoints.Count == 0) return;
            foreach (var ep in _tcpEndpoints)
            {
                if (_disposed) break;
                try
                {
                    var sock = new StreamSocket();
                    sock.Control.NoDelay = true;
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                    {
                        cts.CancelAfter(3500);
                        await sock.ConnectAsync(new HostName(ep.Host), ep.Port).AsTask(cts.Token).ConfigureAwait(false);
                    }

                    // libtgvoip obfuscated2 preamble: protocol_id = 0xefefefef
                    byte[] preamble = new byte[64];
                    do
                    {
                        _rng.NextBytes(preamble, 0, 56);
                    }
                    while (preamble[0] == 0xef);
                    preamble[56] = preamble[57] = preamble[58] = preamble[59] = 0xef;
                    preamble[60] = preamble[61] = preamble[62] = preamble[63] = 0;

                    var sendKey = SliceCopy(preamble, 8, 32);
                    var sendIv = SliceCopy(preamble, 40, 16);
                    Array.Reverse(preamble, 8, 48);
                    var recvKey = SliceCopy(preamble, 8, 32);
                    var recvIv = SliceCopy(preamble, 40, 16);

                    var sendCtr = new Encryption.AesCtr(sendKey, sendIv);
                    var recvCtr = new Encryption.AesCtr(recvKey, recvIv);
                    var enc = (byte[])preamble.Clone();
                    sendCtr.EncryptDecrypt(enc, 0, enc.Length);
                    for (int i = 56; i < 64; i++) preamble[i] = enc[i];

                    var os = sock.OutputStream;
                    await os.WriteAsync(preamble.AsBuffer()).AsTask(_cts.Token).ConfigureAwait(false);
                    await os.FlushAsync().AsTask(_cts.Token).ConfigureAwait(false);

                    ep.TcpSocket = sock;
                    ep.TcpSendCtr = sendCtr;
                    ep.TcpRecvCtr = recvCtr;
                    ep.TcpReady = true;
                    _activeTcpEndpoint = ep;
                    _ = Task.Run(() => TcpReadLoopAsync(ep, _cts.Token));
                    SendInitPacket();
                    return;
                }
                catch { }
            }
        }

        private async Task TcpReadLoopAsync(EndpointEntry ep, CancellationToken ct)
        {
            var stream = ep.TcpSocket.InputStream.AsStreamForRead();
            var lenBuf = new byte[4];
            try
            {
                while (!ct.IsCancellationRequested && !_disposed && ep.TcpReady)
                {
                    if (!await ReadExactAsync(stream, lenBuf, 0, 1, ct).ConfigureAwait(false)) break;
                    ep.TcpRecvCtr.EncryptDecrypt(lenBuf, 0, 1);
                    int byteCount = lenBuf[0];
                    if (byteCount == 0x7f)
                    {
                        if (!await ReadExactAsync(stream, lenBuf, 1, 3, ct).ConfigureAwait(false)) break;
                        ep.TcpRecvCtr.EncryptDecrypt(lenBuf, 1, 3);
                        byteCount = (lenBuf[1] | (lenBuf[2] << 8) | (lenBuf[3] << 16)) * 4;
                    }
                    else
                    {
                        byteCount *= 4;
                    }
                    if (byteCount <= 0 || byteCount > 4096) break;

                    var pkt = new byte[byteCount];
                    if (!await ReadExactAsync(stream, pkt, 0, byteCount, ct).ConfigureAwait(false)) break;
                    ep.TcpRecvCtr.EncryptDecrypt(pkt, 0, byteCount);
                    HandleIncomingRawPacket(pkt, ep);
                }
            }
            catch { }
        }

        private static async Task<bool> ReadExactAsync(Stream s, byte[] buf, int offset, int count, CancellationToken ct)
        {
            int total = 0;
            while (total < count)
            {
                int n = await s.ReadAsync(buf, offset + total, count - total, ct).ConfigureAwait(false);
                if (n <= 0) return false;
                total += n;
            }
            return true;
        }

        private async Task SendAllUdpPingsAsync()
        {
            long now = Environment.TickCount;
            foreach (var ep in _udpEndpoints)
            {
                if (ep.UdpStream == null) continue;
                try
                {
                    byte[] ping = new byte[40];
                    Buffer.BlockCopy(ep.PeerTag, 0, ping, 0, 16);
                    WriteInt32LE(ping, 16, -1);
                    WriteInt32LE(ping, 20, -1);
                    WriteInt32LE(ping, 24, -1);
                    WriteInt32LE(ping, 28, -2);
                    byte[] qid = new byte[8];
                    _rng.NextBytes(qid, 0, 8);
                    Buffer.BlockCopy(qid, 0, ping, 32, 8);
                    ep.LastPingSentMs = now;
                    await ep.UdpStream.WriteAsync(ping.AsBuffer());
                }
                catch { }
            }
        }

        private async Task EncodeSendLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && !_disposed)
            {
                try
                {
                    if (_encodeQueue.TryDequeue(out var pcm))
                    {
                        if (_receivedInitAck)
                        {
                            int len = _opusEncoder.Encode(pcm, 0, OutFrameSamples, _opusEncodeBuf, 0, _opusEncodeBuf.Length);
                            if (len > 0)
                            {
                                SendAudioDataPacket(_opusEncodeBuf, len);
                            }
                        }
                    }
                    else
                    {
                        await Task.Delay(10, ct).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch { }
            }
        }

        private void SendAudioDataPacket(byte[] opusData, int len)
        {
            uint pts = _audioPtsOut;
            _audioPtsOut += 20;

            using (var ms = new MemoryStream(len + 8))
            using (var bw = new BinaryWriter(ms))
            {
                byte streamFlags = len > 255 ? StreamDataFlagLen16 : (byte)0;
                bw.Write((byte)(1 | streamFlags));
                if (len > 255)
                    bw.Write((ushort)len);
                else
                    bw.Write((byte)len);
                bw.Write(pts);
                bw.Write(opusData, 0, len);
                bw.Flush();
                WrapAndSend(PktStreamData, ms.ToArray());
            }
        }

        private void SendInitPacket()
        {
            using (var ms = new MemoryStream(32))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(ProtocolVersion);
                bw.Write(MinProtocolVersion);
                bw.Write(0); // flags
                bw.Write((byte)1); // audio codecs count
                bw.Write(CodecOpus);
                bw.Write((byte)0); // video decoders count
                if (_maxLayer >= 92)
                    bw.Write((byte)0); // max video res
                bw.Flush();
                var payload = ms.ToArray();
                foreach (var ep in _udpEndpoints)
                {
                    if (ep.UdpStream != null)
                        WrapAndSendTo(PktInit, payload, ep);
                }
                if (_activeTcpEndpoint != null)
                    WrapAndSendTo(PktInit, payload, _activeTcpEndpoint);
            }
        }

        private void SendInitAckPacket(EndpointEntry target)
        {
            using (var ms = new MemoryStream(32))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(ProtocolVersion);
                bw.Write(MinProtocolVersion);
                bw.Write((byte)1); // stream count
                bw.Write((byte)1); // id = 1
                bw.Write((byte)1); // STREAM_TYPE_AUDIO = 1
                bw.Write(CodecOpus);
                bw.Write((short)20); // frameDuration = 20ms
                bw.Write((byte)1); // enabled
                bw.Flush();
                WrapAndSendTo(PktInitAck, ms.ToArray(), target);
            }
        }

        private void SendStreamStateSafe(bool enabled)
        {
            try
            {
                byte[] payload = { (byte)1, (byte)(enabled ? 1 : 0) };
                WrapAndSend(PktStreamState, payload);
            }
            catch { }
        }

        private void SendEmptyPacket(byte type)
        {
            WrapAndSend(type, Array.Empty<byte>());
        }

        private void WrapAndSend(byte type, byte[] payload)
        {
            var ep = (_activeUdpEndpoint != null && (_activeUdpEndpoint.LastPongMs > 0 || _activeTcpEndpoint == null))
                ? _activeUdpEndpoint
                : _activeTcpEndpoint;
            if (ep != null)
                WrapAndSendTo(type, payload, ep);
        }

        private void WrapAndSendTo(byte type, byte[] payload, EndpointEntry ep)
        {
            if (_disposed || ep == null) return;
            try
            {
                uint pseq;
                uint lastRemote;
                uint acks = 0;
                lock (_seqLock)
                {
                    pseq = _outSeq++;
                    lastRemote = _lastRemoteSeq;
                    for (int i = 0; i < 32; i++)
                    {
                        if (_recentIncoming.Contains(unchecked(lastRemote - (uint)(i + 1))))
                            acks |= (1u << (31 - i));
                    }
                    _unackCount = 0;
                }

                byte[] packetData;
                using (var ms = new MemoryStream(payload.Length + 16))
                using (var bw = new BinaryWriter(ms))
                {
                    bw.Write(type);
                    bw.Write(lastRemote);
                    bw.Write(pseq);
                    bw.Write(acks);
                    bw.Write((byte)0); // pflags
                    if (payload.Length > 0)
                        bw.Write(payload);
                    bw.Flush();
                    packetData = ms.ToArray();
                }

                // Short format MTProto 2.0 (peerVersion >= 8 || maxLayer >= 92)
                int unpadded = 2 + packetData.Length;
                int padLen = 16 - (unpadded % 16);
                if (padLen < 16) padLen += 16;

                var inner = new byte[unpadded + padLen];
                inner[0] = (byte)(packetData.Length & 0xFF);
                inner[1] = (byte)((packetData.Length >> 8) & 0xFF);
                Buffer.BlockCopy(packetData, 0, inner, 2, packetData.Length);
                _rng.NextBytes(inner, unpadded, padLen);

                int x = _isOutgoing ? 0 : 8;
                var msgKeyLarge = Sha256TwoSlices(_encryptionKey, 88 + x, 32, inner, 0, inner.Length);
                var msgKey = SliceCopy(msgKeyLarge, 8, 16);
                var cipher = Encryption.EncryptDecryptMessage(inner, 0, inner.Length, true, x, _encryptionKey, msgKey, 0);

                var wire = new byte[32 + cipher.Length];
                Buffer.BlockCopy(ep.PeerTag, 0, wire, 0, 16);
                Buffer.BlockCopy(msgKey, 0, wire, 16, 16);
                Buffer.BlockCopy(cipher, 0, wire, 32, cipher.Length);

                if (ep.IsTcp && ep.TcpReady && ep.TcpSocket != null)
                    _ = SendTcpPacketAsync(ep, wire);
                else if (ep.UdpStream != null)
                    _ = ep.UdpStream.WriteAsync(wire.AsBuffer());
            }
            catch { }
        }

        private async Task SendTcpPacketAsync(EndpointEntry ep, byte[] wire)
        {
            if (_disposed || !ep.TcpReady || ep.TcpSocket == null) return;
            try
            {
                int words = wire.Length / 4;
                byte[] header = words < 0x7f
                    ? new[] { (byte)words }
                    : new[] { (byte)0x7f, (byte)(words & 0xFF), (byte)((words >> 8) & 0xFF), (byte)((words >> 16) & 0xFF) };

                var framed = new byte[header.Length + wire.Length];
                Buffer.BlockCopy(header, 0, framed, 0, header.Length);
                Buffer.BlockCopy(wire, 0, framed, header.Length, wire.Length);
                lock (ep)
                {
                    ep.TcpSendCtr.EncryptDecrypt(framed, 0, framed.Length);
                }
                await ep.TcpSocket.OutputStream.WriteAsync(framed.AsBuffer());
            }
            catch { }
        }

        private void OnUdpMessageReceived(DatagramSocket sender, DatagramSocketMessageReceivedEventArgs args)
        {
            if (_disposed) return;
            try
            {
                using (var reader = args.GetDataReader())
                {
                    uint len = reader.UnconsumedBufferLength;
                    if (len < 32 || len > 4096) return;
                    var raw = new byte[len];
                    reader.ReadBytes(raw);

                    var remoteIp = args.RemoteAddress?.CanonicalName;
                    EndpointEntry srcEp = null;
                    foreach (var ep in _udpEndpoints)
                    {
                        if (BytesEqual(raw, 0, ep.PeerTag, 0, 16))
                        {
                            srcEp = ep;
                            break;
                        }
                    }
                    if (srcEp == null && _udpEndpoints.Count > 0)
                        srcEp = _udpEndpoints.Find(e => string.Equals(e.Host, remoteIp, StringComparison.OrdinalIgnoreCase)) ?? _udpEndpoints[0];

                    // Check UDP reflector ping response: peer_tag[16] + -1,-1,-1,-1 + pingId
                    if (raw.Length >= 40
                        && ReadInt32LE(raw, 16) == -1
                        && ReadInt32LE(raw, 20) == -1
                        && ReadInt32LE(raw, 24) == -1
                        && ReadInt32LE(raw, 28) == -1)
                    {
                        if (srcEp != null)
                        {
                            srcEp.LastPongMs = Environment.TickCount;
                            if (_activeUdpEndpoint == null || _activeUdpEndpoint.LastPongMs == 0)
                                _activeUdpEndpoint = srcEp;
                        }
                        return;
                    }

                    HandleIncomingRawPacket(raw, srcEp);
                }
            }
            catch { }
        }

        private void HandleIncomingRawPacket(byte[] raw, EndpointEntry srcEp)
        {
            if (raw == null || raw.Length < 48 || ((raw.Length - 32) % 16) != 0) return;

            var msgKey = SliceCopy(raw, 16, 16);
            int x = _isOutgoing ? 8 : 0;
            var decrypted = Encryption.EncryptDecryptMessage(raw, 32, raw.Length - 32, false, x, _encryptionKey, msgKey, 0);

            var expectedLarge = Sha256TwoSlices(_encryptionKey, 88 + x, 32, decrypted, 0, decrypted.Length);
            if (!BytesEqual(msgKey, 0, expectedLarge, 8, 16))
                return;

            int innerLen = decrypted[0] | (decrypted[1] << 8);
            if (innerLen < 14 || innerLen > decrypted.Length - 2 || decrypted.Length - innerLen < 16)
                return;

            if (srcEp != null && !srcEp.IsTcp)
                _activeUdpEndpoint = srcEp;

            int off = 2;
            int end = 2 + innerLen;
            byte type = decrypted[off++];
            uint ackId = ReadUInt32LE(decrypted, off); off += 4;
            uint pseq = ReadUInt32LE(decrypted, off); off += 4;
            uint acks = ReadUInt32LE(decrypted, off); off += 4;
            byte pflags = decrypted[off++];

            lock (_seqLock)
            {
                if (_recentIncoming.Contains(pseq))
                    return;
                _recentIncoming.Add(pseq);
                if (_recentIncoming.Count > 64)
                    _recentIncoming.RemoveAt(0);
                if (SeqGreater(pseq, _lastRemoteSeq))
                    _lastRemoteSeq = pseq;
                _unackCount++;
            }

            if ((pflags & XpFlagHasExtra) != 0 && off < end)
            {
                int extraCount = decrypted[off++];
                for (int i = 0; i < extraCount && off < end; i++)
                {
                    int exLen = decrypted[off++];
                    off += exLen;
                }
            }
            if ((pflags & XpFlagHasRecvTs) != 0)
                off += 4;

            if (off > end) return;

            switch (type)
            {
                case PktInit:
                    if (off + 12 <= end)
                    {
                        _peerVersion = ReadInt32LE(decrypted, off);
                        _receivedInit = true;
                        if (srcEp != null)
                            SendInitAckPacket(srcEp);
                        CheckEstablished();
                    }
                    break;

                case PktInitAck:
                    if (!_receivedInitAck)
                    {
                        if (off + 8 <= end)
                            _peerVersion = ReadInt32LE(decrypted, off);
                        _receivedInitAck = true;
                        CheckEstablished();
                    }
                    break;

                case PktPing:
                    {
                        var pingPayload = new byte[Math.Max(0, end - off)];
                        if (pingPayload.Length > 0)
                            Buffer.BlockCopy(decrypted, off, pingPayload, 0, pingPayload.Length);
                        WrapAndSendTo(PktPong, pingPayload, srcEp ?? _activeUdpEndpoint ?? _activeTcpEndpoint);
                    }
                    break;

                case PktStreamData:
                case PktStreamDataX2:
                case PktStreamDataX3:
                    {
                        int count = type == PktStreamDataX2 ? 2 : (type == PktStreamDataX3 ? 3 : 1);
                        for (int i = 0; i < count && off + 6 <= end; i++)
                        {
                            byte sidByte = decrypted[off++];
                            byte sFlags = (byte)(sidByte & 0xC0);
                            int sLen = (sFlags & StreamDataFlagLen16) != 0
                                ? (decrypted[off++] | (decrypted[off++] << 8))
                                : decrypted[off++];
                            if (off + 4 > end) break;
                            off += 4; // pts

                            bool fragmented = (sLen & StreamDataXFlagFragmented) != 0;
                            bool extraFec = (sLen & StreamDataXFlagExtraFec) != 0;
                            if (fragmented) off += 2;
                            sLen &= 0x7FF;
                            if (sLen <= 0 || off + sLen > end) break;

                            DecodeOpusAudio(decrypted, off, sLen);
                            off += sLen;

                            if (extraFec && off < end)
                            {
                                int fecCount = decrypted[off++];
                                for (int f = 0; f < fecCount && off < end; f++)
                                {
                                    int fLen = decrypted[off++];
                                    off += fLen;
                                }
                            }
                        }

                        if (_receivedInitAck && !_establishedFired)
                            CheckEstablished();
                    }
                    break;
            }
        }

        private void CheckEstablished()
        {
            if (_establishedFired) return;
            if (_receivedInit && _receivedInitAck)
            {
                _establishedFired = true;
                Established?.Invoke(this, EventArgs.Empty);
            }
        }

        private void DecodeOpusAudio(byte[] packet, int offset, int length)
        {
            try
            {
                var frameCopy = new byte[length];
                Buffer.BlockCopy(packet, offset, frameCopy, 0, length);
                int decodedSamples = _opusDecoder.Decode(frameCopy, 0, length, _decodePcmBuf, 0, _decodePcmBuf.Length, false);
                if (decodedSamples <= 0) return;

                lock (_playbackLock)
                {
                    if (_playbackSamples.Count > SampleRate / 3)
                    {
                        int drop = _playbackSamples.Count - (SampleRate / 6);
                        while (drop-- > 0 && _playbackSamples.Count > 0)
                            _playbackSamples.Dequeue();
                    }

                    for (int i = 0; i < decodedSamples; i++)
                        _playbackSamples.Enqueue(_decodePcmBuf[i] / 32768f);
                }
            }
            catch { }
        }

        private static bool SeqGreater(uint a, uint b)
        {
            return ((a > b) && (a - b < 0x80000000u)) || ((a < b) && (b - a > 0x80000000u));
        }

        private static byte[] Sha256TwoSlices(byte[] a, int aOff, int aLen, byte[] b, int bOff, int bLen)
        {
            var d = new Sha256Digest();
            d.BlockUpdate(a, aOff, aLen);
            d.BlockUpdate(b, bOff, bLen);
            var h = new byte[32];
            d.DoFinal(h, 0);
            return h;
        }

        private static byte[] SliceCopy(byte[] src, int off, int len)
        {
            var dst = new byte[len];
            Buffer.BlockCopy(src, off, dst, 0, len);
            return dst;
        }

        private static bool BytesEqual(byte[] a, int aOff, byte[] b, int bOff, int len)
        {
            if (a == null || b == null || aOff + len > a.Length || bOff + len > b.Length) return false;
            int diff = 0;
            for (int i = 0; i < len; i++)
                diff |= a[aOff + i] ^ b[bOff + i];
            return diff == 0;
        }

        private static int ReadInt32LE(byte[] buf, int off) =>
            buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24);

        private static uint ReadUInt32LE(byte[] buf, int off) =>
            (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));

        private static void WriteInt32LE(byte[] buf, int off, int val)
        {
            buf[off] = (byte)val;
            buf[off + 1] = (byte)(val >> 8);
            buf[off + 2] = (byte)(val >> 16);
            buf[off + 3] = (byte)(val >> 24);
        }

        private static void TrySetMobileAudioRoute(bool speaker)
        {
            try
            {
                var mgrType = Type.GetType("Windows.Phone.Media.Devices.AudioRoutingManager, Windows.Phone.Media.Devices, ContentType=WindowsRuntime")
                    ?? Type.GetType("Windows.Phone.Media.Devices.AudioRoutingManager, Windows, ContentType=WindowsRuntime");
                var getDef = mgrType?.GetRuntimeMethod("GetDefault", new Type[0]);
                var mgr = getDef?.Invoke(null, null);
                var epEnum = Type.GetType("Windows.Phone.Media.Devices.AudioRoutingEndpoint, Windows.Phone.Media.Devices, ContentType=WindowsRuntime")
                    ?? Type.GetType("Windows.Phone.Media.Devices.AudioRoutingEndpoint, Windows, ContentType=WindowsRuntime");
                if (mgr != null && epEnum != null)
                {
                    var target = Enum.Parse(epEnum, speaker ? "Speakerphone" : "Earpiece");
                    var setMethod = mgrType.GetRuntimeMethod("SetAudioEndpoint", new[] { epEnum });
                    setMethod?.Invoke(mgr, new[] { target });
                }
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch { }

            try
            {
                if (_audioGraph != null)
                {
                    _audioGraph.QuantumProcessed -= OnAudioQuantumProcessed;
                    _audioGraph.Stop();
                    _audioGraph.Dispose();
                    _audioGraph = null;
                }
            }
            catch { }

            try
            {
                if (_speakerInNode != null)
                    _speakerInNode.QuantumStarted -= OnSpeakerQuantumStarted;
            }
            catch { }

            try
            {
                if (_udpSocket != null)
                {
                    _udpSocket.MessageReceived -= OnUdpMessageReceived;
                    _udpSocket.Dispose();
                    _udpSocket = null;
                }
            }
            catch { }

            foreach (var ep in _tcpEndpoints)
            {
                ep.TcpReady = false;
                try { ep.TcpSocket?.Dispose(); } catch { }
                ep.TcpSocket = null;
            }
        }
    }
}
