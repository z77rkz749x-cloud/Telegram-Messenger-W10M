// Ported from golang.org/x/image/vp8l (BSD-3-Clause; see LICENSE.GoImage.txt).
using System;

namespace TelegramClient.UWP.Media.Webp
{
    internal static class Vp8lDecoder
    {
        private const uint ColorCacheMultiplier = 0x1e35a7bd;
        private const int LeafNode = -1;
        private const int LutSize = 7;
        private const int LutMask = (1 << LutSize) - 1;
        private const int RepeatsCodeLength = 16;
        private const int NLitCodes = 256;
        private const int NLenCodes = 24;
        private const int NDistCodes = 40;
        private const int MaxHuffImageSize = 2600;

        private const int TransformPredictor = 0;
        private const int TransformCrossColor = 1;
        private const int TransformSubtractGreen = 2;
        private const int TransformColorIndexing = 3;

        private const int HuffGreen = 0;
        private const int HuffRed = 1;
        private const int HuffBlue = 2;
        private const int HuffAlpha = 3;
        private const int HuffDistance = 4;
        private const int NHuff = 5;

        private static readonly uint[] AlphabetSizes =
        {
            NLitCodes + NLenCodes,
            NLitCodes,
            NLitCodes,
            NLitCodes,
            NDistCodes
        };

        private static readonly byte[] ReverseBits =
        {
            0x00, 0x80, 0x40, 0xc0, 0x20, 0xa0, 0x60, 0xe0, 0x10, 0x90, 0x50, 0xd0, 0x30, 0xb0, 0x70, 0xf0,
            0x08, 0x88, 0x48, 0xc8, 0x28, 0xa8, 0x68, 0xe8, 0x18, 0x98, 0x58, 0xd8, 0x38, 0xb8, 0x78, 0xf8,
            0x04, 0x84, 0x44, 0xc4, 0x24, 0xa4, 0x64, 0xe4, 0x14, 0x94, 0x54, 0xd4, 0x34, 0xb4, 0x74, 0xf4,
            0x0c, 0x8c, 0x4c, 0xcc, 0x2c, 0xac, 0x6c, 0xec, 0x1c, 0x9c, 0x5c, 0xdc, 0x3c, 0xbc, 0x7c, 0xfc,
            0x02, 0x82, 0x42, 0xc2, 0x22, 0xa2, 0x62, 0xe2, 0x12, 0x92, 0x52, 0xd2, 0x32, 0xb2, 0x72, 0xf2,
            0x0a, 0x8a, 0x4a, 0xca, 0x2a, 0xaa, 0x6a, 0xea, 0x1a, 0x9a, 0x5a, 0xda, 0x3a, 0xba, 0x7a, 0xfa,
            0x06, 0x86, 0x46, 0xc6, 0x26, 0xa6, 0x66, 0xe6, 0x16, 0x96, 0x56, 0xd6, 0x36, 0xb6, 0x76, 0xf6,
            0x0e, 0x8e, 0x4e, 0xce, 0x2e, 0xae, 0x6e, 0xee, 0x1e, 0x9e, 0x5e, 0xde, 0x3e, 0xbe, 0x7e, 0xfe,
            0x01, 0x81, 0x41, 0xc1, 0x21, 0xa1, 0x61, 0xe1, 0x11, 0x91, 0x51, 0xd1, 0x31, 0xb1, 0x71, 0xf1,
            0x09, 0x89, 0x49, 0xc9, 0x29, 0xa9, 0x69, 0xe9, 0x19, 0x99, 0x59, 0xd9, 0x39, 0xb9, 0x79, 0xf9,
            0x05, 0x85, 0x45, 0xc5, 0x25, 0xa5, 0x65, 0xe5, 0x15, 0x95, 0x55, 0xd5, 0x35, 0xb5, 0x75, 0xf5,
            0x0d, 0x8d, 0x4d, 0xcd, 0x2d, 0xad, 0x6d, 0xed, 0x1d, 0x9d, 0x5d, 0xdd, 0x3d, 0xbd, 0x7d, 0xfd,
            0x03, 0x83, 0x43, 0xc3, 0x23, 0xa3, 0x63, 0xe3, 0x13, 0x93, 0x53, 0xd3, 0x33, 0xb3, 0x73, 0xf3,
            0x0b, 0x8b, 0x4b, 0xcb, 0x2b, 0xab, 0x6b, 0xeb, 0x1b, 0x9b, 0x5b, 0xdb, 0x3b, 0xbb, 0x7b, 0xfb,
            0x07, 0x87, 0x47, 0xc7, 0x27, 0xa7, 0x67, 0xe7, 0x17, 0x97, 0x57, 0xd7, 0x37, 0xb7, 0x77, 0xf7,
            0x0f, 0x8f, 0x4f, 0xcf, 0x2f, 0xaf, 0x6f, 0xef, 0x1f, 0x9f, 0x5f, 0xdf, 0x3f, 0xbf, 0x7f, 0xff
        };

