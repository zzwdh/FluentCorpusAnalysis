using System.Runtime.InteropServices;

namespace WordZ.Core.Analysis;

public sealed partial class JiebaChineseWordSegmenter
{
    private static unsafe class NativeJieba
    {
        internal static readonly delegate* unmanaged[Cdecl]<char*, int, int*, int*, delegate* unmanaged[Cdecl]<nint, int>, nint, int> Cut =
            (delegate* unmanaged[Cdecl]<char*, int, int*, int*, delegate* unmanaged[Cdecl]<nint, int>, nint, int>)NativeAnalysisEngine.Export("fca_jieba_cut");
    }

    internal static unsafe string[] SegmentNativeHanRun(string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (text.Length == 0) return [];
        var ends = GC.AllocateUninitializedArray<int>(text.Length);
        var handle = ct.CanBeCanceled ? GCHandle.Alloc(ct) : default;
        try
        {
            int count;
            fixed (char* body = text)
            fixed (int* output = ends)
            {
                var status = NativeJieba.Cut(body, text.Length, output, &count,
                    handle.IsAllocated ? &NativeAnalysisEngine.IsCancelled : null, GCHandle.ToIntPtr(handle));
                if (status == 1) throw new OperationCanceledException(ct);
                if (status != 0 || count <= 0 || count > text.Length) throw new InvalidDataException($"Rust Jieba segmentation failed ({status}).");
            }
            var result = new string[count];
            int start = 0;
            for (int i = 0; i < count; i++)
            {
                if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
                int end = ends[i];
                if (end <= start || end > text.Length) throw new InvalidDataException("Invalid Rust segmentation boundary.");
                result[i] = text[start..end];
                start = end;
            }
            if (start != text.Length) throw new InvalidDataException("Incomplete Rust segmentation.");
            return result;
        }
        finally { if (handle.IsAllocated) handle.Free(); }
    }
}
