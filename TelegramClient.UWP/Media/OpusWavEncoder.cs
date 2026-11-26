using System;
using System.IO;
using System.Text;
using Concentus.Enums;
using Concentus.Oggfile;
using Concentus.Structs;

namespace TelegramClient.UWP.Media
{
    public static class OpusWavEncoder
    {
        public static (byte[] oggBytes, int durationSeconds, byte[] waveform) EncodeWavBytesToOggOpus(byte[] wavBytes)
        {
            if (wavBytes == null || wavBytes.Length < 44)
                throw new ArgumentException("WAV payload is too short");

            if (wavBytes[0] != 'R' || wavBytes[1] != 'I' || wavBytes[2] != 'F' || wavBytes[3] != 'F' ||
                wavBytes[8] != 'W' || wavBytes[9] != 'A' || wavBytes[10] != 'V' || wavBytes[11] != 'E')
            {
                throw new InvalidDataException("Invalid RIFF/WAVE header");
            }

            short audioFormat = 0;
            short channels = 0;
            int sampleRate = 0;
            short bitsPerSample = 0;
            bool foundFmt = false;
            int dataOffset = -1;
            int dataSize = 0;

            int pos = 12;
            while (pos + 8 <= wavBytes.Length)
            {
                string chunkId = Encoding.ASCII.GetString(wavBytes, pos, 4);
                int chunkSize = BitConverter.ToInt32(wavBytes, pos + 4);
                int payloadOffset = pos + 8;
                if (chunkSize < 0 || payloadOffset > wavBytes.Length)
                    break;

                if (chunkId == "fmt " && chunkSize >= 16 && payloadOffset + 16 <= wavBytes.Length)
                {
                    audioFormat = BitConverter.ToInt16(wavBytes, payloadOffset);
                    channels = BitConverter.ToInt16(wavBytes, payloadOffset + 2);
                    sampleRate = BitConverter.ToInt32(wavBytes, payloadOffset + 4);
                    bitsPerSample = BitConverter.ToInt16(wavBytes, payloadOffset + 14);
                    foundFmt = true;
                }
                else if (chunkId == "data")
                {
                    dataOffset = payloadOffset;
                    dataSize = Math.Min(chunkSize, wavBytes.Length - payloadOffset);
                    break;
                }

                int step = 8 + chunkSize + (chunkSize & 1);
                if (step <= 0) break;
                pos += step;
            }

            if (!foundFmt || dataOffset < 0 || dataSize <= 0 || channels <= 0 || sampleRate <= 0)
                throw new InvalidDataException("WAV file missing valid fmt/data chunks");

            short[] monoSamples = ConvertToMonoInt16(wavBytes, dataOffset, dataSize, audioFormat, channels, bitsPerSample);
            if (monoSamples.Length == 0)
                throw new InvalidDataException("WAV audio contains no samples");

            int durationSec = Math.Max(1, (int)Math.Round((double)monoSamples.Length / sampleRate));
            byte[] waveform = BuildTelegramWaveform(monoSamples);

            var encoder = OpusEncoder.Create(48000, 1, OpusApplication.OPUS_APPLICATION_VOIP);
            encoder.Bitrate = 24000;
            encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;

            byte[] oggBytes;
            using (var outMs = new MemoryStream())
            {
                var oggOut = new OpusOggWriteStream(encoder, outMs, null, sampleRate);
                oggOut.WriteSamples(monoSamples, 0, monoSamples.Length);
                oggOut.Finish();
                oggBytes = outMs.ToArray();
            }

            if (oggBytes == null || oggBytes.Length < 28 ||
                oggBytes[0] != 'O' || oggBytes[1] != 'g' || oggBytes[2] != 'g' || oggBytes[3] != 'S')
            {
                throw new InvalidDataException("Encoded Ogg Opus stream is invalid");
            }

            return (oggBytes, durationSec, waveform);
        }

        private static short[] ConvertToMonoInt16(byte[] wavBytes, int dataOffset, int dataSize, short audioFormat, short channels, short bitsPerSample)
        {
            int bytesPerSample = Math.Max(1, bitsPerSample / 8);
            int blockAlign = bytesPerSample * channels;
            int frameCount = dataSize / blockAlign;
            var mono = new short[frameCount];

            // Note: audioFormat == -2 (0xFFFE) is WAVE_FORMAT_EXTENSIBLE (commonly PCM 16-bit or Float 32-bit)
            bool isFloat = audioFormat == 3 || (audioFormat == -2 && bitsPerSample == 32);

            for (int f = 0; f < frameCount; f++)
            {
                int framePos = dataOffset + f * blockAlign;
                long sum = 0;

                for (int c = 0; c < channels; c++)
                {
                    int sOff = framePos + c * bytesPerSample;
                    int sampleVal;
                    if (isFloat && bitsPerSample == 32)
                    {
                        float fv = BitConverter.ToSingle(wavBytes, sOff);
                        if (fv > 1.0f) fv = 1.0f;
                        else if (fv < -1.0f) fv = -1.0f;
                        sampleVal = (int)(fv * 32767.0f);
                    }
                    else if (bitsPerSample == 16)
                    {
                        sampleVal = BitConverter.ToInt16(wavBytes, sOff);
                    }
                    else if (bitsPerSample == 8)
                    {
                        sampleVal = (wavBytes[sOff] - 128) << 8;
                    }
                    else if (bitsPerSample == 24)
                    {
                        int v = wavBytes[sOff] | (wavBytes[sOff + 1] << 8) | ((sbyte)wavBytes[sOff + 2] << 16);
                        sampleVal = v >> 8;
                    }
                    else if (bitsPerSample == 32)
                    {
                        int v = BitConverter.ToInt32(wavBytes, sOff);
                        sampleVal = v >> 16;
                    }
                    else
                    {
                        throw new NotSupportedException("Unsupported WAV bit depth: " + bitsPerSample);
                    }

                    sum += sampleVal;
                }

                long avg = sum / channels;
                if (avg > short.MaxValue) avg = short.MaxValue;
                else if (avg < short.MinValue) avg = short.MinValue;
                mono[f] = (short)avg;
            }

            return mono;
        }

        public static byte[] BuildTelegramWaveform(short[] samples)
        {
            const int barCount = 100;
            byte[] waveform = new byte[63]; // ceil(100 * 5 / 8)
            if (samples == null || samples.Length == 0) return waveform;

            int[] peaks = new int[barCount];
            int maxPeak = 1;
            for (int i = 0; i < barCount; i++)
            {
                int start = (int)((long)i * samples.Length / barCount);
                int end = (int)((long)(i + 1) * samples.Length / barCount);
                if (end <= start) end = Math.Min(samples.Length, start + 1);

                int peak = 0;
                for (int j = start; j < end; j++)
                {
                    int v = samples[j] == short.MinValue ? 32767 : Math.Abs((int)samples[j]);
                    if (v > peak) peak = v;
                }
                peaks[i] = peak;
                if (peak > maxPeak) maxPeak = peak;
            }

            for (int i = 0; i < barCount; i++)
            {
                int val = (peaks[i] * 31 + (maxPeak / 2)) / maxPeak;
                if (val < 0) val = 0;
                else if (val > 31) val = 31;

                int bitOffset = i * 5;
                int byteIdx = bitOffset >> 3;
                int bitInByte = bitOffset & 7;
                waveform[byteIdx] |= (byte)((val << bitInByte) & 0xFF);
                if (bitInByte > 3 && byteIdx + 1 < waveform.Length)
                    waveform[byteIdx + 1] |= (byte)(val >> (8 - bitInByte));
            }

            return waveform;
        }
    }
}
