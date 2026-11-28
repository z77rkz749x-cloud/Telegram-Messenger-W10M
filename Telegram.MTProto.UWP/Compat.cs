using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Paddings;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Windows.Networking;
using Windows.Networking.Sockets;

namespace WTelegram
{
	internal sealed class NetEndPoint
	{
		public string Address { get; }
		public int Port { get; }
		public bool IsIPv6 => Address != null && Address.IndexOf(':') >= 0;

		public NetEndPoint(string address, int port)
		{
			Address = address ?? string.Empty;
			Port = port;
		}

		public override bool Equals(object obj) =>
			obj is NetEndPoint other && Port == other.Port && string.Equals(Address, other.Address, StringComparison.OrdinalIgnoreCase);

		public override int GetHashCode() => (Address.GetHashCode() * 397) ^ Port;

		public override string ToString() => IsIPv6 ? $"[{Address}]:{Port}" : $"{Address}:{Port}";
	}

	internal static class UwpBinaryPrimitives
	{
		public static int ReadInt32LittleEndian(byte[] buf, int offset = 0) =>
			buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24);

		public static uint ReadUInt32LittleEndian(byte[] buf, int offset = 0) =>
			(uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));

		public static void WriteInt32LittleEndian(byte[] buf, int offset, int value)
		{
			buf[offset] = (byte)value;
			buf[offset + 1] = (byte)(value >> 8);
			buf[offset + 2] = (byte)(value >> 16);
			buf[offset + 3] = (byte)(value >> 24);
		}

		public static long ReadInt64LittleEndian(byte[] buf, int offset = 0)
		{
			uint lo = ReadUInt32LittleEndian(buf, offset);
			uint hi = ReadUInt32LittleEndian(buf, offset + 4);
			return unchecked((long)(((ulong)hi << 32) | lo));
		}

		public static long ReadInt64BigEndian(byte[] buf, int offset = 0)
		{
			return unchecked(
				((long)buf[offset] << 56) |
				((long)buf[offset + 1] << 48) |
				((long)buf[offset + 2] << 40) |
				((long)buf[offset + 3] << 32) |
				((long)buf[offset + 4] << 24) |
				((long)buf[offset + 5] << 16) |
				((long)buf[offset + 6] << 8) |
				buf[offset + 7]);
		}

		public static ushort ReadUInt16BigEndian(byte[] buf, int offset = 0) =>
			(ushort)((buf[offset] << 8) | buf[offset + 1]);
	}

	internal static class UwpHash
	{
		public static byte[] Sha1(byte[] data, int offset, int count)
		{
			var d = new Sha1Digest();
			d.BlockUpdate(data, offset, count);
			var hash = new byte[20];
			d.DoFinal(hash, 0);
			return hash;
		}

		public static byte[] Sha1(byte[] a, int aOff, int aLen, byte[] b, int bOff, int bLen)
		{
			var d = new Sha1Digest();
			d.BlockUpdate(a, aOff, aLen);
			d.BlockUpdate(b, bOff, bLen);
			var hash = new byte[20];
			d.DoFinal(hash, 0);
			return hash;
		}

		public static byte[] Sha256(byte[] data, int offset, int count)
		{
			var d = new Sha256Digest();
			d.BlockUpdate(data, offset, count);
			var hash = new byte[32];
			d.DoFinal(hash, 0);
			return hash;
		}

		public static byte[] Sha256(byte[] a, int aOff, int aLen, byte[] b, int bOff, int bLen)
		{
			var d = new Sha256Digest();
			d.BlockUpdate(a, aOff, aLen);
			d.BlockUpdate(b, bOff, bLen);
			var hash = new byte[32];
			d.DoFinal(hash, 0);
			return hash;
		}

		public static byte[] Sha256(params (byte[] buf, int off, int len)[] parts)
		{
			var d = new Sha256Digest();
			foreach (var part in parts)
			{
				if (part.buf != null && part.len > 0)
					d.BlockUpdate(part.buf, part.off, part.len);
			}
			var hash = new byte[32];
			d.DoFinal(hash, 0);
			return hash;
		}

		public static byte[] HmacSha256(byte[] key, params (byte[] buf, int off, int len)[] parts)
		{
			var hmac = new HMac(new Sha256Digest());
			hmac.Init(new KeyParameter(key));
			foreach (var part in parts)
			{
				if (part.buf != null && part.len > 0)
					hmac.BlockUpdate(part.buf, part.off, part.len);
			}
			var res = new byte[32];
			hmac.DoFinal(res, 0);
			return res;
		}

		public static byte[] HmacSha512(byte[] key, byte[] data, int offset, int count)
		{
			var hmac = new HMac(new Sha512Digest());
			hmac.Init(new KeyParameter(key));
			hmac.BlockUpdate(data, offset, count);
			var res = new byte[64];
			hmac.DoFinal(res, 0);
			return res;
		}

		public static string Md5Hex(byte[] data)
		{
			var d = new MD5Digest();
			d.BlockUpdate(data, 0, data.Length);
			var res = new byte[16];
			d.DoFinal(res, 0);
			return BitConverter.ToString(res).Replace("-", "").ToLowerInvariant();
		}

		public static IBlockCipher CreateAesEngine(byte[] key, bool forEncryption)
		{
			var engine = new AesEngine();
			engine.Init(forEncryption, new KeyParameter(key));
			return engine;
		}

		public static byte[] AesCbcEncrypt(byte[] key, byte[] iv, byte[] input, int offset, int count)
		{
			var cipher = new PaddedBufferedBlockCipher(new CbcBlockCipher(new AesEngine()), new Pkcs7Padding());
			cipher.Init(true, new ParametersWithIV(new KeyParameter(key), iv));
			return cipher.DoFinal(input, offset, count);
		}

		public static byte[] AesCbcDecrypt(byte[] key, byte[] iv, byte[] input, int offset, int count)
		{
			var cipher = new PaddedBufferedBlockCipher(new CbcBlockCipher(new AesEngine()), new Pkcs7Padding());
			cipher.Init(false, new ParametersWithIV(new KeyParameter(key), iv));
			return cipher.DoFinal(input, offset, count);
		}
	}

	internal sealed class UwpSocketClient : IDisposable
	{
		public static bool Socks5Enabled { get; set; }
		public static string Socks5Host { get; set; }
		public static int Socks5Port { get; set; } = 1080;
		public static string Socks5Username { get; set; }
		public static string Socks5Password { get; set; }

		public bool EnableBrokerTransfer { get; set; }
		public Guid BrokerTaskId { get; set; }

		private StreamSocket _socket;
		private UwpNetworkStream _stream;
		private volatile bool _connected;
		private bool _brokerEnabled;
		private volatile bool _transferred;

		public bool IsConnected => _connected && _socket != null;
		public bool CanTransferToBroker => _connected && _socket != null && _brokerEnabled && !_transferred;

		public async Task ConnectAsync(string host, int port, CancellationToken ct = default)
		{
			try
			{
				await ConnectInternalAsync(host, port, allowBrokerAndKeepAlive: EnableBrokerTransfer, ct).ConfigureAwait(false);
			}
			catch (Exception) when (!ct.IsCancellationRequested && EnableBrokerTransfer)
			{
				// Fallback to a plain StreamSocket without KeepAlive or SocketActivity broker if the device rejects them
				await ConnectInternalAsync(host, port, allowBrokerAndKeepAlive: false, ct).ConfigureAwait(false);
			}
		}

		private async Task ConnectInternalAsync(string host, int port, bool allowBrokerAndKeepAlive, CancellationToken ct)
		{
			using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
			timeoutCts.CancelAfter(12000);
			var effectiveCt = timeoutCts.Token;

			var socket = new StreamSocket();
			try
			{
				socket.Control.NoDelay = true;
				if (allowBrokerAndKeepAlive)
					socket.Control.KeepAlive = true;
			}
			catch { }

			_brokerEnabled = false;
			_transferred = false;
			if (allowBrokerAndKeepAlive && BrokerTaskId != Guid.Empty)
			{
				try
				{
					socket.EnableTransferOwnership(BrokerTaskId, SocketActivityConnectedStandbyAction.Wake);
					_brokerEnabled = true;
				}
				catch
				{
					try
					{
						socket.EnableTransferOwnership(BrokerTaskId);
						_brokerEnabled = true;
					}
					catch
					{
						_brokerEnabled = false;
					}
				}
			}

			if (Socks5Enabled && !string.IsNullOrWhiteSpace(Socks5Host) && Socks5Port > 0)
			{
				try
				{
					await socket.ConnectAsync(new HostName(Socks5Host.Trim()), Socks5Port.ToString(CultureInfo.InvariantCulture))
						.AsTask(effectiveCt).ConfigureAwait(false);
				}
				catch (OperationCanceledException oce) when (!ct.IsCancellationRequested)
				{
					socket.Dispose();
					throw new TimeoutException($"Timeout connecting to SOCKS5 proxy {Socks5Host}:{Socks5Port}", oce);
				}
				catch
				{
					socket.Dispose();
					throw;
				}
				var netStream = new UwpNetworkStream(socket);
				try
				{
					await PerformSocks5HandshakeAsync(netStream, host, port, effectiveCt).ConfigureAwait(false);
				}
				catch (OperationCanceledException oce) when (!ct.IsCancellationRequested)
				{
					netStream.Dispose();
					throw new TimeoutException($"Timeout during SOCKS5 handshake to {host}:{port}", oce);
				}
				catch
				{
					netStream.Dispose();
					throw;
				}
				_socket = socket;
				_stream = netStream;
				_connected = true;
			}
			else
			{
				try
				{
					await socket.ConnectAsync(new HostName(host), port.ToString(CultureInfo.InvariantCulture))
						.AsTask(effectiveCt).ConfigureAwait(false);
				}
				catch (OperationCanceledException oce) when (!ct.IsCancellationRequested)
				{
					socket.Dispose();
					throw new TimeoutException($"Timeout connecting to {host}:{port}", oce);
				}
				catch
				{
					socket.Dispose();
					throw;
				}
				_socket = socket;
				_stream = new UwpNetworkStream(socket);
				_connected = true;
			}
		}

		public Stream GetStream() => _stream;

		public async Task<bool> DetachAndTransferOwnershipAsync(string socketId, TimeSpan keepAliveTime)
		{
			if (!_connected || _socket == null || !_brokerEnabled || _transferred || string.IsNullOrEmpty(socketId))
				return false;

			_transferred = true;
			_connected = false;
			if (_stream != null)
				_stream.SuppressSocketClose = true;

			try
			{
				var existing = SocketActivityInformation.AllSockets;
				if (existing != null)
				{
					foreach (var kv in existing)
					{
						if (kv.Value?.StreamSocket != null && !ReferenceEquals(kv.Value.StreamSocket, _socket))
						{
							try { kv.Value.StreamSocket.Dispose(); } catch { }
						}
					}
				}
			}
			catch { }

			try
			{
				await _socket.CancelIOAsync().AsTask().ConfigureAwait(false);
			}
			catch { }

			var sock = _socket;
			_socket = null;
			_stream = null;
			try
			{
				var ctx = new SocketActivityContext((new byte[] { 1 }).AsBuffer());
				sock.TransferOwnership(socketId, ctx, keepAliveTime);
				return true;
			}
			catch
			{
				try
				{
					sock.TransferOwnership(socketId);
					return true;
				}
				catch
				{
					try { sock.Dispose(); } catch { }
					return false;
				}
			}
		}

		public void Dispose()
		{
			_connected = false;
			if (!_transferred)
			{
				try { _stream?.Dispose(); } catch { }
				try { _socket?.Dispose(); } catch { }
			}
			_stream = null;
			_socket = null;
		}

		private static async Task PerformSocks5HandshakeAsync(Stream stream, string targetHost, int targetPort, CancellationToken ct)
		{
			bool hasCreds = !string.IsNullOrEmpty(Socks5Username);
			byte[] greeting = hasCreds ? new byte[] { 0x05, 0x02, 0x00, 0x02 } : new byte[] { 0x05, 0x01, 0x00 };
			await stream.WriteAsync(greeting, 0, greeting.Length, ct).ConfigureAwait(false);

			byte[] choice = new byte[2];
			if (await Helpers.FullReadAsync(stream, choice, 2, ct).ConfigureAwait(false) != 2 || choice[0] != 0x05)
				throw new WTException("Invalid SOCKS5 server greeting response");

			if (choice[1] == 0x02)
			{
				if (!hasCreds) throw new WTException("SOCKS5 server requires username/password");
				byte[] u = Encoding.UTF8.GetBytes(Socks5Username ?? string.Empty);
				byte[] p = Encoding.UTF8.GetBytes(Socks5Password ?? string.Empty);
				byte[] auth = new byte[3 + u.Length + p.Length];
				auth[0] = 0x01;
				auth[1] = (byte)u.Length;
				Buffer.BlockCopy(u, 0, auth, 2, u.Length);
				auth[2 + u.Length] = (byte)p.Length;
				Buffer.BlockCopy(p, 0, auth, 3 + u.Length, p.Length);
				await stream.WriteAsync(auth, 0, auth.Length, ct).ConfigureAwait(false);
				byte[] authResp = new byte[2];
				if (await Helpers.FullReadAsync(stream, authResp, 2, ct).ConfigureAwait(false) != 2 || authResp[1] != 0x00)
					throw new WTException("SOCKS5 authentication failed");
			}
			else if (choice[1] != 0x00)
			{
				throw new WTException($"Unsupported SOCKS5 authentication method: {choice[1]}");
			}

			byte[] hostBytes = Encoding.ASCII.GetBytes(targetHost);
			byte[] req = new byte[7 + hostBytes.Length];
			req[0] = 0x05;
			req[1] = 0x01; // CONNECT
			req[2] = 0x00;
			req[3] = 0x03; // DOMAINNAME (works for IPs too)
			req[4] = (byte)hostBytes.Length;
			Buffer.BlockCopy(hostBytes, 0, req, 5, hostBytes.Length);
			req[5 + hostBytes.Length] = (byte)(targetPort >> 8);
			req[6 + hostBytes.Length] = (byte)targetPort;
			await stream.WriteAsync(req, 0, req.Length, ct).ConfigureAwait(false);

			byte[] hdr = new byte[4];
			if (await Helpers.FullReadAsync(stream, hdr, 4, ct).ConfigureAwait(false) != 4 || hdr[1] != 0x00)
				throw new WTException($"SOCKS5 CONNECT failed with code {hdr[1]}");

			int remLen;
			switch (hdr[3])
			{
				case 0x01: remLen = 4 + 2; break;
				case 0x04: remLen = 16 + 2; break;
				case 0x03:
					byte[] dlen = new byte[1];
					if (await Helpers.FullReadAsync(stream, dlen, 1, ct).ConfigureAwait(false) != 1)
						throw new WTException("SOCKS5 truncated reply");
					remLen = dlen[0] + 2;
					break;
				default: throw new WTException("SOCKS5 unknown address type");
			}
			byte[] discard = new byte[remLen];
			if (await Helpers.FullReadAsync(stream, discard, remLen, ct).ConfigureAwait(false) != remLen)
				throw new WTException("SOCKS5 truncated bind address");
		}

		private sealed class UwpNetworkStream : Stream
		{
			private readonly Stream _in;
			private readonly Stream _out;
			private readonly StreamSocket _socket;

			public bool SuppressSocketClose { get; set; }

			public UwpNetworkStream(StreamSocket socket)
			{
				_socket = socket;
				_in = socket.InputStream.AsStreamForRead(0);
				_out = socket.OutputStream.AsStreamForWrite(0);
			}

			public override bool CanRead => true;
			public override bool CanSeek => false;
			public override bool CanWrite => true;
			public override long Length => throw new NotSupportedException();
			public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
			public override void Flush() => _out.Flush();
			public override Task FlushAsync(CancellationToken ct) => _out.FlushAsync(ct);
			public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
			public override void SetLength(long value) => throw new NotSupportedException();
			public override int Read(byte[] buffer, int offset, int count) => _in.Read(buffer, offset, count);
			public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _in.ReadAsync(buffer, offset, count, ct);
			public override void Write(byte[] buffer, int offset, int count) { _out.Write(buffer, offset, count); _out.Flush(); }
			public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
			{
				await _out.WriteAsync(buffer, offset, count, ct).ConfigureAwait(false);
				await _out.FlushAsync(ct).ConfigureAwait(false);
			}

			protected override void Dispose(bool disposing)
			{
				if (disposing && !SuppressSocketClose)
				{
					try { _in.Dispose(); } catch { }
					try { _out.Dispose(); } catch { }
					try { _socket.Dispose(); } catch { }
				}
				base.Dispose(disposing);
			}
		}
	}

	static partial class Compat
	{
		internal static BigInteger BigEndianInteger(byte[] value)
		{
			var data = new byte[value.Length + 1];
			value.CopyTo(data, 1);
			Array.Reverse(data);
			return new BigInteger(data);
		}

		internal static byte[] ToByteArray(this BigInteger bigInteger, bool isUnsigned, bool isBigEndian)
		{
			if (!isBigEndian || !isUnsigned) throw new ArgumentException("Unexpected parameters to ToByteArray");
			var result = bigInteger.ToByteArray();
			if (result.Length > 1 && result[result.Length - 1] == 0)
			{
				var trimmed = new byte[result.Length - 1];
				Buffer.BlockCopy(result, 0, trimmed, 0, trimmed.Length);
				result = trimmed;
			}
			Array.Reverse(result);
			return result;
		}

		internal static long GetBitLength(this BigInteger bigInteger)
		{
			var bytes = bigInteger.ToByteArray();
			var length = (long)bytes.Length * 8L;
			int lastByte = bytes[bytes.Length - 1];
			while ((lastByte & 0x80) == 0) { length--; lastByte = (lastByte << 1) + 1; }
			return length;
		}

		public static V GetValueOrDefault<K, V>(this IReadOnlyDictionary<K, V> dictionary, K key, V defaultValue = default)
			=> dictionary.TryGetValue(key, out V value) ? value : defaultValue;

		public static void Deconstruct<K, V>(this KeyValuePair<K, V> kvp, out K key, out V value) { key = kvp.Key; value = kvp.Value; }

		internal static NetEndPoint IPEndPoint_Parse(string addr)
		{
			int colon = addr.LastIndexOf(':');
			string host = addr.Substring(0, colon).Trim('[', ']');
			int port = int.Parse(addr.Substring(colon + 1), CultureInfo.InvariantCulture);
			return new NetEndPoint(host, port);
		}

		internal static (byte[] modulus, byte[] exponent) ParseRsaPublicKeyPem(string pem)
		{
			int header = pem.IndexOf("-----BEGIN RSA PUBLIC KEY-----", StringComparison.Ordinal);
			int footer = pem.IndexOf("-----END RSA PUBLIC KEY-----", StringComparison.Ordinal);
			if (header == -1 || footer <= header) throw new ArgumentException("Invalid RSA Public Key");
			string b64 = pem.Substring(header + 30, footer - (header + 30));
			byte[] bytes = System.Convert.FromBase64String(b64);
			if (bytes.Length != 270 || UwpBinaryPrimitives.ReadInt64BigEndian(bytes, 0) != 0x3082010A02820101L || bytes[265] != 0x02 || bytes[266] != 0x03)
				throw new ArgumentException("Unrecognized sequence in RSA Public Key");
			int modStart = bytes[8] == 0 ? 9 : 8;
			var modulus = new byte[265 - modStart];
			Buffer.BlockCopy(bytes, modStart, modulus, 0, modulus.Length);
			var exponent = new byte[3];
			Buffer.BlockCopy(bytes, 267, exponent, 0, 3);
			return (modulus, exponent);
		}

		internal static byte[] GetInternalBuffer(this MemoryStream ms)
		{
			if (ms.TryGetBuffer(out ArraySegment<byte> seg) && seg.Offset == 0 && seg.Array != null)
				return seg.Array;
			return ms.ToArray();
		}

		internal static bool ByteSlicesEqual(byte[] a, int aOff, byte[] b, int bOff, int len)
		{
			if (a == null || b == null || aOff + len > a.Length || bOff + len > b.Length) return false;
			for (int i = 0; i < len; i++)
				if (a[aOff + i] != b[bOff + i]) return false;
			return true;
		}

		internal static Dictionary<string, string> ParseQueryString(string query)
		{
			var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (string.IsNullOrEmpty(query)) return result;
			string q = query[0] == '?' ? query.Substring(1) : query;
			foreach (var pair in q.Split('&'))
			{
				if (string.IsNullOrEmpty(pair)) continue;
				int eq = pair.IndexOf('=');
				if (eq >= 0)
				{
					string k = Uri.UnescapeDataString(pair.Substring(0, eq).Replace('+', ' '));
					string v = Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
					result[k] = v;
				}
				else
				{
					result[Uri.UnescapeDataString(pair)] = string.Empty;
				}
			}
			return result;
		}

		internal static string EscapeJsonString(string s, bool addDoubleQuotes = true)
		{
			if (s == null) return "null";
			var sb = new StringBuilder(s.Length + 4);
			if (addDoubleQuotes) sb.Append('"');
			foreach (char c in s)
			{
				switch (c)
				{
					case '"': sb.Append("\\\""); break;
					case '\\': sb.Append("\\\\"); break;
					case '\b': sb.Append("\\b"); break;
					case '\f': sb.Append("\\f"); break;
					case '\n': sb.Append("\\n"); break;
					case '\r': sb.Append("\\r"); break;
					case '\t': sb.Append("\\t"); break;
					default:
						if (c < ' ') sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:X4}", (int)c);
						else sb.Append(c);
						break;
				}
			}
			if (addDoubleQuotes) sb.Append('"');
			return sb.ToString();
		}

		internal static Task WaitAsync(this Task source, int timeout)
			=> source == null ? Task.CompletedTask : Task.WhenAny(source, Task.Delay(timeout));

		internal static byte[] Slice(byte[] src, int start, int length = -1)
		{
			int len = length < 0 ? src.Length - start : length;
			var dst = new byte[len];
			if (len > 0) Buffer.BlockCopy(src, start, dst, 0, len);
			return dst;
		}
	}
}

internal static class Convert
{
	internal static string ToHexString(byte[] data) => BitConverter.ToString(data).Replace("-", "");

	internal static byte[] FromHexString(string hex)
	{
		if (string.IsNullOrEmpty(hex)) return new byte[0];
		int len = hex.Length / 2;
		var res = new byte[len];
		for (int i = 0; i < len; i++)
			res[i] = System.Convert.ToByte(hex.Substring(i * 2, 2), 16);
		return res;
	}
}

public class RandomNumberGenerator
{
	private static readonly SecureRandom _rng = new SecureRandom();
	public static RandomNumberGenerator Create() => new RandomNumberGenerator();
	public void GetBytes(byte[] data)
	{
		lock (_rng) _rng.NextBytes(data);
	}
	public void GetBytes(byte[] data, int offset, int count)
	{
		lock (_rng) _rng.NextBytes(data, offset, count);
	}
}

namespace System.Runtime.CompilerServices
{
	[EditorBrowsable(EditorBrowsableState.Never)]
	internal class IsExternalInit { }
}
