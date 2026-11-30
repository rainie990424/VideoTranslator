using System.Buffers.Binary;
using System.Text;

namespace VideoTranslator.Core;

/// <summary>16 kHz mono PCM16 WAV.</summary>
public static class Wav
{
    public const int SampleRate = 16000;

    public static byte[] Encode(ReadOnlySpan<float> samples)
    {
        var data = new byte[44 + samples.Length * 2];
        var s = data.AsSpan();
        Encoding.ASCII.GetBytes("RIFF", s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], data.Length - 8);
        Encoding.ASCII.GetBytes("WAVEfmt ", s[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], SampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);
        Encoding.ASCII.GetBytes("data", s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], samples.Length * 2);
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(s[(44 + i * 2)..],
                (short)Math.Clamp(samples[i] * 32767f, short.MinValue, short.MaxValue));
        return data;
    }

    /// <summary>Reads a 16 kHz mono PCM16 WAV (used by the self test).</summary>
    public static float[] Decode(byte[] file)
    {
        var s = file.AsSpan();
        if (s.Length < 12 || Encoding.ASCII.GetString(s[..4]) != "RIFF")
            throw new InvalidDataException("不是 WAV 檔");
        int pos = 12;
        bool formatOk = false;
        while (pos + 8 <= s.Length)
        {
            var id = Encoding.ASCII.GetString(s.Slice(pos, 4));
            int size = BinaryPrimitives.ReadInt32LittleEndian(s[(pos + 4)..]);
            var body = s.Slice(pos + 8, Math.Min(size, s.Length - pos - 8));
            if (id == "fmt ")
                formatOk = BinaryPrimitives.ReadInt16LittleEndian(body) == 1
                    && BinaryPrimitives.ReadInt16LittleEndian(body[2..]) == 1
                    && BinaryPrimitives.ReadInt32LittleEndian(body[4..]) == SampleRate
                    && BinaryPrimitives.ReadInt16LittleEndian(body[14..]) == 16;
            if (id == "data")
            {
                if (!formatOk) throw new InvalidDataException("只支援 16kHz 單聲道 16-bit WAV");
                var result = new float[body.Length / 2];
                for (int i = 0; i < result.Length; i++)
                    result[i] = BinaryPrimitives.ReadInt16LittleEndian(body[(i * 2)..]) / 32768f;
                return result;
            }
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException("WAV 沒有音訊資料");
    }
}