        private static readonly byte[] DistanceMapTable =
        {
            0x18, 0x07, 0x17, 0x19, 0x28, 0x06, 0x27, 0x29, 0x16, 0x1a,
            0x26, 0x2a, 0x38, 0x05, 0x37, 0x39, 0x15, 0x1b, 0x36, 0x3a,
            0x25, 0x2b, 0x48, 0x04, 0x47, 0x49, 0x14, 0x1c, 0x35, 0x3b,
            0x46, 0x4a, 0x24, 0x2c, 0x58, 0x45, 0x4b, 0x34, 0x3c, 0x03,
            0x57, 0x59, 0x13, 0x1d, 0x56, 0x5a, 0x23, 0x2d, 0x44, 0x4c,
            0x55, 0x5b, 0x33, 0x3d, 0x68, 0x02, 0x67, 0x69, 0x12, 0x1e,
            0x66, 0x6a, 0x22, 0x2e, 0x54, 0x5c, 0x43, 0x4d, 0x65, 0x6b,
            0x32, 0x3e, 0x78, 0x01, 0x77, 0x79, 0x53, 0x5d, 0x11, 0x1f,
            0x64, 0x6c, 0x42, 0x4e, 0x76, 0x7a, 0x21, 0x2f, 0x75, 0x7b,
            0x31, 0x3f, 0x63, 0x6d, 0x52, 0x5e, 0x00, 0x74, 0x7c, 0x41,
            0x4f, 0x10, 0x20, 0x62, 0x6e, 0x30, 0x73, 0x7d, 0x51, 0x5f,
            0x40, 0x72, 0x7e, 0x61, 0x6f, 0x50, 0x71, 0x7f, 0x60, 0x70
        };

        private static readonly byte[] CodeLengthCodeOrder =
        {
            17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15
        };

        private static readonly byte[] RepeatBits = { 2, 3, 7 };
        private static readonly byte[] RepeatOffsets = { 3, 3, 11 };

        private struct HNode
        {
            public uint Symbol;
            public int Children;
        }

        private sealed class HTree
        {
            private HNode[] _nodes;
            private int _nodesLen;
            private readonly uint[] _lut = new uint[1 << LutSize];

            private bool Insert(uint symbol, uint code, uint codeLength)
            {
                if (symbol > 0xffff || codeLength > 0xfe)
                    return false;

                uint baseCode;
                if (codeLength > LutSize)
                {
                    baseCode = (uint)ReverseBits[(code >> (int)(codeLength - LutSize)) & 0xff] >> (8 - LutSize);
                }
                else
                {
                    baseCode = (uint)ReverseBits[code & 0xff] >> (int)(8 - codeLength);
                    int count = 1 << (int)(LutSize - codeLength);
                    for (int i = 0; i < count; i++)
                        _lut[baseCode | ((uint)i << (int)codeLength)] = (symbol << 8) | (codeLength + 1);
                }

                uint n = 0;
                int jump = LutSize;
                while (codeLength > 0)
                {
                    codeLength--;
                    if ((int)n > _nodesLen)
                        return false;

                    int ch = _nodes[n].Children;
                    if (ch == LeafNode)
                        return false;

                    if (ch == 0)
                    {
                        if (_nodesLen == _nodes.Length)
                            return false;
                        _nodes[n].Children = _nodesLen;
                        _nodesLen += 2;
                    }

                    n = (uint)_nodes[n].Children + (1u & (code >> (int)codeLength));
                    jump--;
                    if (jump == 0 && _lut[baseCode] == 0)
                        _lut[baseCode] = n << 8;
                }

                if (_nodes[n].Children == 0)
                    _nodes[n].Children = LeafNode;
                else if (_nodes[n].Children != LeafNode)
                    return false;

                _nodes[n].Symbol = symbol;
                return true;
            }

            public bool Build(uint[] codeLengths)
            {
                uint nSymbols = 0;
                uint lastSymbol = 0;
                for (int s = 0; s < codeLengths.Length; s++)
                {
                    if (codeLengths[s] != 0)
                    {
                        nSymbols++;
                        lastSymbol = (uint)s;
                    }
                }
                if (nSymbols == 0)
                    return false;

                _nodes = new HNode[2 * nSymbols - 1];
                _nodesLen = 1;

                if (nSymbols == 1)
                {
                    if (codeLengths.Length <= (int)lastSymbol)
                        return false;
                    return Insert(lastSymbol, 0, 0);
                }

                const int maxAllowed = 15;
                uint maxLen = 0;
                for (int i = 0; i < codeLengths.Length; i++)
                {
                    if (maxLen < codeLengths[i])
                        maxLen = codeLengths[i];
                }
                if (codeLengths.Length == 0 || maxLen > maxAllowed)
                    return false;

                uint[] histogram = new uint[maxAllowed + 1];
                for (int i = 0; i < codeLengths.Length; i++)
                    histogram[codeLengths[i]]++;

                uint currCode = 0;
                uint[] nextCodes = new uint[maxAllowed + 1];
                for (int cl = 1; cl < nextCodes.Length; cl++)
                {
                    currCode = (currCode + histogram[cl - 1]) << 1;
                    nextCodes[cl] = currCode;
                }

                for (int s = 0; s < codeLengths.Length; s++)
                {
                    uint cl = codeLengths[s];
                    if (cl > 0)
                    {
                        uint code = nextCodes[cl];
                        nextCodes[cl]++;
                        if (!Insert((uint)s, code, cl))
                            return false;
                    }
                }

                return true;
            }

