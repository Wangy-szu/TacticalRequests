using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TacticalRequests.Speech;

internal sealed class MandarinPhones
{
    private readonly IcuHandle handle;
    private readonly Dictionary<string, int> symbols;

    // Maps standard Bopomofo finals to the Kokoro 1.1 Chinese symbol inventory.
    // Reference: Misaki zh_frontend.py, Apache-2.0, adapted from PaddleSpeech (2021 PaddlePaddle Authors).
    private static readonly Dictionary<string, string> Finals = new()
    {
        ["ㄧㄝ"]="ㄝ", ["ㄩㄝ"]="月", ["ㄧㄚ"]="压", ["ㄧㄢ"]="言", ["ㄧㄤ"]="阳", ["ㄧㄠ"]="要",
        ["ㄧㄣ"]="阴", ["ㄧㄥ"]="应", ["ㄩㄥ"]="用", ["ㄧㄡ"]="又", ["ㄨㄚ"]="穵", ["ㄨㄞ"]="外",
        ["ㄨㄢ"]="万", ["ㄨㄤ"]="王", ["ㄨㄟ"]="为", ["ㄨㄣ"]="文", ["ㄨㄛ"]="我", ["ㄩㄢ"]="元", ["ㄩㄣ"]="云"
    };
    internal MandarinPhones(Dictionary<string, int> symbols)
    {
        this.symbols = symbols;
        int status = 0;
        handle = utrans_openU("Han-Latin; Latin-Bopomofo", -1, 0, IntPtr.Zero, 0, IntPtr.Zero, ref status);
        if (status > 0 || handle.IsInvalid) throw new InvalidOperationException("System Mandarin transliteration unavailable.");
    }

    internal bool Append(string han, List<int> ids)
    {
        var buffer = new StringBuilder(han, han.Length * 16 + 32);
        int length = han.Length, limit = length, status = 0;
        lock (handle) utrans_transUChars(handle, buffer, ref length, buffer.Capacity, 0, ref limit, ref status);
        if (status > 0) return false;
        string[] syllables = buffer.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (syllables.Length != han.Length) return false;
        int[] tones = syllables.Select(s => s[^1] switch { 'ˊ' => 2, 'ˇ' => 3, 'ˋ' => 4, '˙' => 5, _ => 1 }).ToArray();
        for (int i = 0; i < syllables.Length; i++)
        {
            string letters = syllables[i].Trim('ˊ', 'ˇ', 'ˋ', '˙', 'ˉ');
            if (letters.Length == 0) return false;
            bool initial = letters[0] is >= 'ㄅ' and <= 'ㄙ';
            string final = initial ? letters[1..] : letters;
            if (initial)
            {
                if (!symbols.TryGetValue(letters[0].ToString(), out int consonant)) return false;
                ids.Add(consonant);
            }
            string symbol = final switch
            {
                "" when "ㄓㄔㄕㄖ".Contains(letters[0]) => "十",
                "" when "ㄗㄘㄙ".Contains(letters[0]) => "ㄭ",
                "ㄨㄥ" => initial ? "中" : "瓮",
                _ => Finals.GetValueOrDefault(final, final)
            };
            if (!symbols.TryGetValue(symbol, out int vowel)) return false;
            ids.Add(vowel);
            int tone = tones[i];
            if (i > 0 && han[i] == han[i - 1] && "想看等打帮".Contains(han[i])) tone = 5;
            else if (i + 1 < tones.Length)
            {
                int next = tones[i + 1];
                if (han[i] == '一' && next != 5) tone = next == 4 ? 2 : 4;
                else if (han[i] == '不' && next == 4 || tone == 3 && next == 3 && han[i] != han[i + 1]) tone = 2;
            }
            ids.Add(symbols[tone.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }
        return true;
    }

    private sealed class IcuHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() { utrans_close(handle); return true; }
    }
    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IcuHandle utrans_openU(string id, int idLength, int direction, IntPtr rules, int rulesLength, IntPtr parseError, ref int status);
    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void utrans_transUChars(IcuHandle trans, [In, Out] StringBuilder text, ref int length, int capacity, int start, ref int limit, ref int status);
    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void utrans_close(IntPtr trans);
}
