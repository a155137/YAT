using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace YAT.Application.ImportProfiles;

public sealed record ManualAiRulePackageParseResult(
    bool IsSuccess,
    ManualAiRulePackage? Package,
    IReadOnlyList<string> Errors)
{
    public static ManualAiRulePackageParseResult Success(ManualAiRulePackage package) =>
        new(true, package, []);

    public static ManualAiRulePackageParseResult Failure(IReadOnlyList<string> errors) =>
        new(false, null, errors);
}

// Strict parser and validator for ManualAiRulePackage (FT-E03D).
// Accepts plain JSON or a single unambiguous fenced JSON block; rejects ambiguous, oversized, malformed,
// duplicate-key, unknown-field, invalid-enum, or rule-invalid packages without mutating any ImportProfile.
public sealed class ManualAiRulePackageParser
{
    public const int MaxRawInputLength = 131_072;
    public const int MaxExamplesCount = 200;
    public const int MaxExampleFileNameLength = 512;

    private static readonly TimeSpan FenceScanTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly Regex FencedBlockRegex = new(
        @"^[ \t]*```(?<lang>[^\r\n`]*)\r?\n(?<body>[\s\S]*?)\r?\n[ \t]*```[ \t]*(?=\r?$)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant,
        FenceScanTimeout);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new BatchFilenameValidationItemJsonConverter()
        }
    };

    private readonly ImportProfileValidator _profileValidator = new();

    public string Serialize(ManualAiRulePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return JsonSerializer.Serialize(package, SerializerOptions);
    }

    public ManualAiRulePackageParseResult Parse(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return ManualAiRulePackageParseResult.Failure(["Input is empty. Paste a valid AI Rule Package JSON or fenced JSON block."]);
        }

        if (rawInput.Length > MaxRawInputLength)
        {
            return ManualAiRulePackageParseResult.Failure([$"Input length ({rawInput.Length}) exceeds the maximum allowed limit of {MaxRawInputLength} characters."]);
        }

        if (!TryExtractJsonPayload(rawInput, out var jsonPayload, out var extractError))
        {
            return ManualAiRulePackageParseResult.Failure([extractError!]);
        }

        var utf8Bytes = Encoding.UTF8.GetBytes(jsonPayload!);
        if (TryDetectDuplicateJsonProperties(utf8Bytes, out var duplicateError))
        {
            return ManualAiRulePackageParseResult.Failure([duplicateError!]);
        }

        ManualAiRulePackage? package;
        try
        {
            package = JsonSerializer.Deserialize<ManualAiRulePackage>(utf8Bytes, SerializerOptions);
        }
        catch (JsonException ex)
        {
            return ManualAiRulePackageParseResult.Failure([$"Invalid AI Rule Package JSON: {ex.Message}"]);
        }

        if (package is null)
        {
            return ManualAiRulePackageParseResult.Failure(["AI Rule Package JSON deserialized to null."]);
        }

        var errors = ValidatePackage(package);
        return errors.Count == 0
            ? ManualAiRulePackageParseResult.Success(package)
            : ManualAiRulePackageParseResult.Failure(errors);
    }

    private List<string> ValidatePackage(ManualAiRulePackage package)
    {
        var errors = new List<string>();

        if (!string.Equals(package.PackageType, ManualAiRulePackage.ExpectedPackageType, StringComparison.Ordinal))
        {
            errors.Add($"Unsupported packageType '{package.PackageType}'. Expected '{ManualAiRulePackage.ExpectedPackageType}'.");
        }

        if (package.PackageVersion != ManualAiRulePackage.CurrentPackageVersion)
        {
            errors.Add($"Unsupported packageVersion {package.PackageVersion}. Supported version is {ManualAiRulePackage.CurrentPackageVersion}.");
        }

        if (package.Examples is not null)
        {
            if (package.Examples.Count > MaxExamplesCount)
            {
                errors.Add($"Examples count ({package.Examples.Count}) exceeds the maximum allowed limit of {MaxExamplesCount}.");
            }
            else
            {
                for (var i = 0; i < package.Examples.Count; i++)
                {
                    var ex = package.Examples[i];
                    if (ex is null)
                    {
                        errors.Add($"Examples[{i}] must not be null.");
                    }
                    else if (string.IsNullOrWhiteSpace(ex.FileName))
                    {
                        errors.Add($"Examples[{i}].FileName is required.");
                    }
                    else if (ex.FileName.Length > MaxExampleFileNameLength)
                    {
                        errors.Add($"Examples[{i}].FileName exceeds {MaxExampleFileNameLength} characters.");
                    }
                    else if (ex.ExpectedRetestRole is { } role && !Enum.IsDefined(role))
                    {
                        errors.Add($"Examples[{i}].ExpectedRetestRole is invalid.");
                    }
                }
            }
        }

        // Reuse ImportProfileValidator for AcceptedExtensions, ManualRules, and RetestStageMappings.
        if (package.AcceptedExtensions is null || package.ManualRules is null)
        {
            if (package.AcceptedExtensions is null)
            {
                errors.Add("acceptedExtensions is required.");
            }

            if (package.ManualRules is null)
            {
                errors.Add("manualRules is required.");
            }

            return errors;
        }

        var validationResult = _profileValidator.Validate(package.ToValidationProfile());
        if (!validationResult.IsValid)
        {
            foreach (var err in validationResult.Errors)
            {
                errors.Add($"{err.Field}: {err.Message}");
            }
        }

        return errors;
    }

    private static bool TryExtractJsonPayload(string rawInput, out string? jsonPayload, out string? error)
    {
        jsonPayload = null;
        error = null;

        MatchCollection matches;
        try
        {
            matches = FencedBlockRegex.Matches(rawInput);
        }
        catch (RegexMatchTimeoutException)
        {
            error = "Timed out while scanning input for fenced JSON blocks.";
            return false;
        }

        if (matches.Count > 1)
        {
            error = $"Found {matches.Count} fenced code blocks. Provide either plain JSON or a single fenced JSON block.";
            return false;
        }

        if (matches.Count == 1)
        {
            var lang = matches[0].Groups["lang"].Value.Trim();
            if (!string.IsNullOrEmpty(lang) && !string.Equals(lang, "json", StringComparison.OrdinalIgnoreCase))
            {
                error = $"Fenced code block language '{lang}' is not supported; expected 'json' or plain JSON.";
                return false;
            }

            jsonPayload = matches[0].Groups["body"].Value.Trim();
            if (string.IsNullOrEmpty(jsonPayload))
            {
                error = "The fenced JSON block is empty.";
                return false;
            }

            return true;
        }

        var trimmed = rawInput.Trim();
        if (!trimmed.StartsWith('{') || !trimmed.EndsWith('}'))
        {
            error = "Input must be a JSON object or contain a single ```json ... ``` fenced block.";
            return false;
        }

        jsonPayload = trimmed;
        return true;
    }

    private static bool TryDetectDuplicateJsonProperties(ReadOnlySpan<byte> utf8Bytes, out string? error)
    {
        error = null;
        var reader = new Utf8JsonReader(utf8Bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow
        });

        var objectKeysStack = new Stack<HashSet<string>>();
        try
        {
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        objectKeysStack.Push(new HashSet<string>(StringComparer.Ordinal));
                        break;

                    case JsonTokenType.EndObject:
                        if (objectKeysStack.Count > 0)
                        {
                            objectKeysStack.Pop();
                        }
                        break;

                    case JsonTokenType.PropertyName:
                        var name = reader.GetString() ?? string.Empty;
                        if (objectKeysStack.Count > 0 && !objectKeysStack.Peek().Add(name))
                        {
                            error = $"Duplicate JSON property '{name}' is not allowed.";
                            return true;
                        }
                        break;
                }
            }
        }
        catch (JsonException)
        {
            // Malformed JSON syntax will be reported cleanly by JsonSerializer.Deserialize.
            return false;
        }

        return false;
    }

    private sealed class BatchFilenameValidationItemJsonConverter : JsonConverter<BatchFilenameValidationItem>
    {
        public override BatchFilenameValidationItem? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return null;
            }

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new JsonException("Expected object for BatchFilenameValidationItem.");
            }

            string? fileName = null;
            string? expectedLotId = null;
            string? expectedTestStage = null;
            FtImport.FtTestRole? expectedRole = null;
            int? expectedRound = null;
            int? expectedPart = null;
            var checkRoundNull = false;
            var checkPartNull = false;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    if (fileName is null)
                    {
                        throw new JsonException("Missing required property 'fileName' on example item.");
                    }

                    return new BatchFilenameValidationItem(
                        fileName,
                        expectedLotId,
                        expectedTestStage,
                        expectedRole,
                        expectedRound,
                        expectedPart,
                        checkRoundNull,
                        checkPartNull);
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    throw new JsonException("Expected property name in BatchFilenameValidationItem.");
                }

                var propName = reader.GetString();
                reader.Read();

                switch (propName)
                {
                    case "fileName":
                        fileName = reader.TokenType == JsonTokenType.String ? reader.GetString() : throw new JsonException("'fileName' must be a string.");
                        break;
                    case "expectedLotId":
                        expectedLotId = reader.TokenType == JsonTokenType.Null ? null : reader.TokenType == JsonTokenType.String ? reader.GetString() : throw new JsonException("'expectedLotId' must be string or null.");
                        break;
                    case "expectedTestStage":
                        expectedTestStage = reader.TokenType == JsonTokenType.Null ? null : reader.TokenType == JsonTokenType.String ? reader.GetString() : throw new JsonException("'expectedTestStage' must be string or null.");
                        break;
                    case "expectedRetestRole":
                        expectedRole = reader.TokenType == JsonTokenType.Null ? null : JsonSerializer.Deserialize<FtImport.FtTestRole>(ref reader, CreateInnerEnumOptions());
                        break;
                    case "expectedRetestRound":
                        if (reader.TokenType == JsonTokenType.Null)
                        {
                            expectedRound = null;
                            checkRoundNull = true;
                        }
                        else if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var r))
                        {
                            expectedRound = r;
                        }
                        else
                        {
                            throw new JsonException("'expectedRetestRound' must be an integer or null.");
                        }
                        break;
                    case "expectedFilePart":
                        if (reader.TokenType == JsonTokenType.Null)
                        {
                            expectedPart = null;
                            checkPartNull = true;
                        }
                        else if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var p))
                        {
                            expectedPart = p;
                        }
                        else
                        {
                            throw new JsonException("'expectedFilePart' must be an integer or null.");
                        }
                        break;
                    default:
                        throw new JsonException($"Unknown property '{propName}' in example item.");
                }
            }

            throw new JsonException("Unexpected end of JSON in BatchFilenameValidationItem.");
        }

        public override void Write(Utf8JsonWriter writer, BatchFilenameValidationItem value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("fileName", value.FileName);
            if (value.ExpectedLotId is not null) writer.WriteString("expectedLotId", value.ExpectedLotId);
            if (value.ExpectedTestStage is not null) writer.WriteString("expectedTestStage", value.ExpectedTestStage);
            if (value.ExpectedRetestRole is { } role)
            {
                writer.WriteString("expectedRetestRole", role == FtImport.FtTestRole.Original ? "original" : "retest");
            }

            if (value.ExpectedRetestRound is { } round)
            {
                writer.WriteNumber("expectedRetestRound", round);
            }
            else if (value.CheckExpectedRetestRoundNull)
            {
                writer.WriteNull("expectedRetestRound");
            }

            if (value.ExpectedFilePart is { } part)
            {
                writer.WriteNumber("expectedFilePart", part);
            }
            else if (value.CheckExpectedFilePartNull)
            {
                writer.WriteNull("expectedFilePart");
            }

            writer.WriteEndObject();
        }

        private static JsonSerializerOptions CreateInnerEnumOptions() => new()
        {
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
        };
    }
}