            public bool BuildSimple(uint nSymbols, uint sym0, uint sym1, uint alphabetSize)
            {
                _nodes = new HNode[2 * nSymbols - 1];
                _nodesLen = 1;

                if (sym0 >= alphabetSize)
                    return false;
                if (!Insert(sym0, 0, nSymbols - 1))
                    return false;

                if (nSymbols == 2)
                {
                    if (sym1 >= alphabetSize)
                        return false;
                    if (!Insert(sym1, 1, nSymbols - 1))
                        return false;
                }

                return true;
            }

            public bool TryNext(BitReader r, out uint symbol)
            {
                uint n = 0;
                if (r.NBits < LutSize)
                {
                    byte c;
                    if (!r.TryReadByte(out c))
                    {
                        return TryNextSlow(r, n, out symbol);
                    }
                    r.Bits |= (uint)c << (int)r.NBits;
                    r.NBits += 8;
                }

                uint entry = _lut[r.Bits & LutMask];
                uint b = entry & 0xff;
                if (b != 0)
                {
                    b--;
                    r.Bits >>= (int)b;
                    r.NBits -= b;
                    symbol = entry >> 8;
                    return true;
                }

                n = entry >> 8;
                r.Bits >>= LutSize;
                r.NBits -= LutSize;
                return TryNextSlow(r, n, out symbol);
            }

            private bool TryNextSlow(BitReader r, uint n, out uint symbol)
            {
                while (_nodes[n].Children != LeafNode)
                {
                    if (r.NBits == 0)
                    {
                        byte c;
                        if (!r.TryReadByte(out c))
                        {
                            symbol = 0;
                            return false;
                        }
                        r.Bits = c;
                        r.NBits = 8;
                    }
                    n = (uint)_nodes[n].Children + (1u & r.Bits);
                    r.Bits >>= 1;
                    r.NBits--;
                }
                symbol = _nodes[n].Symbol;
                return true;
            }
        }

        private sealed class BitReader
        {
            private readonly byte[] _data;
            private readonly int _end;
            private int _pos;
            public uint Bits;
            public uint NBits;

            public BitReader(byte[] data, int offset, int length)
            {
                _data = data;
                _pos = offset;
                _end = offset + length;
            }

            public bool TryReadByte(out byte b)
            {
                if (_pos >= _end)
                {
                    b = 0;
                    return false;
                }
                b = _data[_pos++];
                return true;
            }

            public bool TryRead(int n, out uint value)
            {
                while (NBits < n)
                {
                    if (_pos >= _end)
                    {
                        value = 0;
                        return false;
                    }
                    Bits |= (uint)_data[_pos++] << (int)NBits;
                    NBits += 8;
                }
                value = n == 0 ? 0u : (Bits & ((1u << n) - 1u));
                Bits >>= n;
                NBits -= (uint)n;
                return true;
            }
        }

        private struct Transform
        {
            public uint TransformType;
            public int OldWidth;
            public uint Bits;
            public byte[] Pix;
        }

        public static bool TryDecode(byte[] data, int offset, int length, out int width, out int height, out byte[] rgba)
        {
            width = 0;
            height = 0;
            rgba = null;
            if (data == null || offset < 0 || length < 5 || offset + length > data.Length)
                return false;

            var r = new BitReader(data, offset, length);
            uint magic, wM1, hM1, alphaHint, version;
            if (!r.TryRead(8, out magic) || magic != 0x2f)
                return false;
            if (!r.TryRead(14, out wM1))
                return false;
            if (!r.TryRead(14, out hM1))
                return false;
            if (!r.TryRead(1, out alphaHint))
                return false;
            if (!r.TryRead(3, out version) || version != 0)
                return false;

            int w = (int)wM1 + 1;
            int h = (int)hM1 + 1;
            int originalW = w;

            var transforms = new Transform[4];
            var seen = new bool[4];
            int nTransforms = 0;

            while (true)
            {
                uint more;
                if (!r.TryRead(1, out more))
                    return false;
                if (more == 0)
                    break;

                Transform t;
                int newW;
                if (!DecodeTransform(r, w, h, out t, out newW))
                    return false;
                if (t.TransformType >= 4 || seen[t.TransformType])
                    return false;
                seen[t.TransformType] = true;
                transforms[nTransforms++] = t;
                w = newW;
            }

            byte[] pix = DecodePix(r, w, h, 0, true);
            if (pix == null)
                return false;

            for (int i = nTransforms - 1; i >= 0; i--)
            {
                pix = ApplyInverseTransform(ref transforms[i], pix, h);
                if (pix == null)
                    return false;
            }

            width = originalW;
            height = h;
            rgba = pix;
            return true;
        }

        private static int NTiles(int size, uint bits)
        {
            return (size + (1 << (int)bits) - 1) >> (int)bits;
        }

