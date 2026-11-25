using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using TL;
using static WTelegram.Compat;

namespace WTelegram
{
	public static class Encryption
	{
		private static readonly Dictionary<long, RSAPublicKey> PublicKeys = new Dictionary<long, RSAPublicKey>();
		internal static readonly RandomNumberGenerator RNG = RandomNumberGenerator.Create();

		internal static async Task CreateAuthorizationKey(Client client, Session.DCSession session)
		{
			if (PublicKeys.Count == 0) LoadDefaultPublicKeys();

			//1)
			var nonce = new TL.Int128(RNG);
			var resPQ = await client.ReqPqMulti(nonce);
			//2)
			if (resPQ.nonce != nonce) throw new WTException("Nonce mismatch");
			var fingerprint = resPQ.server_public_key_fingerprints.FirstOrDefault(PublicKeys.ContainsKey);
			if (fingerprint == 0) throw new WTException("Couldn't match any server_public_key_fingerprints");
			var publicKey = PublicKeys[fingerprint];
			Helpers.Log(2, $"Selected public key with fingerprint {fingerprint:X}");
			//3)
			long retry_id = 0;
			ulong pq = Helpers.FromBigEndian(resPQ.pq);
			ulong p = Helpers.PQFactorize(pq);
			ulong q = pq / p;
			//4)
			var pqInnerData = new PQInnerDataDc
			{
				pq = resPQ.pq,
				p = Helpers.ToBigEndian(p),
				q = Helpers.ToBigEndian(q),
				nonce = nonce,
				server_nonce = resPQ.server_nonce,
				new_nonce = new Int256(RNG),
				dc = session.DataCenter?.id ?? 0
			};
			if (client.TLConfig?.test_mode == true) pqInnerData.dc += 10000;
			if (session.DataCenter?.flags.HasFlag(DcOption.Flags.media_only) == true) pqInnerData.dc = -pqInnerData.dc;
			byte[] encrypted_data = null;
			{
				//4.1) RSA_PAD(data, server_public_key)
				using var clearStream = new MemoryStream(256);
				using var writer = new BinaryWriter(clearStream);
				byte[] aes_key = new byte[32], zero_iv = new byte[32];
				var n = BigEndianInteger(publicKey.n);
				var e = BigEndianInteger(publicKey.e);
				do
				{
					RNG.GetBytes(aes_key);
					clearStream.Position = 0;
					clearStream.SetLength(256);
					clearStream.Write(aes_key, 0, 32); // write aes_key as prefix for initial Sha256 computation
					writer.WriteTLObject(pqInnerData);
					writer.Flush();
					int clearLength = (int)clearStream.Position - 32;  // length before padding
					if (clearLength > 144) throw new WTException("PQInnerData too big");
					byte[] clearBuffer = new byte[256];
					Buffer.BlockCopy(clearStream.GetInternalBuffer(), 0, clearBuffer, 0, 32 + clearLength);
					RNG.GetBytes(clearBuffer, 32 + clearLength, 192 - clearLength);
					var shaInit = UwpHash.Sha256(clearBuffer, 0, 32 + 192);
					Buffer.BlockCopy(shaInit, 0, clearBuffer, 224, 32);
					Array.Reverse(clearBuffer, 32, 192);
					var aes_encrypted = AES_IGE_EncryptDecrypt(clearBuffer, 32, 224, aes_key, zero_iv, true);
					var hash_aes = UwpHash.Sha256(aes_encrypted, 0, aes_encrypted.Length);
					for (int i = 0; i < 32; i++) // prefix aes_encrypted with temp_key_xor
						clearBuffer[i] = (byte)(aes_key[i] ^ hash_aes[i]);
					Buffer.BlockCopy(aes_encrypted, 0, clearBuffer, 32, aes_encrypted.Length);
					var x = BigEndianInteger(clearBuffer);
					if (x < n) // if good result, encrypt with RSA key:
						encrypted_data = BigInteger.ModPow(x, e, n).To256Bytes();
				} while (encrypted_data == null); // otherwise, repeat the steps
			}
			var serverDHparams = await client.ReqDHParams(pqInnerData.nonce, pqInnerData.server_nonce, pqInnerData.p, pqInnerData.q, fingerprint, encrypted_data);
			//5)
			var localTime = DateTimeOffset.UtcNow;
			if (serverDHparams is not ServerDHParamsOk serverDHparamsOk) throw new WTException("not server_DH_params_ok");
			if (serverDHparamsOk.nonce != nonce) throw new WTException("Nonce mismatch");
			if (serverDHparamsOk.server_nonce != resPQ.server_nonce) throw new WTException("Server Nonce mismatch");
			var (tmp_aes_key, tmp_aes_iv) = ConstructTmpAESKeyIV(resPQ.server_nonce, pqInnerData.new_nonce);
			var answer = AES_IGE_EncryptDecrypt(serverDHparamsOk.encrypted_answer, 0, serverDHparamsOk.encrypted_answer.Length, tmp_aes_key, tmp_aes_iv, false);

			using var answerReader = new BinaryReader(new MemoryStream(answer));
			var answerHash = answerReader.ReadBytes(20);
			var answerObj = answerReader.ReadTLObject();
			if (answerObj is not ServerDHInnerData serverDHinnerData) throw new WTException("not server_DH_inner_data");
			long padding = answerReader.BaseStream.Length - answerReader.BaseStream.Position;
			if (padding >= 16) throw new WTException("Too much pad");
			var calcAnswerHash = UwpHash.Sha1(answer, 20, answer.Length - (int)padding - 20);
			if (!ByteSlicesEqual(calcAnswerHash, 0, answerHash, 0, 20))
				throw new WTException("Answer SHA1 mismatch");
			if (serverDHinnerData.nonce != nonce) throw new WTException("Nonce mismatch");
			if (serverDHinnerData.server_nonce != resPQ.server_nonce) throw new WTException("Server Nonce mismatch");
			var g_a = BigEndianInteger(serverDHinnerData.g_a);
			var dh_prime = BigEndianInteger(serverDHinnerData.dh_prime);
			CheckGoodPrime(dh_prime, serverDHinnerData.g);
			session.lastSentMsgId = 0;
			session.serverTicksOffset = (serverDHinnerData.server_time - localTime).Ticks;
			Helpers.Log(1, $"Time offset: {session.serverTicksOffset} | Server: {serverDHinnerData.server_time.TimeOfDay} UTC | Local: {localTime.TimeOfDay} UTC");
			//6)
			var salt = new byte[256];
			RNG.GetBytes(salt);
			var b = BigEndianInteger(salt);
			var g_b = BigInteger.ModPow(serverDHinnerData.g, b, dh_prime);
			CheckGoodGaAndGb(g_a, dh_prime);
			CheckGoodGaAndGb(g_b, dh_prime);
			var clientDHinnerData = new ClientDHInnerData
			{
				nonce = nonce,
				server_nonce = resPQ.server_nonce,
				retry_id = retry_id,
				g_b = g_b.ToByteArray(true, true)
			};
			{
				using var clearStream = new MemoryStream(384);
				clearStream.Position = 20; // skip SHA1 area (to be patched)
				using var writer = new BinaryWriter(clearStream);
				writer.WriteTLObject(clientDHinnerData);
				writer.Flush();
				int clearLength = (int)clearStream.Length;  // length before padding (= 20 + message_data_length)
				int paddingToAdd = (0x7FFFFFF0 - clearLength) % 16;
				byte[] clearBuffer = new byte[clearLength + paddingToAdd];
				Buffer.BlockCopy(clearStream.GetInternalBuffer(), 0, clearBuffer, 0, clearLength);
				RNG.GetBytes(clearBuffer, clearLength, paddingToAdd);
				var sha = UwpHash.Sha1(clearBuffer, 20, clearLength - 20);
				Buffer.BlockCopy(sha, 0, clearBuffer, 0, 20);

				encrypted_data = AES_IGE_EncryptDecrypt(clearBuffer, 0, clearBuffer.Length, tmp_aes_key, tmp_aes_iv, true);
			}
			var setClientDHparamsAnswer = await client.SetClientDHParams(clientDHinnerData.nonce, clientDHinnerData.server_nonce, encrypted_data);
			//7)
			var gab = BigInteger.ModPow(g_a, b, dh_prime);
			var authKey = gab.ToByteArray(true, true);
			//8)
			var authKeyHash = UwpHash.Sha1(authKey, 0, authKey.Length);
			retry_id = UwpBinaryPrimitives.ReadInt64LittleEndian(authKeyHash, 0); // (auth_key_aux_hash)
			//9)
			if (setClientDHparamsAnswer is not DhGenOk dhGenOk) throw new WTException("not dh_gen_ok");
			if (dhGenOk.nonce != nonce) throw new WTException("Nonce mismatch");
			if (dhGenOk.server_nonce != resPQ.server_nonce) throw new WTException("Server Nonce mismatch");
			var expected_new_nonceN = new byte[32 + 1 + 8];
			Buffer.BlockCopy(pqInnerData.new_nonce.raw, 0, expected_new_nonceN, 0, 32);
			expected_new_nonceN[32] = 1;
			Buffer.BlockCopy(authKeyHash, 0, expected_new_nonceN, 33, 8); // (auth_key_aux_hash)
			var expectedHash = UwpHash.Sha1(expected_new_nonceN, 0, expected_new_nonceN.Length);
			if (!ByteSlicesEqual(dhGenOk.new_nonce_hash1.raw, 0, expectedHash, 4, 16))
				throw new WTException("setClientDHparamsAnswer.new_nonce_hashN mismatch");

			session.authKeyID = UwpBinaryPrimitives.ReadInt64LittleEndian(authKeyHash, 12);
			session.AuthKey = authKey;
			session.Salt = UwpBinaryPrimitives.ReadInt64LittleEndian(pqInnerData.new_nonce.raw, 0) ^ UwpBinaryPrimitives.ReadInt64LittleEndian(resPQ.server_nonce.raw, 0);
			session.OldSalt = session.Salt;
		}

