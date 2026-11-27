using System;
using System.IO;
using System.IO.Compression;
using TelegramClient.UWP.Media;
using TelegramClient.UWP.Media.Tgs;
using TelegramClient.UWP.Media.Webp;

namespace WebpSelfTest
{
    internal static class Program
    {
        private static int Main()
        {
            Verify(
                "lossy-1x1.webp",
                "UklGRjoAAABXRUJQVlA4IC0AAADQAQCdASoBAAEAAgA0JYgCdaoD+AIDsAD+xO//mwK5rn3+//Z3fp3fp3f3vgAA",
                1, 1, expectTransparent: false);

            Verify(
                "lossless-alpha-13x7.webp",
                "UklGRvYBAABXRUJQVlA4TOkBAAAvDIABENfiVgFAKYmitSla2mtoawkOWoQkcArCghwcogajQSrhwEVcdBNHcdH5wkXEUXFwERQnf+Hp4iKIv+FWATAtue+u6+ogk4haGoKmxoaCcHH5GXX+g3sxcXBwEMTFBxAU30HBWVzEwUFRcKQAgE3Nm5kmvV6vfhssbMSC5AKycQFXcQaHcAG3sLNQtg6gSKRP0p8B40AwxCYHx+aXmD8cK7AJyGeBCSGZG90dkeCNKxVOdEeTgXk/FCBlRUEiH2yTdwl2H9px2VRSAdZCTrHxzYIzz5W7GqkCqIa45PQz0JIfis5EXRqMF3Gs5Rt6IN+BCZcZV055L6PHD2tFYhtm8Fw+Iefy8MVNlq7p/pvwlWbtdskMFLwGAaG+57FsuGLXg7NUGca0yts7/eUbvlNCbhbzi81TLeD5nh8STTQLvduNSrSKLzx3nWrbvN59xTX6HiOZcHm9fmiLXhDccyg+AwE1uZLZCDz+/xqUjk2mV9sx7frwx3RDpexdf3WtXjAF7nddlK1evx1hU3AQAADZ5m/bts3Zth3R/9hevhivB6Eh4P/bG2E1PzFFArjvF7TqxpZEgo/DMl1xIlumoOdx1cgWap7CwK/Tetgp54ptDv2cN/NJv5lP1Xu/6248m4661UypNQAA",
                13, 7, expectTransparent: true);

            Verify(
                "lossy-alpha-17x19.webp",
                "UklGRhwCAABXRUJQVlA4WAoAAAAQAAAAEAAAEgAAQUxQSKsAAAANH4GgYdO863L/WpBIEBEx/+vw4kMpCgWFFEOIgLZxNgccBmCbNhpjO+bFsuP/n3SgL0T0H4EhKCpDrDvqGeNpHI77zWoB+X2e98t5cMukZIgkqpoPZtRAEVINfowSg4pImTMOSlFYquaAHUlYzDR1B7ClIJffWMO6iJSWK1i6l7QD84Y1MJM0AUzlhXbgT6kO06lvLF4dou23qvbhRfNeGv3oLN70bRKukwAAVlA4IEkBAABQCQCdASoRABMAPpFAmkklo6KhKAqosBIJZgCdbok1P6b+JPMqxA2iQu4yT+s3QQfsl7Kv6gawD6EH7AdayA3ObFV84j/fugPHCr2d/LuT/AAg1QDN89U2Z0/NyohY4J9JvCSvf0neNkGV38kqeM4KWkeGjnZdIRaFfdcVIPGm6ztyJeA+qGfbWUjzkFNz1O68LsVvl+J+imYg80KnlX/8bvY84mnqyu3Y/QnFOjCoWCUVCsj/QKEXf8WKJIS5+mRkf/Vz89IsRUf55F/8d8rVm8GvOeBxuX7jIG/2aQs//JZuKfo0d59QDE5fdVb+h011ZObeSHG+/FwdzRBR9rXnuhLyavGLNYi3GSzJV442y/4Z6OsSZx/Uo/2dmFsuseTDJR4j0Bd9fXgs8UdYjWRLZy3Zp6wSsTPHPi/dW+1G9CB6FnuM66dAAAA=",
                17, 19, expectTransparent: true);

            Verify(
                "anim-blend-dispose.webp",
                "UklGRiYFAABXRUJQVlA4WAoAAAASAAAADwAACwAAQU5JTQYAAACAgID/AgBBTk1GtAMAAAAAAAAAAA8AAAsAACgAAABWUDhMnAMAAC8PwAIQ/wVnAYBL6WofQxekFByJthRNLlFDHYRXn+AhRBEYQS0SFEIR8RiyRHB5DDp4CiLncHD4hvegPNDzMT3Ac1EUBM9BnosInpMiXAX4byXf9zv/c463LtAiFFFQEgVCcSFdKrEjRUHiGcIgiNIyorxt1023y+ILCE46OAsugoPgG/gI4gu4CFcBaDvNEdtLmtrmQpa2XNo6XHBozRqcWrt0qlN3/QDBH/AbnFz8AQfByUEEISA8QOTNgxcoKF4wgZhEotEYtmGYAI0GLIoLYd3OslMmQJ8fzDokEqr4mIIhwBlCsOEaX2TQsOwxUkAyhOGTZ/ZtciiBiB6rjjSJQn6JscbJyDkOwqz7VzFa9SaPPYhtt0QOWdHX/mQkKKYsSz5qU3EDP5GUvaukjuHIMQCwJgjPthFFmCsT8lhRpI04xNFBw6aUpg09ISKE0ywQk2MwIoauohSQmflP58zRmSn4mgHRP7gccxY3R+URyZUKFkFIjmo/zsiSab9nGWjEuaRNIfqPVSyHuEMHAjHql5qGa4ubfA/W6f7lhM4XwQTZ4GHegcZn3N5BHhWF8wZfED6J6aHEnZQHzIb/mvXpJTDz6VOZu/JI+suF8O6s2DI94WHp13u7WLh4jzJtKfDbcKR7k33YxVLWs9J1B2lLI1ysF6RcvJDhuBnO7hDWA91BfeNrE1GnaMxOa+lnRhinstpYNEzDnbJPQWTQ0tzf0+RX1uuImq5ebft5mooC0Sm8fIBmY2mxDmwZktPlaahvExq2vT6SqA6NUe4gbFVTCJEHTdxw9GCYSwbKXWQ/SHe9Z6Lx7dRLG8VjJP330N9zL3dl1+hoj4qLDTqcn4we+RXGZJnEjVjjwlVtZD6Fms9WTOzq+YFmcN8nXzs8i/f375W0HaAPHvuxySl5VIHfu5p3/cgnX8EbjngF7PhdLRsXva/78IPLN+zJbQPEAAAIJrZt27Zt27btmm3bto03I/ofi7vXnzCq2OgzS2mIn7v9o4c/DEth8+sFJPDb5fbcC4jA0zhdKi7u//F4fboMThEZvBYZA/19s7c03pzPlFs9OiEZ+n6xOZvWU5+ptjuUHDzw+XRtMiSnqzrZbZLQUb/3h8tjcdFF7aUxWj4R8nG1s9BaGJpQ0ZgXzsYCns42ZnobsgIyauvSg5BftwcrE4PdNSnBuU2VSRGv51vzQ6MDHeWxkSVtxVHxJ6tT/SPDfS0FYYlVndmBqUFOTUY+AQAAAgAAAQAABwAABQAAUAAAAVZQOEwmAQAALwdAARB/wUQBwCgfsAliEj9gPxDBn4hgEoPN4gM02ER8gtWiwZXllSMurA7WNsbK9g+mDQAEGWxYNDiDc8pm1XmKXqDRYrFRGJETCIwL+IDGSEQGD9BpvMBCAK0wTzbY5Msf9GUymuwc8y6Td4Uuk+RJkidRkpQkjFSBpq3qeKH7FPUZGBAJNlIgnlapNqdEFp+qGnrtopkmETOJ0GUdIwSZHiICfhnh3THRm2cHb/jVc75bKbFYd+kGkN4V1hSF/mwc01lE4zNK6Yzf7sI85h/VXsUZpEtXy7HezWeU3TT45HhvZHh0/77Vr8yPxSNPcqW8pzQIAIMAAMsmb9v+bET0P8b9516A80LKsncdiNH4mfPKSXhMUVnQb+u7sM7uJUmboI0B",
                16, 12, expectTransparent: false);

            VerifyOpusRoundTrip();
            VerifyTgsAnimatedStickers();

            Console.WriteLine("All WebP + PNG + Opus + TGS self-tests passed.");
            return 0;
        }