        private static bool DecodeTransform(BitReader r, int w, int h, out Transform t, out int newWidth)
        {
            t = new Transform { OldWidth = w };
            newWidth = w;

            if (!r.TryRead(2, out t.TransformType))
                return false;

            switch (t.TransformType)
            {
                case TransformPredictor:
                case TransformCrossColor:
                {
                    if (!r.TryRead(3, out t.Bits))
                        return false;
                    t.Bits += 2;
                    t.Pix = DecodePix(r, NTiles(w, t.Bits), NTiles(h, t.Bits), 0, false);
                    return t.Pix != null;
                }
                case TransformSubtractGreen:
                    return true;
                case TransformColorIndexing:
                {
                    uint nColors;
                    if (!r.TryRead(8, out nColors))
                        return false;
                    nColors++;
                    t.Bits = 0;
                    if (nColors <= 2)
                        t.Bits = 3;
                    else if (nColors <= 4)
                        t.Bits = 2;
                    else if (nColors <= 16)
                        t.Bits = 1;

                    newWidth = NTiles(w, t.Bits);
                    byte[] raw = DecodePix(r, (int)nColors, 1, 4 * 256, false);
                    if (raw == null)
                        return false;

                    int colorBytes = 4 * (int)nColors;
                    for (int p = 4; p < colorBytes; p += 4)
                    {
                        raw[p + 0] = (byte)(raw[p + 0] + raw[p - 4]);
                        raw[p + 1] = (byte)(raw[p + 1] + raw[p - 3]);
                        raw[p + 2] = (byte)(raw[p + 2] + raw[p - 2]);
                        raw[p + 3] = (byte)(raw[p + 3] + raw[p - 1]);
                    }
                    t.Pix = raw;
                    return true;
                }
                default:
                    return false;
            }
        }

        private static bool DecodeCodeLengths(BitReader r, uint[] dst, uint[] codeLengthCodeLengths)
        {
            var h = new HTree();
            if (!h.Build(codeLengthCodeLengths))
                return false;

            int maxSymbol = dst.Length;
            uint useLength;
            if (!r.TryRead(1, out useLength))
                return false;
            if (useLength != 0)
            {
                uint nBitsFlag, ms;
                if (!r.TryRead(3, out nBitsFlag))
                    return false;
                int bitsCount = 2 + 2 * (int)nBitsFlag;
                if (!r.TryRead(bitsCount, out ms))
                    return false;
                maxSymbol = (int)ms + 2;
                if (maxSymbol > dst.Length)
                    return false;
            }

            uint prevCodeLength = 8;
            for (int symbol = 0; symbol < dst.Length;)
            {
                if (maxSymbol == 0)
                    break;
                maxSymbol--;

                uint codeLength;
                if (!h.TryNext(r, out codeLength))
                    return false;
                if (codeLength < RepeatsCodeLength)
                {
                    dst[symbol++] = codeLength;
                    if (codeLength != 0)
                        prevCodeLength = codeLength;
                    continue;
                }

                uint repeat;
                if (!r.TryRead(RepeatBits[codeLength - RepeatsCodeLength], out repeat))
                    return false;
                repeat += RepeatOffsets[codeLength - RepeatsCodeLength];
                if (symbol + (int)repeat > dst.Length)
                    return false;

                uint cl = codeLength == 16 ? prevCodeLength : 0u;
                for (; repeat > 0; repeat--)
                    dst[symbol++] = cl;
            }

            return true;
        }

        private static bool DecodeHuffmanTree(BitReader r, HTree h, uint alphabetSize)
        {
            uint useSimple;
            if (!r.TryRead(1, out useSimple))
                return false;

            if (useSimple != 0)
            {
                uint nSymbols, firstLenCode, sym0, sym1 = 0;
                if (!r.TryRead(1, out nSymbols))
                    return false;
                nSymbols++;
                if (!r.TryRead(1, out firstLenCode))
                    return false;
                int symBits = 7 * (int)firstLenCode + 1;
                if (!r.TryRead(symBits, out sym0))
                    return false;
                if (nSymbols == 2 && !r.TryRead(8, out sym1))
                    return false;

                if (h == null)
                    return true;
                return h.BuildSimple(nSymbols, sym0, sym1, alphabetSize);
            }

            uint nCodes;
            if (!r.TryRead(4, out nCodes))
                return false;
            nCodes += 4;
            if ((int)nCodes > CodeLengthCodeOrder.Length)
                return false;

            uint[] clcl = new uint[CodeLengthCodeOrder.Length];
            for (int i = 0; i < (int)nCodes; i++)
            {
                uint v;
                if (!r.TryRead(3, out v))
                    return false;
                clcl[CodeLengthCodeOrder[i]] = v;
            }

            uint[] codeLengths = new uint[alphabetSize];
            if (!DecodeCodeLengths(r, codeLengths, clcl))
                return false;

            if (h == null)
                return true;
            return h.Build(codeLengths);
        }

