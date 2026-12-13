using Godot;
using TacticalRequests.Core;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace TacticalRequests;

public static class RequestVoiceApi
{
    /// <summary>
    /// Optional local provider for tactical speech. Receives a cue, plain text and a cancellation token.
    /// Return up to eight seconds of WAV audio, or null to use local speech. Called on a worker thread.
    /// </summary>
    public static Func<string, string, CancellationToken, Task<byte[]?>>? ExternalSynthesis { get; set; }

    /// <summary>Voice-aware alternative. Receives the speaker's concrete preset, including for automatic seat choices.</summary>
    public static Func<string, string, VoiceChoice, CancellationToken, Task<byte[]?>>? ExternalSynthesisWithVoice { get; set; }
}

internal sealed class RequestVoice
{
    private const string VoiceDirectory = "user://tactical_requests_voice/";
    private const int MaxWavBytes = 2 * 1024 * 1024;
    private const double MaxClipSeconds = 8;
    private const double MaxQueueWaitSeconds = 12;
    internal static VoicePreference Preference { get; } = new(ProjectSettings.GlobalizePath("user://tactical_requests_voice_choice.json"));
    private sealed record VoiceLine(string Cue, string Text, int VoiceSlot, string? AlternateText, double QueueDeadline, bool Preview, int FocusOffset);
    private sealed record SpeechAudio(byte[] Data, bool IsWav, string Source);

    internal event Action<string, string>? CueRequested;
    private readonly AudioStreamPlayer player = new() { VolumeDb = -3, ProcessMode = Node.ProcessModeEnum.Always };
    private readonly Queue<VoiceLine> queue = new();
    private readonly Dictionary<string, string> clips = new();
    private Task<SpeechAudio?>? synthesis;
    private VoiceLine? currentLine;
    private Action<string?>? previewResult;
    private readonly HashSet<string> reportedOutputs = new();
    private bool reportedSynthesisError;
    private double Now => Time.GetTicksMsec() / 1000.0;

