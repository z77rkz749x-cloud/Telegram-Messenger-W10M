// 
// Pure C# UWP SRP helper ported from TelegramClient.WP81/Utils/SRP.cs
// Uses WinRT KeyDerivationAlgorithmProvider (Pbkdf2Sha512) without any C++ component.
// 
using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
using Windows.Storage.Streams;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Telegram.Api.TL;

namespace TelegramClient.UWP.Utils
{
    public static class SRP
    {
        public static byte[] GetBigIntegerBytes(BigInteger value)
        {
            byte[] bytes = value.ToByteArray();
            if (bytes.Length > 256)
            {
                byte[] correctedAuth = new byte[256];
                Array.Copy(bytes, bytes.Length - 256, correctedAuth, 0, 256);
                return correctedAuth;
            }
            if (bytes.Length < 256)
            {
                byte[] correctedAuth = new byte[256];
                Array.Copy(bytes, 0, correctedAuth, 256 - bytes.Length, bytes.Length);
                return correctedAuth;
            }
            return bytes;
        }

        private static byte[] Pbkdf2Sha512(byte[] password, byte[] salt, uint iterations, uint length)
        {
            var provider = KeyDerivationAlgorithmProvider.OpenAlgorithm(KeyDerivationAlgorithmNames.Pbkdf2Sha512);
            var key = provider.CreateKey(password.AsBuffer());
            var parameters = KeyDerivationParameters.BuildForPbkdf2(salt.AsBuffer(), iterations);
            IBuffer derived = CryptographicEngine.DeriveKeyMaterial(key, parameters, length);
            return derived.ToArray();
        }

        public static TLString GetX(TLString password, TLPasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow algo)
        {
            var xBytes = Telegram.Api.Helpers.Utils.ComputeSHA256(TLUtils.Combine(algo.Salt1.Data, password.Data, algo.Salt1.Data));
            xBytes = Telegram.Api.Helpers.Utils.ComputeSHA256(TLUtils.Combine(algo.Salt2.Data, xBytes, algo.Salt2.Data));
            xBytes = Pbkdf2Sha512(xBytes, algo.Salt1.Data, 100000, 64);
            xBytes = Telegram.Api.Helpers.Utils.ComputeSHA256(TLUtils.Combine(algo.Salt2.Data, xBytes, algo.Salt2.Data));

            return TLString.FromBigEndianData(xBytes);
        }

        public static TLInputCheckPasswordBase GetCheck(TLString xStr, TLLong srpId, TLString srpB, TLPasswordKdfAlgoBase algoBase)
        {
            var algo = algoBase as TLPasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow;
            if (algo == null)
            {
                return new TLInputCheckPasswordEmpty();
            }

            if (xStr == null || srpB == null || srpB.Data.Length == 0 || !TLUtils.CheckPrime(algo.P.Data, algo.G.Value))
            {
                return new TLInputCheckPasswordEmpty();
            }

            var g = new BigInteger(1, algo.G.ToBytes().Reverse().ToArray());
            var gBytes = GetBigIntegerBytes(g);

            var p = new BigInteger(1, algo.P.Data);
            var pBytes = GetBigIntegerBytes(p);

            var kBytes = Telegram.Api.Helpers.Utils.ComputeSHA256(TLUtils.Combine(pBytes, gBytes));
            var k = new BigInteger(1, kBytes);

            var x = new BigInteger(1, xStr.Data);

            var aBytes = new byte[256];
            var secureRandom = new SecureRandom();
            secureRandom.NextBytes(aBytes);
            var a = new BigInteger(1, aBytes);

            var A = g.ModPow(a, p);
            var ABytes = GetBigIntegerBytes(A);

            var B = new BigInteger(1, srpB.Data);
            if (B.CompareTo(BigInteger.Zero) <= 0 || B.CompareTo(p) >= 0)
            {
                return null;
            }
            var BBytes = GetBigIntegerBytes(B);

            var uBytes = Telegram.Api.Helpers.Utils.ComputeSHA256(TLUtils.Combine(ABytes, BBytes));
            var u = new BigInteger(1, uBytes);
            if (u.CompareTo(BigInteger.Zero) == 0)
            {
                return null;
            }

            var Bkgx = B.Subtract(k.Multiply(g.ModPow(x, p)).Mod(p));
            if (Bkgx.CompareTo(BigInteger.Zero) < 0)
            {
                Bkgx = Bkgx.Add(p);
            }
            if (!TLUtils.CheckGaAndGb(Bkgx, p))
            {
                return null;
            }

            var S = Bkgx.ModPow(a.Add(u.Multiply(x)), p);
            var SBytes = GetBigIntegerBytes(S);

            var KBytes = Telegram.Api.Helpers.Utils.ComputeSHA256(SBytes);

            var pHash = Telegram.Api.Helpers.Utils.ComputeSHA256(algo.P.Data);
            var gHash = Telegram.Api.Helpers.Utils.ComputeSHA256(gBytes);
            for (var i = 0; i < pHash.Length; i++)
            {
                pHash[i] = (byte)(gHash[i] ^ pHash[i]);
            }

            var M1 = Telegram.Api.Helpers.Utils.ComputeSHA256(TLUtils.Combine(
                pHash,
                Telegram.Api.Helpers.Utils.ComputeSHA256(algo.Salt1.Data),
                Telegram.Api.Helpers.Utils.ComputeSHA256(algo.Salt2.Data),
                ABytes,
                BBytes,
                KBytes));

            return new TLInputCheckPasswordSRP
            {
                SRPId = srpId,
                A = TLString.FromBigEndianData(ABytes),
                M1 = TLString.FromBigEndianData(M1)
            };
        }
    }
}