        private static bool DecodeHuffmanGroups(
            BitReader r, int w, int h, bool topLevel, uint ccBits,
            out HTree[][] hGroups, out byte[] hPix, out uint hBits)
        {
            hGroups = null;
            hPix = null;
            hBits = 0;

            short[] mapping = null;
            int maxHGroupIndex = 0;
            short numHGroups = 1;

            if (topLevel)
            {
                uint useMeta;
                if (!r.TryRead(1, out useMeta))
                    return false;
                if (useMeta != 0)
                {
                    if (!r.TryRead(3, out hBits))
                        return false;
                    hBits += 2;
                    int tileW = NTiles(w, hBits);
                    int tileH = NTiles(h, hBits);
                    int numTiles = tileW * tileH;
                    hPix = DecodePix(r, tileW, tileH, 0, false);
                    if (hPix == null)
                        return false;

                    for (int p = 0; p < hPix.Length; p += 4)
                    {
                        int idx = (hPix[p] << 8) | hPix[p + 1];
                        if (maxHGroupIndex < idx)
                            maxHGroupIndex = idx;
                    }

                    if (maxHGroupIndex >= MaxHuffImageSize)
                        return false;

                    if (maxHGroupIndex >= 1000 || maxHGroupIndex >= numTiles)
                    {
                        mapping = new short[maxHGroupIndex + 1];
                        for (int i = 0; i < mapping.Length; i++)
                            mapping[i] = -1;
                        numHGroups = 0;
                        for (int p = 0; p < hPix.Length; p += 4)
                        {
                            int idx = (hPix[p] << 8) | hPix[p + 1];
                            if (mapping[idx] == -1)
                            {
                                mapping[idx] = numHGroups;
                                numHGroups++;
                            }
                            hPix[p] = (byte)(mapping[idx] >> 8);
                            hPix[p + 1] = (byte)mapping[idx];
                        }
                    }
                    else
                    {
                        numHGroups = (short)(maxHGroupIndex + 1);
                    }
                }
            }

            hGroups = new HTree[numHGroups][];
            for (int i = 0; i < numHGroups; i++)
            {
                hGroups[i] = new HTree[NHuff];
                for (int j = 0; j < NHuff; j++)
                    hGroups[i][j] = new HTree();
            }

            for (int i = 0; i <= maxHGroupIndex; i++)
            {
                HTree[] hg = null;
                if (mapping == null)
                    hg = hGroups[i];
                else if (mapping[i] != -1)
                    hg = hGroups[mapping[i]];

                for (int j = 0; j < NHuff; j++)
                {
                    uint alphabetSize = AlphabetSizes[j];
                    if (j == 0 && ccBits > 0)
                        alphabetSize += 1u << (int)ccBits;

                    HTree dstTree = hg != null ? hg[j] : null;
                    if (!DecodeHuffmanTree(r, dstTree, alphabetSize))
                        return false;
                }
            }

            return true;
        }

        private static bool Lz77Param(BitReader r, uint symbol, out uint result)
        {
            if (symbol < 4)
            {
                result = symbol + 1;
                return true;
            }
            int extraBits = (int)((symbol - 2) >> 1);
            uint offset = (2u + (symbol & 1u)) << extraBits;
            uint extra;
            if (!r.TryRead(extraBits, out extra))
            {
                result = 0;
                return false;
            }
            result = offset + extra + 1u;
            return true;
        }

        private static int DistanceMap(int w, uint code)
        {
            if (code > (uint)DistanceMapTable.Length)
                return (int)code - DistanceMapTable.Length;
            int distCode = DistanceMapTable[code - 1];
            int yOffset = distCode >> 4;
            int xOffset = 8 - (distCode & 0xf);
            int d = yOffset * w + xOffset;
            return d >= 1 ? d : 1;
        }

        private static byte[] DecodePix(BitReader r, int w, int h, int minCap, bool topLevel)
        {
            if (w <= 0 || h <= 0)
                return null;

            long totalPixels = (long)w * h;
            if (totalPixels > 64L * 1024 * 1024)
                return null;

            uint ccBits = 0;
            uint ccShift = 0;
            uint[] ccEntries = null;
            uint useColorCache;
            if (!r.TryRead(1, out useColorCache))
                return null;
            if (useColorCache != 0)
            {
                if (!r.TryRead(4, out ccBits))
                    return null;
                if (ccBits < 1 || ccBits > 11)
                    return null;
                ccShift = 32u - ccBits;
                ccEntries = new uint[1u << (int)ccBits];
            }

            HTree[][] hGroups;
            byte[] hPix;
            uint hBits;
            if (!DecodeHuffmanGroups(r, w, h, topLevel, ccBits, out hGroups, out hPix, out hBits))
                return null;

            int hMask = 0;
            int tilesPerRow = 0;
            if (hBits != 0)
            {
                hMask = (1 << (int)hBits) - 1;
                tilesPerRow = NTiles(w, hBits);
            }

            int byteLen = 4 * w * h;
            int allocLen = minCap > byteLen ? minCap : byteLen;
            byte[] pix = new byte[allocLen];

            int p = 0;
            int cachedP = 0;
            int x = 0;
            int y = 0;
            HTree[] hg = hGroups[0];
            bool lookupHG = hMask != 0;

            while (p < byteLen)
            {
                if (lookupHG)
                {
                    int idx = 4 * (tilesPerRow * (y >> (int)hBits) + (x >> (int)hBits));
                    hg = hGroups[(hPix[idx] << 8) | hPix[idx + 1]];
                }

                uint green;
                if (!hg[HuffGreen].TryNext(r, out green))
                    return null;

                if (green < NLitCodes)
                {
                    uint red, blue, alpha;
                    if (!hg[HuffRed].TryNext(r, out red) ||
                        !hg[HuffBlue].TryNext(r, out blue) ||
                        !hg[HuffAlpha].TryNext(r, out alpha))
                    {
                        return null;
                    }
                    pix[p + 0] = (byte)red;
                    pix[p + 1] = (byte)green;
                    pix[p + 2] = (byte)blue;
                    pix[p + 3] = (byte)alpha;
                    p += 4;

                    x++;
                    if (x == w)
                    {
                        x = 0;
                        y++;
                    }
                    lookupHG = hMask != 0 && (x & hMask) == 0;
                }
                else if (green < NLitCodes + NLenCodes)
                {
                    uint length, distSym, distCode;
                    if (!Lz77Param(r, green - NLitCodes, out length) ||
                        !hg[HuffDistance].TryNext(r, out distSym) ||
                        !Lz77Param(r, distSym, out distCode))
                    {
                        return null;
                    }
                    int dist = DistanceMap(w, distCode);
                    int pEnd = p + 4 * (int)length;
                    int q = p - 4 * dist;
                    int qEnd = pEnd - 4 * dist;
                    if (p < 0 || byteLen < pEnd || q < 0 || byteLen < qEnd)
                        return null;

                    while (p < pEnd)
                        pix[p++] = pix[q++];

                    x += (int)length;
                    while (x >= w)
                    {
                        x -= w;
                        y++;
                    }
                    lookupHG = hMask != 0;
                }
                else
                {
                    while (cachedP < p)
                    {
                        uint cArgb = ((uint)pix[cachedP + 0] << 16) |
                                     ((uint)pix[cachedP + 1] << 8) |
                                     (uint)pix[cachedP + 2] |
                                     ((uint)pix[cachedP + 3] << 24);
                        ccEntries[unchecked(cArgb * ColorCacheMultiplier) >> (int)ccShift] = cArgb;
                        cachedP += 4;
                    }

                    uint ccIdx = green - (NLitCodes + NLenCodes);
                    if (ccEntries == null || ccIdx >= (uint)ccEntries.Length)
                        return null;

                    uint val = ccEntries[ccIdx];
                    pix[p + 0] = (byte)(val >> 16);
                    pix[p + 1] = (byte)(val >> 8);
                    pix[p + 2] = (byte)val;
                    pix[p + 3] = (byte)(val >> 24);
                    p += 4;

                    x++;
                    if (x == w)
                    {
                        x = 0;
                        y++;
                    }
                    lookupHG = hMask != 0 && (x & hMask) == 0;
                }
            }

            return pix;
        }

