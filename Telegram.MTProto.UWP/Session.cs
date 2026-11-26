using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TL;

// Binary zero-reflection session persistence encrypted with AES-256-CBC + SHA-256 integrity check.

namespace WTelegram
{
	internal sealed partial class Session : IDisposable
	{
		private const int FormatMagic = 0x57545331; // "WTS1"

		public int ApiId;
		public long UserId;
		public int MainDC;
		public Dictionary<int, DCSession> DCSessions = new Dictionary<int, DCSession>();
		public TL.DcOption[] DcOptions;

		public sealed class DCSession
		{
			public byte[] AuthKey;      // 2048-bit = 256 bytes
			public long UserId;
			public long OldSalt;        // still accepted for a further 1800 seconds
			public long Salt;
			public SortedList<DateTime, long> Salts;
			public TL.DcOption DataCenter;
			public int Layer;

			internal long id = Helpers.RandomLong();
			internal long authKeyID;
			internal int seqno;
			internal long serverTicksOffset;
			internal long lastSentMsgId;
			internal bool withoutUpdates;
			internal Client Client;
			internal int DcID => DataCenter == null ? 0 : DataCenter.flags.HasFlag(TL.DcOption.Flags.media_only) ? -DataCenter.id : DataCenter.id;
			internal NetEndPoint EndPoint => DataCenter == null ? null : new NetEndPoint(DataCenter.ip_address, DataCenter.port);
			internal void Renew() { Helpers.Log(3, $"Renewing session on DC {DcID}..."); id = Helpers.RandomLong(); seqno = 0; lastSentMsgId = 0; }
			public void DisableUpdates(bool disable = true) { if (withoutUpdates != disable) { withoutUpdates = disable; Renew(); } }

			const int MsgIdsN = 512;
			private long[] _msgIds;
			private int _msgIdsHead;
			internal bool CheckNewMsgId(long msg_id)
			{
				if (_msgIds == null)
				{
					_msgIds = new long[MsgIdsN];
					_msgIds[0] = msg_id;
					msg_id -= 300L << 32; // until the array is filled with real values, allow ids up to 300 seconds in the past
					for (int i = 1; i < MsgIdsN; i++) _msgIds[i] = msg_id;
					return true;
				}
				int newHead = (_msgIdsHead + 1) % MsgIdsN;
				if (msg_id > _msgIds[_msgIdsHead])
					_msgIds[_msgIdsHead = newHead] = msg_id;
				else if (msg_id <= _msgIds[newHead])
					return false;
				else
				{
					int min = 0, max = MsgIdsN - 1;
					while (min <= max)  // binary search (rotated at newHead)
					{
						int mid = (min + max) / 2;
						int sign = msg_id.CompareTo(_msgIds[(mid + newHead) % MsgIdsN]);
						if (sign == 0) return false;
						else if (sign < 0) max = mid - 1;
						else min = mid + 1;
					}
					_msgIdsHead = newHead;
					for (min = (min + newHead) % MsgIdsN; newHead != min;)
						_msgIds[newHead] = _msgIds[newHead = newHead == 0 ? MsgIdsN - 1 : newHead - 1];
					_msgIds[min] = msg_id;
				}
				return true;
			}
		}

		public DateTime SessionStart => _sessionStart;
		private readonly DateTime _sessionStart = DateTime.UtcNow;
		private Stream _store;
		private byte[] _key;

		public void Dispose()
		{
			try { _store?.Dispose(); } catch { }
		}

		internal static Session LoadOrCreate(Stream store, byte[] rgbKey)
		{
			Session session = null;
			try
			{
				var length = (int)store.Length;
				if (length > 16)
				{
					store.Position = 0;
					var input = new byte[length];
					if (store.Read(input, 0, length) != length)
						throw new WTException($"Can't read session block ({store.Position}, {length})");
					var iv = new byte[16];
					Buffer.BlockCopy(input, 0, iv, 0, 16);
					var plain = UwpHash.AesCbcDecrypt(rgbKey, iv, input, 16, length - 16);
					if (plain.Length < 36)
						throw new WTException("Session block too short");
					var hash = UwpHash.Sha256(plain, 32, plain.Length - 32);
					if (!Compat.ByteSlicesEqual(hash, 0, plain, 0, 32))
						throw new WTException("Integrity check failed in session loading");
					using (var ms = new MemoryStream(plain, 32, plain.Length - 32))
					using (var br = new BinaryReader(ms))
					{
						session = ReadBinary(br);
					}
					Helpers.Log(2, "Loaded previous session");
					foreach (var dcs in session.DCSessions.Values)
					{
						if (dcs.AuthKey != null)
							dcs.authKeyID = UwpBinaryPrimitives.ReadInt64LittleEndian(UwpHash.Sha1(dcs.AuthKey, 0, dcs.AuthKey.Length), 12);
					}
				}
				session ??= new Session();
				session._store = store;
				session._key = rgbKey;
				return session;
			}
			catch (Exception ex)
			{
				store.Dispose();
				throw new WTException($"Exception while reading session file: {ex.Message}\nUse the correct api_hash/id/key, or delete the file to start a new session", ex);
			}
		}

