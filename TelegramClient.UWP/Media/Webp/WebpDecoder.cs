// Ported from golang.org/x/image/webp & riff (BSD-3-Clause; see LICENSE.GoImage.txt).
using System;

namespace TelegramClient.UWP.Media.Webp
{
    public static class WebpDecoder
    {
        private static readonly uint FccRiff = FourCC('R', 'I', 'F', 'F');
        private static readonly uint FccWebp = FourCC('W', 'E', 'B', 'P');
        private static readonly uint FccVp8  = FourCC('V', 'P', '8', ' ');
        private static readonly uint FccVp8L = FourCC('V', 'P', '8', 'L');
        private static readonly uint FccVp8X = FourCC('V', 'P', '8', 'X');
        private static readonly uint FccAlph = FourCC('A', 'L', 'P', 'H');
        private static readonly uint FccAnmf = FourCC('A', 'N', 'M', 'F');

        public static bool IsWebp(byte[] data)
        {
            if (data == null || data.Length < 12)
                return false;
            return ReadU32(data, 0) == FccRiff && ReadU32(data, 8) == FccWebp;
        }

        public static bool TryDecode(byte[] data, out int width, out int height, out byte[] rgba)
        {
            width = 0;
            height = 0;
            rgba = null;

            if (!IsWebp(data))
                return false;

            uint riffLen = ReadU32(data, 4);
            if (riffLen < 4)
                return false;

            long riffEndLong = 8L + riffLen;
            int end = riffEndLong > data.Length ? data.Length : (int)riffEndLong;
            int pos = 12;

            bool seenVp8X = false;
            bool wantAlpha = false;
            uint wM1 = 0;
            uint hM1 = 0;
            byte[] alpha = null;
            int alphaStride = 0;

            while (pos + 8 <= end)
            {
                uint chunkId = ReadU32(data, pos);
                uint chunkLen = ReadU32(data, pos + 4);
                int cStart = pos + 8;
                if ((long)cStart + chunkLen > end)
                    return false;

                int cLen = (int)chunkLen;
                int padded = cStart + cLen + ((cLen & 1) != 0 ? 1 : 0);

                if (chunkId == FccVp8X)
                {
                    if (seenVp8X || cLen != 10)
                        return false;
                    seenVp8X = true;
                    wantAlpha = (data[cStart] & (1 << 4)) != 0;
                    wM1 = ReadU24(data, cStart + 4);
                    hM1 = ReadU24(data, cStart + 7);
                    ulong total = ((ulong)wM1 + 1UL) * ((ulong)hM1 + 1UL);
                    if (total == 0 || total > 64UL * 1024UL * 1024UL)
                        return false;
                }
                else if (chunkId == FccAlph)
                {
                    if (!wantAlpha || cLen < 1)
                        return false;
                    wantAlpha = false;
                    if (!ReadAlpha(data, cStart + 1, cLen - 1, wM1, hM1, data[cStart], out alpha, out alphaStride))
                        return false;
                }
                else if (chunkId == FccVp8)
                {
                    if (wantAlpha)
                        return false;
                    return DecodeVp8Chunk(data, cStart, cLen, seenVp8X, (int)wM1 + 1, (int)hM1 + 1, alpha, alphaStride, out width, out height, out rgba);
                }
                else if (chunkId == FccVp8L)
                {
                    if (alpha != null)
                        return false;
                    if (!Vp8lDecoder.TryDecode(data, cStart, cLen, out width, out height, out rgba))
                        return false;
                    if (seenVp8X && (width != (int)wM1 + 1 || height != (int)hM1 + 1))
                        return false;
                    return true;
                }
                else if (chunkId == FccAnmf && cLen > 16)
                {
                    int fx = (int)ReadU24(data, cStart + 0) * 2;
                    int fy = (int)ReadU24(data, cStart + 3) * 2;
                    uint fwM1 = ReadU24(data, cStart + 6);
                    uint fhM1 = ReadU24(data, cStart + 9);
                    int fw, fh;
                    byte[] frameRgba;
                    if (DecodeAnmfFrame(data, cStart + 16, cStart + cLen, fwM1, fhM1, out fw, out fh, out frameRgba))
                    {
                        int canvasW = seenVp8X ? (int)wM1 + 1 : fw + fx;
                        int canvasH = seenVp8X ? (int)hM1 + 1 : fh + fy;
                        if (fx == 0 && fy == 0 && fw == canvasW && fh == canvasH)
                        {
                            width = fw;
                            height = fh;
                            rgba = frameRgba;
                            return true;
                        }

                        byte[] canvas = new byte[canvasW * canvasH * 4];
                        int copyW = Math.Min(fw, Math.Max(0, canvasW - fx));
                        int copyH = Math.Min(fh, Math.Max(0, canvasH - fy));
                        for (int y = 0; y < copyH; y++)
                        {
                            Buffer.BlockCopy(frameRgba, y * fw * 4, canvas, ((fy + y) * canvasW + fx) * 4, copyW * 4);
                        }
                        width = canvasW;
                        height = canvasH;
                        rgba = canvas;
                        return true;
                    }
                }

                pos = padded;
                if (pos > end && padded == end + 1)
                    pos = end;
            }

            return false;
        }