        private static byte[] ApplyInverseTransform(ref Transform t, byte[] pix, int h)
        {
            switch (t.TransformType)
            {
                case TransformPredictor:
                    return InversePredictor(ref t, pix, h);
                case TransformCrossColor:
                    return InverseCrossColor(ref t, pix, h);
                case TransformSubtractGreen:
                    return InverseSubtractGreen(pix);
                case TransformColorIndexing:
                    return InverseColorIndexing(ref t, pix, h);
                default:
                    return null;
            }
        }

        private static byte Avg2(byte a, byte b)
        {
            return (byte)(((int)a + (int)b) / 2);
        }

        private static byte ClampAddSubtractFull(byte a, byte b, byte c)
        {
            int x = (int)a + (int)b - (int)c;
            if (x < 0) return 0;
            if (x > 255) return 255;
            return (byte)x;
        }

        private static byte ClampAddSubtractHalf(byte a, byte b)
        {
            int x = (int)a + ((int)a - (int)b) / 2;
            if (x < 0) return 0;
            if (x > 255) return 255;
            return (byte)x;
        }

        private static byte[] InversePredictor(ref Transform t, byte[] pix, int h)
        {
            if (t.OldWidth == 0 || h == 0)
                return pix;

            pix[3] = (byte)(pix[3] + 0xff);
            int p = 4;
            int mask = (1 << (int)t.Bits) - 1;
            for (int x = 1; x < t.OldWidth; x++)
            {
                pix[p + 0] = (byte)(pix[p + 0] + pix[p - 4]);
                pix[p + 1] = (byte)(pix[p + 1] + pix[p - 3]);
                pix[p + 2] = (byte)(pix[p + 2] + pix[p - 2]);
                pix[p + 3] = (byte)(pix[p + 3] + pix[p - 1]);
                p += 4;
            }

            int top = 0;
            int tilesPerRow = NTiles(t.OldWidth, t.Bits);
            for (int y = 1; y < h; y++)
            {
                pix[p + 0] = (byte)(pix[p + 0] + pix[top + 0]);
                pix[p + 1] = (byte)(pix[p + 1] + pix[top + 1]);
                pix[p + 2] = (byte)(pix[p + 2] + pix[top + 2]);
                pix[p + 3] = (byte)(pix[p + 3] + pix[top + 3]);
                p += 4;
                top += 4;

                int q = 4 * (y >> (int)t.Bits) * tilesPerRow;
                int mode = t.Pix[q + 1] & 0x0f;
                q += 4;

                for (int x = 1; x < t.OldWidth; x++)
                {
                    if ((x & mask) == 0)
                    {
                        mode = t.Pix[q + 1] & 0x0f;
                        q += 4;
                    }

                    switch (mode)
                    {
                        case 0:
                            pix[p + 3] = (byte)(pix[p + 3] + 0xff);
                            break;
                        case 1:
                            pix[p + 0] = (byte)(pix[p + 0] + pix[p - 4]);
                            pix[p + 1] = (byte)(pix[p + 1] + pix[p - 3]);
                            pix[p + 2] = (byte)(pix[p + 2] + pix[p - 2]);
                            pix[p + 3] = (byte)(pix[p + 3] + pix[p - 1]);
                            break;
                        case 2:
                            pix[p + 0] = (byte)(pix[p + 0] + pix[top + 0]);
                            pix[p + 1] = (byte)(pix[p + 1] + pix[top + 1]);
                            pix[p + 2] = (byte)(pix[p + 2] + pix[top + 2]);
                            pix[p + 3] = (byte)(pix[p + 3] + pix[top + 3]);
                            break;
                        case 3:
                            pix[p + 0] = (byte)(pix[p + 0] + pix[top + 4]);
                            pix[p + 1] = (byte)(pix[p + 1] + pix[top + 5]);
                            pix[p + 2] = (byte)(pix[p + 2] + pix[top + 6]);
                            pix[p + 3] = (byte)(pix[p + 3] + pix[top + 7]);
                            break;
                        case 4:
                            pix[p + 0] = (byte)(pix[p + 0] + pix[top - 4]);
                            pix[p + 1] = (byte)(pix[p + 1] + pix[top - 3]);
                            pix[p + 2] = (byte)(pix[p + 2] + pix[top - 2]);
                            pix[p + 3] = (byte)(pix[p + 3] + pix[top - 1]);
                            break;
                        case 5:
                            pix[p + 0] = (byte)(pix[p + 0] + Avg2(Avg2(pix[p - 4], pix[top + 4]), pix[top + 0]));
                            pix[p + 1] = (byte)(pix[p + 1] + Avg2(Avg2(pix[p - 3], pix[top + 5]), pix[top + 1]));
                            pix[p + 2] = (byte)(pix[p + 2] + Avg2(Avg2(pix[p - 2], pix[top + 6]), pix[top + 2]));
                            pix[p + 3] = (byte)(pix[p + 3] + Avg2(Avg2(pix[p - 1], pix[top + 7]), pix[top + 3]));
                            break;
                        case 6:
                            pix[p + 0] = (byte)(pix[p + 0] + Avg2(pix[p - 4], pix[top - 4]));
                            pix[p + 1] = (byte)(pix[p + 1] + Avg2(pix[p - 3], pix[top - 3]));
                            pix[p + 2] = (byte)(pix[p + 2] + Avg2(pix[p - 2], pix[top - 2]));
                            pix[p + 3] = (byte)(pix[p + 3] + Avg2(pix[p - 1], pix[top - 1]));
                            break;
                        case 7:
                            pix[p + 0] = (byte)(pix[p + 0] + Avg2(pix[p - 4], pix[top + 0]));
                            pix[p + 1] = (byte)(pix[p + 1] + Avg2(pix[p - 3], pix[top + 1]));
                            pix[p + 2] = (byte)(pix[p + 2] + Avg2(pix[p - 2], pix[top + 2]));
                            pix[p + 3] = (byte)(pix[p + 3] + Avg2(pix[p - 1], pix[top + 3]));
                            break;
                        case 8:
                            pix[p + 0] = (byte)(pix[p + 0] + Avg2(pix[top - 4], pix[top + 0]));
                            pix[p + 1] = (byte)(pix[p + 1] + Avg2(pix[top - 3], pix[top + 1]));
                            pix[p + 2] = (byte)(pix[p + 2] + Avg2(pix[top - 2], pix[top + 2]));
                            pix[p + 3] = (byte)(pix[p + 3] + Avg2(pix[top - 1], pix[top + 3]));
                            break;
                        case 9:
                            pix[p + 0] = (byte)(pix[p + 0] + Avg2(pix[top + 0], pix[top + 4]));
                            pix[p + 1] = (byte)(pix[p + 1] + Avg2(pix[top + 1], pix[top + 5]));
                            pix[p + 2] = (byte)(pix[p + 2] + Avg2(pix[top + 2], pix[top + 6]));
                            pix[p + 3] = (byte)(pix[p + 3] + Avg2(pix[top + 3], pix[top + 7]));
                            break;
                        case 10:
                            pix[p + 0] = (byte)(pix[p + 0] + Avg2(Avg2(pix[p - 4], pix[top - 4]), Avg2(pix[top + 0], pix[top + 4])));
                            pix[p + 1] = (byte)(pix[p + 1] + Avg2(Avg2(pix[p - 3], pix[top - 3]), Avg2(pix[top + 1], pix[top + 5])));
                            pix[p + 2] = (byte)(pix[p + 2] + Avg2(Avg2(pix[p - 2], pix[top - 2]), Avg2(pix[top + 2], pix[top + 6])));
                            pix[p + 3] = (byte)(pix[p + 3] + Avg2(Avg2(pix[p - 1], pix[top - 1]), Avg2(pix[top + 3], pix[top + 7])));
                            break;
                        case 11:
                        {
                            int l0 = pix[p - 4], l1 = pix[p - 3], l2 = pix[p - 2], l3 = pix[p - 1];
                            int c0 = pix[top - 4], c1 = pix[top - 3], c2 = pix[top - 2], c3 = pix[top - 1];
                            int t0 = pix[top + 0], t1 = pix[top + 1], t2 = pix[top + 2], t3 = pix[top + 3];
                            int dl = Math.Abs(c0 - t0) + Math.Abs(c1 - t1) + Math.Abs(c2 - t2) + Math.Abs(c3 - t3);
                            int dt = Math.Abs(c0 - l0) + Math.Abs(c1 - l1) + Math.Abs(c2 - l2) + Math.Abs(c3 - l3);
                            if (dl < dt)
                            {
                                pix[p + 0] = (byte)(pix[p + 0] + l0);
                                pix[p + 1] = (byte)(pix[p + 1] + l1);
                                pix[p + 2] = (byte)(pix[p + 2] + l2);
                                pix[p + 3] = (byte)(pix[p + 3] + l3);
                            }
                            else
                            {
                                pix[p + 0] = (byte)(pix[p + 0] + t0);
                                pix[p + 1] = (byte)(pix[p + 1] + t1);
                                pix[p + 2] = (byte)(pix[p + 2] + t2);
                                pix[p + 3] = (byte)(pix[p + 3] + t3);
                            }
                            break;
                        }
                        case 12:
                            pix[p + 0] = (byte)(pix[p + 0] + ClampAddSubtractFull(pix[p - 4], pix[top + 0], pix[top - 4]));
                            pix[p + 1] = (byte)(pix[p + 1] + ClampAddSubtractFull(pix[p - 3], pix[top + 1], pix[top - 3]));
                            pix[p + 2] = (byte)(pix[p + 2] + ClampAddSubtractFull(pix[p - 2], pix[top + 2], pix[top - 2]));
                            pix[p + 3] = (byte)(pix[p + 3] + ClampAddSubtractFull(pix[p - 1], pix[top + 3], pix[top - 1]));
                            break;
                        case 13:
                            pix[p + 0] = (byte)(pix[p + 0] + ClampAddSubtractHalf(Avg2(pix[p - 4], pix[top + 0]), pix[top - 4]));
                            pix[p + 1] = (byte)(pix[p + 1] + ClampAddSubtractHalf(Avg2(pix[p - 3], pix[top + 1]), pix[top - 3]));
                            pix[p + 2] = (byte)(pix[p + 2] + ClampAddSubtractHalf(Avg2(pix[p - 2], pix[top + 2]), pix[top - 2]));
                            pix[p + 3] = (byte)(pix[p + 3] + ClampAddSubtractHalf(Avg2(pix[p - 1], pix[top + 3]), pix[top - 1]));
                            break;
                    }

                    p += 4;
                    top += 4;
                }
            }

            return pix;
        }

