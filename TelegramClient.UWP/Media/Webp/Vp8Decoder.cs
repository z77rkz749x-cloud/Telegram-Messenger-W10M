// Ported from golang.org/x/image/vp8 (BSD-3-Clause; see LICENSE.GoImage.txt).
using System;

namespace TelegramClient.UWP.Media.Webp
{
    internal sealed class Vp8Decoder
    {
        private const int NSegment = 4;
        private const int NSegmentProb = 3;
        private const int NRefLFDelta = 4;
        private const int NModeLFDelta = 4;

        private const int PlaneY1WithY2 = 0;
        private const int PlaneY2 = 1;
        private const int PlaneUV = 2;
        private const int PlaneY1SansY2 = 3;
        private const int NPlane = 4;
        private const int NBand = 8;
        private const int NContext = 3;
        private const int NProb = 11;

        private const int NPred = 10;
        private const byte PredDC = 0;
        private const byte PredTM = 1;
        private const byte PredVE = 2;
        private const byte PredHE = 3;
        private const byte PredRD = 4;
        private const byte PredVR = 5;
        private const byte PredLD = 6;
        private const byte PredVL = 7;
        private const byte PredHD = 8;
        private const byte PredHU = 9;
        private const byte PredDCTop = 10;
        private const byte PredDCLeft = 11;
        private const byte PredDCTopLeft = 12;

        private const byte UniformProb = 128;

        private const int BCoeffBase = 1 * 16 * 16 + 0 * 8 * 8;
        private const int RCoeffBase = 1 * 16 * 16 + 1 * 8 * 8;
        private const int WhtCoeffBase = 1 * 16 * 16 + 2 * 8 * 8;

        private const int YbrYX = 8;
        private const int YbrYY = 1;
        private const int YbrBX = 8;
        private const int YbrBY = 18;
        private const int YbrRX = 24;
        private const int YbrRY = 18;

        private static readonly byte[] LutShift =
        {
            7, 6, 6, 5, 5, 5, 5, 4, 4, 4, 4, 4, 4, 4, 4,
            3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
            2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
            2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1
        };

        private static readonly byte[] LutRangeM1 =
        {
            127,
            127, 191,
            127, 159, 191, 223,
            127, 143, 159, 175, 191, 207, 223, 239,
            127, 135, 143, 151, 159, 167, 175, 183, 191, 199, 207, 215, 223, 231, 239, 247,
            127, 131, 135, 139, 143, 147, 151, 155, 159, 163, 167, 171, 175, 179, 183, 187,
            191, 195, 199, 203, 207, 211, 215, 219, 223, 227, 231, 235, 239, 243, 247, 251,
            127, 129, 131, 133, 135, 137, 139, 141, 143, 145, 147, 149, 151, 153, 155, 157,
            159, 161, 163, 165, 167, 169, 171, 173, 175, 177, 179, 181, 183, 185, 187, 189,
            191, 193, 195, 197, 199, 201, 203, 205, 207, 209, 211, 213, 215, 217, 219, 221,
            223, 225, 227, 229, 231, 233, 235, 237, 239, 241, 243, 245, 247, 249, 251, 253
        };

        private static readonly ushort[] DequantTableDC =
        {
            4, 5, 6, 7, 8, 9, 10, 10,
            11, 12, 13, 14, 15, 16, 17, 17,
            18, 19, 20, 20, 21, 21, 22, 22,
            23, 23, 24, 25, 25, 26, 27, 28,
            29, 30, 31, 32, 33, 34, 35, 36,
            37, 37, 38, 39, 40, 41, 42, 43,
            44, 45, 46, 46, 47, 48, 49, 50,
            51, 52, 53, 54, 55, 56, 57, 58,
            59, 60, 61, 62, 63, 64, 65, 66,
            67, 68, 69, 70, 71, 72, 73, 74,
            75, 76, 76, 77, 78, 79, 80, 81,
            82, 83, 84, 85, 86, 87, 88, 89,
            91, 93, 95, 96, 98, 100, 101, 102,
            104, 106, 108, 110, 112, 114, 116, 118,
            122, 124, 126, 128, 130, 132, 134, 136,
            138, 140, 143, 145, 148, 151, 154, 157
        };

        private static readonly ushort[] DequantTableAC =
        {
            4, 5, 6, 7, 8, 9, 10, 11,
            12, 13, 14, 15, 16, 17, 18, 19,
            20, 21, 22, 23, 24, 25, 26, 27,
            28, 29, 30, 31, 32, 33, 34, 35,
            36, 37, 38, 39, 40, 41, 42, 43,
            44, 45, 46, 47, 48, 49, 50, 51,
            52, 53, 54, 55, 56, 57, 58, 60,
            62, 64, 66, 68, 70, 72, 74, 76,
            78, 80, 82, 84, 86, 88, 90, 92,
            94, 96, 98, 100, 102, 104, 106, 108,
            110, 112, 114, 116, 119, 122, 125, 128,
            131, 134, 137, 140, 143, 146, 149, 152,
            155, 158, 161, 164, 167, 170, 173, 177,
            181, 185, 189, 193, 197, 201, 205, 209,
            213, 217, 221, 225, 229, 234, 239, 245,
            249, 254, 259, 264, 269, 274, 279, 284
        };

        private static readonly byte[] Bands = { 0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0 };

        private static readonly byte[] Zigzag = { 0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15 };

