using System.IO;
using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Scripts;
using Sims4ModSieve.Desktop.Infrastructure;

namespace Sims4ModSieve.Desktop.ViewModels;

public sealed record ConflictFile(string Path, FileStamp? Stamp)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public bool HasStamp => Stamp is not null;
    public string Metadata => Stamp is { } stamp
        ? $"{stamp.LastWriteTimeUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {DuplicateGroupViewModel.FormatBytes(stamp.Length)}"
        : UiText.Conflict_MetadataUnknown;
    public string TechnicalMetadata => Stamp is { } stamp
        ? string.Format(UiText.Conflict_TechnicalMetadata, stamp.LastWriteTimeUtc.ToLocalTime(), stamp.Length)
        : UiText.Conflict_TechnicalMetadataUnknown;
}

public sealed record ConflictCard(string Key, string Type, string Title, ConflictPairPriority Priority,
    IReadOnlyList<ConflictFile> Files, string Explanation,
    PackageConflictGroup? Package = null, IReadOnlyList<ScriptModuleCollision>? Modules = null, DuplicateGroup? Duplicate = null)
{
    public int GroupIndex { get; init; }
    public bool HasRemovedFiles { get; init; }
    public IReadOnlyList<ResourceKey> ResourceKeys => Package?.ResourceKeys ?? [];
}

public sealed record ConflictTechnicalCell(string FileName, string Version, string Evidence, ConflictTechnicalTableState? Table = null)
{
    public bool IsType { get; init; }
    public bool IsHeader { get; init; }
    public bool IsRelated { get; init; }
    public bool IsIdenticalVersion { get; init; }
    public bool IsFile => !IsType && !IsRelated;
    public IReadOnlyList<ConflictGroupLink> RelatedGroups { get; init; } = [];
}
public sealed record ConflictTechnicalEntry(string Identifier, string TypeName, IReadOnlyList<ConflictTechnicalCell> Cells)
{
    public string Conclusion { get; init; } = "";
    public string TypeLabel => Conclusion.Length > 0 ? TypeName + " · " + Conclusion : TypeName;
    public string? ShortTypeName { get; init; }
    public string VisibleTypeLabel => ShortTypeName ?? TypeLabel;
    public string? TypeTooltip { get; init; }
    public bool HasDifferentVersions { get; init; }
    public bool HasIdenticalVersions { get; init; }
    public IReadOnlyList<ConflictGroupLink> RelatedGroups { get; init; } = [];
    public string TableIdentifier => Identifier.Count(character => character == ':') == 2
        ? Identifier.Insert(Identifier.LastIndexOf(':') + 1, "\n") : Identifier;
    public string CopyText => Identifier + "\t" + TypeLabel + "\n\n" + string.Join("\n\n", Cells.Select(cell =>
        cell.FileName + "\t" + cell.Version + "\t" + cell.Evidence));
}

public sealed class ConflictTechnicalTableState(int fileCount, bool hasRelatedGroups) : ObservableObject
{
    public const double ColumnWidth = 96;
    public const double TypeWidth = 80;
    public const double RelatedWidth = 224;
    private double horizontalOffset;
    private double viewportWidth;
    private double headerHeight = 64;

    public ConflictResultRow? HeaderRow { get; set; }
    public bool HasRelatedGroups { get; } = hasRelatedGroups;
    public double HeaderHeight { get => headerHeight; set => SetProperty(ref headerHeight, value); }

    public double HorizontalOffset
    {
        get => horizontalOffset;
        set => SetProperty(ref horizontalOffset, value);
    }

    public double ViewportWidth
    {
        get => viewportWidth;
        set
        {
            if (!SetProperty(ref viewportWidth, value)) return;
            OnPropertyChanged(nameof(ScrollableWidth));
            OnPropertyChanged(nameof(CellWidth));
            OnPropertyChanged(nameof(ContentWidth));
        }
    }

    public double CellWidth => Math.Max(ColumnWidth, (ViewportWidth - TypeWidth - (HasRelatedGroups ? RelatedWidth : 0)) / fileCount);
    public double ContentWidth => Math.Max(ViewportWidth, TypeWidth + fileCount * ColumnWidth + (HasRelatedGroups ? RelatedWidth : 0));
    public double ScrollableWidth => Math.Max(0, TypeWidth + fileCount * ColumnWidth + (HasRelatedGroups ? RelatedWidth : 0) - ViewportWidth);
}

public sealed record ConflictGroupLink(string Key, int GroupIndex)
{
    public string TechnicalLabel => string.Format(UiText.Conflict_GroupNumber, GroupIndex);
    public string Label => string.Format(UiText.Conflict_ViewGroup, GroupIndex);
    public string CopyLabel => string.Format(UiText.Conflict_GoToGroup, GroupIndex);
}

public sealed record ConflictRelationship(string Label, string Detail, ConflictGroupLink Link,
    bool ContainsMain = false, bool ContainedByMain = false)
{
    public bool IsContainment => ContainsMain || ContainedByMain;
    public string AccessibleLabel => ContainsMain ? UiText.Conflict_ContainsMainFile : ContainedByMain ? UiText.Conflict_ContainedByMainFile : Label;
}

public sealed record ConflictRelationshipRow(ConflictFile File, ConflictPairPriority Priority,
    IReadOnlyList<ConflictRelationship> Relationships, IReadOnlyList<ConflictFile> Copies,
    ConflictGroupLink? DuplicateLink)
{
    public IReadOnlyList<ConflictRelationship> Annotations => Relationships.GroupBy(item => (item.Label, item.ContainsMain, item.ContainedByMain))
        .Select(group => group.First() with { Detail = string.Join("\n", group.Select(item => item.Detail).Where(detail => detail.Length > 0).Distinct()) }).ToArray();
    public string CopiesLabel => string.Format(UiText.Conflict_OtherCopies, Copies.Count);
    public bool HasCopies => Copies.Count > 0;
}

public sealed class ConflictRelationshipsViewModel(ConflictFile file, int cardCount, bool hasContainment,
    IReadOnlyList<ConflictRelationshipRow> related, IReadOnlyList<ConflictFile> copies, ConflictGroupLink? duplicateLink)
    : ObservableObject
{
    public ConflictFile File { get; } = file;
    public int CardCount { get; } = cardCount;
    public string Footer => string.Format(UiText.Conflict_AppearsInCards, CardCount);
    public bool HasContainment { get; } = hasContainment;
    public IReadOnlyList<ConflictRelationshipRow> Related { get; } = related;
    public IReadOnlyList<ConflictFile> Copies { get; } = copies;
    public bool HasCopies => Copies.Count > 0;
    public string CopiesLabel => string.Format(UiText.Conflict_IdenticalCopies, Copies.Count);
    public ConflictGroupLink? DuplicateLink { get; } = duplicateLink;
}
