namespace TacticalRequests.Speech;

// Character boundaries refer to the NFKC-normalized line. The synthesizer maps them to its
// pronunciation of the whole line so a player's name is never pronounced in isolated chunks.
internal sealed class PerformanceDelivery
{
    internal readonly record struct Beat(double Timing, double Semitones, double Tilt, double Decibels);
    private static readonly Beat Introduction = new(.90, 0, 0, -.6);
    private static readonly Beat Punctuation = new(1, 0, 0, 0);
    internal int[] Ends { get; }
    private readonly Beat[] beats;

    private PerformanceDelivery(int[] ends, Beat[] beats)
    {
        Ends = ends;
        this.beats = beats;
    }

    internal static PerformanceDelivery? Plan(string cue, string normalizedText, int focusOffset)
    {
        if (!normalizedText.EndsWith('!')) return null;
        int length = normalizedText.Length;
        if (cue == "need.Focus")
        {
            int action = focusOffset;
            if (action == -1)
            {
                action = normalizedText.IndexOf("集火", StringComparison.Ordinal);
                if (action != normalizedText.LastIndexOf("集火", StringComparison.Ordinal)) return null;
            }
            if (action <= 0 || action > length - 4 || !normalizedText.AsSpan(action).StartsWith("集火", StringComparison.Ordinal))
                return null;
            return new([action, action + 2, length - 1, length],
                [new(1, .15, .1, -.3), new(1.10, 2.6, 1.1, 1.35), new(.95, .85, -1.4, 0), new(.90, -.1, 0, 0)]);
        }

        // Match from the end. Nicknames can themselves contain a comma, a full praise line or 夸.
        return cue switch
        {
            "praise.0" => Praise(normalizedText, "你打得太好了!", 3, 1,
                new(.97, .90, .90, .20), new(1.06, 2.30, .80, .85), new(1.12, 2.05, -2.65, .95)),
            "praise.1" => Praise(normalizedText, "这手漂亮!", 2, 1,
                new(.97, 1.45, 1.1, .35), new(1.17, 3.3, .75, 1.3), new(1.06, .85, -1.5, .5)),
            "praise.2" => Praise(normalizedText, "救得及时!", 2, 1,
                new(1.04, 1.55, -.75, .65), new(1.10, 2.10, .75, .85), new(1.09, .45, -1.65, .35)),
            "praise.3" => Praise(normalizedText, "配合得好!", 2, 1,
                new(.99, 1.45, 1.15, .45), new(.92, .35, .25, -.10), new(1.16, 2.20, -2.3, 1.0)),
            _ => null
        };
    }

    private static PerformanceDelivery? Praise(string text, string suffix, int leadLength, int stressLength,
        Beat lead, Beat stress, Beat finish)
    {
        if (!text.EndsWith(suffix, StringComparison.Ordinal)) return null;
        int first = text.Length - suffix.Length;
        if (first != 0 && text[first - 1] != ',') return null;
        return new([first, first + leadLength, first + leadLength + stressLength, text.Length - 1, text.Length],
            [Introduction, lead, stress, finish, Punctuation]);
    }

    internal float[] Timing(int[] phoneEnds, int paddedLength)
    {
        var timing = new float[paddedLength];
        Array.Fill(timing, 1f);
        int start = 1;
        for (int k = 0; k < beats.Length; k++)
        {
            Array.Fill(timing, (float)beats[k].Timing, start, phoneEnds[k] - start);
            start = phoneEnds[k];
        }
        return timing;
    }

    internal (long[] Spans, float[] Curve) PitchControls(int[] phoneEnds)
    {
        int count = beats.Length;
        var spans = new long[2 * count];
        var curve = new float[2 * count];
        for (int k = 0; k < count; k++)
        {
            spans[k] = k == 0 ? 1 : phoneEnds[k - 1];
            spans[count + k] = phoneEnds[k];
            curve[k] = (float)beats[k].Semitones;
            curve[count + k] = (float)beats[k].Tilt;
        }
        return (spans, curve);
    }

    internal float[] Gain(ReadOnlySpan<float> durations, int[] phoneEnds)
    {
        // The pinned graph clamps /Round_output_0 to one before aligning phonemes.
        // Its F0 predictor upsamples that alignment by exactly two.
        var framesAtPhone = new int[durations.Length + 1];
        for (int i = 0; i < durations.Length; i++)
        {
            float d = durations[i];
            if (!float.IsFinite(d) || d > 1024) throw new InvalidDataException("Invalid phoneme duration.");
            framesAtPhone[i + 1] = framesAtPhone[i] + 2 * Math.Max(1, (int)d);
        }
        int frames = framesAtPhone[^1];
        var gain = new float[frames];
        Array.Fill(gain, 1f);
        int start = framesAtPhone[1];
        for (int k = 0; k < beats.Length; k++)
        {
            int end = framesAtPhone[phoneEnds[k]];
            var beat = beats[k];
            for (int i = start; i < end; i++)
            {
                double phase = (i - start + .5) / (end - start);
                double taper = Math.Pow(Math.Sin(Math.PI * phase), .90);
                gain[i] = (float)Math.Pow(10, taper * beat.Decibels / 20);
            }
            start = end;
        }
        return gain;
    }
}
