namespace WordZ.Core.Storage;

public sealed record CorpusDocumentInfo(
    long Id,
    string Name,
    string? SourcePath,
    long? FolderId,
    long CharacterCount,
    long Utf8ByteCount,
    DateTimeOffset ImportedAt,
    DateTimeOffset? DeletedAt = null);

public sealed record CorpusDocument(
    long Id,
    string Name,
    string Text,
    string? SourcePath,
    long? FolderId,
    DateTimeOffset ImportedAt,
    DateTimeOffset? DeletedAt = null);

public sealed record CorpusFolder(long Id, string Name, long? ParentId);

public sealed record CorpusSet(long Id, string Name, long DocumentCount);