		internal void Save() // must be called with lock(session)
		{
			if (_store == null || _key == null) return;
			byte[] payload;
			using (var ms = new MemoryStream(2048))
			using (var bw = new BinaryWriter(ms))
			{
				WriteBinary(bw);
				bw.Flush();
				payload = ms.ToArray();
			}

			var sha = UwpHash.Sha256(payload, 0, payload.Length);
			var plain = new byte[32 + payload.Length];
			Buffer.BlockCopy(sha, 0, plain, 0, 32);
			Buffer.BlockCopy(payload, 0, plain, 32, payload.Length);

			var iv = new byte[16];
			Encryption.RNG.GetBytes(iv, 0, 16);
			var enc = UwpHash.AesCbcEncrypt(_key, iv, plain, 0, plain.Length);

			var output = new byte[16 + enc.Length];
			Buffer.BlockCopy(iv, 0, output, 0, 16);
			Buffer.BlockCopy(enc, 0, output, 16, enc.Length);

			lock (_store)
			{
				try
				{
					_store.Position = 0;
					_store.Write(output, 0, output.Length);
					_store.SetLength(output.Length);
					_store.Flush();
				}
				catch (Exception ex)
				{
					Helpers.Log(4, $"{_store} raised {ex}");
				}
			}
		}

		private void WriteBinary(BinaryWriter bw)
		{
			bw.Write(FormatMagic);
			bw.Write(ApiId);
			bw.Write(UserId);
			bw.Write(MainDC);

			int dcCount = DcOptions != null ? DcOptions.Length : 0;
			bw.Write(dcCount);
			for (int i = 0; i < dcCount; i++)
			{
				bool hasDc = DcOptions[i] != null;
				bw.Write(hasDc);
				if (hasDc) bw.WriteTLObject(DcOptions[i]);
			}

			bw.Write(DCSessions != null ? DCSessions.Count : 0);
			if (DCSessions != null)
			{
				foreach (var kv in DCSessions)
				{
					bw.Write(kv.Key);
					var dcs = kv.Value;
					WriteBytes(bw, dcs.AuthKey);
					bw.Write(dcs.UserId);
					bw.Write(dcs.OldSalt);
					bw.Write(dcs.Salt);
					int saltCount = dcs.Salts != null ? dcs.Salts.Count : 0;
					bw.Write(saltCount);
					if (saltCount > 0)
					{
						foreach (var skv in dcs.Salts)
						{
							bw.Write(skv.Key.ToBinary());
							bw.Write(skv.Value);
						}
					}
					bw.Write(dcs.DataCenter != null);
					if (dcs.DataCenter != null) bw.WriteTLObject(dcs.DataCenter);
					bw.Write(dcs.Layer);
				}
			}
		}

		private static Session ReadBinary(BinaryReader br)
		{
			int magic = br.ReadInt32();
			if (magic != FormatMagic)
				throw new WTException("Unsupported session format");
			var s = new Session
			{
				ApiId = br.ReadInt32(),
				UserId = br.ReadInt64(),
				MainDC = br.ReadInt32()
			};

			int dcCount = br.ReadInt32();
			if (dcCount > 0)
			{
				s.DcOptions = new TL.DcOption[dcCount];
				for (int i = 0; i < dcCount; i++)
				{
					if (br.ReadBoolean())
						s.DcOptions[i] = (TL.DcOption)br.ReadTLObject();
				}
			}

			int sessCount = br.ReadInt32();
			for (int i = 0; i < sessCount; i++)
			{
				int key = br.ReadInt32();
				var dcs = new DCSession
				{
					AuthKey = ReadBytes(br),
					UserId = br.ReadInt64(),
					OldSalt = br.ReadInt64(),
					Salt = br.ReadInt64()
				};
				int saltCount = br.ReadInt32();
				if (saltCount > 0)
				{
					dcs.Salts = new SortedList<DateTime, long>(saltCount);
					for (int j = 0; j < saltCount; j++)
					{
						var dt = DateTime.FromBinary(br.ReadInt64());
						long salt = br.ReadInt64();
						dcs.Salts[dt] = salt;
					}
				}
				if (br.ReadBoolean())
					dcs.DataCenter = (TL.DcOption)br.ReadTLObject();
				dcs.Layer = br.ReadInt32();
				s.DCSessions[key] = dcs;
			}
			return s;
		}

