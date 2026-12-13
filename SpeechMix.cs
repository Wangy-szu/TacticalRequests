using System.Runtime.InteropServices;

namespace TacticalRequests;

internal static class SpeechMix
{
    internal static readonly string[] VoiceNames = ["年轻女声", "年长男声", "成熟女声", "年轻男声"];
    // Both local synthesizers return 24 kHz, signed 16-bit mono. Leave user-supplied recordings alone.
    internal static byte[] Prepare(byte[] pcm, int slot)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        double energy = 0;
        int activeSamples = 0, peak = 0;
        const int frameSize = 480; // 20 ms; pauses should not drive the gain.
        for (int offset = 0; offset < samples.Length; offset += frameSize)
        {
            var frame = samples.Slice(offset, Math.Min(frameSize, samples.Length - offset));
            double frameEnergy = 0;
            foreach (int sample in frame)
            {
                peak = Math.Max(peak, Math.Abs(sample));
                frameEnergy += (double)sample * sample;
            }
            if (frameEnergy > 328.0 * 328 * frame.Length)
            {
                energy += frameEnergy;
                activeSamples += frame.Length;
            }
        }
        if (activeSamples == 0) return pcm;
        double gain = Math.Min(3, Math.Min(0.89 * short.MaxValue / peak,
            0.115 * short.MaxValue / Math.Sqrt(energy / activeSamples)));
        double pitch = slot switch { 1 => 0.96, 3 => 1.035, _ => 1.0 };
        int length = Math.Max(1, (int)Math.Round(samples.Length / pitch));
        var output = new byte[length * sizeof(short)];
        var result = MemoryMarshal.Cast<byte, short>(output);
        for (int i = 0; i < length; i++)
        {
            double pos = Math.Min(i * pitch, samples.Length - 1);
            int left = (int)pos;
            int right = Math.Min(left + 1, samples.Length - 1);
            double sample = samples[left] + (samples[right] - samples[left]) * (pos - left);
            result[i] = (short)Math.Round(sample * gain);
        }
        return output;
    }
}