        private static readonly byte[][] Cat3456 =
        {
            new byte[] { 173, 148, 140, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
            new byte[] { 176, 155, 140, 135, 0, 0, 0, 0, 0, 0, 0, 0 },
            new byte[] { 180, 157, 141, 134, 130, 0, 0, 0, 0, 0, 0, 0 },
            new byte[] { 254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129, 0 }
        };

        private static readonly byte[][] Unpack =
        {
            new byte[] { 0, 0, 0, 0 }, new byte[] { 1, 0, 0, 0 },
            new byte[] { 0, 1, 0, 0 }, new byte[] { 1, 1, 0, 0 },
            new byte[] { 0, 0, 1, 0 }, new byte[] { 1, 0, 1, 0 },
            new byte[] { 0, 1, 1, 0 }, new byte[] { 1, 1, 1, 0 },
            new byte[] { 0, 0, 0, 1 }, new byte[] { 1, 0, 0, 1 },
            new byte[] { 0, 1, 0, 1 }, new byte[] { 1, 1, 0, 1 },
            new byte[] { 0, 0, 1, 1 }, new byte[] { 1, 0, 1, 1 },
            new byte[] { 0, 1, 1, 1 }, new byte[] { 1, 1, 1, 1 }
        };

        private static readonly byte[] PredProb =
        {
            // 0
            231, 120, 48, 89, 115, 113, 120, 152, 112,
            152, 179, 64, 126, 170, 118, 46, 70, 95,
            175, 69, 143, 80, 85, 82, 72, 155, 103,
            56, 58, 10, 171, 218, 189, 17, 13, 152,
            114, 26, 17, 163, 44, 195, 21, 10, 173,
            121, 24, 80, 195, 26, 62, 44, 64, 85,
            144, 71, 10, 38, 171, 213, 144, 34, 26,
            170, 46, 55, 19, 136, 160, 33, 206, 71,
            63, 20, 8, 114, 114, 208, 12, 9, 226,
            81, 40, 11, 96, 182, 84, 29, 16, 36,
            // 1
            134, 183, 89, 137, 98, 101, 106, 165, 148,
            72, 187, 100, 130, 157, 111, 32, 75, 80,
            66, 102, 167, 99, 74, 62, 40, 234, 128,
            41, 53, 9, 178, 241, 141, 26, 8, 107,
            74, 43, 26, 146, 73, 166, 49, 23, 157,
            65, 38, 105, 160, 51, 52, 31, 115, 128,
            104, 79, 12, 27, 217, 255, 87, 17, 7,
            87, 68, 71, 44, 114, 51, 15, 186, 23,
            47, 41, 14, 110, 182, 183, 21, 17, 194,
            66, 45, 25, 102, 197, 189, 23, 18, 22,
            // 2
            88, 88, 147, 150, 42, 46, 45, 196, 205,
            43, 97, 183, 117, 85, 38, 35, 179, 61,
            39, 53, 200, 87, 26, 21, 43, 232, 171,
            56, 34, 51, 104, 114, 102, 29, 93, 77,
            39, 28, 85, 171, 58, 165, 90, 98, 64,
            34, 22, 116, 206, 23, 34, 43, 166, 73,
            107, 54, 32, 26, 51, 1, 81, 43, 31,
            68, 25, 106, 22, 64, 171, 36, 225, 114,
            34, 19, 21, 102, 132, 188, 16, 76, 124,
            62, 18, 78, 95, 85, 57, 50, 48, 51,
            // 3
            193, 101, 35, 159, 215, 111, 89, 46, 111,
            60, 148, 31, 172, 219, 228, 21, 18, 111,
            112, 113, 77, 85, 179, 255, 38, 120, 114,
            40, 42, 1, 196, 245, 209, 10, 25, 109,
            88, 43, 29, 140, 166, 213, 37, 43, 154,
            61, 63, 30, 155, 67, 45, 68, 1, 209,
            100, 80, 8, 43, 154, 1, 51, 26, 71,
            142, 78, 78, 16, 255, 128, 34, 197, 171,
            41, 40, 5, 102, 211, 183, 4, 1, 221,
            51, 50, 17, 168, 209, 192, 23, 25, 82,
            // 4
            138, 31, 36, 171, 27, 166, 38, 44, 229,
            67, 87, 58, 169, 82, 115, 26, 59, 179,
            63, 59, 90, 180, 59, 166, 93, 73, 154,
            40, 40, 21, 116, 143, 209, 34, 39, 175,
            47, 15, 16, 183, 34, 223, 49, 45, 183,
            46, 17, 33, 183, 6, 98, 15, 32, 183,
            57, 46, 22, 24, 128, 1, 54, 17, 37,
            65, 32, 73, 115, 28, 128, 23, 128, 205,
            40, 3, 9, 115, 51, 192, 18, 6, 223,
            87, 37, 9, 115, 59, 77, 64, 21, 47,
            // 5
            104, 55, 44, 218, 9, 54, 53, 130, 226,
            64, 90, 70, 205, 40, 41, 23, 26, 57,
            54, 57, 112, 184, 5, 41, 38, 166, 213,
            30, 34, 26, 133, 152, 116, 10, 32, 134,
            39, 19, 53, 221, 26, 114, 32, 73, 255,
            31, 9, 65, 234, 2, 15, 1, 118, 73,
            75, 32, 12, 51, 192, 255, 160, 43, 51,
            88, 31, 35, 67, 102, 85, 55, 186, 85,
            56, 21, 23, 111, 59, 205, 45, 37, 192,
            55, 38, 70, 124, 73, 102, 1, 34, 98,
            // 6
            125, 98, 42, 88, 104, 85, 117, 175, 82,
            95, 84, 53, 89, 128, 100, 113, 101, 45,
            75, 79, 123, 47, 51, 128, 81, 171, 1,
            57, 17, 5, 71, 102, 57, 53, 41, 49,
            38, 33, 13, 121, 57, 73, 26, 1, 85,
            41, 10, 67, 138, 77, 110, 90, 47, 114,
            115, 21, 2, 10, 102, 255, 166, 23, 6,
            101, 29, 16, 10, 85, 128, 101, 196, 26,
            57, 18, 10, 102, 102, 213, 34, 20, 43,
            117, 20, 15, 36, 163, 128, 68, 1, 26,
            // 7
            102, 61, 71, 37, 34, 53, 31, 243, 192,
            69, 60, 71, 38, 73, 119, 28, 222, 37,
            68, 45, 128, 34, 1, 47, 11, 245, 171,
            62, 17, 19, 70, 146, 85, 55, 62, 70,
            37, 43, 37, 154, 100, 163, 85, 160, 1,
            63, 9, 92, 136, 28, 64, 32, 201, 85,
            75, 15, 9, 9, 64, 255, 184, 119, 16,
            86, 6, 28, 5, 64, 255, 25, 248, 1,
            56, 8, 17, 132, 137, 255, 55, 116, 128,
            58, 15, 20, 82, 135, 57, 26, 121, 40,
            // 8
            164, 50, 31, 137, 154, 133, 25, 35, 218,
            51, 103, 44, 131, 131, 123, 31, 6, 158,
            86, 40, 64, 135, 148, 224, 45, 183, 128,
            22, 26, 17, 131, 240, 154, 14, 1, 209,
            45, 16, 21, 91, 64, 222, 7, 1, 197,
            56, 21, 39, 155, 60, 138, 23, 102, 213,
            83, 12, 13, 54, 192, 255, 68, 47, 28,
            85, 26, 85, 85, 128, 128, 32, 146, 171,
            18, 11, 7, 63, 144, 171, 4, 4, 246,
            35, 27, 10, 146, 174, 171, 12, 26, 128,
            // 9
            190, 80, 35, 99, 180, 80, 126, 54, 45,
            85, 126, 47, 87, 176, 51, 41, 20, 32,
            101, 75, 128, 139, 118, 146, 116, 128, 85,
            56, 41, 15, 176, 236, 85, 37, 9, 62,
            71, 30, 17, 119, 118, 255, 17, 18, 138,
            101, 38, 60, 138, 55, 70, 43, 26, 142,
            146, 36, 19, 30, 171, 255, 97, 27, 20,
            138, 45, 61, 62, 219, 1, 81, 188, 64,
            32, 41, 20, 117, 151, 142, 20, 21, 163,
            112, 19, 12, 61, 195, 128, 48, 4, 24
        };

        private static readonly byte[] TokenProbUpdateProb =
        {
            // Plane 0
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            176, 246, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            223, 241, 252, 255, 255, 255, 255, 255, 255, 255, 255,
            249, 253, 253, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 244, 252, 255, 255, 255, 255, 255, 255, 255, 255,
            234, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            253, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 246, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            239, 253, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            254, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 248, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            251, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 253, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            251, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            254, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 254, 253, 255, 254, 255, 255, 255, 255, 255, 255,
            250, 255, 254, 255, 254, 255, 255, 255, 255, 255, 255,
            254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            // Plane 1
            217, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            225, 252, 241, 253, 255, 255, 254, 255, 255, 255, 255,
            234, 250, 241, 250, 253, 255, 253, 254, 255, 255, 255,
            255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            223, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            238, 253, 254, 254, 255, 255, 255, 255, 255, 255, 255,
            255, 248, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            249, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 253, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            247, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 253, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            252, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            253, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 254, 253, 255, 255, 255, 255, 255, 255, 255, 255,
            250, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            // Plane 2
            186, 251, 250, 255, 255, 255, 255, 255, 255, 255, 255,
            234, 251, 244, 254, 255, 255, 255, 255, 255, 255, 255,
            251, 251, 243, 253, 254, 255, 254, 255, 255, 255, 255,
            255, 253, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            236, 253, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            251, 253, 253, 254, 254, 255, 255, 255, 255, 255, 255,
            255, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            254, 254, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            254, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            // Plane 3
            248, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            250, 254, 252, 254, 255, 255, 255, 255, 255, 255, 255,
            248, 254, 249, 253, 255, 255, 255, 255, 255, 255, 255,
            255, 253, 253, 255, 255, 255, 255, 255, 255, 255, 255,
            246, 253, 253, 255, 255, 255, 255, 255, 255, 255, 255,
            252, 254, 251, 254, 254, 255, 255, 255, 255, 255, 255,
            255, 254, 252, 255, 255, 255, 255, 255, 255, 255, 255,
            248, 254, 253, 255, 255, 255, 255, 255, 255, 255, 255,
            253, 255, 254, 254, 255, 255, 255, 255, 255, 255, 255,
            255, 251, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            245, 251, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            253, 253, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 251, 253, 255, 255, 255, 255, 255, 255, 255, 255,
            252, 253, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 254, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 252, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            249, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 254, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 253, 255, 255, 255, 255, 255, 255, 255, 255,
            250, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            254, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255
        };

        private static readonly byte[] DefaultTokenProb =
        {
            // Plane 0
            128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
            128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
            128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
            253, 136, 254, 255, 228, 219, 128, 128, 128, 128, 128,
            189, 129, 242, 255, 227, 213, 255, 219, 128, 128, 128,
            106, 126, 227, 252, 214, 209, 255, 255, 128, 128, 128,
            1, 98, 248, 255, 236, 226, 255, 255, 128, 128, 128,
            181, 133, 238, 254, 221, 234, 255, 154, 128, 128, 128,
            78, 134, 202, 247, 198, 180, 255, 219, 128, 128, 128,
            1, 185, 249, 255, 243, 255, 128, 128, 128, 128, 128,
            184, 150, 247, 255, 236, 224, 128, 128, 128, 128, 128,
            77, 110, 216, 255, 236, 230, 128, 128, 128, 128, 128,
            1, 101, 251, 255, 241, 255, 128, 128, 128, 128, 128,
            170, 139, 241, 252, 236, 209, 255, 255, 128, 128, 128,
            37, 116, 196, 243, 228, 255, 255, 255, 128, 128, 128,
            1, 204, 254, 255, 245, 255, 128, 128, 128, 128, 128,
            207, 160, 250, 255, 238, 128, 128, 128, 128, 128, 128,
            102, 103, 231, 255, 211, 171, 128, 128, 128, 128, 128,
            1, 152, 252, 255, 240, 255, 128, 128, 128, 128, 128,
            177, 135, 243, 255, 234, 225, 128, 128, 128, 128, 128,
            80, 129, 211, 255, 194, 224, 128, 128, 128, 128, 128,
            1, 1, 255, 128, 128, 128, 128, 128, 128, 128, 128,
            246, 1, 255, 128, 128, 128, 128, 128, 128, 128, 128,
            255, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
            // Plane 1
            198, 35, 237, 223, 193, 187, 162, 160, 145, 155, 62,
            131, 45, 198, 221, 172, 176, 220, 157, 252, 221, 1,
            68, 47, 146, 208, 149, 167, 221, 162, 255, 223, 128,
            1, 149, 241, 255, 221, 224, 255, 255, 128, 128, 128,
            184, 141, 234, 253, 222, 220, 255, 199, 128, 128, 128,
            81, 99, 181, 242, 176, 190, 249, 202, 255, 255, 128,
            1, 129, 232, 253, 214, 197, 242, 196, 255, 255, 128,
            99, 121, 210, 250, 201, 198, 255, 202, 128, 128, 128,
            23, 91, 163, 242, 170, 187, 247, 210, 255, 255, 128,
            1, 200, 246, 255, 234, 255, 128, 128, 128, 128, 128,
            109, 178, 241, 255, 231, 245, 255, 255, 128, 128, 128,
            44, 130, 201, 253, 205, 192, 255, 255, 128, 128, 128,
            1, 132, 239, 251, 219, 209, 255, 165, 128, 128, 128,
            94, 136, 225, 251, 218, 190, 255, 255, 128, 128, 128,
            22, 100, 174, 245, 186, 161, 255, 199, 128, 128, 128,
            1, 182, 249, 255, 232, 235, 128, 128, 128, 128, 128,
            124, 143, 241, 255, 227, 234, 128, 128, 128, 128, 128,
            35, 77, 181, 251, 193, 211, 255, 205, 128, 128, 128,
            1, 157, 247, 255, 236, 231, 255, 255, 128, 128, 128,
            121, 141, 235, 255, 225, 227, 255, 255, 128, 128, 128,
            45, 99, 188, 251, 195, 217, 255, 224, 128, 128, 128,
            1, 1, 251, 255, 213, 255, 128, 128, 128, 128, 128,
            203, 1, 248, 255, 255, 128, 128, 128, 128, 128, 128,
            137, 1, 177, 255, 224, 255, 128, 128, 128, 128, 128,
            // Plane 2
            253, 9, 248, 251, 207, 208, 255, 192, 128, 128, 128,
            175, 13, 224, 243, 193, 185, 249, 198, 255, 255, 128,
            73, 17, 171, 221, 161, 179, 236, 167, 255, 234, 128,
            1, 95, 247, 253, 212, 183, 255, 255, 128, 128, 128,
            239, 90, 244, 250, 211, 209, 255, 255, 128, 128, 128,
            155, 77, 195, 248, 188, 195, 255, 255, 128, 128, 128,
            1, 24, 239, 251, 218, 219, 255, 205, 128, 128, 128,
            201, 51, 219, 255, 196, 186, 128, 128, 128, 128, 128,
            69, 46, 190, 239, 201, 218, 255, 228, 128, 128, 128,
            1, 191, 251, 255, 255, 128, 128, 128, 128, 128, 128,
            223, 165, 249, 255, 213, 255, 128, 128, 128, 128, 128,
            141, 124, 248, 255, 255, 128, 128, 128, 128, 128, 128,
            1, 16, 248, 255, 255, 128, 128, 128, 128, 128, 128,
            190, 36, 230, 255, 236, 255, 128, 128, 128, 128, 128,
            149, 1, 255, 128, 128, 128, 128, 128, 128, 128, 128,
            1, 226, 255, 128, 128, 128, 128, 128, 128, 128, 128,
            247, 192, 255, 128, 128, 128, 128, 128, 128, 128, 128,
            240, 128, 255, 128, 128, 128, 128, 128, 128, 128, 128,
            1, 134, 252, 255, 255, 128, 128, 128, 128, 128, 128,
            213, 62, 250, 255, 255, 128, 128, 128, 128, 128, 128,
            55, 93, 255, 128, 128, 128, 128, 128, 128, 128, 128,
            128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
            128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
            128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
            // Plane 3
            202, 24, 213, 235, 186, 191, 220, 160, 240, 175, 255,
            126, 38, 182, 232, 169, 184, 228, 174, 255, 187, 128,
            61, 46, 138, 219, 151, 178, 240, 170, 255, 216, 128,
            1, 112, 230, 250, 199, 191, 247, 159, 255, 255, 128,
            166, 109, 228, 252, 211, 215, 255, 174, 128, 128, 128,
            39, 77, 162, 232, 172, 180, 245, 178, 255, 255, 128,
            1, 52, 220, 246, 198, 199, 249, 220, 255, 255, 128,
            124, 74, 191, 243, 183, 193, 250, 221, 255, 255, 128,
            24, 71, 130, 219, 154, 170, 243, 182, 255, 255, 128,
            1, 182, 225, 249, 219, 240, 255, 224, 128, 128, 128,
            149, 150, 226, 252, 216, 205, 255, 171, 128, 128, 128,
            28, 108, 170, 242, 183, 194, 254, 223, 255, 255, 128,
            1, 81, 230, 252, 204, 203, 255, 192, 128, 128, 128,
            123, 102, 209, 247, 188, 196, 255, 233, 128, 128, 128,
            20, 95, 153, 243, 164, 173, 255, 203, 128, 128, 128,
            1, 222, 248, 255, 216, 213, 128, 128, 128, 128, 128,
            168, 175, 246, 252, 235, 205, 255, 255, 128, 128, 128,
            47, 116, 215, 255, 211, 212, 255, 255, 128, 128, 128,
            1, 121, 236, 253, 212, 214, 255, 255, 128, 128, 128,
            141, 84, 213, 252, 201, 202, 255, 219, 128, 128, 128,
            42, 80, 160, 240, 162, 185, 255, 205, 128, 128, 128,
            1, 1, 255, 128, 128, 128, 128, 128, 128, 128, 128,
            244, 1, 255, 128, 128, 128, 128, 128, 128, 128, 128,
            238, 1, 255, 128, 128, 128, 128, 128, 128, 128, 128
        };

        private sealed class Partition
        {
            private byte[] _buf;
            private int _pos;
            private int _end;
            private uint _rangeM1;
            private uint _bits;
            private byte _nBits;
            public bool UnexpectedEOF;

            public void Init(byte[] buf, int offset, int length)
            {
                _buf = buf;
                _pos = offset;
                _end = offset + length;
                _rangeM1 = 254;
                _bits = 0;
                _nBits = 0;
                UnexpectedEOF = false;
            }

            public bool ReadBit(byte prob)
            {
                if (_nBits < 8)
                {
                    if (_pos >= _end)
                    {
                        UnexpectedEOF = true;
                        return false;
                    }
                    uint x = _buf[_pos++];
                    _bits |= x << (8 - _nBits);
                    _nBits += 8;
                }
                uint split = ((_rangeM1 * prob) >> 8) + 1u;
                bool bit = _bits >= (split << 8);
                if (bit)
                {
                    _rangeM1 -= split;
                    _bits -= (split << 8);
                }
                else
                {
                    _rangeM1 = split - 1u;
                }
                if (_rangeM1 < 127u)
                {
                    byte shift = LutShift[_rangeM1];
                    _rangeM1 = LutRangeM1[_rangeM1];
                    _bits <<= shift;
                    _nBits -= shift;
                }
                return bit;
            }

            public uint ReadUint(byte prob, byte n)
            {
                uint u = 0;
                while (n > 0)
                {
                    n--;
                    if (ReadBit(prob))
                        u |= 1u << n;
                }
                return u;
            }

            public int ReadInt(byte prob, byte n)
            {
                uint u = ReadUint(prob, n);
                bool b = ReadBit(prob);
                return b ? -(int)u : (int)u;
            }

            public int ReadOptionalInt(byte prob, byte n)
            {
                if (!ReadBit(prob))
                    return 0;
                return ReadInt(prob, n);
            }
        }

        private struct Quant
        {
            public ushort Y1Dc, Y1Ac;
            public ushort Y2Dc, Y2Ac;
            public ushort UvDc, UvAc;
        }

        private struct FilterParam
        {
            public byte Level;
            public byte ILevel;
            public byte HLevel;
            public bool Inner;
        }

        private struct MbState
        {
            public byte Pred0, Pred1, Pred2, Pred3;
            public byte NzMask;
            public byte NzY16;
        }

        public bool KeyFrame { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public int YStride { get; private set; }
        public int CStride { get; private set; }
        public byte[] YPlane { get; private set; }
        public byte[] CbPlane { get; private set; }
        public byte[] CrPlane { get; private set; }

        private byte[] _data;
        private int _pos;
        private int _end;

        private uint _firstPartitionLen;
        private int _mbw, _mbh;

        private bool _useSegment;
        private bool _updateMap;
        private bool _relativeDelta;
        private readonly sbyte[] _segQuantizer = new sbyte[NSegment];
        private readonly sbyte[] _segFilterStrength = new sbyte[NSegment];
        private readonly byte[] _segProb = new byte[NSegmentProb];

        private bool _filterSimple;
        private sbyte _filterLevel;
        private byte _filterSharpness;
        private bool _useLFDelta;
        private readonly sbyte[] _refLFDelta = new sbyte[NRefLFDelta];
        private readonly sbyte[] _modeLFDelta = new sbyte[NModeLFDelta];
        private readonly sbyte[] _perSegmentLevel = new sbyte[NSegment];

        private readonly Partition _fp = new Partition();
        private readonly Partition[] _op =
        {
            new Partition(), new Partition(), new Partition(), new Partition(),
            new Partition(), new Partition(), new Partition(), new Partition()
        };
        private int _nOP;

        private readonly Quant[] _quant = new Quant[NSegment];
        private readonly byte[] _tokenProb = new byte[NPlane * NBand * NContext * NProb];
        private bool _useSkipProb;
        private byte _skipProb;

        private readonly FilterParam[] _filterParams = new FilterParam[NSegment * 2];
        private FilterParam[] _perMBFilterParams;

        private int _segment;
        private MbState _leftMB;
        private MbState[] _upMB;
        private uint _nzDCMask;
        private uint _nzACMask;
        private bool _usePredY16;
        private byte _predY16;
        private byte _predC8;
        private readonly byte[] _predY4 = new byte[16];

        private readonly short[] _coeff = new short[1 * 16 * 16 + 2 * 8 * 8 + 1 * 4 * 4];
        private readonly byte[] _ybr = new byte[26 * 32];

        public bool DecodeHeader(byte[] data, int offset, int length)
        {
            if (data == null || offset < 0 || length < 3 || offset + length > data.Length)
                return false;

            _data = data;
            _pos = offset;
            _end = offset + length;

            byte b0 = _data[_pos++];
            byte b1 = _data[_pos++];
            byte b2 = _data[_pos++];

            KeyFrame = (b0 & 1) == 0;
            _firstPartitionLen = ((uint)b0 >> 5) | ((uint)b1 << 3) | ((uint)b2 << 11);
            if (!KeyFrame)
                return false;

            if (_pos + 7 > _end)
                return false;

            byte m0 = _data[_pos++];
            byte m1 = _data[_pos++];
            byte m2 = _data[_pos++];
            byte w0 = _data[_pos++];
            byte w1 = _data[_pos++];
            byte h0 = _data[_pos++];
            byte h1 = _data[_pos++];

            if (m0 != 0x9d || m1 != 0x01 || m2 != 0x2a)
                return false;

            Width = ((w1 & 0x3f) << 8) | w0;
            Height = ((h1 & 0x3f) << 8) | h0;
            if (Width <= 0 || Height <= 0)
                return false;

            _mbw = (Width + 0x0f) >> 4;
            _mbh = (Height + 0x0f) >> 4;

            _useSegment = false;
            _updateMap = false;
            _relativeDelta = false;
            Array.Clear(_segQuantizer, 0, NSegment);
            Array.Clear(_segFilterStrength, 0, NSegment);
            _segProb[0] = 0xff;
            _segProb[1] = 0xff;
            _segProb[2] = 0xff;

            Array.Clear(_refLFDelta, 0, NRefLFDelta);
            Array.Clear(_modeLFDelta, 0, NModeLFDelta);
            Array.Clear(_perSegmentLevel, 0, NSegment);

            Buffer.BlockCopy(DefaultTokenProb, 0, _tokenProb, 0, _tokenProb.Length);
            _segment = 0;

            return true;
        }

        public bool DecodeFrame()
        {
            YStride = 16 * _mbw;
            CStride = 8 * _mbw;
            int ySize = YStride * 16 * _mbh;
            int cSize = CStride * 8 * _mbh;
            if (YPlane == null || YPlane.Length < ySize)
                YPlane = new byte[ySize];
            if (CbPlane == null || CbPlane.Length < cSize)
                CbPlane = new byte[cSize];
            if (CrPlane == null || CrPlane.Length < cSize)
                CrPlane = new byte[cSize];
            if (_perMBFilterParams == null || _perMBFilterParams.Length < _mbw * _mbh)
                _perMBFilterParams = new FilterParam[_mbw * _mbh];
            if (_upMB == null || _upMB.Length < _mbw)
                _upMB = new MbState[_mbw];

            if (!ParseOtherHeaders())
                return false;

            Array.Clear(_upMB, 0, _mbw);
            for (int mby = 0; mby < _mbh; mby++)
            {
                _leftMB = new MbState();
                for (int mbx = 0; mbx < _mbw; mbx++)
                {
                    bool skip = Reconstruct(mbx, mby);
                    int idx = _segment * 2 + (!_usePredY16 ? 1 : 0);
                    FilterParam fs = _filterParams[idx];
                    fs.Inner = fs.Inner || !skip;
                    _perMBFilterParams[_mbw * mby + mbx] = fs;
                }
            }

            if (_fp.UnexpectedEOF)
                return false;
            for (int i = 0; i < _nOP; i++)
            {
                if (_op[i].UnexpectedEOF)
                    return false;
            }

            if (_filterLevel != 0)
            {
                if (_filterSimple)
                    SimpleFilter();
                else
                    NormalFilter();
            }

            return true;
        }

        private bool ParseOtherHeaders()
        {
            int fpLen = (int)_firstPartitionLen;
            if (fpLen < 0 || _pos + fpLen > _end)
                return false;

            _fp.Init(_data, _pos, fpLen);
            _pos += fpLen;

            if (KeyFrame)
            {
                _fp.ReadBit(UniformProb);
                _fp.ReadBit(UniformProb);
            }

            ParseSegmentHeader();
            ParseFilterHeader();
            if (!ParseOtherPartitions())
                return false;
            ParseQuant();

            if (!KeyFrame)
                return false;

            _fp.ReadBit(UniformProb);
            ParseTokenProb();
            _useSkipProb = _fp.ReadBit(UniformProb);
            if (_useSkipProb)
                _skipProb = (byte)_fp.ReadUint(UniformProb, 8);

            return !_fp.UnexpectedEOF;
        }

        private void ParseSegmentHeader()
        {
            _useSegment = _fp.ReadBit(UniformProb);
            if (!_useSegment)
            {
                _updateMap = false;
                return;
            }
            _updateMap = _fp.ReadBit(UniformProb);
            if (_fp.ReadBit(UniformProb))
            {
                _relativeDelta = !_fp.ReadBit(UniformProb);
                for (int i = 0; i < NSegment; i++)
                    _segQuantizer[i] = (sbyte)_fp.ReadOptionalInt(UniformProb, 7);
                for (int i = 0; i < NSegment; i++)
                    _segFilterStrength[i] = (sbyte)_fp.ReadOptionalInt(UniformProb, 6);
            }
            if (!_updateMap)
                return;
            for (int i = 0; i < NSegmentProb; i++)
            {
                if (_fp.ReadBit(UniformProb))
                    _segProb[i] = (byte)_fp.ReadUint(UniformProb, 8);
                else
                    _segProb[i] = 0xff;
            }
        }

        private void ParseFilterHeader()
        {
            _filterSimple = _fp.ReadBit(UniformProb);
            _filterLevel = (sbyte)_fp.ReadUint(UniformProb, 6);
            _filterSharpness = (byte)_fp.ReadUint(UniformProb, 3);
            _useLFDelta = _fp.ReadBit(UniformProb);
            if (_useLFDelta && _fp.ReadBit(UniformProb))
            {
                for (int i = 0; i < NRefLFDelta; i++)
                    _refLFDelta[i] = (sbyte)_fp.ReadOptionalInt(UniformProb, 6);
                for (int i = 0; i < NModeLFDelta; i++)
                    _modeLFDelta[i] = (sbyte)_fp.ReadOptionalInt(UniformProb, 6);
            }
            if (_filterLevel == 0)
                return;
            if (_useSegment)
            {
                for (int i = 0; i < NSegment; i++)
                {
                    sbyte strength = _segFilterStrength[i];
                    if (_relativeDelta)
                        strength = (sbyte)(strength + _filterLevel);
                    _perSegmentLevel[i] = strength;
                }
            }
            else
            {
                _perSegmentLevel[0] = _filterLevel;
            }
            ComputeFilterParams();
        }

        private bool ParseOtherPartitions()
        {
            _nOP = 1 << (int)_fp.ReadUint(UniformProb, 2);
            int rem = _end - _pos;
            int n = 3 * (_nOP - 1);
            int[] partLens = new int[_nOP];
            partLens[_nOP - 1] = rem - n;
            if (partLens[_nOP - 1] < 0)
                return false;

            if (n > 0)
            {
                int hdrStart = _pos;
                _pos += n;
                for (int i = 0; i < _nOP - 1; i++)
                {
                    int b0 = _data[hdrStart + 3 * i + 0];
                    int b1 = _data[hdrStart + 3 * i + 1];
                    int b2 = _data[hdrStart + 3 * i + 2];
                    int pl = b0 | (b1 << 8) | (b2 << 16);
                    if (pl > partLens[_nOP - 1])
                        return false;
                    partLens[i] = pl;
                    partLens[_nOP - 1] -= pl;
                }
            }

            if (partLens[_nOP - 1] >= (1 << 24))
                return false;

            for (int i = 0; i < _nOP; i++)
            {
                int pl = partLens[i];
                if (_pos + pl > _end)
                    return false;
                _op[i].Init(_data, _pos, pl);
                _pos += pl;
            }
            return true;
        }

        private static int Clip(int x, int min, int max)
        {
            if (x < min) return min;
            if (x > max) return max;
            return x;
        }

        private void ParseQuant()
        {
            int baseQ0 = (int)_fp.ReadUint(UniformProb, 7);
            int dqy1DC = _fp.ReadOptionalInt(UniformProb, 4);
            const int dqy1AC = 0;
            int dqy2DC = _fp.ReadOptionalInt(UniformProb, 4);
            int dqy2AC = _fp.ReadOptionalInt(UniformProb, 4);
            int dquvDC = _fp.ReadOptionalInt(UniformProb, 4);
            int dquvAC = _fp.ReadOptionalInt(UniformProb, 4);

            for (int i = 0; i < NSegment; i++)
            {
                int q = baseQ0;
                if (_useSegment)
                    q = _relativeDelta ? (q + _segQuantizer[i]) : _segQuantizer[i];

                _quant[i].Y1Dc = DequantTableDC[Clip(q + dqy1DC, 0, 127)];
                _quant[i].Y1Ac = DequantTableAC[Clip(q + dqy1AC, 0, 127)];
                _quant[i].Y2Dc = (ushort)(DequantTableDC[Clip(q + dqy2DC, 0, 127)] * 2);
                _quant[i].Y2Ac = (ushort)(DequantTableAC[Clip(q + dqy2AC, 0, 127)] * 155 / 100);
                if (_quant[i].Y2Ac < 8)
                    _quant[i].Y2Ac = 8;
                _quant[i].UvDc = DequantTableDC[Clip(q + dquvDC, 0, 117)];
                _quant[i].UvAc = DequantTableAC[Clip(q + dquvAC, 0, 127)];
            }
        }

        private void ParseTokenProb()
        {
            for (int i = 0; i < _tokenProb.Length; i++)
            {
                if (_fp.ReadBit(TokenProbUpdateProb[i]))
                    _tokenProb[i] = (byte)_fp.ReadUint(UniformProb, 8);
            }
        }

        private void ComputeFilterParams()
        {
            for (int i = 0; i < NSegment; i++)
            {
                int baseLevel = _filterLevel;
                if (_useSegment)
                {
                    baseLevel = _segFilterStrength[i];
                    if (_relativeDelta)
                        baseLevel += _filterLevel;
                }

                for (int j = 0; j < 2; j++)
                {
                    FilterParam p = new FilterParam { Inner = j != 0 };
                    int level = baseLevel;
                    if (_useLFDelta)
                    {
                        level += _refLFDelta[0];
                        if (j != 0)
                            level += _modeLFDelta[0];
                    }

                    if (level <= 0)
                    {
                        p.Level = 0;
                        _filterParams[i * 2 + j] = p;
                        continue;
                    }
                    if (level > 63)
                        level = 63;

                    int ilevel = level;
                    if (_filterSharpness > 0)
                    {
                        if (_filterSharpness > 4)
                            ilevel >>= 2;
                        else
                            ilevel >>= 1;
                        int x = 9 - _filterSharpness;
                        if (ilevel > x)
                            ilevel = x;
                    }
                    if (ilevel < 1)
                        ilevel = 1;

                    p.ILevel = (byte)ilevel;
                    p.Level = (byte)(2 * level + ilevel);
                    if (KeyFrame)
                    {
                        if (level < 15) p.HLevel = 0;
                        else if (level < 40) p.HLevel = 1;
                        else p.HLevel = 2;
                    }
                    else
                    {
                        if (level < 15) p.HLevel = 0;
                        else if (level < 20) p.HLevel = 1;
                        else if (level < 40) p.HLevel = 2;
                        else p.HLevel = 3;
                    }
                    _filterParams[i * 2 + j] = p;
                }
            }
        }

        private void PrepareYBR(int mbx, int mby)
        {
            if (mbx == 0)
            {
                for (int y = 0; y < 17; y++)
                    _ybr[(y << 5) + 7] = 0x81;
                for (int y = 17; y < 26; y++)
                {
                    _ybr[(y << 5) + 7] = 0x81;
                    _ybr[(y << 5) + 23] = 0x81;
                }
            }
            else
            {
                for (int y = 0; y < 17; y++)
                    _ybr[(y << 5) + 7] = _ybr[(y << 5) + 7 + 16];
                for (int y = 17; y < 26; y++)
                {
                    _ybr[(y << 5) + 7] = _ybr[(y << 5) + 15];
                    _ybr[(y << 5) + 23] = _ybr[(y << 5) + 31];
                }
            }

            if (mby == 0)
            {
                for (int x = 7; x < 28; x++)
                    _ybr[x] = 0x7f;
                for (int x = 7; x < 16; x++)
                    _ybr[(17 << 5) + x] = 0x7f;
                for (int x = 23; x < 32; x++)
                    _ybr[(17 << 5) + x] = 0x7f;
            }
            else
            {
                int yRowBase = (16 * mby - 1) * YStride + 16 * mbx;
                for (int i = 0; i < 16; i++)
                    _ybr[8 + i] = YPlane[yRowBase + i];

                int cRowBase = (8 * mby - 1) * CStride + 8 * mbx;
                for (int i = 0; i < 8; i++)
                    _ybr[(17 << 5) + 8 + i] = CbPlane[cRowBase + i];
                for (int i = 0; i < 8; i++)
                    _ybr[(17 << 5) + 24 + i] = CrPlane[cRowBase + i];

                if (mbx == _mbw - 1)
                {
                    byte last = YPlane[yRowBase + 15];
                    for (int i = 16; i < 20; i++)
                        _ybr[8 + i] = last;
                }
                else
                {
                    for (int i = 16; i < 20; i++)
                        _ybr[8 + i] = YPlane[yRowBase + i];
                }
            }

            for (int y = 4; y < 16; y += 4)
            {
                int row = y << 5;
                _ybr[row + 24] = _ybr[24];
                _ybr[row + 25] = _ybr[25];
                _ybr[row + 26] = _ybr[26];
                _ybr[row + 27] = _ybr[27];
            }
        }

        private void ParsePredModeY16(int mbx)
        {
            byte p;
            if (!_fp.ReadBit(156))
                p = !_fp.ReadBit(163) ? PredDC : PredVE;
            else
                p = !_fp.ReadBit(128) ? PredHE : PredTM;

            _upMB[mbx].Pred0 = p; _upMB[mbx].Pred1 = p; _upMB[mbx].Pred2 = p; _upMB[mbx].Pred3 = p;
            _leftMB.Pred0 = p; _leftMB.Pred1 = p; _leftMB.Pred2 = p; _leftMB.Pred3 = p;
            _predY16 = p;
        }

        private void ParsePredModeC8()
        {
            if (!_fp.ReadBit(142)) _predC8 = PredDC;
            else if (!_fp.ReadBit(114)) _predC8 = PredVE;
            else if (!_fp.ReadBit(183)) _predC8 = PredHE;
            else _predC8 = PredTM;
        }

        private static byte GetPred(ref MbState s, int idx)
        {
            switch (idx)
            {
                case 0: return s.Pred0;
                case 1: return s.Pred1;
                case 2: return s.Pred2;
                default: return s.Pred3;
            }
        }

        private static void SetPred(ref MbState s, int idx, byte v)
        {
            switch (idx)
            {
                case 0: s.Pred0 = v; break;
                case 1: s.Pred1 = v; break;
                case 2: s.Pred2 = v; break;
                default: s.Pred3 = v; break;
            }
        }

        private void ParsePredModeY4(int mbx)
        {
            for (int j = 0; j < 4; j++)
            {
                byte p = GetPred(ref _leftMB, j);
                for (int i = 0; i < 4; i++)
                {
                    int up = GetPred(ref _upMB[mbx], i);
                    int probOff = (up * NPred + p) * 9;
                    if (!_fp.ReadBit(PredProb[probOff + 0])) p = PredDC;
                    else if (!_fp.ReadBit(PredProb[probOff + 1])) p = PredTM;
                    else if (!_fp.ReadBit(PredProb[probOff + 2])) p = PredVE;
                    else if (!_fp.ReadBit(PredProb[probOff + 3]))
                    {
                        if (!_fp.ReadBit(PredProb[probOff + 4])) p = PredHE;
                        else if (!_fp.ReadBit(PredProb[probOff + 5])) p = PredRD;
                        else p = PredVR;
                    }
                    else if (!_fp.ReadBit(PredProb[probOff + 6])) p = PredLD;
                    else if (!_fp.ReadBit(PredProb[probOff + 7])) p = PredVL;
                    else if (!_fp.ReadBit(PredProb[probOff + 8])) p = PredHD;
                    else p = PredHU;

                    _predY4[j * 4 + i] = p;
                    SetPred(ref _upMB[mbx], i, p);
                }
                SetPred(ref _leftMB, j, p);
            }
        }

        private byte ParseResiduals4(Partition r, int plane, byte context, ushort qDc, ushort qAc, bool skipFirstCoeff, int coeffBase)
        {
            int planeBase = plane * NBand * NContext * NProb;
            int n = skipFirstCoeff ? 1 : 0;
            int pOff = planeBase + (Bands[n] * NContext + context) * NProb;
            if (!r.ReadBit(_tokenProb[pOff + 0]))
                return 0;

            while (n != 16)
            {
                n++;
                if (!r.ReadBit(_tokenProb[pOff + 1]))
                {
                    pOff = planeBase + (Bands[n] * NContext + 0) * NProb;
                    continue;
                }

                uint v;
                if (!r.ReadBit(_tokenProb[pOff + 2]))
                {
                    v = 1;
                    pOff = planeBase + (Bands[n] * NContext + 1) * NProb;
                }
                else
                {
                    if (!r.ReadBit(_tokenProb[pOff + 3]))
                    {
                        if (!r.ReadBit(_tokenProb[pOff + 4]))
                            v = 2;
                        else
                            v = 3u + r.ReadUint(_tokenProb[pOff + 5], 1);
                    }
                    else if (!r.ReadBit(_tokenProb[pOff + 6]))
                    {
                        if (!r.ReadBit(_tokenProb[pOff + 7]))
                            v = 5u + r.ReadUint(159, 1);
                        else
                            v = 7u + 2u * r.ReadUint(165, 1) + r.ReadUint(145, 1);
                    }
                    else
                    {
                        uint b1 = r.ReadUint(_tokenProb[pOff + 8], 1);
                        uint b0 = r.ReadUint(_tokenProb[pOff + 9 + (int)b1], 1);
                        uint cat = 2u * b1 + b0;
                        byte[] tab = Cat3456[cat];
                        v = 0;
                        for (int i = 0; tab[i] != 0; i++)
                        {
                            v *= 2u;
                            v += r.ReadUint(tab[i], 1);
                        }
                        v += 3u + (8u << (int)cat);
                    }
                    pOff = planeBase + (Bands[n] * NContext + 2) * NProb;
                }

                byte z = Zigzag[n - 1];
                int c = (int)v * (z > 0 ? qAc : qDc);
                if (r.ReadBit(UniformProb))
                    c = -c;
                _coeff[coeffBase + z] = (short)c;

                if (n == 16 || !r.ReadBit(_tokenProb[pOff + 0]))
                    return 1;
            }
            return 1;
        }

        private static uint Pack4(byte[] x, int shift)
        {
            uint u = (uint)x[0] | ((uint)x[1] << 1) | ((uint)x[2] << 2) | ((uint)x[3] << 3);
            return u << shift;
        }

        private bool ParseResiduals(int mbx, int mby)
        {
            Partition part = _op[mby & (_nOP - 1)];
            int plane = PlaneY1SansY2;
            Quant q = _quant[_segment];

            if (_usePredY16)
            {
                byte nz = ParseResiduals4(part, PlaneY2, (byte)(_leftMB.NzY16 + _upMB[mbx].NzY16), q.Y2Dc, q.Y2Ac, false, WhtCoeffBase);
                _leftMB.NzY16 = nz;
                _upMB[mbx].NzY16 = nz;
                InverseWHT16();
                plane = PlaneY1WithY2;
            }

            byte[] nzDC = new byte[4];
            byte[] nzAC = new byte[4];
            uint nzDCMask = 0;
            uint nzACMask = 0;
            int coeffBase = 0;

            byte[] lnz = new byte[4];
            byte[] unz = new byte[4];
            Array.Copy(Unpack[_leftMB.NzMask & 0x0f], lnz, 4);
            Array.Copy(Unpack[_upMB[mbx].NzMask & 0x0f], unz, 4);

            for (int y = 0; y < 4; y++)
            {
                byte nz = lnz[y];
                for (int x = 0; x < 4; x++)
                {
                    nz = ParseResiduals4(part, plane, (byte)(nz + unz[x]), q.Y1Dc, q.Y1Ac, _usePredY16, coeffBase);
                    unz[x] = nz;
                    nzAC[x] = nz;
                    nzDC[x] = _coeff[coeffBase] != 0 ? (byte)1 : (byte)0;
                    coeffBase += 16;
                }
                lnz[y] = nz;
                nzDCMask |= Pack4(nzDC, y * 4);
                nzACMask |= Pack4(nzAC, y * 4);
            }

            uint lnzMask = Pack4(lnz, 0);
            uint unzMask = Pack4(unz, 0);

            Array.Copy(Unpack[_leftMB.NzMask >> 4], lnz, 4);
            Array.Copy(Unpack[_upMB[mbx].NzMask >> 4], unz, 4);

            for (int c = 0; c < 4; c += 2)
            {
                for (int y = 0; y < 2; y++)
                {
                    byte nz = lnz[y + c];
                    for (int x = 0; x < 2; x++)
                    {
                        nz = ParseResiduals4(part, PlaneUV, (byte)(nz + unz[x + c]), q.UvDc, q.UvAc, false, coeffBase);
                        unz[x + c] = nz;
                        nzAC[y * 2 + x] = nz;
                        nzDC[y * 2 + x] = _coeff[coeffBase] != 0 ? (byte)1 : (byte)0;
                        coeffBase += 16;
                    }
                    lnz[y + c] = nz;
                }
                nzDCMask |= Pack4(nzDC, 16 + c * 2);
                nzACMask |= Pack4(nzAC, 16 + c * 2);
            }

            lnzMask |= Pack4(lnz, 4);
            unzMask |= Pack4(unz, 4);

            _leftMB.NzMask = (byte)lnzMask;
            _upMB[mbx].NzMask = (byte)unzMask;
            _nzDCMask = nzDCMask;
            _nzACMask = nzACMask;

            return nzDCMask == 0 && nzACMask == 0;
        }

        private bool Reconstruct(int mbx, int mby)
        {
            if (_updateMap)
            {
                if (!_fp.ReadBit(_segProb[0]))
                    _segment = (int)_fp.ReadUint(_segProb[1], 1);
                else
                    _segment = (int)_fp.ReadUint(_segProb[2], 1) + 2;
            }

            bool skip = false;
            if (_useSkipProb)
                skip = _fp.ReadBit(_skipProb);

            Array.Clear(_coeff, 0, _coeff.Length);
            PrepareYBR(mbx, mby);

            _usePredY16 = _fp.ReadBit(145);
            if (_usePredY16)
                ParsePredModeY16(mbx);
            else
                ParsePredModeY4(mbx);
            ParsePredModeC8();

            if (!skip)
            {
                skip = ParseResiduals(mbx, mby);
            }
            else
            {
                if (_usePredY16)
                {
                    _leftMB.NzY16 = 0;
                    _upMB[mbx].NzY16 = 0;
                }
                _leftMB.NzMask = 0;
                _upMB[mbx].NzMask = 0;
                _nzDCMask = 0;
                _nzACMask = 0;
            }

            ReconstructMacroblock(mbx, mby);

            for (int row = 0, dst = (mby * YStride + mbx) * 16; row < 16; row++, dst += YStride)
                Buffer.BlockCopy(_ybr, ((YbrYY + row) << 5) + YbrYX, YPlane, dst, 16);

            for (int row = 0, dst = (mby * CStride + mbx) * 8; row < 8; row++, dst += CStride)
            {
                Buffer.BlockCopy(_ybr, ((YbrBY + row) << 5) + YbrBX, CbPlane, dst, 8);
                Buffer.BlockCopy(_ybr, ((YbrRY + row) << 5) + YbrRX, CrPlane, dst, 8);
            }

            return skip;
        }

        private static byte CheckTopLeftPred(int mbx, int mby, byte p)
        {
            if (p != PredDC)
                return p;
            if (mbx == 0)
                return mby == 0 ? PredDCTopLeft : PredDCLeft;
            return mby == 0 ? PredDCTop : PredDC;
        }

        private void ReconstructMacroblock(int mbx, int mby)
        {
            if (_usePredY16)
            {
                byte p16 = CheckTopLeftPred(mbx, mby, _predY16);
                RunPred16(p16, 1, 8);
                for (int j = 0; j < 4; j++)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        int n = 4 * j + i;
                        int y = 4 * j + 1;
                        int x = 4 * i + 8;
                        uint mask = 1u << n;
                        if ((_nzACMask & mask) != 0)
                            InverseDCT4(y, x, 16 * n);
                        else if ((_nzDCMask & mask) != 0)
                            InverseDCT4DCOnly(y, x, 16 * n);
                    }
                }
            }
            else
            {
                for (int j = 0; j < 4; j++)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        int n = 4 * j + i;
                        int y = 4 * j + 1;
                        int x = 4 * i + 8;
                        RunPred4(_predY4[n], y, x);
                        uint mask = 1u << n;
                        if ((_nzACMask & mask) != 0)
                            InverseDCT4(y, x, 16 * n);
                        else if ((_nzDCMask & mask) != 0)
                            InverseDCT4DCOnly(y, x, 16 * n);
                    }
                }
            }