		internal static (byte[] key, byte[] iv) ConstructTmpAESKeyIV(TL.Int128 server_nonce, Int256 new_nonce)
		{
			byte[] tmp_aes_key = new byte[32], tmp_aes_iv = new byte[32];
			var h1 = UwpHash.Sha1(new_nonce.raw, 0, 32, server_nonce.raw, 0, 16);
			Buffer.BlockCopy(h1, 0, tmp_aes_key, 0, 20);
			var h2 = UwpHash.Sha1(server_nonce.raw, 0, 16, new_nonce.raw, 0, 32);
			Buffer.BlockCopy(h2, 0, tmp_aes_key, 20, 12);
			Buffer.BlockCopy(h2, 12, tmp_aes_iv, 0, 8);
			var h3 = UwpHash.Sha1(new_nonce.raw, 0, 32, new_nonce.raw, 0, 32);
			Buffer.BlockCopy(h3, 0, tmp_aes_iv, 8, 20);
			Buffer.BlockCopy(new_nonce.raw, 0, tmp_aes_iv, 28, 4);
			return (tmp_aes_key, tmp_aes_iv);
		}

		internal static void CheckGoodPrime(BigInteger p, int g)
		{
			Helpers.Log(2, "Verifying encryption key safety... (this should happen only once per DC)");
			if (p.GetBitLength() != 2048) throw new WTException("p is not 2048-bit number");
			if (g switch
			{
				2 => p % 8 != 7,
				3 => p % 3 != 2,
				4 => false,
				5 => (int)(p % 5) is not 1 and not 4,
				6 => (int)(p % 24) is not 19 and not 23,
				7 => (int)(p % 7) is not 3 and not 5 and not 6,
				_ => true,
			})
				throw new WTException("Bad prime mod 4g");
			if (SafePrimes.Contains(p)) return;
			if (!p.IsProbablePrime()) throw new WTException("p is not a prime number");
			if (!((p - 1) / 2).IsProbablePrime()) throw new WTException("(p - 1) / 2 is not a prime number");
			SafePrimes.Add(p);
		}