        private static void VerifyTgsAnimatedStickers()
        {
            for (int v = 0; v < 3; v++)
            {
                byte[] tgs = TgsLottieDecoder.CreateSampleTgsSticker(v);
                if (!TgsLottieDecoder.IsTgs(tgs))
                    throw new Exception("tgs-sample-" + v + ": IsTgs returned false");

                DecodedTgsAnimation anim;
                if (!TgsLottieDecoder.TryDecode(tgs, 64, 24, out anim) || anim == null)
                    throw new Exception("tgs-sample-" + v + ": TryDecode failed");

                if (anim.Width != 64 || anim.Height != 64 || anim.FrameCount < 8)
                    throw new Exception("tgs-sample-" + v + ": unexpected dimensions/frames");

                // Ensure frames actually contain visible artwork and motion between frame 0 and mid-frame
                int nonZeroAlpha = 0;
                int diffBytes = 0;
                byte[] f0 = anim.FramesBgra[0];
                byte[] fMid = anim.FramesBgra[anim.FrameCount / 2];
                for (int i = 0; i < f0.Length; i += 4)
                {
                    if (f0[i + 3] > 20) nonZeroAlpha++;
                    if (Math.Abs(f0[i] - fMid[i]) + Math.Abs(f0[i + 1] - fMid[i + 1]) + Math.Abs(f0[i + 2] - fMid[i + 2]) + Math.Abs(f0[i + 3] - fMid[i + 3]) > 16)
                        diffBytes++;
                }
                if (nonZeroAlpha < 120)
                    throw new Exception("tgs-sample-" + v + ": blank rendered frame");
                if (diffBytes < 20)
                    throw new Exception("tgs-sample-" + v + ": frames did not animate");

                byte[] png = PngEncoder.EncodeRgba(anim.Width, anim.Height, anim.Frame0Rgba);
                if (png == null || png.Length < 100)
                    throw new Exception("tgs-sample-" + v + ": failed PNG encode of frame 0");

                Console.WriteLine($"OK tgs-sample-{v}: {anim.Width}x{anim.Height} x{anim.FrameCount} @ {anim.FrameRate}fps (visPx={nonZeroAlpha}, deltaPx={diffBytes}, png0={png.Length}B)");
            }
        }