		private static void WriteBytes(BinaryWriter bw, byte[] data)
		{
			if (data == null) bw.Write(-1);
			else { bw.Write(data.Length); bw.Write(data); }
		}

		private static byte[] ReadBytes(BinaryReader br)
		{
			int len = br.ReadInt32();
			return len < 0 ? null : br.ReadBytes(len);
		}
	}

	internal sealed class SessionStore : Stream // Lock-free atomic snapshot store so background tasks can read/write while foreground app is suspended
	{
		private readonly string _pathname;
		private readonly MemoryStream _mem = new MemoryStream();
		private readonly byte[] _header = new byte[8];

		public override bool CanRead => true;
		public override bool CanSeek => true;
		public override bool CanWrite => true;
		public override long Length => _mem.Length;
		public override long Position { get => _mem.Position; set => _mem.Position = value; }

		public SessionStore(string pathname)
		{
			_pathname = pathname;
			if (string.IsNullOrEmpty(pathname) || !File.Exists(pathname))
				return;

			for (int attempt = 0; attempt < 4; attempt++)
			{
				try
				{
					using (var fs = new FileStream(pathname, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096))
					{
						long fileLen = fs.Length;
						if (fileLen >= 24 && ReadExact(fs, _header, 0, 8) == 8)
						{
							int position = UwpBinaryPrimitives.ReadInt32LittleEndian(_header, 0);
							int length = UwpBinaryPrimitives.ReadInt32LittleEndian(_header, 4);
							if (position >= 8 && length > 16 && (long)position + length <= fileLen)
							{
								fs.Position = position;
								var buf = new byte[length];
								int got = ReadExact(fs, buf, 0, length);
								_mem.Write(buf, 0, got);
								_mem.Position = 0;
								return;
							}
						}
						if (fileLen > 16)
						{
							fs.Position = 0;
							fs.CopyTo(_mem);
							_mem.Position = 0;
						}
					}
					return;
				}
				catch (IOException) when (attempt < 3)
				{
					_mem.SetLength(0);
					System.Threading.Tasks.Task.Delay(35).GetAwaiter().GetResult();
				}
				catch (UnauthorizedAccessException) when (attempt < 3)
				{
					_mem.SetLength(0);
					System.Threading.Tasks.Task.Delay(35).GetAwaiter().GetResult();
				}
			}
		}

		private static int ReadExact(Stream s, byte[] buffer, int offset, int count)
		{
			int total = 0;
			while (total < count)
			{
				int n = s.Read(buffer, offset + total, count - total);
				if (n <= 0) break;
				total += n;
			}
			return total;
		}

		public override int Read(byte[] buffer, int offset, int count) => _mem.Read(buffer, offset, count);
		public override long Seek(long offset, SeekOrigin origin) => _mem.Seek(offset, origin);
		public override void SetLength(long value) => _mem.SetLength(value);
		public override void Flush() => _mem.Flush();

		public override void Write(byte[] buffer, int offset, int count)
		{
			_mem.SetLength(0);
			_mem.Write(buffer, offset, count);
			_mem.Position = 0;

			if (string.IsNullOrEmpty(_pathname)) return;
			UwpBinaryPrimitives.WriteInt32LittleEndian(_header, 0, 8);
			UwpBinaryPrimitives.WriteInt32LittleEndian(_header, 4, count);
			string tmpPath = _pathname + ".tmp";

			for (int attempt = 0; attempt < 4; attempt++)
			{
				try
				{
					var dir = Path.GetDirectoryName(_pathname);
					if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
					using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 4096))
					{
						fs.Write(_header, 0, 8);
						fs.Write(buffer, offset, count);
						fs.Flush();
					}
					File.Copy(tmpPath, _pathname, overwrite: true);
					try { File.Delete(tmpPath); } catch { }
					return;
				}
				catch (IOException) when (attempt < 3)
				{
					System.Threading.Tasks.Task.Delay(35).GetAwaiter().GetResult();
				}
				catch (UnauthorizedAccessException) when (attempt < 3)
				{
					System.Threading.Tasks.Task.Delay(35).GetAwaiter().GetResult();
				}
			}
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				try { _mem.Dispose(); } catch { }
			}
			base.Dispose(disposing);
		}
	}

	internal sealed class ActionStore : MemoryStream
	{
		private readonly Action<byte[]> _save;
		public ActionStore(byte[] initial, Action<byte[]> save) : base(initial ?? new byte[0]) { _save = save; }
		public override void Write(byte[] buffer, int offset, int count)
		{
			var copy = new byte[count];
			Buffer.BlockCopy(buffer, offset, copy, 0, count);
			_save(copy);
		}
		public override void SetLength(long value) { }
	}
}
