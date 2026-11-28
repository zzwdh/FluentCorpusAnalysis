using WordZ.Core.Analysis;
using WordZ.Core.Storage;

namespace WordZ.Core.Tests;

public sealed class HotPostingTests
{
    [Fact]
    public void RepeatedIndexedSearchPreservesHitsLimitsInvalidationAndCacheBudget()
    {
        var path = Directory.CreateTempSubdirectory("posting-index-").FullName;
        try
        {
            var cache = new SqliteAnalysisTokenCache(Path.Combine(path, "index.db"), 8 * 1024 * 1024);
            var engine = new TextAnalysisService(tokenCache: cache);
            string body = string.Concat(Enumerable.Repeat("foo bar foo. ", 1100)) + "tail";
            var doc = new TextDocument("id","test",body);
            var options = new TokenizationOptions();
            var fingerprint = TextAnalysisService.TokenIndexFingerprint(options);
            var tokens = engine.Tokenize(doc, options);
            var expected = new TextAnalysisService(executionOptions: new() {AnalysisBackend=AnalysisBackend.Managed}).Search(doc,new("foo"));
            Assert.Equal(expected, engine.Search(doc, new("foo")));
            Assert.Equal(expected, engine.Search(doc, new("foo")));
            Assert.Equal(expected, engine.Search(doc, new("foo")));
            Assert.Empty(engine.Search(doc, new("absent")));
            Assert.Equal(body.Length-4, Assert.Single(engine.Search(doc,new("tail"))).Start);
            Assert.Throws<InvalidOperationException>(()=>engine.Search(doc,new("foo",MaxMatches:1)));
            Assert.True(cache.HotCacheBytes <= cache.HotCacheBudgetBytes);
            cache.HotCacheBudgetBytes=1;
            Assert.Equal(0, cache.HotCacheBytes);
            Assert.Equal(expected, engine.Search(doc, new("foo")));
            var changed = doc with { Text = "new tail" };
            Assert.Null(cache.TrySearchLiteral(changed,fingerprint,"foo",1));
            engine.Tokenize(changed, options);
            Assert.Empty(engine.Search(changed,new("foo")));
        }
        finally { Directory.Delete(path, true); }
    }
}