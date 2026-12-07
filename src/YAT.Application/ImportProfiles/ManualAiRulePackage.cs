using YAT.Application.FtImport;

namespace YAT.Application.ImportProfiles;

// Independent, versioned filename-only exchange contract for external AI-assisted rule authoring (FT-E03D).
// Contains only filename identification settings and optional validation examples—never unrelated ImportProfile settings.
public sealed record ManualAiRulePackage
{
    public const string ExpectedPackageType = "yat.manual_filename_rules";
    public const int CurrentPackageVersion = 1;

    public required string PackageType { get; init; }

    public required int PackageVersion { get; init; }

    public required IReadOnlyList<string> AcceptedExtensions { get; init; }

    public required IReadOnlyList<ManualFilenameRule> ManualRules { get; init; }

    public IReadOnlyList<FilenameStageMapping>? RetestStageMappings { get; init; }

    public IReadOnlyList<BatchFilenameValidationItem>? Examples { get; init; }

    public FilenameRuleSet ToFilenameRuleSet(FilenameRuleSet? existingRules = null) => new()
    {
        AcceptedExtensions = Array.AsReadOnly(AcceptedExtensions.ToArray()),
        Mode = FilenameRuleMode.ManualRegex,
        SegmentDelimiters = existingRules?.SegmentDelimiters ?? ['.', '_'],
        LotId = existingRules?.LotId ?? new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 0 },
        TestStage = existingRules?.TestStage ?? new FilenameFieldRule { Kind = FilenameFieldKind.WholeSegment, SegmentIndex = 1 },
        Retest = existingRules?.Retest ?? new FilenameRetestRule(),
        FilePart = existingRules?.FilePart,
        AdvancedRegexPattern = existingRules?.AdvancedRegexPattern,
        RetestStageMappings = RetestStageMappings is null
            ? null
            : Array.AsReadOnly(RetestStageMappings.Select(m => m is null ? null! : m with { }).ToArray()),
        ManualRules = Array.AsReadOnly(ManualRules.Select(r => r is null ? null! : r with { }).ToArray())
    };

    public ImportProfile ToValidationProfile(ImportProfile? baseProfile = null)
    {
        if (baseProfile is not null)
        {
            return baseProfile with
            {
                SchemaVersion = ImportProfile.SchemaVersionV3,
                FilenameRules = ToFilenameRuleSet(baseProfile.FilenameRules)
            };
        }

        return new ImportProfile
        {
            Id = Guid.NewGuid(),
            Name = "Manual AI Package Validation",
            SchemaVersion = ImportProfile.SchemaVersionV3,
            FilenameRules = ToFilenameRuleSet(),
            StructureRules = new DatalogStructureRuleSet
            {
                Delimiter = ",",
                HeaderRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 1, ColumnIndex = 0 },
                DataStartRow = new RowIdentifier { Kind = RowMatchKind.FixedRowIndex, RowNumber = 2, ColumnIndex = 0 },
                BinColumn = new ColumnSelector { Kind = ColumnSelectorKind.Index, ColumnIndex = 1 },
                IgnoredColumns = []
            },
            BinRules = new BinRuleSet
            {
                GoodBins = ["1"],
                NonRetestFailBins = []
            },
            MissingValueRules = new MissingValueRuleSet
            {
                Policy = MissingValuePolicy.UseMissing,
                Markers = ["", "NA"]
            }
        };
    }
}
