using System;
using System.IO;
using System.Numerics;
using System.Text;

namespace WTelegram
{
	public sealed class DecryptedSecretPacket
	{
		public bool IsService { get; set; }
		public long RandomId { get; set; }
		public int TtlSeconds { get; set; }
		public string Text { get; set; }
		public uint ServiceActionCtor { get; set; }
		public int ServiceIntParam { get; set; }
		public int Layer { get; set; }
		public int InSeqNo { get; set; }
		public int OutSeqNo { get; set; }
	}

	public static class SecretChatCrypto
	{
		public const int CurrentSecretLayer = 73;

		private const uint CtorDecryptedMessageLayer = 0x1BE31789u;
		private const uint CtorDecryptedMessage73 = 0x91CC4674u;
		private const uint CtorDecryptedMessage45 = 0x36B091DEu;
		private const uint CtorDecryptedMessage17 = 0x204D3878u;
		private const uint CtorDecryptedMessage8 = 0x1F814F1Fu;
		private const uint CtorDecryptedMessageService = 0x73164160u;
		private const uint CtorDecryptedMessageService8 = 0xAA48327Du;

		public const uint ActionSetMessageTtl = 0xA1733AECu;
		public const uint ActionDeleteMessages = 0x65614304u;
		public const uint ActionFlushHistory = 0x6719E45Cu;
		public const uint ActionNotifyLayer = 0xF3048883u;
		public const uint ActionReadMessages = 0x0C4F40BEu;

		public static (byte[] secret256, byte[] gA256) GenerateDhSecretAndPublic(int g, byte[] pBytes, byte[] serverRandom)
		{
			if (pBytes == null || pBytes.Length != 256)
				throw new ArgumentException("Invalid DH prime length.");
			var p = Compat.BigEndianInteger(pBytes);
			Encryption.CheckGoodPrime(p, g);

			var aBytes = new byte[256];
			Encryption.RNG.GetBytes(aBytes);
			if (serverRandom != null && serverRandom.Length > 0)
			{
				int mix = Math.Min(aBytes.Length, serverRandom.Length);
				for (int i = 0; i < mix; i++)
					aBytes[i] ^= serverRandom[i];
			}
			// Keep exponent positive and well in range (255+ bytes, bit 2046 set avoids trivial small exponent)
			aBytes[0] &= 0x7F;
			aBytes[0] |= 0x40;

			var a = Compat.BigEndianInteger(aBytes);
			var ga = BigInteger.ModPow(g, a, p);
			Encryption.CheckGoodGaAndGb(ga, p);
			return (aBytes, ga.To256Bytes());
		}

		public static (byte[] authKey256, long fingerprint) ComputeSharedKeyAndFingerprint(byte[] otherPublic256, byte[] mySecret256, byte[] pBytes)
		{
			if (otherPublic256 == null || mySecret256 == null || pBytes == null)
				throw new ArgumentNullException(nameof(otherPublic256));
			var p = Compat.BigEndianInteger(pBytes);
			var other = Compat.BigEndianInteger(otherPublic256);
			Encryption.CheckGoodGaAndGb(other, p);

			var mySecret = Compat.BigEndianInteger(mySecret256);
			var gab = BigInteger.ModPow(other, mySecret, p).To256Bytes();
			var sha1 = UwpHash.Sha1(gab, 0, gab.Length);
			long fp = UwpBinaryPrimitives.ReadInt64LittleEndian(sha1, 12);
			return (gab, fp);
		}

		public static byte[] EncryptPayload(byte[] authKey256, long keyFingerprint, bool isSenderAdminInitiator, byte[] innerTlBytes)
		{
			if (authKey256 == null || authKey256.Length != 256)
				throw new ArgumentException("Secret chat auth key missing.");
			if (innerTlBytes == null || innerTlBytes.Length == 0)
				throw new ArgumentException("Empty payload.");

			int baseLen = 4 + innerTlBytes.Length;
			int rem = baseLen % 16;
			int minTotal = baseLen + 12;
			int totalLen = ((minTotal + 15) / 16) * 16;
			int padLen = totalLen - baseLen;
			if (padLen < 12)
			{
				totalLen += 16;
				padLen += 16;
			}

			var plain = new byte[totalLen];
			UwpBinaryPrimitives.WriteInt32LittleEndian(plain, 0, innerTlBytes.Length);
			Buffer.BlockCopy(innerTlBytes, 0, plain, 4, innerTlBytes.Length);
			Encryption.RNG.GetBytes(plain, baseLen, padLen);

			int x = isSenderAdminInitiator ? 0 : 8;
			var msgKeyLarge = UwpHash.Sha256((authKey256, 88 + x, 32), (plain, 0, totalLen));
			var msgKey = Compat.Slice(msgKeyLarge, 8, 16);
			var cipher = Encryption.EncryptDecryptMessage(plain, 0, totalLen, encrypt: true, x, authKey256, msgKey, 0);

			var packet = new byte[8 + 16 + cipher.Length];
			WriteInt64LittleEndian(packet, 0, keyFingerprint);
			Buffer.BlockCopy(msgKey, 0, packet, 8, 16);
			Buffer.BlockCopy(cipher, 0, packet, 24, cipher.Length);
			return packet;
		}