        private static bool DecodeAnmfFrame(byte[] data, int start, int end, uint fwM1, uint fhM1, out int fw, out int fh, out byte[] rgba)
        {
            fw = 0;
            fh = 0;
            rgba = null;

            byte[] frameAlpha = null;
            int frameAlphaStride = 0;
            int pos = start;
            int targetW = (int)fwM1 + 1;
            int targetH = (int)fhM1 + 1;

            while (pos + 8 <= end)
            {
                uint cid = ReadU32(data, pos);
                uint clen = ReadU32(data, pos + 4);
                int cStart = pos + 8;
                if ((long)cStart + clen > end)
                    return false;
                int cLen = (int)clen;

                if (cid == FccAlph && cLen >= 1)
                {
                    if (!ReadAlpha(data, cStart + 1, cLen - 1, fwM1, fhM1, data[cStart], out frameAlpha, out frameAlphaStride))
                        return false;
                }
                else if (cid == FccVp8)
                {
                    return DecodeVp8Chunk(data, cStart, cLen, true, targetW, targetH, frameAlpha, frameAlphaStride, out fw, out fh, out rgba);
                }
                else if (cid == FccVp8L)
                {
                    if (!Vp8lDecoder.TryDecode(data, cStart, cLen, out fw, out fh, out rgba))
                        return false;
                    return fw == targetW && fh == targetH;
                }

                pos = cStart + cLen + ((cLen & 1) != 0 ? 1 : 0);
            }

            return false;
        }

        private static bool DecodeVp8Chunk(
            byte[] data, int offset, int length,
            bool checkDims, int expectedW, int expectedH,
            byte[] alpha, int alphaStride,
            out int width, out int height, out byte[] rgba)
        {
            width = 0;
            height = 0;
            rgba = null;

            var vp8 = new Vp8Decoder();
            if (!vp8.DecodeHeader(data, offset, length))
                return false;
            if (checkDims && (vp8.Width != expectedW || vp8.Height != expectedH))
                return false;
            if (!vp8.DecodeFrame())
                return false;

            int w = vp8.Width;
            int h = vp8.Height;
            byte[] dst = new byte[w * h * 4];
            byte[] yPlane = vp8.YPlane;
            byte[] cbPlane = vp8.CbPlane;
            byte[] crPlane = vp8.CrPlane;
            int yStride = vp8.YStride;
            int cStride = vp8.CStride;

            int di = 0;
            for (int y = 0; y < h; y++)
            {
                int yRow = y * yStride;
                int cRow = (y >> 1) * cStride;
                int aRow = alpha != null ? y * alphaStride : 0;

                for (int x = 0; x < w; x++)
                {
                    int yy1 = yPlane[yRow + x] * 0x10101;
                    int cb1 = cbPlane[cRow + (x >> 1)] - 128;
                    int cr1 = crPlane[cRow + (x >> 1)] - 128;

                    int r = (yy1 + 91881 * cr1) >> 16;
                    int g = (yy1 - 22554 * cb1 - 46802 * cr1) >> 16;
                    int b = (yy1 + 116130 * cb1) >> 16;

                    dst[di + 0] = r < 0 ? (byte)0 : (r > 255 ? (byte)255 : (byte)r);
                    dst[di + 1] = g < 0 ? (byte)0 : (g > 255 ? (byte)255 : (byte)g);
                    dst[di + 2] = b < 0 ? (byte)0 : (b > 255 ? (byte)255 : (byte)b);
                    dst[di + 3] = alpha != null ? alpha[aRow + x] : (byte)255;
                    di += 4;
                }
            }

            width = w;
            height = h;
            rgba = dst;
            return true;
        }

