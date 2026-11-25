using System;
using System.IO;
using WTelegram;

namespace TelegramClient.UWP.Media
{
    public static class StrippedThumbHelper
    {
        public static byte[] InflateStrippedThumb(byte[] stripped)
        {
            if (stripped == null || stripped.Length <= 3 || stripped[0] != 1)
                return null;

            var header = Helpers.StrippedThumbJPG;
            using (var ms = new MemoryStream(header.Length + stripped.Length))
            {
                ms.Write(header, 0, 164);
                ms.WriteByte(stripped[1]);
                ms.WriteByte(0);
                ms.WriteByte(stripped[2]);
                ms.Write(header, 167, header.Length - 167);
                ms.Write(stripped, 3, stripped.Length - 3);
                ms.WriteByte(0xFF);
                ms.WriteByte(0xD9);
                return ms.ToArray();
            }
        }
    }
}