		private static readonly HashSet<BigInteger> SafePrimes = new HashSet<BigInteger>
		{
			new BigInteger(new byte[] // C71CAEB9C6B1C904...
			{
				0x5B, 0xCC, 0x2F, 0xB9, 0xE3, 0xD8, 0x9C, 0x11, 0x03, 0x04, 0xB1, 0x34, 0xF0, 0xAD, 0x4F, 0x6F,
				0xBF, 0x54, 0x24, 0x4B, 0xD0, 0x15, 0x4E, 0x2E, 0xEE, 0x05, 0xB1, 0x35, 0xF6, 0x15, 0x81, 0x0D,
				0x1F, 0x85, 0x29, 0xE9, 0x0C, 0x85, 0x56, 0xD9, 0x59, 0xF9, 0x7B, 0xF4, 0x49, 0x28, 0xED, 0x0D,
				0x05, 0x70, 0xED, 0x5E, 0xFF, 0xA9, 0x7F, 0xF8, 0xA0, 0xBE, 0x3E, 0xE8, 0x15, 0xFC, 0x18, 0xE4,
				0xE4, 0x9A, 0x5B, 0xEF, 0x8F, 0x92, 0xA3, 0x9C, 0xFF, 0xD6, 0xB0, 0x65, 0xC4, 0x6B, 0x9C, 0x16,
				0x8D, 0x17, 0xB1, 0x2D, 0x58, 0x46, 0xDD, 0xB9, 0xB4, 0x65, 0x59, 0x0D, 0x95, 0xED, 0x17, 0xFD,
				0x54, 0x47, 0x28, 0xF1, 0x0E, 0x4E, 0x14, 0xB3, 0x14, 0x2A, 0x4B, 0xA8, 0xD8, 0x74, 0xBA, 0x0D,
				0x41, 0x6B, 0x0F, 0x6B, 0xB5, 0x53, 0x27, 0x16, 0x7E, 0x90, 0x51, 0x10, 0x81, 0x95, 0xA6, 0xA4,
				0xA4, 0xF9, 0x7C, 0xE6, 0xBE, 0x60, 0x90, 0x3A, 0x4F, 0x3C, 0x8E, 0x37, 0x9B, 0xFA, 0x08, 0x07,
				0x88, 0x49, 0xCC, 0xC8, 0x4A, 0x1D, 0xCD, 0x5B, 0x1D, 0x94, 0x2A, 0xBB, 0x96, 0xFE, 0x77, 0x24,
				0x64, 0x5F, 0x59, 0x8C, 0xAF, 0x8F, 0xF1, 0x54, 0x84, 0x32, 0x69, 0x29, 0x51, 0x46, 0x97, 0xDC,
				0xAB, 0x13, 0x6B, 0x6B, 0xFE, 0xD4, 0x8C, 0xC6, 0x5A, 0x70, 0x58, 0x94, 0xF6, 0x51, 0xFD, 0x20,
				0x37, 0x7C, 0xCE, 0x4C, 0xD4, 0xAE, 0x43, 0x95, 0x13, 0x25, 0xC9, 0x0A, 0x6E, 0x6F, 0x33, 0xFA,
				0xDB, 0xF4, 0x30, 0x25, 0xD2, 0x93, 0x94, 0x22, 0x58, 0x40, 0xC1, 0xA7, 0x0A, 0x8A, 0x19, 0x48,
				0x0F, 0x93, 0x3D, 0x56, 0x37, 0xD0, 0x34, 0x49, 0xC1, 0x21, 0x3E, 0x8E, 0x23, 0x40, 0x0D, 0x98,
				0x73, 0x3F, 0xF1, 0x70, 0x2F, 0x52, 0x6C, 0x8E, 0x04, 0xC9, 0xB1, 0xC6, 0xB9, 0xAE, 0x1C, 0xC7, 0x00
			})
		};

