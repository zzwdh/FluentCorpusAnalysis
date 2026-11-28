using JiebaNet.Segmenter;

namespace WordZ.Core.Analysis;

/// <summary>Offline accurate-mode Jieba segmentation. Dictionary and HMM resources are embedded by Faithlife.</summary>
public sealed partial class JiebaChineseWordSegmenter : IChineseWordSegmenter
{
    // Jieba has lazy shared dictionaries; serialize initial use and enumeration as its API does not promise thread safety.
    private static readonly object Gate = new();
    private static readonly Lazy<JiebaSegmenter> Segmenter = new(() => new JiebaSegmenter());

    public IEnumerable<string> Segment(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var words = new List<string>();
        lock (Gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var word in Segmenter.Value.Cut(text, cutAll: false, hmm: true))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (word.Length > 0) words.Add(word);
            }
        }
        return words;
    }
}
