namespace TacticalRequests.Speech;

internal static class YoungVoiceDelivery
{
    private const int Window = 240; // 10 ms at the model's native 24 kHz.
    private readonly record struct Contour(double Arch, double TailTilt, double HeadLevel, double TailLevel, double MiddleAccent);

    internal static void Shape(ReadOnlySpan<float> source, Span<short> output, string cue, string words)
    {
        var phrase = words.AsSpan().TrimEnd();
        var contour = cue switch
        {
            "reply.Wait" => new Contour(0, -.042, 1, .60, .105),
            "reply.Cannot" => new Contour(.014, -.030, .98, .76, .05),
            "reply.Take" => new Contour(.033, -.045, .95, .84, .08),
            "need.Focus" or "need.BurstTarget" => new Contour(.065, -.025, .91, .92, .08),
            "need.PotionSupport" or "need.CardSupport" => new Contour(-.012, .058, .97, .94, .015),
            _ when !phrase.IsEmpty && phrase[^1] is '？' or '?' => new Contour(-.012, .058, .97, .94, .015),
            _ => new Contour(.022, -.018, .97, .89, .035)
        };

        // An addressed player name and the request after its comma need separate phrasing.
        // Anchor longer quiet intervals so breathing space never moves.
        int start = -1, last = 0;
        for (int i = 0; i < source.Length; i += Window)
        {
            var block = source.Slice(i, Math.Min(Window, source.Length - i));
            double energy = 0;
            foreach (float sample in block) energy += sample * sample;
            if (energy <= block.Length * .000016) continue; // about -48 dBFS
            if (start >= 0 && i - last >= 18 * Window)
            {
                // Keep an introductory clause close to the native read. Save the turn at the end for the final phrase.
                ApplyPhrase(source, output, start, last, contour, .45);
                start = -1;
            }
            if (start < 0) start = i;
            last = i + block.Length;
        }
        if (start >= 0) ApplyPhrase(source, output, start, last, contour, 1);
    }

    private static void ApplyPhrase(ReadOnlySpan<float> source, Span<short> output, int start, int end, Contour contour, double strength)
    {
        if (end - start < 12 * Window) return;
        start = Math.Max(0, start - 2 * Window);
        end = Math.Min(source.Length, end + 2 * Window);
        int span = end - 1 - start;
        for (int i = 0; i <= span; i++)
        {
            double t = (double)i / span;
            double arc = t * (1 - t);
            // Both endpoints stay fixed. The slope gently changes pitch inside the phrase and the total sample count stays exact.
            double position = start + span * (t + strength * arc * (contour.Arch * (2 * t - 1) - contour.TailTilt));
            int left = (int)position;
            double sample = source[left] + (source[Math.Min(left + 1, end - 1)] - source[left]) * (position - left);
            double level = contour.HeadLevel + (contour.TailLevel - contour.HeadLevel) * t + 4 * arc * contour.MiddleAccent;
            // Rejoin the untouched signal smoothly even across a low-level breath.
            double edge = Math.Min(1, Math.Min(i, span - i) / (double)Window);
            double value = source[start + i] + edge * (sample * (1 + strength * (level - 1)) - source[start + i]);
            output[start + i] = (short)Math.Round(Math.Clamp(value, -1, 1) * short.MaxValue);
        }
    }
}