		internal static void CheckGoodGaAndGb(BigInteger g, BigInteger dh_prime)
		{
			if (g.GetBitLength() < 2048 - 64 || (dh_prime - g).GetBitLength() < 2048 - 64)
				throw new WTException("g^a or g^b is not between 2^{2048-64} and dh_prime - 2^{2048-64}");
		}

		/// <summary>Load a specific Telegram server public key</summary>
		/// <param name="pem">A string starting with <c>-----BEGIN RSA PUBLIC KEY-----</c></param>
		public static void LoadPublicKey(string pem)
		{
			var (modulus, exponent) = ParseRsaPublicKeyPem(pem);
			var publicKey = new RSAPublicKey { n = modulus, e = exponent };
			var bareData = publicKey.ToBytes();
			var sha = UwpHash.Sha1(bareData, 4, bareData.Length - 4);
			var fingerprint = UwpBinaryPrimitives.ReadInt64LittleEndian(sha, 12); // 64 lower-order bits of SHA1
			PublicKeys[fingerprint] = publicKey;
			Helpers.Log(1, $"Loaded a public key with fingerprint {fingerprint:X}");
		}

		private static void LoadDefaultPublicKeys()
		{
			// Production Public Key (D09D1D85DE64FD85)
			LoadPublicKey(@"-----BEGIN RSA PUBLIC KEY-----
MIIBCgKCAQEA6LszBcC1LGzyr992NzE0ieY+BSaOW622Aa9Bd4ZHLl+TuFQ4lo4g
5nKaMBwK/BIb9xUfg0Q29/2mgIR6Zr9krM7HjuIcCzFvDtr+L0GQjae9H0pRB2OO
62cECs5HKhT5DZ98K33vmWiLowc621dQuwKWSQKjWf50XYFw42h21P2KXUGyp2y/
+aEyZ+uVgLLQbRA1dEjSDZ2iGRy12Mk5gpYc397aYp438fsJoHIgJ2lgMv5h7WY9
t6N/byY9Nw9p21Og3AoXSL2q/2IJ1WRUhebgAdGVMlV1fkuOQoEzR7EdpqtQD9Cs
5+bfo3Nhmcyvk5ftB0WkJ9z6bNZ7yxrP8wIDAQAB
-----END RSA PUBLIC KEY-----");
			// Test Public Key (B25898DF208D2603)
			LoadPublicKey(@"-----BEGIN RSA PUBLIC KEY-----
MIIBCgKCAQEAyMEdY1aR+sCR3ZSJrtztKTKqigvO/vBfqACJLZtS7QMgCGXJ6XIR
yy7mx66W0/sOFa7/1mAZtEoIokDP3ShoqF4fVNb6XeqgQfaUHd8wJpDWHcR2OFwv
plUUI1PLTktZ9uW2WE23b+ixNwJjJGwBDJPQEQFBE+vfmH0JP503wr5INS1poWg/
j25sIWeYPHYeOrFp/eXaqhISP6G+q2IeTaWTXpwZj4LzXq5YOpk4bYEQ6mvRq7D1
aHWfYmlEGepfaYR8Q0YqvvhYtMte3ITnuSJs171+GDqpdKcSwHnd6FudwGO4pcCO
j4WcDuXc2CTHgH8gFTNhp/Y8/SpDOhvn9QIDAQAB
-----END RSA PUBLIC KEY-----");
		}

		public static byte[] EncryptDecryptMessage(byte[] input, int inputOffset, int inputLength, bool encrypt, int x, byte[] authKey, byte[] msgKey, int msgKeyOffset)
		{
			byte[] aes_key = new byte[32], aes_iv = new byte[32];
			var sha256_a = UwpHash.Sha256((msgKey, msgKeyOffset, 16), (authKey, x, 36));
			var sha256_b = UwpHash.Sha256((authKey, 40 + x, 36), (msgKey, msgKeyOffset, 16));
			Buffer.BlockCopy(sha256_a, 0, aes_key, 0, 8);
			Buffer.BlockCopy(sha256_b, 8, aes_key, 8, 16);
			Buffer.BlockCopy(sha256_a, 24, aes_key, 24, 8);
			Buffer.BlockCopy(sha256_b, 0, aes_iv, 0, 8);
			Buffer.BlockCopy(sha256_a, 8, aes_iv, 8, 16);
			Buffer.BlockCopy(sha256_b, 24, aes_iv, 24, 8);
			return AES_IGE_EncryptDecrypt(input, inputOffset, inputLength, aes_key, aes_iv, encrypt);
		}

		public static byte[] AES_IGE_EncryptDecrypt(byte[] input, int inputOffset, int inputLength, byte[] aes_key, byte[] aes_iv, bool encrypt)
		{
			if (inputLength % 16 != 0) throw new WTException("AES_IGE input size not divisible by 16");

			var engine = UwpHash.CreateAesEngine(aes_key, encrypt);
			var output = new byte[inputLength];
			var prev = new byte[32];
			if (encrypt)
			{
				Buffer.BlockCopy(aes_iv, 0, prev, 0, 32);
			}
			else
			{
				Buffer.BlockCopy(aes_iv, 0, prev, 16, 16);
				Buffer.BlockCopy(aes_iv, 16, prev, 0, 16);
			}

			var inBlock = new byte[16];
			var xorBlock = new byte[16];
			var outBlock = new byte[16];
			for (int blockOff = 0; blockOff < inputLength; blockOff += 16)
			{
				Buffer.BlockCopy(input, inputOffset + blockOff, inBlock, 0, 16);
				for (int j = 0; j < 16; j++)
					xorBlock[j] = (byte)(inBlock[j] ^ prev[j]);
				engine.ProcessBlock(xorBlock, 0, outBlock, 0);
				for (int j = 0; j < 16; j++)
				{
					byte res = (byte)(outBlock[j] ^ prev[16 + j]);
					output[blockOff + j] = res;
					prev[j] = res;
					prev[16 + j] = inBlock[j];
				}
			}
			return output;
		}

#if OBFUSCATION
		public sealed class AesCtr : IDisposable
		{
			private readonly Org.BouncyCastle.Crypto.IBlockCipher _engine;
			private readonly byte[] _ivec;
			private readonly byte[] _ecount = new byte[16];
			private int _num;

			public AesCtr(byte[] key, byte[] ivec)
			{
				_engine = UwpHash.CreateAesEngine(key, true);
				_ivec = ivec;
			}

			public void Dispose() { }

			public void EncryptDecrypt(byte[] buffer, int offset, int count)
			{
				for (int i = 0; i < count; i++)
				{
					if (_num == 0)
					{
						_engine.ProcessBlock(_ivec, 0, _ecount, 0);
						for (int n = 15; n >= 0; n--) // increment big-endian counter
							if (++_ivec[n] != 0) break;
					}
					buffer[offset + i] ^= _ecount[_num];
					_num = (_num + 1) % 16;
				}
			}
		}

		// see https://core.telegram.org/mtproto/mtproto-transports#transport-obfuscation
		internal static (AesCtr, AesCtr, byte[]) InitObfuscation(byte[] secret, byte protocolId, int dcId)
		{
			byte[] preamble = new byte[64];
			do
				RNG.GetBytes(preamble, 0, 58);
			while (preamble[0] == 0xef ||
				UwpBinaryPrimitives.ReadUInt32LittleEndian(preamble, 0) is 0x44414548 or 0x54534f50 or 0x20544547 or 0x4954504f or 0x02010316 or 0xdddddddd or 0xeeeeeeee ||
				UwpBinaryPrimitives.ReadInt32LittleEndian(preamble, 4) == 0);
			preamble[62] = preamble[56]; preamble[63] = preamble[57];
			preamble[56] = preamble[57] = preamble[58] = preamble[59] = protocolId;
			preamble[60] = (byte)dcId; preamble[61] = (byte)(dcId >> 8);

			byte[] recvKey = Compat.Slice(preamble, 8, 32), recvIV = Compat.Slice(preamble, 40, 16);
			Array.Reverse(preamble, 8, 48);
			byte[] sendKey = Compat.Slice(preamble, 8, 32), sendIV = Compat.Slice(preamble, 40, 16);
			if (secret != null)
			{
				sendKey = UwpHash.Sha256((sendKey, 0, 32), (secret, 0, 16));
				recvKey = UwpHash.Sha256((recvKey, 0, 32), (secret, 0, 16));
			}
			var sendCtr = new AesCtr(sendKey, sendIV);
			var recvCtr = new AesCtr(recvKey, recvIV);
			var encrypted = (byte[])preamble.Clone();
			sendCtr.EncryptDecrypt(encrypted, 0, encrypted.Length);
			for (int i = 56; i < 64; i++)
				preamble[i] = encrypted[i];
			return (sendCtr, recvCtr, preamble);
		}
#endif

		internal static async Task<InputCheckPasswordSRP> Check2FA(Account_Password accountPassword, Func<Task<string>> getPassword)
		{
			if (accountPassword.current_algo is not PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow algo)
				if (accountPassword.current_algo == null && (algo = accountPassword.new_algo as PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow) != null)
				{
					int salt1len = algo.salt1.Length;
					Array.Resize(ref algo.salt1, salt1len + 32);
					RNG.GetBytes(algo.salt1, salt1len, 32);
				}
				else
					throw new WTException("2FA authentication uses an unsupported algo: " + accountPassword.current_algo?.GetType().Name);

			var g = new BigInteger(algo.g);
			var p = BigEndianInteger(algo.p);
			var validTask = Task.Run(() => CheckGoodPrime(p, algo.g));

			Helpers.Log(3, $"This account has enabled 2FA. A password is needed. {accountPassword.hint}");
			var passwordBytes = Encoding.UTF8.GetBytes(await getPassword());

			var hash = UwpHash.Sha256((algo.salt1, 0, algo.salt1.Length), (passwordBytes, 0, passwordBytes.Length), (algo.salt1, 0, algo.salt1.Length));
			hash = UwpHash.Sha256((algo.salt2, 0, algo.salt2.Length), (hash, 0, 32), (algo.salt2, 0, algo.salt2.Length));
			var pbkdf2 = PBKDF2_SHA512(hash, algo.salt1, 100000, 64);
			var xBytes = UwpHash.Sha256((algo.salt2, 0, algo.salt2.Length), (pbkdf2, 0, 64), (algo.salt2, 0, algo.salt2.Length));
			var x = BigEndianInteger(xBytes);

			var v = BigInteger.ModPow(g, x, p);
			if (accountPassword.current_algo == null) // we're computing a new password
			{
				await validTask;
				return new InputCheckPasswordSRP { A = v.To256Bytes() };
			}

			var g_b = BigEndianInteger(accountPassword.srp_B);
			var g_b_256 = g_b.To256Bytes();
			var g_256 = g.To256Bytes();

			var k = BigEndianInteger(UwpHash.Sha256((algo.p, 0, 256), (g_256, 0, 256)));

			var k_v = (k * v) % p;
			var a = BigEndianInteger(new Int256(RNG).raw);
			var g_a = BigInteger.ModPow(g, a, p);
			var g_a_256 = g_a.To256Bytes();

			var u = BigEndianInteger(UwpHash.Sha256((g_a_256, 0, 256), (g_b_256, 0, 256)));

			var t = (g_b - k_v) % p; //(positive modulo, if the result is negative increment by p)
			if (t.Sign < 0) t += p;
			var s_a = BigInteger.ModPow(t, a + u * x, p);
			var k_a = UwpHash.Sha256(s_a.To256Bytes(), 0, 32);

			hash = UwpHash.Sha256(algo.p, 0, algo.p.Length);
			var h2 = UwpHash.Sha256(g_256, 0, g_256.Length);
			for (int i = 0; i < 32; i++) hash[i] ^= h2[i];
			var hs1 = UwpHash.Sha256(algo.salt1, 0, algo.salt1.Length);
			var hs2 = UwpHash.Sha256(algo.salt2, 0, algo.salt2.Length);
			var m1 = UwpHash.Sha256(
				(hash, 0, 32),
				(hs1, 0, 32),
				(hs2, 0, 32),
				(g_a_256, 0, 256),
				(g_b_256, 0, 256),
				(k_a, 0, 32));

			await validTask;
			return new InputCheckPasswordSRP { A = g_a_256, M1 = m1, srp_id = accountPassword.srp_id };
		}

		private static byte[] PBKDF2_SHA512(byte[] password, byte[] salt, int iterationCount, int numBytesRequested)
		{
			byte[] retVal = new byte[numBytesRequested];
			int numBytesWritten = 0;
			int numBytesRemaining = numBytesRequested;

			byte[] saltWithBlockIndex = new byte[checked(salt.Length + sizeof(uint))];
			Buffer.BlockCopy(salt, 0, saltWithBlockIndex, 0, salt.Length);
			int sLen = saltWithBlockIndex.Length;

			for (uint blockIndex = 1; numBytesRemaining > 0; blockIndex++)
			{
				saltWithBlockIndex[sLen - 4] = (byte)(blockIndex >> 24);
				saltWithBlockIndex[sLen - 3] = (byte)(blockIndex >> 16);
				saltWithBlockIndex[sLen - 2] = (byte)(blockIndex >> 8);
				saltWithBlockIndex[sLen - 1] = (byte)blockIndex;

				byte[] U_iter = UwpHash.HmacSha512(password, saltWithBlockIndex, 0, sLen);
				byte[] T_blockIndex = (byte[])U_iter.Clone();

				for (int iter = 1; iter < iterationCount; iter++)
				{
					U_iter = UwpHash.HmacSha512(password, U_iter, 0, U_iter.Length);
					for (int j = U_iter.Length - 1; j >= 0; j--)
						T_blockIndex[j] ^= U_iter[j];
				}

				int numBytesToCopy = Math.Min(numBytesRemaining, T_blockIndex.Length);
				Buffer.BlockCopy(T_blockIndex, 0, retVal, numBytesWritten, numBytesToCopy);
				numBytesWritten += numBytesToCopy;
				numBytesRemaining -= numBytesToCopy;
			}
			return retVal;
		}
	}

	internal sealed class AES_IGE_Stream : Helpers.IndirectStream
	{
		private readonly Org.BouncyCastle.Crypto.IBlockCipher _engine;
		private readonly byte[] _prevBytes;

		public AES_IGE_Stream(Stream stream, long size, byte[] key, byte[] iv) : this(stream, key, iv, false) { ContentLength = size; }
		public AES_IGE_Stream(Stream stream, byte[] key, byte[] iv, bool encrypt) : base(stream)
		{
			_engine = UwpHash.CreateAesEngine(key, encrypt);
			if (encrypt) _prevBytes = (byte[])iv.Clone();
			else { _prevBytes = new byte[32]; Buffer.BlockCopy(iv, 0, _prevBytes, 16, 16); Buffer.BlockCopy(iv, 16, _prevBytes, 0, 16); }
		}

		public override long Length => (base.Length + 15) & ~15L;
		public override bool CanSeek => false;
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override int Read(byte[] buffer, int offset, int count)
		{
			count = _innerStream.Read(buffer, offset, count);
			if (count == 0) return 0;
			Process(buffer, offset, count);
			if (ContentLength.HasValue && _innerStream.Position == _innerStream.Length)
				return count - (int)(_innerStream.Position - ContentLength.Value);
			return (count + 15) & ~15;
		}

		public override void Write(byte[] buffer, int offset, int count)
		{
			Process(buffer, offset, count);
			if (ContentLength.HasValue && _innerStream.Position + count > ContentLength)
				count -= (int)(_innerStream.Position + count - ContentLength.Value);
			_innerStream.Write(buffer, offset, count);
		}

		public void Process(byte[] buffer, int offset, int count)
		{
			count = (count + 15) & ~15;
			var inBlock = new byte[16];
			var outBlock = new byte[16];
			for (int pos = 0; pos < count; pos += 16)
			{
				Buffer.BlockCopy(buffer, offset + pos, inBlock, 0, 16);
				for (int j = 0; j < 16; j++)
					_prevBytes[j] ^= inBlock[j];
				_engine.ProcessBlock(_prevBytes, 0, outBlock, 0);
				for (int j = 0; j < 16; j++)
				{
					byte res = (byte)(outBlock[j] ^ _prevBytes[16 + j]);
					_prevBytes[j] = res;
					_prevBytes[16 + j] = inBlock[j];
					buffer[offset + pos + j] = res;
				}
			}
		}
	}
}