    internal RequestVoice(Node parent)
    {
        if (AudioServer.GetBusIndex("SFX") >= 0) player.Bus = "SFX";
        parent.AddChild(player);
        BundledRequestSpeech.Installed?.WarmUp();
        try
        {
            using var file = Godot.FileAccess.Open(VoiceDirectory + "manifest.json", Godot.FileAccess.ModeFlags.Read);
            if (file != null)
                foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, string>>(file.GetAsText()) ?? new())
                    if (pair.Value?.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) == true && pair.Value == Path.GetFileName(pair.Value))
                        clips[pair.Key] = pair.Value;
        }
        catch (Exception error) { GD.PushWarning("[TacticalRequests] Voice configuration unavailable: " + error.Message); }
        var timer = new Godot.Timer { Name = "TacticalVoiceTimer", WaitTime = 0.1, Autostart = true, ProcessMode = Node.ProcessModeEnum.Always };
        parent.AddChild(timer); timer.Timeout += Tick;
        parent.TreeExiting += Clear;
    }

    internal void EnqueueRequest(SpokenRequest message, string? speaker, string? provider, int slot)
    {
        // A nickname or an enemy can itself contain the word 集火. Mark the action at the formatter boundary.
        int offset = message is { Kind: Need.Focus, Response: null } ? CleanText(SpokenRequest.Speaker(speaker), 160).Length : -1;
        EnqueueLine(message.Cue, message.Words(speaker, provider), slot, message.Words(null, null), offset);
    }

    internal void Enqueue(string cue, string words, int voiceSlot, string? alternateWords = null) =>
        EnqueueLine(cue, words, voiceSlot, alternateWords, -1);

    private void EnqueueLine(string cue, string words, int voiceSlot, string? alternateWords, int focusOffset)
    {
        string phrase = CleanText(words, 160);
        if (phrase.Length == 0) return;
        StopPreview();
        try { CueRequested?.Invoke(cue, phrase); }
        catch (Exception error) { GD.PushWarning("[TacticalRequests] Voice provider failed: " + error.Message); }
        string? alternate = alternateWords == null ? null : CleanText(alternateWords, 160);
        QueueLine(cue, phrase, voiceSlot, alternate == phrase ? null : alternate, focusOffset);
    }

    internal bool TryPreview(int slot, Action<string?> result)
    {
        StopPreview();
        if (currentLine != null || player.Playing || queue.Count > 0) return false;
        previewResult = result;
        var sample = new SpokenRequest(Need.Focus, "帝王蟹");
        const string speaker = "松风";
        QueueLine(sample.Cue, sample.Words(speaker, null), slot, null, speaker.Length, preview: true);
        return true;
    }

    internal void StopPreview()
    {
        if (previewResult != null) Clear();
    }

    private void QueueLine(string cue, string phrase, int slot, string? alternate, int focusOffset, bool preview = false)
    {
        double now = Now;
        while (queue.TryPeek(out var oldest) && oldest.QueueDeadline <= now) queue.Dequeue();
        if (queue.Count >= 8) return;
        bool idle = currentLine == null && !player.Playing && queue.Count == 0;
        queue.Enqueue(new VoiceLine(cue, phrase, slot, alternate, idle ? double.PositiveInfinity : now + MaxQueueWaitSeconds, preview, focusOffset));
        Tick();
    }

    private static string CleanText(string value, int limit)
    {
        var result = new StringBuilder(Math.Min(value.Length, limit));
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.IsControl(rune) || (rune.IsBmp && !XmlConvert.IsXmlChar((char)rune.Value))) continue;
            if (result.Length + rune.Utf16SequenceLength > limit) break;
            result.Append(rune);
        }
        return result.ToString().Trim();
    }

    internal void Clear()
    {
        queue.Clear();
        currentLine = null;
        previewResult = null;
        player.Stop();
        player.Stream = null;
    }

    private void Tick()
    {
        if (synthesis is { } pending)
        {
            if (!pending.IsCompleted) return;
            synthesis = null;
            var line = currentLine;
            currentLine = null;
            if (pending.Exception is { } error && !reportedSynthesisError)
            {
                reportedSynthesisError = true;
                GD.PushWarning("[TacticalRequests] Windows speech unavailable: " + error.GetBaseException().GetType().Name);
            }
            if (line != null && pending.Status == TaskStatus.RanToCompletion && pending.Result is { } rendered)
            {
                var stream = rendered.IsWav ? AudioStreamWav.LoadFromBuffer(rendered.Data) : FromPcm(rendered.Data);
                if (stream != null) stream.ResourceName = rendered.Source;
                if (TryPlay(stream, limitClipLength: rendered.IsWav)) return;
                if (rendered.IsWav && OperatingSystem.IsWindows()) { StartSynthesis(line, null); return; }
            }
            if (line != null) ReportNoAudio();
        }
        if (player.Playing) return;
        while (queue.TryDequeue(out var line))
        {
            if (line.QueueDeadline <= Now) continue;
            Func<string, string, CancellationToken, Task<byte[]?>>? provider = null;
            if (!line.Preview)
            {
                if (clips.TryGetValue(line.Cue, out string? file) && TryPlay(LoadClip(file))) return;
                provider = RequestVoiceApi.ExternalSynthesis;
                if (RequestVoiceApi.ExternalSynthesisWithVoice is { } selected)
                    provider = (cue, text, token) => selected(cue, text, (VoiceChoice)(line.VoiceSlot + 1), token);
            }
            if (OperatingSystem.IsWindows() || provider != null) { StartSynthesis(line, provider); return; }
            ReportNoAudio();
        }
        previewResult = null;
    }

    private void StartSynthesis(VoiceLine line, Func<string, string, CancellationToken, Task<byte[]?>>? provider)
    {
        currentLine = line;
        var bundled = BundledRequestSpeech.Installed;
        synthesis = Task.Run(() => Synthesize(line, provider, bundled));
    }

    private static async Task<SpeechAudio?> Synthesize(VoiceLine line, Func<string, string, CancellationToken, Task<byte[]?>>? provider, BundledRequestSpeech? bundled)
    {
        if (provider != null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                var wav = await provider(line.Cue, line.Text, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                if (IsWave(wav)) return new SpeechAudio(wav!, true, "External");
            }
            catch (Exception) { /* An optional provider may fail; try the local voice. */ }
        }
        var offline = bundled?.Speak(line.Cue, line.Text, line.VoiceSlot, line.FocusOffset);
        if (offline == null && line.AlternateText is { Length: > 0 } alternate)
            offline = bundled?.Speak(line.Cue, alternate, line.VoiceSlot, line.FocusOffset >= 0 ? SpokenRequest.Speaker(null).Length : -1);
        if (offline is { Length: > 0 }) return new SpeechAudio(SpeechMix.Prepare(offline, line.VoiceSlot), false, "Kokoro");
        if (OperatingSystem.IsWindows() && WindowsRequestSpeech.Synthesize(line.Cue, line.Text, line.VoiceSlot) is { Length: > 0 } pcm)
            return new SpeechAudio(SpeechMix.Prepare(pcm, line.VoiceSlot), false, "Windows");
        return null;
    }

    private void ReportNoAudio()
    {
        if (reportedOutputs.Add("unavailable"))
            GD.PushWarning("[TacticalRequests] Tactical voice produced no audio. Check the complete VoicePack and installed Mandarin voices.");
        previewResult?.Invoke(null);
    }

    private static AudioStreamWav? LoadClip(string name)
    {
        using var file = Godot.FileAccess.Open(VoiceDirectory + name, Godot.FileAccess.ModeFlags.Read);
        if (file == null || file.GetLength() > MaxWavBytes) return null;
        byte[] wav = file.GetBuffer((long)file.GetLength());
        return IsWave(wav) ? AudioStreamWav.LoadFromBuffer(wav) : null;
    }

    private static bool IsWave(byte[]? bytes) => bytes is { Length: >= 44 and <= MaxWavBytes }
        && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8);

    private static AudioStreamWav FromPcm(byte[] data) => new()
    {
        Format = AudioStreamWav.FormatEnum.Format16Bits,
        MixRate = 24000,
        Data = data
    };

    private bool TryPlay(AudioStreamWav? stream, bool limitClipLength = true)
    {
        if (stream == null) return false;
        double seconds = stream.GetLength();
        if (seconds <= 0 || (limitClipLength && seconds > MaxClipSeconds))
        {
            stream.Dispose();
            return false;
        }
        stream.LoopMode = AudioStreamWav.LoopModeEnum.Disabled;
        player.Stream = stream;
        player.Play();
        string source = string.IsNullOrEmpty(stream.ResourceName) ? "WAV" : stream.ResourceName;
        if (reportedOutputs.Add(source))
            GD.Print($"[TacticalRequests] Tactical voice playback: {source}, driver={AudioServer.GetDriverName()}, bus={player.Bus}");
        previewResult?.Invoke(source);
        return true;
    }
}
