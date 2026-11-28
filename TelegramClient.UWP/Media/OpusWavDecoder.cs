using System;
using System.IO;
using Concentus.Oggfile;
using Concentus.Structs;

namespace TelegramClient.UWP.Media
{
    public static class OpusWavDecoder
    {
        private static short DetectOpusChannels(byte[] oggBytes)
        {
            if (oggBytes != null && oggBytes.Length >= 38)
            {
                // Locate "OpusHead" (8 bytes) followed by version (1) + channel count (1)
                int searchLimit = Math.Min(oggBytes.Length - 10, 512);
                for (int i = 0; i <= searchLimit; i++)
                {
                    if (oggBytes[i] == (byte)'O'
                        && oggBytes[i + 1] == (byte)'p'
                        && oggBytes[i + 2] == (byte)'u'
                        && oggBytes[i + 3] == (byte)'s'
                        && oggBytes[i + 4] == (byte)'H'
                        && oggBytes[i + 5] == (byte)'e'
                        && oggBytes[i + 6] == (byte)'a'
                        && oggBytes[i + 7] == (byte)'d')
                    {
                        byte ch = oggBytes[i + 9];
                        return ch >= 2 ? (short)2 : (short)1;
                    }
                }
            }
            return 1;
        }

        public static byte[] DecodeOggOpusToWavBytes(byte[] oggBytes)
        {
            if (oggBytes == null || oggBytes.Length < 28)
                throw new ArgumentException("Invalid Ogg Opus payload");

            const int sampleRate = 48000;
            short channels = DetectOpusChannels(oggBytes);
            const short bitsPerSample = 16;

            using (var input = new MemoryStream(oggBytes, false))
            using (var pcmOut = new MemoryStream())
            {
                // Leave 44 bytes for RIFF/WAVE header
                var header = new byte[44];
                pcmOut.Write(header, 0, header.Length);

                var decoder = OpusDecoder.Create(sampleRate, channels);
                var oggIn = new OpusOggReadStream(decoder, input);
                var byteBuf = new byte[8192];

                try
                {
                    while (oggIn.HasNextPacket)
                    {
                        short[] samples = oggIn.DecodeNextPacket();
                        if (samples == null || samples.Length == 0) continue;

                        int needed = samples.Length * 2;
                        if (byteBuf.Length < needed) byteBuf = new byte[needed];
                        Buffer.BlockCopy(samples, 0, byteBuf, 0, needed);
                        pcmOut.Write(byteBuf, 0, needed);
                    }
                }
                catch
                {
                    if (pcmOut.Length <= 44) throw;
                }

                long dataSize = pcmOut.Length - 44;
                if (dataSize <= 0)
                    throw new InvalidDataException("No Opus frames decoded from voice message");

                pcmOut.Position = 0;
                using (var bw = new BinaryWriter(pcmOut, System.Text.Encoding.ASCII, true))
                {
                    bw.Write(new[] { 'R', 'I', 'F', 'F' });
                    bw.Write((int)(36 + dataSize));
                    bw.Write(new[] { 'W', 'A', 'V', 'E' });
                    bw.Write(new[] { 'f', 'm', 't', ' ' });
                    bw.Write(16); // PCM chunk size
                    bw.Write((short)1); // AudioFormat = 1 (PCM)
                    bw.Write(channels);
                    bw.Write(sampleRate);
                    bw.Write(sampleRate * channels * (bitsPerSample / 8));
                    bw.Write((short)(channels * (bitsPerSample / 8)));
                    bw.Write(bitsPerSample);
                    bw.Write(new[] { 'd', 'a', 't', 'a' });
                    bw.Write((int)dataSize);
                }

                return pcmOut.ToArray();
            }
        }

        public static void DecodeOggOpusToWavFile(string oggPath, string wavPath)
        {
            var oggBytes = File.ReadAllBytes(oggPath);
            var wavBytes = DecodeOggOpusToWavBytes(oggBytes);
            File.WriteAllBytes(wavPath, wavBytes);
        }
    }
}