        private static byte[] InverseCrossColor(ref Transform t, byte[] pix, int h)
        {
            int greenToRed = 0, greenToBlue = 0, redToBlue = 0;
            int p = 0;
            int mask = (1 << (int)t.Bits) - 1;
            int tilesPerRow = NTiles(t.OldWidth, t.Bits);

            for (int y = 0; y < h; y++)
            {
                int q = 4 * (y >> (int)t.Bits) * tilesPerRow;
                for (int x = 0; x < t.OldWidth; x++)
                {
                    if ((x & mask) == 0)
                    {
                        redToBlue = (sbyte)t.Pix[q + 0];
                        greenToBlue = (sbyte)t.Pix[q + 1];
                        greenToRed = (sbyte)t.Pix[q + 2];
                        q += 4;
                    }

                    byte red = pix[p + 0];
                    byte green = pix[p + 1];
                    byte blue = pix[p + 2];

                    red = (byte)(red + (byte)((uint)(greenToRed * (sbyte)green) >> 5));
                    blue = (byte)(blue + (byte)((uint)(greenToBlue * (sbyte)green) >> 5));
                    blue = (byte)(blue + (byte)((uint)(redToBlue * (sbyte)red) >> 5));

                    pix[p + 0] = red;
                    pix[p + 2] = blue;
                    p += 4;
                }
            }

            return pix;
        }

