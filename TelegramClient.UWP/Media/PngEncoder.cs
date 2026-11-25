using System;
using System.IO;
using System.IO.Compression;

namespace TelegramClient.UWP.Media
{
    public static class PngEncoder
    {
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                }
                table[n] = c;
            }
            return table;
        }

        public static byte[] EncodeRgba(int width, int height, byte[] rgba)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (rgba == null || rgba.Length < width * height * 4) throw new ArgumentException("Invalid RGBA buffer");

            int stride = width * 4;
            var rawScanlines = new byte[height * (stride + 1)];
            for (int y = 0; y < height; y++)
            {
                int rowOut = y * (stride + 1);
                rawScanlines[rowOut] = 0; // Filter type 0 (None)
                Buffer.BlockCopy(rgba, y * stride, rawScanlines, rowOut + 1, stride);
            }

            byte[] compressed;
            using (var zlibStream = new MemoryStream())
            {
                // Standard zlib header (CM=8 deflate, CINFO=7 32K window, FCHECK makes 0x789C divisible by 31)
                zlibStream.WriteByte(0x78);
                zlibStream.WriteByte(0x9C);
                using (var deflate = new DeflateStream(zlibStream, CompressionLevel.Fastest, true))
                {
                    deflate.Write(rawScanlines, 0, rawScanlines.Length);
                }
                uint adler = ComputeAdler32(rawScanlines, 0, rawScanlines.Length);
                WriteBigEndianUInt32(zlibStream, adler);
                compressed = zlibStream.ToArray();
            }

            using (var png = new MemoryStream())
            {
                png.Write(PngSignature, 0, PngSignature.Length);

                var ihdr = new byte[13];
                WriteBigEndianInt32(ihdr, 0, width);
                WriteBigEndianInt32(ihdr, 4, height);
                ihdr[8] = 8; // Bit depth
                ihdr[9] = 6; // Color type 6: RGBA
                ihdr[10] = 0; // Compression
                ihdr[11] = 0; // Filter
                ihdr[12] = 0; // Interlace
                WriteChunk(png, "IHDR", ihdr, 0, ihdr.Length);

                WriteChunk(png, "IDAT", compressed, 0, compressed.Length);
                WriteChunk(png, "IEND", Array.Empty<byte>(), 0, 0);

                return png.ToArray();
            }
        }

        private static void WriteChunk(Stream output, string type, byte[] data, int offset, int length)
        {
            WriteBigEndianUInt32(output, (uint)length);
            byte[] typeBytes = new byte[4]
            {
                (byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3]
            };
            output.Write(typeBytes, 0, 4);
            if (length > 0)
            {
                output.Write(data, offset, length);
            }

            uint crc = 0xFFFFFFFFu;
            crc = UpdateCrc(crc, typeBytes, 0, 4);
            if (length > 0)
            {
                crc = UpdateCrc(crc, data, offset, length);
            }
            crc ^= 0xFFFFFFFFu;
            WriteBigEndianUInt32(output, crc);
        }

        private static uint UpdateCrc(uint crc, byte[] buf, int offset, int count)
        {
            for (int i = 0; i < count; i++)
            {
                crc = CrcTable[(crc ^ buf[offset + i]) & 0xFF] ^ (crc >> 8);
            }
            return crc;
        }

        private static uint ComputeAdler32(byte[] data, int offset, int length)
        {
            const uint Mod = 65521u;
            uint s1 = 1u;
            uint s2 = 0u;
            for (int i = 0; i < length; i++)
            {
                s1 = (s1 + data[offset + i]) % Mod;
                s2 = (s2 + s1) % Mod;
            }
            return (s2 << 16) | s1;
        }

        private static void WriteBigEndianInt32(byte[] buf, int offset, int value)
        {
            buf[offset] = (byte)(value >> 24);
            buf[offset + 1] = (byte)(value >> 16);
            buf[offset + 2] = (byte)(value >> 8);
            buf[offset + 3] = (byte)value;
        }

        private static void WriteBigEndianUInt32(Stream s, uint value)
        {
            s.WriteByte((byte)(value >> 24));
            s.WriteByte((byte)(value >> 16));
            s.WriteByte((byte)(value >> 8));
            s.WriteByte((byte)value);
        }
    }
}
