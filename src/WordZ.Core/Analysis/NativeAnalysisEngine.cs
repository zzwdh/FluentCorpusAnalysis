using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

internal static unsafe class NativeAnalysisEngine
{
    private static readonly Lazy<nint> Module = new(Load);

    private static nint Load()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return 0;
        var path = Path.Combine(AppContext.BaseDirectory, "fluent_corpus_engine.dll");
        if (!NativeLibrary.TryLoad(path, out var module)) return 0;
        if (NativeLibrary.TryGetExport(module, "fca_engine_abi_version", out var version)
            && ((delegate* unmanaged[Cdecl]<uint>)version)() == 5)
            return module;
        NativeLibrary.Free(module);
        return 0;
    }

    internal static bool ShouldUse(AnalysisBackend backend) => backend switch
    {
        AnalysisBackend.Managed => false,
        AnalysisBackend.Rust when Module.Value == 0 => throw new PlatformNotSupportedException("The x64 Rust analysis engine requires ABI version 5."),
        _ => Module.Value != 0
    };

    internal static nint Export(string name) => NativeLibrary.GetExport(Module.Value, name);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static int IsCancelled(nint context) =>
        ((CancellationToken)GCHandle.FromIntPtr(context).Target!).IsCancellationRequested ? 1 : 0;
}