		public static byte[] DecryptPayload(byte[] authKey256, long expectedFingerprint, bool senderIsAdminInitiator, byte[] encryptedData)
		{
			if (authKey256 == null || authKey256.Length != 256 || encryptedData == null || encryptedData.Length < 40)
				return null;
			int cipherLen = encryptedData.Length - 24;
			if (cipherLen <= 0 || (cipherLen % 16) != 0)
				return null;

			long pktFp = UwpBinaryPrimitives.ReadInt64LittleEndian(encryptedData, 0);
			if (expectedFingerprint != 0 && pktFp != expectedFingerprint)
				return null;

			int x = senderIsAdminInitiator ? 0 : 8;
			var plain = Encryption.EncryptDecryptMessage(encryptedData, 24, cipherLen, encrypt: false, x, authKey256, encryptedData, 8);
			var expectedMsgKeyLarge = UwpHash.Sha256((authKey256, 88 + x, 32), (plain, 0, plain.Length));

			int diff = 0;
			for (int i = 0; i < 16; i++)
				diff |= encryptedData[8 + i] ^ expectedMsgKeyLarge[8 + i];
			if (diff != 0)
				return null;

			int innerLen = UwpBinaryPrimitives.ReadInt32LittleEndian(plain, 0);
			if (innerLen < 4 || innerLen > plain.Length - 12 || (innerLen % 4) != 0)
				return null;

			var result = new byte[innerLen];
			Buffer.BlockCopy(plain, 4, result, 0, innerLen);
			return result;
		}

		public static byte[] PackTextMessage(long randomId, int ttlSeconds, string message, int inSeqNo, int outSeqNo)
		{
			using (var ms = new MemoryStream(128))
			using (var bw = new BinaryWriter(ms))
			{
				WriteLayerHeader(bw, inSeqNo, outSeqNo);
				bw.Write(CtorDecryptedMessage45);
				bw.Write(0u); // flags = 0 (plain text + ttl)
				bw.Write(randomId);
				bw.Write(Math.Max(0, ttlSeconds));
				WriteTlString(bw, message ?? string.Empty);
				bw.Flush();
				return ms.ToArray();
			}
		}

		public static byte[] PackServiceAction(long randomId, uint actionCtor, int intParam, int inSeqNo, int outSeqNo)
		{
			using (var ms = new MemoryStream(64))
			using (var bw = new BinaryWriter(ms))
			{
				WriteLayerHeader(bw, inSeqNo, outSeqNo);
				bw.Write(CtorDecryptedMessageService);
				bw.Write(randomId);
				bw.Write(actionCtor);
				if (actionCtor == ActionSetMessageTtl || actionCtor == ActionNotifyLayer)
					bw.Write(intParam);
				bw.Flush();
				return ms.ToArray();
			}
		}

		public static DecryptedSecretPacket UnpackDecryptedPayload(byte[] innerTlBytes)
		{
			if (innerTlBytes == null || innerTlBytes.Length < 4) return null;
			try
			{
				using (var ms = new MemoryStream(innerTlBytes))
				using (var br = new BinaryReader(ms))
				{
					int layer = 0;
					int inSeq = 0;
					int outSeq = 0;
					uint ctor = br.ReadUInt32();
					if (ctor == CtorDecryptedMessageLayer)
					{
						ReadTlBytes(br); // random_bytes
						layer = br.ReadInt32();
						inSeq = br.ReadInt32();
						outSeq = br.ReadInt32();
						if (ms.Position + 4 > ms.Length) return null;
						ctor = br.ReadUInt32();
					}

					if (ctor == CtorDecryptedMessage73 || ctor == CtorDecryptedMessage45)
					{
						br.ReadUInt32(); // flags
						long randomId = br.ReadInt64();
						int ttl = br.ReadInt32();
						string msg = ReadTlString(br);
						return new DecryptedSecretPacket
						{
							IsService = false,
							RandomId = randomId,
							TtlSeconds = ttl,
							Text = msg ?? string.Empty,
							Layer = layer,
							InSeqNo = inSeq,
							OutSeqNo = outSeq
						};
					}
					if (ctor == CtorDecryptedMessage17)
					{
						long randomId = br.ReadInt64();
						int ttl = br.ReadInt32();
						string msg = ReadTlString(br);
						return new DecryptedSecretPacket
						{
							IsService = false,
							RandomId = randomId,
							TtlSeconds = ttl,
							Text = msg ?? string.Empty,
							Layer = layer,
							InSeqNo = inSeq,
							OutSeqNo = outSeq
						};
					}
					if (ctor == CtorDecryptedMessage8)
					{
						long randomId = br.ReadInt64();
						ReadTlBytes(br); // random_bytes
						string msg = ReadTlString(br);
						return new DecryptedSecretPacket
						{
							IsService = false,
							RandomId = randomId,
							TtlSeconds = 0,
							Text = msg ?? string.Empty,
							Layer = layer,
							InSeqNo = inSeq,
							OutSeqNo = outSeq
						};
					}
					if (ctor == CtorDecryptedMessageService || ctor == CtorDecryptedMessageService8)
					{
						long randomId = br.ReadInt64();
						if (ctor == CtorDecryptedMessageService8)
							ReadTlBytes(br);
						uint actionCtor = br.ReadUInt32();
						int param = 0;
						if ((actionCtor == ActionSetMessageTtl || actionCtor == ActionNotifyLayer) && ms.Position + 4 <= ms.Length)
							param = br.ReadInt32();
						return new DecryptedSecretPacket
						{
							IsService = true,
							RandomId = randomId,
							ServiceActionCtor = actionCtor,
							ServiceIntParam = param,
							Layer = layer,
							InSeqNo = inSeq,
							OutSeqNo = outSeq
						};
					}
				}
			}
			catch { }
			return null;
		}

