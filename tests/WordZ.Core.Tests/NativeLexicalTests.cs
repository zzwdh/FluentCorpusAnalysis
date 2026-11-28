using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using JiebaNet.Segmenter;
using WordZ.Core.Analysis;

namespace WordZ.Core.Tests;

public sealed class NativeLexicalTests
{
    private static void Compare(string text, TokenizationOptions options)
    {
        var document = new TextDocument("lexical", "Lexical", text);
        var managed = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Managed });
        var rust = new TextAnalysisService(executionOptions: new() { AnalysisBackend = AnalysisBackend.Rust });
        Assert.Equal(managed.Tokenize(document, options).ToArray(), rust.Tokenize(document, options).ToArray());
    }

    [Fact]
    public void JiebaDictionaryAmbiguitiesUnknownWordsHmmAndOffsetsAgree()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var random = new Random(3829);
        var corpus = new StringBuilder("小明硕士毕业于中国科学院计算所，后在日本京都大学深造。南京市长江大桥。乒乓球拍卖完了。研究生命起源。杭研大厦。龘靐齉爨，㐁𠀀中𠀀𠮷国。");
        // Deterministic sample from the installed upstream dictionary plus concatenated out-of-vocabulary runs.
        using var zip = new ZipArchive(typeof(JiebaSegmenter).Assembly.GetManifestResourceStream("Resources.zip")!);
        using var reader = new StreamReader(zip.GetEntry("dict.txt")!.Open());
        int lines = 0;
        while (reader.ReadLine() is {} line)
        {
            if (lines++ % 347 == 0) corpus.Append(line.Split(' ')[0]);
            if (lines % 2082 == 0) corpus.Append("甲乙未收入的词。");
        }
        for (int i = 0; i < 1536; i++) corpus.Append((char)random.Next(0x4e00,0x9fd6));
        var text = corpus.ToString();
        Compare(text, new());
        Compare(text, new() { CustomChineseWords = ["中国科学院计算所", "中国科学院", "京都大学", "𠀀𠮷"] });
    }

    [Fact]
    public void WordNetExceptionsRulePrecedenceCaseAndUnknownFormsAgree()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var corpus = new StringBuilder("run ran running WALKED cities churches species gas news better best unknownnxy ");
        var assembly = typeof(WordNetEnglishLemmatizer).Assembly;
        foreach (string name in assembly.GetManifestResourceNames().Where(name => name.EndsWith(".exc.gz",StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(new GZipStream(assembly.GetManifestResourceStream(name)!, CompressionMode.Decompress));
            while (reader.ReadLine() is {} line) corpus.Append(line.Split(' ')[0]).Append(' ');
        }
        foreach (string name in assembly.GetManifestResourceNames().Where(name => name.Contains(".index.",StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(new GZipStream(assembly.GetManifestResourceStream(name)!, CompressionMode.Decompress));
            int count = 0;
            while (reader.ReadLine() is {} line)
            {
                if (line.Length == 0 || !char.IsAsciiLetter(line[0]) || count++ % 211 != 0) continue;
                var word = line.Split(' ')[0];
                corpus.Append(word).Append("es ").Append(word).Append("ing ").Append(word).Append("ed ").Append(word).Append("est ");
            }
        }
        var text = corpus.ToString();
        Compare(text, new(LemmatizeEnglish:true));
        Compare(text, new(CaseSensitive:true,LemmatizeEnglish:true));
    }

    [Fact]
    public void SharedWordNetCachePreservesKnownAndUnseenWordsAcrossWorkers()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var lemmatizer = new WordNetEnglishLemmatizer();
        string[] forms = ["CHILDREN", "running", "went", new string('z', 80)];
        string[] expected = ["child", "run", "go", new string('z', 80)];
        Parallel.For(0, 4096, i =>
        {
            string unseen = "zzzx" + (char)('a' + i % 26) + (char)('a' + i / 26 % 26) + (char)('a' + i / 676);
            Assert.Equal(unseen, lemmatizer.Lemmatize(unseen));
            Assert.Equal(expected[i % forms.Length], lemmatizer.Lemmatize(forms[i % forms.Length]));
        });
    }
}
