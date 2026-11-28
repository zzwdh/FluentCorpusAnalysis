using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using WordZ.Core.Analysis;

namespace WordZ.Core.IO;

internal sealed record ImportFacts(string Source, long Bytes, long Fingerprint);

internal static class NativeImportReader
{
    private const int ChunkBytes = 64 * 1024;
    private const ulong HashSeed = 14695981039346656037UL;

    [StructLayout(LayoutKind.Sequential)]
    private struct Metrics
    {
        internal ulong Hash, Bytes, Tail;
        internal uint TailCount, Controls, NonWhite, Null, PreviousHigh;
    }

    private static unsafe class Api
    {
        internal static readonly delegate* unmanaged[Cdecl]<byte*, nuint, int*, int> Size =
            (delegate* unmanaged[Cdecl]<byte*, nuint, int*, int>)NativeAnalysisEngine.Export("fca_import_utf8_size");
        internal static readonly delegate* unmanaged[Cdecl]<byte*, nuint, char*, nuint, Metrics*, int*, int> Decode =
            (delegate* unmanaged[Cdecl]<byte*, nuint, char*, nuint, Metrics*, int*, int>)NativeAnalysisEngine.Export("fca_import_ascii");
        internal static readonly delegate* unmanaged[Cdecl]<char*, nuint, Metrics*, int, void> Inspect =
            (delegate* unmanaged[Cdecl]<char*, nuint, Metrics*, int, void>)NativeAnalysisEngine.Export("fca_import_inspect");
    }

    internal static async Task<ImportFacts> ReadAsync(FileStream stream, Encoding encoding, int utf8PreambleBytes, CancellationToken ct)
    {
        if (encoding.CodePage == Encoding.UTF8.CodePage)
            return await Task.Run(() => ReadUtf8(stream, utf8PreambleBytes, ct), ct).ConfigureAwait(false);
        var capacity = (int)Math.Clamp(stream.Length, 256, ChunkBytes);
        var chars = new char[capacity];
        var output = new StringBuilder();
        var stats = new Metrics { Hash = HashSeed };
        using var reader = new StreamReader(stream, encoding, false, capacity, leaveOpen: true);
        var first = true;
        while (true)
        {
            int n = await reader.ReadAsync(chars.AsMemory(), ct).ConfigureAwait(false);
            if (n == 0) break;
            var skip = first && chars[0] == '\uFEFF' ? 1 : 0;
            first = false;
            if (n > skip) Inspect(chars.AsSpan(skip, n - skip), ref stats);
            if (output.Length + (long)n - skip > CorpusFileImporter.MaximumTextCharacters) throw TooLarge();
            output.Append(chars, skip, n - skip);
        }
        ct.ThrowIfCancellationRequested();
        Validate(output.Length, stats);
        return new(output.ToString(), (long)stats.Bytes, unchecked((long)(stats.Hash ^ stats.Tail)));
    }

    // The handle was opened FileShare.Read. Both passes use the same stable mapping.
    // Size and decode in bounded chunks to preserve cancellation during large imports.
    private static unsafe ImportFacts ReadUtf8(FileStream stream, int preamble, CancellationToken ct)
    {
        int size = checked((int)stream.Length) - preamble;
        if (size <= 0) throw EmptyText();
        if (size > CorpusFileImporter.MaximumFileBytes) throw TooLarge();
        using var map = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, true);
        using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        byte* ptr = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
        try
        {
            var body = (nint)(ptr + view.PointerOffset + preamble);
            var total = 0;
            for (int start = 0; start < size;)
            {
                ct.ThrowIfCancellationRequested();
                int used = 0, length = Math.Min(ChunkBytes, size - start);
                int count = Api.Size((byte*)body + start, (nuint)length, &used);
                if (count < 0 || used == 0) throw InvalidUtf8();
                total = checked(total + count);
                start += used;
            }
            if (total == 0 || total > size) throw InvalidUtf8();
            var metrics = new Metrics[] { new() { Hash = HashSeed } };
            var result = string.Create(total, body, (dest, source) =>
            {
                int written = 0;
                fixed (char* output = dest)
                fixed (Metrics* state = metrics)
                {
                    for (int start = 0; start < size;)
                    {
                        ct.ThrowIfCancellationRequested();
                        int used = 0, length = Math.Min(ChunkBytes, size - start);
                        var bytes = new ReadOnlySpan<byte>((byte*)source + start, length);
                        int count;
                        if (Ascii.IsValid(bytes))
                        {
                            count = Api.Decode((byte*)source + start, (nuint)length, output + written,
                                (nuint)(dest.Length - written), state, &used);
                        }
                        else
                        {
                            var status = System.Text.Unicode.Utf8.ToUtf16(bytes, dest[written..], out used, out count,
                                replaceInvalidSequences: false, isFinalBlock: start + length == size);
                            if (status != System.Buffers.OperationStatus.Done && status != System.Buffers.OperationStatus.NeedMoreData)
                                throw InvalidUtf8();
                            Api.Inspect(output + written, (nuint)count, state, used);
                        }
                        if (count < 0 || used == 0) throw InvalidUtf8();
                        start += used;
                        written += count;
                    }
                }
                if (written != dest.Length) throw InvalidUtf8();
            });
            var stats = metrics[0];
            Validate(result.Length, stats);
            return new(result, (long)stats.Bytes, unchecked((long)(stats.Hash ^ stats.Tail)));
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    private static DecoderFallbackException InvalidUtf8() => new("Invalid or incomplete UTF-8 sequence.");
    private static InvalidDataException EmptyText() => new(CoreText.Text("文件中没有可分析的正文。", "The file contains no text to analyze."));
    private static InvalidDataException TooLarge() => new(CoreText.Text("提取后的正文过大，请拆分后导入。", "The extracted text is too large. Split the document before importing."));

    private static void Validate(int length, Metrics stats)
    {
        if (stats.NonWhite == 0) throw EmptyText();
        if (stats.Bytes > CorpusFileImporter.MaximumFileBytes) throw TooLarge();
        if (stats.Null != 0)
            throw new InvalidDataException(CoreText.Text("解码后的内容含有空字符。请选择文本文件并核对编码。", "The decoded content contains null characters. Select a text file and check its encoding."));
        if (stats.Controls > Math.Max(8, length / 100))
            throw new InvalidDataException(CoreText.Text("文件包含较多二进制控制字符，无法作为正文导入。", "The file contains too many binary control characters to import as text."));
    }

    private static unsafe void Inspect(ReadOnlySpan<char> input, ref Metrics stats)
    {
        fixed (char* text = input)
        fixed (Metrics* state = &stats) Api.Inspect(text, (nuint)input.Length, state, -1);
    }
}