		public static (byte[] grid64, string hexSummary) BuildKeyIdenticon(byte[] authKey256)
		{
			var grid = new byte[64];
			if (authKey256 == null || authKey256.Length == 0)
				return (grid, string.Empty);

			var sha1 = UwpHash.Sha1(authKey256, 0, authKey256.Length);
			var sha256 = UwpHash.Sha256(authKey256, 0, authKey256.Length);
			var combined = new byte[sha1.Length + sha256.Length];
			Buffer.BlockCopy(sha1, 0, combined, 0, sha1.Length);
			Buffer.BlockCopy(sha256, 0, combined, sha1.Length, sha256.Length);

			// Pack 2 bits per cell across 64 cells
			for (int i = 0; i < 64; i++)
			{
				int bIdx = (i * 2) / 8;
				int bitShift = (i * 2) % 8;
				grid[i] = (byte)((combined[bIdx % combined.Length] >> bitShift) & 0x03);
			}

			var sb = new StringBuilder(96);
			for (int i = 0; i < 16; i++)
			{
				if (i > 0) sb.Append(i % 4 == 0 ? '\n' : ' ');
				sb.AppendFormat("{0:x2}", combined[i]);
			}
			return (grid, sb.ToString());
		}

		private static void WriteLayerHeader(BinaryWriter bw, int inSeqNo, int outSeqNo)
		{
			bw.Write(CtorDecryptedMessageLayer);
			var rndBytes = new byte[15];
			Encryption.RNG.GetBytes(rndBytes);
			WriteTlBytes(bw, rndBytes);
			bw.Write(CurrentSecretLayer);
			bw.Write(inSeqNo);
			bw.Write(outSeqNo);
		}

		private static void WriteTlString(BinaryWriter bw, string value)
		{
			WriteTlBytes(bw, Encoding.UTF8.GetBytes(value ?? string.Empty));
		}

		private static void WriteTlBytes(BinaryWriter bw, byte[] data)
		{
			int len = data?.Length ?? 0;
			int hdrLen;
			if (len <= 253)
			{
				bw.Write((byte)len);
				hdrLen = 1;
			}
			else
			{
				bw.Write((byte)0xFE);
				bw.Write((byte)(len & 0xFF));
				bw.Write((byte)((len >> 8) & 0xFF));
				bw.Write((byte)((len >> 16) & 0xFF));
				hdrLen = 4;
			}
			if (len > 0) bw.Write(data, 0, len);
			int pad = (4 - ((hdrLen + len) % 4)) % 4;
			for (int i = 0; i < pad; i++) bw.Write((byte)0);
		}

		private static string ReadTlString(BinaryReader br)
		{
			var b = ReadTlBytes(br);
			return b.Length > 0 ? Encoding.UTF8.GetString(b) : string.Empty;
		}

		private static byte[] ReadTlBytes(BinaryReader br)
		{
			byte b0 = br.ReadByte();
			int len;
			int hdrLen;
			if (b0 <= 253)
			{
				len = b0;
				hdrLen = 1;
			}
			else
			{
				byte b1 = br.ReadByte();
				byte b2 = br.ReadByte();
				byte b3 = br.ReadByte();
				len = b1 | (b2 << 8) | (b3 << 16);
				hdrLen = 4;
			}
			var buf = len > 0 ? br.ReadBytes(len) : Array.Empty<byte>();
			int pad = (4 - ((hdrLen + len) % 4)) % 4;
			if (pad > 0) br.ReadBytes(pad);
			return buf;
		}

		private static void WriteInt64LittleEndian(byte[] buf, int offset, long value)
		{
			unchecked
			{
				UwpBinaryPrimitives.WriteInt32LittleEndian(buf, offset, (int)(uint)value);
				UwpBinaryPrimitives.WriteInt32LittleEndian(buf, offset + 4, (int)(uint)((ulong)value >> 32));
			}
		}
	}
}