        private static void VerifyOpusRoundTrip()
        {
            const int sampleRate = 16000;
            const int numSamples = sampleRate; // 1.0 second
            byte[] wav = new byte[44 + numSamples * 2];
            using (var ms = new MemoryStream(wav))
            using (var bw = new BinaryWriter(ms, System.Text.Encoding.ASCII, true))
            {
                bw.Write(new[] { 'R', 'I', 'F', 'F' });
                bw.Write(36 + numSamples * 2);
                bw.Write(new[] { 'W', 'A', 'V', 'E' });
                bw.Write(new[] { 'f', 'm', 't', ' ' });
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(new[] { 'd', 'a', 't', 'a' });
                bw.Write(numSamples * 2);
                for (int i = 0; i < numSamples; i++)
                {
                    short s = (short)(14000.0 * Math.Sin(2.0 * Math.PI * 440.0 * i / sampleRate));
                    bw.Write(s);
                }
            }

            var (ogg, dur, waveform) = OpusWavEncoder.EncodeWavBytesToOggOpus(wav);
            if (ogg == null || ogg.Length < 40 || ogg[0] != 'O' || ogg[1] != 'g' || ogg[2] != 'g' || ogg[3] != 'S')
                throw new Exception("Opus encoder failed OggS check");
            if (dur != 1)
                throw new Exception("Opus encoder duration mismatch: " + dur);
            if (waveform == null || waveform.Length != 63)
                throw new Exception("Opus waveform length mismatch");

            byte[] decodedWav = OpusWavDecoder.DecodeOggOpusToWavBytes(ogg);
            if (decodedWav == null || decodedWav.Length < 1000 || decodedWav[0] != 'R' || decodedWav[8] != 'W')
                throw new Exception("Opus decoder failed WAV round-trip");

            Console.WriteLine($"OK opus-roundtrip: ogg={ogg.Length} bytes, dur={dur}s, waveform={waveform.Length} bytes, decodedWav={decodedWav.Length} bytes");
        }

