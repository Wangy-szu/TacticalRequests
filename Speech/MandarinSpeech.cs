using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.ML.OnnxRuntime;

namespace TacticalRequests.Speech;

// This assembly and its private ONNX Runtime are loaded on the synthesis worker.
public sealed class MandarinSpeech
{
    private const int StyleRows = 510;
    private const int StyleWidth = 256;
    private readonly InferenceSession session;
    private readonly float[] styles;
    private readonly Dictionary<string, int> symbols;
    private readonly Dictionary<string, int[]> words = new(StringComparer.OrdinalIgnoreCase);
    private readonly MandarinPhones mandarin;
    private readonly HashSet<int> tones;
    private readonly bool hasTimingControl;
    private readonly bool supportsPerformance;
    private static readonly string[] StandardInputs = ["tokens", "style", "speed"];
    private static readonly string[] TimingInputs = [..StandardInputs, "acting_timing", "acting_pitch"];
    private static readonly string[] PerformanceInputs = [..TimingInputs, "acting_spans", "acting_curve"];
    private const string DurationsOutput = "/Round_output_0";

    public MandarinSpeech(string directory)
    {
        symbols = File.ReadLines(Path.Combine(directory, "tokens.txt")).ToDictionary(
            line => line[..line.LastIndexOf(' ')], line => int.Parse(line[(line.LastIndexOf(' ') + 1)..], CultureInfo.InvariantCulture));
        mandarin = new MandarinPhones(symbols);
        tones = Enumerable.Range(1, 5).Select(t => symbols[t.ToString(CultureInfo.InvariantCulture)]).ToHashSet();
        ReadEnglish(Path.Combine(directory, "cmudict.dict"));
        var bytes = File.ReadAllBytes(Path.Combine(directory, "party-voices.bin"));
        if (bytes.Length != 4 * StyleRows * StyleWidth * sizeof(float)) throw new InvalidDataException("Invalid voice bank size.");
        styles = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
        using var options = new SessionOptions { InterOpNumThreads = 1, IntraOpNumThreads = 2, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
        session = new InferenceSession(Path.Combine(directory, "model.int8.onnx"), options);
        hasTimingControl = session.InputMetadata.ContainsKey("acting_timing") && session.InputMetadata.ContainsKey("acting_pitch");
        supportsPerformance = hasTimingControl && session.InputMetadata.ContainsKey("acting_spans") && session.InputMetadata.ContainsKey("acting_curve");
    }

    private void ReadEnglish(string path)
    {
        var phonemes = new Dictionary<string, string>
        {
            ["AA"]="ɑ", ["AE"]="æ", ["AH"]="ʌ", ["AO"]="ɔ", ["AW"]="W", ["AY"]="I", ["B"]="b", ["CH"]="ʧ", ["D"]="d",
            ["DH"]="ð", ["EH"]="ɛ", ["ER"]="ɜɹ", ["EY"]="A", ["F"]="f", ["G"]="ɡ", ["HH"]="h", ["IH"]="ɪ", ["IY"]="i",
            ["JH"]="ʤ", ["K"]="k", ["L"]="l", ["M"]="m", ["N"]="n", ["NG"]="ŋ", ["OW"]="O", ["OY"]="Y", ["P"]="p",
            ["R"]="ɹ", ["S"]="s", ["SH"]="ʃ", ["T"]="t", ["TH"]="θ", ["UH"]="ʊ", ["UW"]="u", ["V"]="v", ["W"]="w",
            ["Y"]="j", ["Z"]="z", ["ZH"]="ʒ"
        };
        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Split('#')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0].Contains('(')) continue;
            var phones = new List<int>();
            foreach (string phone in parts.AsSpan(1))
            {
                if (phone[^1] is '1' or '2') phones.Add(symbols[phone[^1] == '1' ? "ˈ" : "ˌ"]);
                string sound = phone switch { "AH0" => "ə", "ER0" => "əɹ", _ => phonemes[phone.TrimEnd('0','1','2')] };
                foreach (char c in sound) phones.Add(symbols[c.ToString()]);
            }
            words.TryAdd(parts[0], phones.ToArray());
        }
    }

    public byte[]? Speak(string cue, string text, int slot) => SpeakWithFocusOffset(cue, text, slot, -1);

    public byte[]? SpeakWithFocusOffset(string cue, string text, int slot, int focusOffset)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string normalized;
        try { normalized = text.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return null; }
        PerformanceDelivery? performance = null;
        if (supportsPerformance && session.OutputMetadata.ContainsKey(DurationsOutput))
        {
            if (cue == "need.Focus" && focusOffset >= 0)
            {
                if (focusOffset > text.Length - 2 || !text.AsSpan(focusOffset).StartsWith("集火", StringComparison.Ordinal)) focusOffset = -2;
                else if (normalized != text) focusOffset = text[..focusOffset].Normalize(NormalizationForm.FormKC).Length;
            }
            performance = PerformanceDelivery.Plan(cue, normalized, focusOffset);
        }
        int[]? offsets = performance == null ? null : new int[normalized.Length + 1];
        var phones = offsets == null ? Tokenize(normalized) : TokenizeWithOffsets(normalized, offsets);
        if (phones == null || phones.Count is 0 or >= StyleRows) return null;
        int voice = Math.Clamp(slot, 0, 3);
        int start = (voice * StyleRows + phones.Count) * StyleWidth;
        var ids = new long[phones.Count + 2]; // The model expects zero padding at both ends.
        for (int i = 0; i < phones.Count; i++) ids[i + 1] = phones[i];
        float speed = voice switch { 0 => 0.90f, 1 => 0.96f, 3 => 1.10f, _ => 1f };
        using var tokens = OrtValue.CreateTensorValueFromMemory(ids, [1, ids.Length]);
        using var style = OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, styles.AsMemory(start, StyleWidth), [1, StyleWidth]);
        if (performance != null && offsets != null)
        {
            int[] ends = performance.Ends.Select(end => 1 + offsets[end]).ToArray();
            try
            {
                return Render(tokens, style, speed, voice, cue, text, performance, ends, ids.Length);
            }
            catch (Exception ex) when (ex is OnnxRuntimeException or InvalidDataException)
            {
                // A graph without usable alignment can still read the full line with neutral controls.
            }
        }
        // Ordinary readings retain the existing pace and zf_001 reply contours.
        if (voice != 0)
            speed *= cue switch { "need.Focus" or "need.HoldFire" or "need.BurstTarget" => 1.06f, "reply.Wait" => 0.98f, _ => 1f };
        return Render(tokens, style, speed, voice, cue, text, null, [], ids.Length);
    }

    private byte[] Render(OrtValue tokens, OrtValue style, float speed, int voice, string cue, string text,
        PerformanceDelivery? performance, int[] ends, int paddedLength)
    {
        using var tempo = OrtValue.CreateTensorValueFromMemory(new[] { speed }, [1]);
        float[] weights = performance?.Timing(ends, paddedLength) ?? [1f];
        var (spans, curve) = performance?.PitchControls(ends) ?? (new long[2], new float[2]);
        long[] shape = [2, spans.Length / 2];
        using var timing = hasTimingControl ? OrtValue.CreateTensorValueFromMemory(weights, [(long)weights.Length]) : null;
        using var identity = hasTimingControl ? OrtValue.CreateTensorValueFromMemory(new[] { 1f }, [1]) : null;
        using var segments = supportsPerformance ? OrtValue.CreateTensorValueFromMemory(spans, shape) : null;
        using var melody = supportsPerformance ? OrtValue.CreateTensorValueFromMemory(curve, shape) : null;
        using var options = new RunOptions();
        string[] outputs = performance == null ? ["audio"] : ["audio", DurationsOutput];
        using var audio = supportsPerformance
            ? session.Run(options, PerformanceInputs, new[] { tokens, style, tempo, timing!, identity!, segments!, melody! }, outputs)
            : hasTimingControl ? session.Run(options, TimingInputs, new[] { tokens, style, tempo, timing!, identity! }, outputs)
            : session.Run(options, StandardInputs, new[] { tokens, style, tempo }, outputs);
        var signal = audio[0].GetTensorDataAsSpan<float>();
        float[]? gain = null;
        if (performance != null)
        {
            var durations = audio[1].GetTensorDataAsSpan<float>();
            if (durations.Length != paddedLength) throw new InvalidDataException("Phoneme alignment length mismatch.");
            gain = performance.Gain(durations, ends);
        }
        var pcm = new byte[signal.Length * sizeof(short)];
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        for (int i = 0; i < signal.Length; i++)
        {
            float level = gain == null ? 1f : gain[(int)((long)i * gain.Length / signal.Length)];
            samples[i] = (short)Math.Round(Math.Clamp(signal[i] * level, -1f, 1f) * short.MaxValue);
        }
        if (performance == null && voice == 0) YoungVoiceDelivery.Shape(signal, samples, cue, text);
        return pcm;
    }

    private List<int>? Tokenize(string text) => TokenizeWithOffsets(text, null);

    private List<int>? TokenizeWithOffsets(string text, int[]? offsets)
    {
        var result = new List<int>();
        for (int i = 0; i < text.Length;)
        {
            int start = i;
            char ch = text[i++];
            if (char.IsAsciiLetter(ch))
            {
                while (i < text.Length && char.IsAsciiLetter(text[i])) i++;
                var name = text[start..i];
                if (words.TryGetValue(name, out var pronunciation)) result.AddRange(pronunciation);
                else foreach (char letter in name)
                {
                    if (!words.TryGetValue(letter.ToString(), out var spelled)) return null;
                    result.AddRange(spelled);
                    result.Add(symbols[" "]);
                }
            }
            else if (char.IsAsciiDigit(ch))
            {
                if (!mandarin.Append("零一二三四五六七八九"[ch - '0'].ToString(), result)) return null;
            }
            else if (char.IsLetter(ch))
            {
                while (i < text.Length && char.IsLetter(text[i]) && !char.IsAsciiLetter(text[i])) i++;
                int firstPhone = result.Count;
                if (!mandarin.Append(text[start..i], result)) return null;
                if (offsets != null)
                {
                    // MandarinPhones appends exactly one tone symbol after every Han syllable.
                    int character = start;
                    for (int j = firstPhone; j < result.Count; j++)
                        if (tones.Contains(result[j])) offsets[++character] = j + 1;
                }
            }
            else
            {
                string mark = ch switch { '。' => ".", '、' => ",", '·' or '_' or '-' => " ", _ when char.IsWhiteSpace(ch) => " ", _ => ch.ToString() };
                if (symbols.TryGetValue(mark, out int symbol)) result.Add(symbol);
                else if (char.IsSurrogate(ch) && Rune.TryGetRuneAt(text, start, out var rune))
                {
                    if (Rune.IsLetterOrDigit(rune)) return null;
                    i = start + rune.Utf16SequenceLength;
                }
            }
            // Segment boundaries can fall after a Latin name, emoji or punctuation, never inside a Latin word.
            if (offsets != null) offsets[i] = result.Count;
        }
        return result;
    }
}
