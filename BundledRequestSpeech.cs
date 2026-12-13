using System.Reflection;
using System.Runtime.Loader;
using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace TacticalRequests;

internal sealed class BundledRequestSpeech
{
    private const string Folder = "VoicePack";
    private static BundledRequestSpeech? installed;
    // Discovery uses Godot paths on the game thread. A lookup during startup can precede mod registration.
    internal static BundledRequestSpeech? Installed => installed ??= Find();
    private readonly Lazy<Func<string, string, int, int, byte[]?>> engine;
    private int warned;

    private BundledRequestSpeech(string path) => engine = new(() =>
    {
        var context = new VoiceLoadContext(path);
        var assembly = context.LoadFromAssemblyPath(Path.Combine(path, "TacticalSpeechEngine.dll"));
        var type = assembly.GetType("TacticalRequests.Speech.MandarinSpeech", throwOnError: true)!;
        var instance = Activator.CreateInstance(type, path);
        if (type.GetMethod("SpeakWithFocusOffset") is { } performance)
            return performance.CreateDelegate<Func<string, string, int, int, byte[]?>>(instance);
        var speak = type.GetMethod("Speak")!.CreateDelegate<Func<string, string, int, byte[]?>>(instance);
        return (cue, text, slot, _) => speak(cue, text, slot);
    });

    private static BundledRequestSpeech? Find()
    {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
            return null;
        var besideAssembly = Path.GetDirectoryName(typeof(BundledRequestSpeech).Assembly.Location);
        string? modPath = ModManager.Mods?.FirstOrDefault(mod => mod.manifest?.id == "TacticalRequests")?.path;
        if (!string.IsNullOrEmpty(modPath)) modPath = ProjectSettings.GlobalizePath(modPath);
        foreach (var parent in new[] { besideAssembly, Directory.Exists(modPath) ? modPath : Path.GetDirectoryName(modPath),
                     Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, "mods", "TacticalRequests") })
        {
            if (string.IsNullOrEmpty(parent)) continue;
            string path = Path.GetFullPath(Path.Combine(parent, Folder));
            if (File.Exists(Path.Combine(path, "TacticalSpeechEngine.dll"))) return new BundledRequestSpeech(path);
        }
        return null;
    }

    internal void WarmUp() => _ = Task.Run(() => { _ = GetEngine(); });

    private Func<string, string, int, int, byte[]?>? GetEngine()
    {
        try { return engine.Value; }
        catch (Exception ex) { ReportFailure(ex); return null; }
    }

    private void ReportFailure(Exception ex)
    {
        if (Interlocked.Exchange(ref warned, 1) == 0)
            GD.PushWarning("[TacticalRequests] Offline speech pack unavailable: " + ex.GetBaseException().Message);
    }

    internal byte[]? Speak(string cue, string text, int slot, int focusOffset)
    {
        try { return GetEngine()?.Invoke(cue, text, slot, focusOffset); }
        catch (Exception ex) { ReportFailure(ex); return null; }
    }

    // Keep our managed and native ONNX Runtime private to the voice pack.
    private sealed class VoiceLoadContext(string directory) : AssemblyLoadContext("TacticalRequests.OfflineSpeech")
    {
        protected override Assembly? Load(AssemblyName name) => name.Name == "Microsoft.ML.OnnxRuntime"
            ? LoadFromAssemblyPath(Path.Combine(directory, "Microsoft.ML.OnnxRuntime.dll")) : null;
        protected override IntPtr LoadUnmanagedDll(string name) => name is "onnxruntime" or "onnxruntime.dll"
            ? LoadUnmanagedDllFromPath(Path.Combine(directory, "onnxruntime.dll")) : IntPtr.Zero;
    }
}
