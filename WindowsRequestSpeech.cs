using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TacticalRequests;

[SupportedOSPlatform("windows")]
internal static class WindowsRequestSpeech
{
    private const int Pcm24Khz16BitMono = 26;
    private const int SpeakPlainText = 16;
    private static readonly Lazy<string[][]> mandarinVoices = new(() =>
    [
        FindMandarinVoices(@"SOFTWARE\Microsoft\Speech_OneCore\Voices\Tokens"),
        FindMandarinVoices(@"SOFTWARE\Microsoft\Speech\Voices\Tokens")
    ]);

    internal static byte[]? Synthesize(string cue, string text, int playerSlot)
    {
        COMException? lastFailure = null;
        foreach (var installed in mandarinVoices.Value)
        {
            for (int offset = 0; offset < installed.Length; offset++)
            {
                string id = installed[(Math.Max(0, playerSlot) + offset) % installed.Length];
                try
                {
                    if (Render(id, cue, text, playerSlot) is { Length: > 0 } pcm) return pcm;
                }
                catch (COMException error) { lastFailure = error; }
            }
        }
        if (lastFailure != null) throw new InvalidOperationException("No installed Mandarin voice could read this line.", lastFailure);
        return null;
    }

    private static byte[] Render(string voiceId, string cue, string text, int slot)
    {
        object? speaker = null;
        object? token = null;
        object? stream = null;
        object? format = null;
        try
        {
            speaker = Create("SAPI.SpVoice");
            token = Create("SAPI.SpObjectToken");
            ((dynamic)token).SetId(voiceId, "", false);
            stream = Create("SAPI.SpMemoryStream");
            format = ((dynamic)stream).Format;
            ((dynamic)format).Type = Pcm24Khz16BitMono;

            dynamic engine = speaker;
            engine.Voice = (dynamic)token;
            engine.SynchronousSpeakTimeout = 4000;
            engine.AllowAudioOutputFormatChangesOnNextSet = false;
            engine.AudioOutputStream = (dynamic)stream;
            int pace = slot switch { 1 => -1, 3 => 1, _ => 0 };
            engine.Rate = pace + (cue is "need.Focus" or "need.HoldFire" or "need.BurstTarget" ? 1 : 0);
            // A whole sentence lets the voice phrase the name with the verb. Nicknames are always literal text.
            engine.Speak(text, SpeakPlainText);
            return (byte[])((dynamic)stream).GetData();
        }
        finally
        {
            Release(speaker);
            Release(format);
            Release(stream);
            Release(token);
        }
    }

    private static string[] FindMandarinVoices(string category)
    {
        using var tokens = Registry.LocalMachine.OpenSubKey(category);
        if (tokens == null) return [];
        var voices = new List<(int Priority, string Id, string Data)>();
        foreach (string name in tokens.GetSubKeyNames().Order(StringComparer.OrdinalIgnoreCase))
        {
            using var token = tokens.OpenSubKey(name);
            using var attributes = tokens.OpenSubKey(name + @"\Attributes");
            if (attributes?.GetValue("Language") is not string language) continue;
            string id = @"HKEY_LOCAL_MACHINE\" + category + "\\" + name;
            foreach (string code in language.Split(';'))
            {
                if (int.TryParse(code, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int locale) && locale is 0x804 or 0x1004)
                    voices.Add((locale == 0x804 ? 0 : 1, id, token?.GetValue("VoicePath") as string ?? id));
            }
        }
        // Some token names are aliases for the same installed voice data.
        return voices.OrderBy(v => v.Priority).DistinctBy(v => v.Data, StringComparer.OrdinalIgnoreCase).Select(v => v.Id).ToArray();
    }

    private static object Create(string progId) => Activator.CreateInstance(Type.GetTypeFromProgID(progId, throwOnError: true)!)!;

    private static void Release(object? value)
    {
        if (value != null) Marshal.FinalReleaseComObject(value);
    }
}