        private static byte[] InverseSubtractGreen(byte[] pix)
        {
            for (int p = 0; p < pix.Length; p += 4)
            {
                byte green = pix[p + 1];
                pix[p + 0] = (byte)(pix[p + 0] + green);
                pix[p + 2] = (byte)(pix[p + 2] + green);
            }
            return pix;
        }

        private static byte[] InverseColorIndexing(ref Transform t, byte[] pix, int h)
        {
            if (t.Bits == 0)
            {
                for (int p = 0; p < pix.Length; p += 4)
                {
                    int idx = 4 * pix[p + 1];
                    pix[p + 0] = t.Pix[idx + 0];
                    pix[p + 1] = t.Pix[idx + 1];
                    pix[p + 2] = t.Pix[idx + 2];
                    pix[p + 3] = t.Pix[idx + 3];
                }
                return pix;
            }

            uint vMask = 0;
            int xMask = 0;
            int bitsPerPixel = 8 >> (int)t.Bits;
            switch (t.Bits)
            {
                case 1:
                    vMask = 0x0f;
                    xMask = 0x01;
                    break;
                case 2:
                    vMask = 0x03;
                    xMask = 0x03;
                    break;
                case 3:
                    vMask = 0x01;
                    xMask = 0x07;
                    break;
            }

            int d = 0;
            int pIn = 0;
            uint v = 0;
            byte[] dst = new byte[4 * t.OldWidth * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < t.OldWidth; x++)
                {
                    if ((x & xMask) == 0)
                    {
                        v = pix[pIn + 1];
                        pIn += 4;
                    }

                    int idx = 4 * (int)(v & vMask);
                    dst[d + 0] = t.Pix[idx + 0];
                    dst[d + 1] = t.Pix[idx + 1];
                    dst[d + 2] = t.Pix[idx + 2];
                    dst[d + 3] = t.Pix[idx + 3];
                    d += 4;

                    v >>= bitsPerPixel;
                }
            }

            return dst;
        }
    }
}