        private static void Verify(string name, string base64, int expectedW, int expectedH, bool expectTransparent)
        {
            byte[] webp = Convert.FromBase64String(base64);
            if (!WebpDecoder.IsWebp(webp))
                throw new Exception(name + ": IsWebp failed");

            int w, h;
            byte[] rgba;
            if (!WebpDecoder.TryDecode(webp, out w, out h, out rgba))
                throw new Exception(name + ": TryDecode failed");

            if (w != expectedW || h != expectedH)
                throw new Exception($"{name}: dims {w}x{h} != {expectedW}x{expectedH}");

            if (rgba == null || rgba.Length != w * h * 4)
                throw new Exception(name + ": rgba length mismatch");

            bool hasAlphaLess255 = false;
            bool hasNonZeroColor = false;
            for (int i = 0; i < rgba.Length; i += 4)
            {
                if (rgba[i + 0] != 0 || rgba[i + 1] != 0 || rgba[i + 2] != 0)
                    hasNonZeroColor = true;
                if (rgba[i + 3] < 255)
                    hasAlphaLess255 = true;
            }
            if (!hasNonZeroColor)
                throw new Exception(name + ": all-zero RGB");
            if (expectTransparent && !hasAlphaLess255)
                throw new Exception(name + ": expected non-opaque alpha channel");

            byte[] png = PngEncoder.EncodeRgba(w, h, rgba);
            if (png == null || png.Length < 45)
                throw new Exception(name + ": PNG too short");

            byte[] magic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            for (int i = 0; i < 8; i++)
            {
                if (png[i] != magic[i])
                    throw new Exception(name + ": bad PNG magic");
            }

            // Round-trip IDAT zlib payload back into raw scanlines and compare byte-for-byte with rgba.
            int pos = 8;
            byte[] idat = null;
            while (pos + 12 <= png.Length)
            {
                int len = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
                string tag = "" + (char)png[pos + 4] + (char)png[pos + 5] + (char)png[pos + 6] + (char)png[pos + 7];
                if (tag == "IDAT")
                {
                    idat = new byte[len];
                    Buffer.BlockCopy(png, pos + 8, idat, 0, len);
                    break;
                }
                pos += 12 + len;
            }
            if (idat == null)
                throw new Exception(name + ": missing IDAT");

            using (var ms = new MemoryStream(idat))
            using (var z = new ZLibStream(ms, CompressionMode.Decompress))
            using (var rawOut = new MemoryStream())
            {
                z.CopyTo(rawOut);
                byte[] scanlines = rawOut.ToArray();
                int rowStride = 1 + w * 4;
                if (scanlines.Length != h * rowStride)
                    throw new Exception(name + ": inflated PNG size mismatch");

                for (int y = 0; y < h; y++)
                {
                    if (scanlines[y * rowStride] != 0)
                        throw new Exception(name + ": unexpected filter type");
                    for (int x = 0; x < w * 4; x++)
                    {
                        if (scanlines[y * rowStride + 1 + x] != rgba[y * w * 4 + x])
                            throw new Exception(name + ": PNG pixel mismatch");
                    }
                }
            }

            Console.WriteLine($"OK {name}: {w}x{h} (transparent={hasAlphaLess255}, png={png.Length} bytes)");
        }
    }
}