        private static bool ReadAlpha(
            byte[] data, int offset, int length,
            uint wM1, uint hM1, byte headerByte,
            out byte[] alpha, out int alphaStride)
        {
            alpha = null;
            alphaStride = 0;

            int compression = headerByte & 0x03;
            byte filter = (byte)((headerByte >> 2) & 0x03);
            int w = (int)wM1 + 1;
            int h = (int)hM1 + 1;

            if (compression == 0)
            {
                if (length < w * h)
                    return false;
                alpha = new byte[w * h];
                Buffer.BlockCopy(data, offset, alpha, 0, w * h);
                alphaStride = w;
            }
            else if (compression == 1)
            {
                if (wM1 > 0x3fff || hM1 > 0x3fff)
                    return false;
                byte[] synth = new byte[5 + length];
                synth[0] = 0x2f;
                synth[1] = (byte)wM1;
                synth[2] = (byte)((wM1 >> 8) | (hM1 << 6));
                synth[3] = (byte)(hM1 >> 2);
                synth[4] = (byte)(hM1 >> 10);
                Buffer.BlockCopy(data, offset, synth, 5, length);

                int aw, ah;
                byte[] rgba;
                if (!Vp8lDecoder.TryDecode(synth, 0, synth.Length, out aw, out ah, out rgba))
                    return false;
                if (aw != w || ah != h)
                    return false;

                alpha = new byte[w * h];
                for (int i = 0; i < alpha.Length; i++)
                    alpha[i] = rgba[4 * i + 1];
                alphaStride = w;
            }
            else
            {
                return false;
            }

            UnfilterAlpha(alpha, alphaStride, filter);
            return true;
        }

        private static void UnfilterAlpha(byte[] alpha, int alphaStride, byte filter)
        {
            if (alpha == null || alpha.Length == 0 || alphaStride == 0)
                return;

            switch (filter)
            {
                case 1:
                {
                    for (int i = 1; i < alphaStride; i++)
                        alpha[i] = (byte)(alpha[i] + alpha[i - 1]);
                    for (int i = alphaStride; i < alpha.Length; i += alphaStride)
                    {
                        alpha[i] = (byte)(alpha[i] + alpha[i - alphaStride]);
                        for (int j = 1; j < alphaStride; j++)
                            alpha[i + j] = (byte)(alpha[i + j] + alpha[i + j - 1]);
                    }
                    break;
                }
                case 2:
                {
                    for (int i = 1; i < alphaStride; i++)
                        alpha[i] = (byte)(alpha[i] + alpha[i - 1]);
                    for (int i = alphaStride; i < alpha.Length; i++)
                        alpha[i] = (byte)(alpha[i] + alpha[i - alphaStride]);
                    break;
                }
                case 3:
                {
                    for (int i = 1; i < alphaStride; i++)
                        alpha[i] = (byte)(alpha[i] + alpha[i - 1]);
                    for (int i = alphaStride; i < alpha.Length; i += alphaStride)
                    {
                        alpha[i] = (byte)(alpha[i] + alpha[i - alphaStride]);
                        for (int j = 1; j < alphaStride; j++)
                        {
                            int c = alpha[i + j - alphaStride - 1];
                            int b = alpha[i + j - alphaStride];
                            int a = alpha[i + j - 1];
                            int x = a + b - c;
                            if (x < 0) x = 0;
                            else if (x > 255) x = 255;
                            alpha[i + j] = (byte)(alpha[i + j] + x);
                        }
                    }
                    break;
                }
            }
        }

        private static uint FourCC(char a, char b, char c, char d)
        {
            return (uint)a | ((uint)b << 8) | ((uint)c << 16) | ((uint)d << 24);
        }

        private static uint ReadU32(byte[] d, int o)
        {
            return (uint)d[o] | ((uint)d[o + 1] << 8) | ((uint)d[o + 2] << 16) | ((uint)d[o + 3] << 24);
        }

        private static uint ReadU24(byte[] d, int o)
        {
            return (uint)d[o] | ((uint)d[o + 1] << 8) | ((uint)d[o + 2] << 16);
        }
    }
}
