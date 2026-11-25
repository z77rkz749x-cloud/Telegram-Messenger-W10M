using System;
using System.IO;
using Concentus.Oggfile;
using Concentus.Structs;

namespace TelegramClient.UWP.Media
{
    public static class OpusWavDecoder
    {
        public static byte[] DecodeOggOpusToWavBytes(byte[] oggBytes)
        {
            if (oggBytes == null || oggBytes.Length < 28)
                throw new ArgumentException("Invalid Ogg Opus payload");

            const int sampleRate = 48000;
            const short channels = 1;
            const short bitsPerSample = 16;

            using (var input = new MemoryStream(oggBytes, false))
            using (var pcmOut = new MemoryStream())
            {
                // Leave 44 bytes for RIFF/WAVE header
                var header = new byte[44];
                pcmOut.Write(header, 0, header.Length);

                var decoder = OpusDecoder.Create(sampleRate, channels);
                var oggIn = new OpusOggReadStream(decoder, input);
                var byteBuf = new byte[4096];

                while (oggIn.HasNextPacket)
                {
                    short[] samples = oggIn.DecodeNextPacket();
                    if (samples == null || samples.Length == 0) continue;

                    int needed = samples.Length * 2;
                    if (byteBuf.Length < needed) byteBuf = new byte[needed];
                    Buffer.BlockCopy(samples, 0, byteBuf, 0, needed);
                    pcmOut.Write(byteBuf, 0, needed);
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