            byte p8 = CheckTopLeftPred(mbx, mby, _predC8);
            RunPred8(p8, YbrBY, YbrBX);
            if ((_nzACMask & 0x0f0000u) != 0)
                InverseDCT8(YbrBY, YbrBX, BCoeffBase);
            else if ((_nzDCMask & 0x0f0000u) != 0)
                InverseDCT8DCOnly(YbrBY, YbrBX, BCoeffBase);

            RunPred8(p8, YbrRY, YbrRX);
            if ((_nzACMask & 0xf00000u) != 0)
                InverseDCT8(YbrRY, YbrRX, RCoeffBase);
            else if ((_nzDCMask & 0xf00000u) != 0)
                InverseDCT8DCOnly(YbrRY, YbrRX, RCoeffBase);
        }

        private static byte Clip8(int i)
        {
            if (i < 0) return 0;
            if (i > 255) return 255;
            return (byte)i;
        }

        private void InverseDCT4(int y, int x, int coeffBase)
        {
            const int c1 = 85627;
            const int c2 = 35468;
            int[] m = new int[16];

            for (int i = 0; i < 4; i++)
            {
                int a = _coeff[coeffBase + 0] + _coeff[coeffBase + 8];
                int b = _coeff[coeffBase + 0] - _coeff[coeffBase + 8];
                int c = ((_coeff[coeffBase + 4] * c2) >> 16) - ((_coeff[coeffBase + 12] * c1) >> 16);
                int d = ((_coeff[coeffBase + 4] * c1) >> 16) + ((_coeff[coeffBase + 12] * c2) >> 16);
                int row = i * 4;
                m[row + 0] = a + d;
                m[row + 1] = b + c;
                m[row + 2] = b - c;
                m[row + 3] = a - d;
                coeffBase++;
            }

            for (int j = 0; j < 4; j++)
            {
                int dc = m[0 + j] + 4;
                int a = dc + m[8 + j];
                int b = dc - m[8 + j];
                int c = ((m[4 + j] * c2) >> 16) - ((m[12 + j] * c1) >> 16);
                int d = ((m[4 + j] * c1) >> 16) + ((m[12 + j] * c2) >> 16);
                int idx = ((y + j) << 5) + x;
                _ybr[idx + 0] = Clip8(_ybr[idx + 0] + ((a + d) >> 3));
                _ybr[idx + 1] = Clip8(_ybr[idx + 1] + ((b + c) >> 3));
                _ybr[idx + 2] = Clip8(_ybr[idx + 2] + ((b - c) >> 3));
                _ybr[idx + 3] = Clip8(_ybr[idx + 3] + ((a - d) >> 3));
            }
        }

        private void InverseDCT4DCOnly(int y, int x, int coeffBase)
        {
            int dc = (_coeff[coeffBase] + 4) >> 3;
            for (int j = 0; j < 4; j++)
            {
                int idx = ((y + j) << 5) + x;
                for (int i = 0; i < 4; i++)
                    _ybr[idx + i] = Clip8(_ybr[idx + i] + dc);
            }
        }

        private void InverseDCT8(int y, int x, int coeffBase)
        {
            InverseDCT4(y + 0, x + 0, coeffBase + 0 * 16);
            InverseDCT4(y + 0, x + 4, coeffBase + 1 * 16);
            InverseDCT4(y + 4, x + 0, coeffBase + 2 * 16);
            InverseDCT4(y + 4, x + 4, coeffBase + 3 * 16);
        }

        private void InverseDCT8DCOnly(int y, int x, int coeffBase)
        {
            InverseDCT4DCOnly(y + 0, x + 0, coeffBase + 0 * 16);
            InverseDCT4DCOnly(y + 0, x + 4, coeffBase + 1 * 16);
            InverseDCT4DCOnly(y + 4, x + 0, coeffBase + 2 * 16);
            InverseDCT4DCOnly(y + 4, x + 4, coeffBase + 3 * 16);
        }

        private void InverseWHT16()
        {
            int[] m = new int[16];
            for (int i = 0; i < 4; i++)
            {
                int c0 = _coeff[384 + 0 + i];
                int c1 = _coeff[384 + 4 + i];
                int c2 = _coeff[384 + 8 + i];
                int c3 = _coeff[384 + 12 + i];
                int a0 = c0 + c3;
                int a1 = c1 + c2;
                int a2 = c1 - c2;
                int a3 = c0 - c3;
                m[0 + i] = a0 + a1;
                m[8 + i] = a0 - a1;
                m[4 + i] = a3 + a2;
                m[12 + i] = a3 - a2;
            }
            int outIdx = 0;
            for (int i = 0; i < 4; i++)
            {
                int row = i * 4;
                int dc = m[0 + row] + 3;
                int a0 = dc + m[3 + row];
                int a1 = m[1 + row] + m[2 + row];
                int a2 = m[1 + row] - m[2 + row];
                int a3 = dc - m[3 + row];
                _coeff[outIdx + 0] = (short)((a0 + a1) >> 3);
                _coeff[outIdx + 16] = (short)((a3 + a2) >> 3);
                _coeff[outIdx + 32] = (short)((a0 - a1) >> 3);
                _coeff[outIdx + 48] = (short)((a3 - a2) >> 3);
                outIdx += 64;
            }
        }

        private void RunPred4(byte mode, int y, int x)
        {
            switch (mode)
            {
                case PredDC: Pred4DC(y, x); break;
                case PredTM: Pred4TM(y, x); break;
                case PredVE: Pred4VE(y, x); break;
                case PredHE: Pred4HE(y, x); break;
                case PredRD: Pred4RD(y, x); break;
                case PredVR: Pred4VR(y, x); break;
                case PredLD: Pred4LD(y, x); break;
                case PredVL: Pred4VL(y, x); break;
                case PredHD: Pred4HD(y, x); break;
                case PredHU: Pred4HU(y, x); break;
            }
        }

        private void RunPred8(byte mode, int y, int x)
        {
            switch (mode)
            {
                case PredDC: Pred8DC(y, x); break;
                case PredTM: Pred8TM(y, x); break;
                case PredVE: Pred8VE(y, x); break;
                case PredHE: Pred8HE(y, x); break;
                case PredDCTop: Pred8DCTop(y, x); break;
                case PredDCLeft: Pred8DCLeft(y, x); break;
                case PredDCTopLeft: Pred8DCTopLeft(y, x); break;
            }
        }

        private void RunPred16(byte mode, int y, int x)
        {
            switch (mode)
            {
                case PredDC: Pred16DC(y, x); break;
                case PredTM: Pred16TM(y, x); break;
                case PredVE: Pred16VE(y, x); break;
                case PredHE: Pred16HE(y, x); break;
                case PredDCTop: Pred16DCTop(y, x); break;
                case PredDCLeft: Pred16DCLeft(y, x); break;
                case PredDCTopLeft: Pred16DCTopLeft(y, x); break;
            }
        }

        private void Pred4DC(int y, int x)
        {
            uint sum = 4;
            int top = ((y - 1) << 5) + x;
            for (int i = 0; i < 4; i++) sum += _ybr[top + i];
            for (int j = 0; j < 4; j++) sum += _ybr[((y + j) << 5) + x - 1];
            byte avg = (byte)(sum / 8);
            for (int j = 0; j < 4; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 4; i++) _ybr[row + i] = avg;
            }
        }

        private void Pred4TM(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            int d0 = -_ybr[top - 1];
            for (int j = 0; j < 4; j++)
            {
                int row = ((y + j) << 5) + x;
                int d1 = d0 + _ybr[row - 1];
                for (int i = 0; i < 4; i++)
                    _ybr[row + i] = Clip8(d1 + _ybr[top + i]);
            }
        }

        private void Pred4VE(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            int a = _ybr[top - 1], b = _ybr[top], c = _ybr[top + 1], d = _ybr[top + 2], e = _ybr[top + 3], f = _ybr[top + 4];
            byte abc = (byte)((a + 2 * b + c + 2) / 4);
            byte bcd = (byte)((b + 2 * c + d + 2) / 4);
            byte cde = (byte)((c + 2 * d + e + 2) / 4);
            byte def = (byte)((d + 2 * e + f + 2) / 4);
            for (int j = 0; j < 4; j++)
            {
                int row = ((y + j) << 5) + x;
                _ybr[row + 0] = abc; _ybr[row + 1] = bcd; _ybr[row + 2] = cde; _ybr[row + 3] = def;
            }
        }

        private void Pred4HE(int y, int x)
        {
            int s = _ybr[((y + 3) << 5) + x - 1];
            int r = _ybr[((y + 2) << 5) + x - 1];
            int q = _ybr[((y + 1) << 5) + x - 1];
            int p = _ybr[((y + 0) << 5) + x - 1];
            int a = _ybr[((y - 1) << 5) + x - 1];
            byte ssr = (byte)((s + 2 * s + r + 2) / 4);
            byte srq = (byte)((s + 2 * r + q + 2) / 4);
            byte rqp = (byte)((r + 2 * q + p + 2) / 4);
            byte apq = (byte)((a + 2 * p + q + 2) / 4);
            int r0 = (y << 5) + x, r1 = ((y + 1) << 5) + x, r2 = ((y + 2) << 5) + x, r3 = ((y + 3) << 5) + x;
            for (int i = 0; i < 4; i++)
            {
                _ybr[r0 + i] = apq; _ybr[r1 + i] = rqp; _ybr[r2 + i] = srq; _ybr[r3 + i] = ssr;
            }
        }

        private void Pred4RD(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            int s = _ybr[((y + 3) << 5) + x - 1];
            int r = _ybr[((y + 2) << 5) + x - 1];
            int q = _ybr[((y + 1) << 5) + x - 1];
            int p = _ybr[((y + 0) << 5) + x - 1];
            int a = _ybr[top - 1], b = _ybr[top], c = _ybr[top + 1], d = _ybr[top + 2], e = _ybr[top + 3];
            byte srq = (byte)((s + 2 * r + q + 2) / 4);
            byte rqp = (byte)((r + 2 * q + p + 2) / 4);
            byte qpa = (byte)((q + 2 * p + a + 2) / 4);
            byte pab = (byte)((p + 2 * a + b + 2) / 4);
            byte abc = (byte)((a + 2 * b + c + 2) / 4);
            byte bcd = (byte)((b + 2 * c + d + 2) / 4);
            byte cde = (byte)((c + 2 * d + e + 2) / 4);
            int r0 = (y << 5) + x, r1 = ((y + 1) << 5) + x, r2 = ((y + 2) << 5) + x, r3 = ((y + 3) << 5) + x;
            _ybr[r0 + 0] = pab; _ybr[r0 + 1] = abc; _ybr[r0 + 2] = bcd; _ybr[r0 + 3] = cde;
            _ybr[r1 + 0] = qpa; _ybr[r1 + 1] = pab; _ybr[r1 + 2] = abc; _ybr[r1 + 3] = bcd;
            _ybr[r2 + 0] = rqp; _ybr[r2 + 1] = qpa; _ybr[r2 + 2] = pab; _ybr[r2 + 3] = abc;
            _ybr[r3 + 0] = srq; _ybr[r3 + 1] = rqp; _ybr[r3 + 2] = qpa; _ybr[r3 + 3] = pab;
        }

        private void Pred4VR(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            int r = _ybr[((y + 2) << 5) + x - 1];
            int q = _ybr[((y + 1) << 5) + x - 1];
            int p = _ybr[((y + 0) << 5) + x - 1];
            int a = _ybr[top - 1], b = _ybr[top], c = _ybr[top + 1], d = _ybr[top + 2], e = _ybr[top + 3];
            byte ab = (byte)((a + b + 1) / 2);
            byte bc = (byte)((b + c + 1) / 2);
            byte cd = (byte)((c + d + 1) / 2);
            byte de = (byte)((d + e + 1) / 2);
            byte rqp = (byte)((r + 2 * q + p + 2) / 4);
            byte qpa = (byte)((q + 2 * p + a + 2) / 4);
            byte pab = (byte)((p + 2 * a + b + 2) / 4);
            byte abc = (byte)((a + 2 * b + c + 2) / 4);
            byte bcd = (byte)((b + 2 * c + d + 2) / 4);
            byte cde = (byte)((c + 2 * d + e + 2) / 4);
            int r0 = (y << 5) + x, r1 = ((y + 1) << 5) + x, r2 = ((y + 2) << 5) + x, r3 = ((y + 3) << 5) + x;
            _ybr[r0 + 0] = ab; _ybr[r0 + 1] = bc; _ybr[r0 + 2] = cd; _ybr[r0 + 3] = de;
            _ybr[r1 + 0] = pab; _ybr[r1 + 1] = abc; _ybr[r1 + 2] = bcd; _ybr[r1 + 3] = cde;
            _ybr[r2 + 0] = qpa; _ybr[r2 + 1] = ab; _ybr[r2 + 2] = bc; _ybr[r2 + 3] = cd;
            _ybr[r3 + 0] = rqp; _ybr[r3 + 1] = pab; _ybr[r3 + 2] = abc; _ybr[r3 + 3] = bcd;
        }

        private void Pred4LD(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            int a = _ybr[top], b = _ybr[top + 1], c = _ybr[top + 2], d = _ybr[top + 3];
            int e = _ybr[top + 4], f = _ybr[top + 5], g = _ybr[top + 6], h = _ybr[top + 7];
            byte abc = (byte)((a + 2 * b + c + 2) / 4);
            byte bcd = (byte)((b + 2 * c + d + 2) / 4);
            byte cde = (byte)((c + 2 * d + e + 2) / 4);
            byte def = (byte)((d + 2 * e + f + 2) / 4);
            byte efg = (byte)((e + 2 * f + g + 2) / 4);
            byte fgh = (byte)((f + 2 * g + h + 2) / 4);
            byte ghh = (byte)((g + 2 * h + h + 2) / 4);
            int r0 = (y << 5) + x, r1 = ((y + 1) << 5) + x, r2 = ((y + 2) << 5) + x, r3 = ((y + 3) << 5) + x;
            _ybr[r0 + 0] = abc; _ybr[r0 + 1] = bcd; _ybr[r0 + 2] = cde; _ybr[r0 + 3] = def;
            _ybr[r1 + 0] = bcd; _ybr[r1 + 1] = cde; _ybr[r1 + 2] = def; _ybr[r1 + 3] = efg;
            _ybr[r2 + 0] = cde; _ybr[r2 + 1] = def; _ybr[r2 + 2] = efg; _ybr[r2 + 3] = fgh;
            _ybr[r3 + 0] = def; _ybr[r3 + 1] = efg; _ybr[r3 + 2] = fgh; _ybr[r3 + 3] = ghh;
        }

        private void Pred4VL(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            int a = _ybr[top], b = _ybr[top + 1], c = _ybr[top + 2], d = _ybr[top + 3];
            int e = _ybr[top + 4], f = _ybr[top + 5], g = _ybr[top + 6], h = _ybr[top + 7];
            byte ab = (byte)((a + b + 1) / 2);
            byte bc = (byte)((b + c + 1) / 2);
            byte cd = (byte)((c + d + 1) / 2);
            byte de = (byte)((d + e + 1) / 2);
            byte abc = (byte)((a + 2 * b + c + 2) / 4);
            byte bcd = (byte)((b + 2 * c + d + 2) / 4);
            byte cde = (byte)((c + 2 * d + e + 2) / 4);
            byte def = (byte)((d + 2 * e + f + 2) / 4);
            byte efg = (byte)((e + 2 * f + g + 2) / 4);
            byte fgh = (byte)((f + 2 * g + h + 2) / 4);
            int r0 = (y << 5) + x, r1 = ((y + 1) << 5) + x, r2 = ((y + 2) << 5) + x, r3 = ((y + 3) << 5) + x;
            _ybr[r0 + 0] = ab; _ybr[r0 + 1] = bc; _ybr[r0 + 2] = cd; _ybr[r0 + 3] = de;
            _ybr[r1 + 0] = abc; _ybr[r1 + 1] = bcd; _ybr[r1 + 2] = cde; _ybr[r1 + 3] = def;
            _ybr[r2 + 0] = bc; _ybr[r2 + 1] = cd; _ybr[r2 + 2] = de; _ybr[r2 + 3] = efg;
            _ybr[r3 + 0] = bcd; _ybr[r3 + 1] = cde; _ybr[r3 + 2] = def; _ybr[r3 + 3] = fgh;
        }

        private void Pred4HD(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            int s = _ybr[((y + 3) << 5) + x - 1];
            int r = _ybr[((y + 2) << 5) + x - 1];
            int q = _ybr[((y + 1) << 5) + x - 1];
            int p = _ybr[((y + 0) << 5) + x - 1];
            int a = _ybr[top - 1], b = _ybr[top], c = _ybr[top + 1], d = _ybr[top + 2];
            byte sr = (byte)((s + r + 1) / 2);
            byte rq = (byte)((r + q + 1) / 2);
            byte qp = (byte)((q + p + 1) / 2);
            byte pa = (byte)((p + a + 1) / 2);
            byte srq = (byte)((s + 2 * r + q + 2) / 4);
            byte rqp = (byte)((r + 2 * q + p + 2) / 4);
            byte qpa = (byte)((q + 2 * p + a + 2) / 4);
            byte pab = (byte)((p + 2 * a + b + 2) / 4);
            byte abc = (byte)((a + 2 * b + c + 2) / 4);
            byte bcd = (byte)((b + 2 * c + d + 2) / 4);
            int r0 = (y << 5) + x, r1 = ((y + 1) << 5) + x, r2 = ((y + 2) << 5) + x, r3 = ((y + 3) << 5) + x;
            _ybr[r0 + 0] = pa; _ybr[r0 + 1] = pab; _ybr[r0 + 2] = abc; _ybr[r0 + 3] = bcd;
            _ybr[r1 + 0] = qp; _ybr[r1 + 1] = qpa; _ybr[r1 + 2] = pa; _ybr[r1 + 3] = pab;
            _ybr[r2 + 0] = rq; _ybr[r2 + 1] = rqp; _ybr[r2 + 2] = qp; _ybr[r2 + 3] = qpa;
            _ybr[r3 + 0] = sr; _ybr[r3 + 1] = srq; _ybr[r3 + 2] = rq; _ybr[r3 + 3] = rqp;
        }

        private void Pred4HU(int y, int x)
        {
            int s = _ybr[((y + 3) << 5) + x - 1];
            int r = _ybr[((y + 2) << 5) + x - 1];
            int q = _ybr[((y + 1) << 5) + x - 1];
            int p = _ybr[((y + 0) << 5) + x - 1];
            byte pq = (byte)((p + q + 1) / 2);
            byte qr = (byte)((q + r + 1) / 2);
            byte rs = (byte)((r + s + 1) / 2);
            byte pqr = (byte)((p + 2 * q + r + 2) / 4);
            byte qrs = (byte)((q + 2 * r + s + 2) / 4);
            byte rss = (byte)((r + 2 * s + s + 2) / 4);
            byte sss = (byte)s;
            int r0 = (y << 5) + x, r1 = ((y + 1) << 5) + x, r2 = ((y + 2) << 5) + x, r3 = ((y + 3) << 5) + x;
            _ybr[r0 + 0] = pq; _ybr[r0 + 1] = pqr; _ybr[r0 + 2] = qr; _ybr[r0 + 3] = qrs;
            _ybr[r1 + 0] = qr; _ybr[r1 + 1] = qrs; _ybr[r1 + 2] = rs; _ybr[r1 + 3] = rss;
            _ybr[r2 + 0] = rs; _ybr[r2 + 1] = rss; _ybr[r2 + 2] = sss; _ybr[r2 + 3] = sss;
            _ybr[r3 + 0] = sss; _ybr[r3 + 1] = sss; _ybr[r3 + 2] = sss; _ybr[r3 + 3] = sss;
        }

        private void Pred8DC(int y, int x)
        {
            uint sum = 8;
            int top = ((y - 1) << 5) + x;
            for (int i = 0; i < 8; i++) sum += _ybr[top + i];
            for (int j = 0; j < 8; j++) sum += _ybr[((y + j) << 5) + x - 1];
            byte avg = (byte)(sum / 16);
            for (int j = 0; j < 8; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 8; i++) _ybr[row + i] = avg;
            }
        }

        private void Pred8TM(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            int d0 = -_ybr[top - 1];
            for (int j = 0; j < 8; j++)
            {
                int row = ((y + j) << 5) + x;
                int d1 = d0 + _ybr[row - 1];
                for (int i = 0; i < 8; i++)
                    _ybr[row + i] = Clip8(d1 + _ybr[top + i]);
            }
        }

        private void Pred8VE(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            for (int j = 0; j < 8; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 8; i++) _ybr[row + i] = _ybr[top + i];
            }
        }

        private void Pred8HE(int y, int x)
        {
            for (int j = 0; j < 8; j++)
            {
                int row = ((y + j) << 5) + x;
                byte v = _ybr[row - 1];
                for (int i = 0; i < 8; i++) _ybr[row + i] = v;
            }
        }

        private void Pred8DCTop(int y, int x)
        {
            uint sum = 4;
            for (int j = 0; j < 8; j++) sum += _ybr[((y + j) << 5) + x - 1];
            byte avg = (byte)(sum / 8);
            for (int j = 0; j < 8; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 8; i++) _ybr[row + i] = avg;
            }
        }

        private void Pred8DCLeft(int y, int x)
        {
            uint sum = 4;
            int top = ((y - 1) << 5) + x;
            for (int i = 0; i < 8; i++) sum += _ybr[top + i];
            byte avg = (byte)(sum / 8);
            for (int j = 0; j < 8; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 8; i++) _ybr[row + i] = avg;
            }
        }

        private void Pred8DCTopLeft(int y, int x)
        {
            for (int j = 0; j < 8; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 8; i++) _ybr[row + i] = 0x80;
            }
        }

        private void Pred16DC(int y, int x)
        {
            uint sum = 16;
            int top = ((y - 1) << 5) + x;
            for (int i = 0; i < 16; i++) sum += _ybr[top + i];
            for (int j = 0; j < 16; j++) sum += _ybr[((y + j) << 5) + x - 1];
            byte avg = (byte)(sum / 32);
            for (int j = 0; j < 16; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 16; i++) _ybr[row + i] = avg;
            }
        }

        private void Pred16TM(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            int d0 = -_ybr[top - 1];
            for (int j = 0; j < 16; j++)
            {
                int row = ((y + j) << 5) + x;
                int d1 = d0 + _ybr[row - 1];
                for (int i = 0; i < 16; i++)
                    _ybr[row + i] = Clip8(d1 + _ybr[top + i]);
            }
        }

        private void Pred16VE(int y, int x)
        {
            int top = ((y - 1) << 5) + x;
            for (int j = 0; j < 16; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 16; i++) _ybr[row + i] = _ybr[top + i];
            }
        }

        private void Pred16HE(int y, int x)
        {
            for (int j = 0; j < 16; j++)
            {
                int row = ((y + j) << 5) + x;
                byte v = _ybr[row - 1];
                for (int i = 0; i < 16; i++) _ybr[row + i] = v;
            }
        }

        private void Pred16DCTop(int y, int x)
        {
            uint sum = 8;
            for (int j = 0; j < 16; j++) sum += _ybr[((y + j) << 5) + x - 1];
            byte avg = (byte)(sum / 16);
            for (int j = 0; j < 16; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 16; i++) _ybr[row + i] = avg;
            }
        }

        private void Pred16DCLeft(int y, int x)
        {
            uint sum = 8;
            int top = ((y - 1) << 5) + x;
            for (int i = 0; i < 16; i++) sum += _ybr[top + i];
            byte avg = (byte)(sum / 16);
            for (int j = 0; j < 16; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 16; i++) _ybr[row + i] = avg;
            }
        }

        private void Pred16DCTopLeft(int y, int x)
        {
            for (int j = 0; j < 16; j++)
            {
                int row = ((y + j) << 5) + x;
                for (int i = 0; i < 16; i++) _ybr[row + i] = 0x80;
            }
        }

        private static int Abs(int x) { return x < 0 ? -x : x; }
        private static int Clamp15(int x) { return x < -16 ? -16 : (x > 15 ? 15 : x); }
        private static int Clamp127(int x) { return x < -128 ? -128 : (x > 127 ? 127 : x); }
        private static byte Clamp255(int x) { return x < 0 ? (byte)0 : (x > 255 ? (byte)255 : (byte)x); }

        private static void Filter2(byte[] pix, int level, int index, int iStep, int jStep)
        {
            for (int n = 16; n > 0; n--, index += iStep)
            {
                int p1 = pix[index - 2 * jStep];
                int p0 = pix[index - 1 * jStep];
                int q0 = pix[index + 0 * jStep];
                int q1 = pix[index + 1 * jStep];
                if ((Abs(p0 - q0) << 1) + (Abs(p1 - q1) >> 1) > level)
                    continue;
                int a = 3 * (q0 - p0) + Clamp127(p1 - q1);
                int a1 = Clamp15((a + 4) >> 3);
                int a2 = Clamp15((a + 3) >> 3);
                pix[index - 1 * jStep] = Clamp255(p0 + a2);
                pix[index + 0 * jStep] = Clamp255(q0 - a1);
            }
        }

        private static void Filter246(byte[] pix, int n, int level, int ilevel, int hlevel, int index, int iStep, int jStep, bool fourNotSix)
        {
            for (; n > 0; n--, index += iStep)
            {
                int p3 = pix[index - 4 * jStep];
                int p2 = pix[index - 3 * jStep];
                int p1 = pix[index - 2 * jStep];
                int p0 = pix[index - 1 * jStep];
                int q0 = pix[index + 0 * jStep];
                int q1 = pix[index + 1 * jStep];
                int q2 = pix[index + 2 * jStep];
                int q3 = pix[index + 3 * jStep];

                if ((Abs(p0 - q0) << 1) + (Abs(p1 - q1) >> 1) > level)
                    continue;
                if (Abs(p3 - p2) > ilevel || Abs(p2 - p1) > ilevel || Abs(p1 - p0) > ilevel ||
                    Abs(q1 - q0) > ilevel || Abs(q2 - q1) > ilevel || Abs(q3 - q2) > ilevel)
                    continue;

                if (Abs(p1 - p0) > hlevel || Abs(q1 - q0) > hlevel)
                {
                    int a = 3 * (q0 - p0) + Clamp127(p1 - q1);
                    int a1 = Clamp15((a + 4) >> 3);
                    int a2 = Clamp15((a + 3) >> 3);
                    pix[index - 1 * jStep] = Clamp255(p0 + a2);
                    pix[index + 0 * jStep] = Clamp255(q0 - a1);
                }
                else if (fourNotSix)
                {
                    int a = 3 * (q0 - p0);
                    int a1 = Clamp15((a + 4) >> 3);
                    int a2 = Clamp15((a + 3) >> 3);
                    int a3 = (a1 + 1) >> 1;
                    pix[index - 2 * jStep] = Clamp255(p1 + a3);
                    pix[index - 1 * jStep] = Clamp255(p0 + a2);
                    pix[index + 0 * jStep] = Clamp255(q0 - a1);
                    pix[index + 1 * jStep] = Clamp255(q1 - a3);
                }
                else
                {
                    int a = Clamp127(3 * (q0 - p0) + Clamp127(p1 - q1));
                    int a1 = (27 * a + 63) >> 7;
                    int a2 = (18 * a + 63) >> 7;
                    int a3 = (9 * a + 63) >> 7;
                    pix[index - 3 * jStep] = Clamp255(p2 + a3);
                    pix[index - 2 * jStep] = Clamp255(p1 + a2);
                    pix[index - 1 * jStep] = Clamp255(p0 + a1);
                    pix[index + 0 * jStep] = Clamp255(q0 - a1);
                    pix[index + 1 * jStep] = Clamp255(q1 - a2);
                    pix[index + 2 * jStep] = Clamp255(q2 - a3);
                }
            }
        }

        private void SimpleFilter()
        {
            for (int mby = 0; mby < _mbh; mby++)
            {
                for (int mbx = 0; mbx < _mbw; mbx++)
                {
                    FilterParam f = _perMBFilterParams[_mbw * mby + mbx];
                    if (f.Level == 0)
                        continue;
                    int l = f.Level;
                    int yIndex = (mby * YStride + mbx) * 16;
                    if (mbx > 0)
                        Filter2(YPlane, l + 4, yIndex, YStride, 1);
                    if (f.Inner)
                    {
                        Filter2(YPlane, l, yIndex + 0x4, YStride, 1);
                        Filter2(YPlane, l, yIndex + 0x8, YStride, 1);
                        Filter2(YPlane, l, yIndex + 0xc, YStride, 1);
                    }
                    if (mby > 0)
                        Filter2(YPlane, l + 4, yIndex, 1, YStride);
                    if (f.Inner)
                    {
                        Filter2(YPlane, l, yIndex + YStride * 0x4, 1, YStride);
                        Filter2(YPlane, l, yIndex + YStride * 0x8, 1, YStride);
                        Filter2(YPlane, l, yIndex + YStride * 0xc, 1, YStride);
                    }
                }
            }
        }

        private void NormalFilter()
        {
            for (int mby = 0; mby < _mbh; mby++)
            {
                for (int mbx = 0; mbx < _mbw; mbx++)
                {
                    FilterParam f = _perMBFilterParams[_mbw * mby + mbx];
                    if (f.Level == 0)
                        continue;
                    int l = f.Level, il = f.ILevel, hl = f.HLevel;
                    int yIndex = (mby * YStride + mbx) * 16;
                    int cIndex = (mby * CStride + mbx) * 8;
                    if (mbx > 0)
                    {
                        Filter246(YPlane, 16, l + 4, il, hl, yIndex, YStride, 1, false);
                        Filter246(CbPlane, 8, l + 4, il, hl, cIndex, CStride, 1, false);
                        Filter246(CrPlane, 8, l + 4, il, hl, cIndex, CStride, 1, false);
                    }
                    if (f.Inner)
                    {
                        Filter246(YPlane, 16, l, il, hl, yIndex + 0x4, YStride, 1, true);
                        Filter246(YPlane, 16, l, il, hl, yIndex + 0x8, YStride, 1, true);
                        Filter246(YPlane, 16, l, il, hl, yIndex + 0xc, YStride, 1, true);
                        Filter246(CbPlane, 8, l, il, hl, cIndex + 0x4, CStride, 1, true);
                        Filter246(CrPlane, 8, l, il, hl, cIndex + 0x4, CStride, 1, true);
                    }
                    if (mby > 0)
                    {
                        Filter246(YPlane, 16, l + 4, il, hl, yIndex, 1, YStride, false);
                        Filter246(CbPlane, 8, l + 4, il, hl, cIndex, 1, CStride, false);
                        Filter246(CrPlane, 8, l + 4, il, hl, cIndex, 1, CStride, false);
                    }
                    if (f.Inner)
                    {
                        Filter246(YPlane, 16, l, il, hl, yIndex + YStride * 0x4, 1, YStride, true);
                        Filter246(YPlane, 16, l, il, hl, yIndex + YStride * 0x8, 1, YStride, true);
                        Filter246(YPlane, 16, l, il, hl, yIndex + YStride * 0xc, 1, YStride, true);
                        Filter246(CbPlane, 8, l, il, hl, cIndex + CStride * 0x4, 1, CStride, true);
                        Filter246(CrPlane, 8, l, il, hl, cIndex + CStride * 0x4, 1, CStride, true);
                    }
                }
            }
        }
    }
}
