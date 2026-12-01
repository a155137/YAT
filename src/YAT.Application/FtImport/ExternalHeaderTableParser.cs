using System.Text;

namespace YAT.Application.FtImport;

/// <summary>
/// Parses 2-row external header mapping tables (Row 1 = New Header, Row 2 = Original Header)
/// from explicit CSV or Excel TSV clipboard text without modifying general paste or datalog parsers.
/// </summary>
public sealed class ExternalHeaderTableParser
{
    public const int DefaultMaxInputChars = 4 * 1024 * 1024; // 4M chars (~8 MB UTF-16) cap to prevent OOM on misselected datalog files.
    private const char Utf8BomChar = '\uFEFF';

    private readonly int _maxInputChars;

    public ExternalHeaderTableParser(int maxInputChars = DefaultMaxInputChars)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxInputChars, 1);
        _maxInputChars = maxInputChars;
    }

    public ExternalHeaderParseResult ParseCsv(string text, string? sourceLabel = null) =>
        Parse(text, ExternalHeaderInputFormat.Csv, sourceLabel);

    public ExternalHeaderParseResult ParseTsv(string text, string? sourceLabel = null) =>
        Parse(text, ExternalHeaderInputFormat.Tsv, sourceLabel);

    public ExternalHeaderParseResult ParseCsv(Stream stream, string? sourceLabel = null)
    {
        ArgumentNullException.ThrowIfNull(stream);

        try
        {
            using var reader = new StreamReader(
                stream,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                detectEncodingFromByteOrderMarks: true,
                bufferSize: 16_384,
                leaveOpen: true);

            if (!TryReadBoundedText(reader, _maxInputChars, out var text))
            {
                return Failure(
                    "InputTooLarge",
                    $"External header input exceeded the maximum allowed size of {_maxInputChars:N0} characters.");
            }

            return Parse(text, ExternalHeaderInputFormat.Csv, sourceLabel);
        }
        catch (DecoderFallbackException ex)
        {
            return Failure(
                "InvalidEncoding",
                $"External header file contains invalid UTF-8 bytes: {ex.Message}");
        }
    }

    public ExternalHeaderParseResult Parse(
        string text,
        ExternalHeaderInputFormat format,
        string? sourceLabel = null)
    {
        if (text is null)
        {
            return Failure("EmptyInput", "External header input must not be null.");
        }

        if (text.Length > _maxInputChars)
        {
            return Failure(
                "InputTooLarge",
                $"External header input exceeded the maximum allowed size of {_maxInputChars:N0} characters.");
        }

        var content = text.Length > 0 && text[0] == Utf8BomChar
            ? text[1..]
            : text;

        if (string.IsNullOrWhiteSpace(content))
        {
            return Failure("EmptyInput", "External header input is empty. Expected 2 rows: Row 1 (New Header) and Row 2 (Original Header).");
        }

        var delimiter = format == ExternalHeaderInputFormat.Csv ? ',' : '\t';
        if (!TryParseRecords(content, delimiter, format, out var records, out var parseError))
        {
            return new ExternalHeaderParseResult(false, null, [parseError!]);
        }

        if (records.Count != 2)
        {
            return Failure(
                "InvalidRecordCount",
                $"External header input must contain exactly 2 rows (Row 1: New Header, Row 2: Original Header), but found {records.Count} row(s).");
        }

        var newRow = records[0];
        var originalRow = records[1];

        if (newRow.Count != originalRow.Count)
        {
            return Failure(
                "UnequalFieldCount",
                $"Row 1 (New Header) has {newRow.Count} field(s), but Row 2 (Original Header) has {originalRow.Count} field(s). Both rows must have the same number of fields.",
                rowNumber: 2);
        }

        var entries = new List<ExternalHeaderMappingEntry>(originalRow.Count);
        var seenOriginals = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < originalRow.Count; i++)
        {
            var originalRaw = originalRow[i];
            var newTrimmed = newRow[i].Trim();

            if (originalRaw.Length == 0 && newTrimmed.Length == 0)
            {
                // Empty pair (e.g. internal/trailing alignment filler) is safely ignored.
                continue;
            }

            if (string.IsNullOrWhiteSpace(originalRaw))
            {
                return Failure(
                    "EmptyOriginalHeader",
                    $"Column {i + 1} has an empty or whitespace-only Original Header with New Header '{newTrimmed}'.",
                    rowNumber: 2,
                    columnIndex: i);
            }

            if (ContainsControlChars(newTrimmed))
            {
                return Failure(
                    "InvalidNewHeader",
                    $"Column {i + 1} New Header for '{originalRaw}' contains unsupported control characters.",
                    rowNumber: 1,
                    columnIndex: i);
            }

            if (!seenOriginals.Add(originalRaw))
            {
                return Failure(
                    "DuplicateOriginalHeader",
                    $"Duplicate Original Header '{originalRaw}' at column {i + 1}. Original Header entries must be unique.",
                    rowNumber: 2,
                    columnIndex: i);
            }

            entries.Add(new ExternalHeaderMappingEntry(i, originalRaw, newTrimmed));
        }

        var spec = new ExternalHeaderMappingSpec(
            format,
            sourceLabel,
            Array.AsReadOnly(entries.ToArray()),
            originalRow.Count);

        return new ExternalHeaderParseResult(true, spec, Array.AsReadOnly(Array.Empty<ExternalHeaderParseDiagnostic>()));
    }

    private static bool TryParseRecords(
        string content,
        char delimiter,
        ExternalHeaderInputFormat format,
        out List<List<string>> records,
        out ExternalHeaderParseDiagnostic? error)
    {
        records = [];
        error = null;

        var currentRecord = new List<string>();
        var field = new StringBuilder();
        var index = 0;
        var length = content.Length;
        var rowNumber = 1;
        var atFieldStart = true;
        var inQuotes = false;

        while (index < length)
        {
            var ch = content[index];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (index + 1 < length && content[index + 1] == '"')
                    {
                        field.Append('"');
                        index += 2;
                        continue;
                    }

                    inQuotes = false;
                    index++;

                    // After a closing quote, only delimiter, line ending, or EOF is valid.
                    if (index < length)
                    {
                        var next = content[index];
                        if (next != delimiter && next != '\r' && next != '\n')
                        {
                            error = new ExternalHeaderParseDiagnostic(
                                true,
                                "MalformedQuotedField",
                                $"Row {rowNumber}, column {currentRecord.Count + 1}: unexpected character '{next}' after closing quote in {format} input.",
                                rowNumber,
                                currentRecord.Count);
                            return false;
                        }
                    }

                    continue;
                }

                field.Append(ch);
                if (ch == '\r')
                {
                    if (index + 1 < length && content[index + 1] == '\n')
                    {
                        field.Append('\n');
                        index += 2;
                        continue;
                    }
                }

                index++;
                continue;
            }

            if (atFieldStart && ch == '"')
            {
                inQuotes = true;
                atFieldStart = false;
                index++;
                continue;
            }

            if (ch == '"')
            {
                error = new ExternalHeaderParseDiagnostic(
                    true,
                    "MalformedQuotedField",
                    $"Row {rowNumber}, column {currentRecord.Count + 1}: unexpected quote character inside an unquoted {format} field.",
                    rowNumber,
                    currentRecord.Count);
                return false;
            }

            if (ch == delimiter)
            {
                currentRecord.Add(field.ToString());
                field.Clear();
                atFieldStart = true;
                index++;
                continue;
            }

            if (ch == '\r' || ch == '\n')
            {
                currentRecord.Add(field.ToString());
                field.Clear();
                records.Add(currentRecord);
                currentRecord = [];
                atFieldStart = true;
                rowNumber++;

                if (ch == '\r' && index + 1 < length && content[index + 1] == '\n')
                {
                    index += 2;
                }
                else
                {
                    index++;
                }

                // Ignore a single normal terminating newline at EOF.
                if (index == length)
                {
                    return true;
                }

                continue;
            }

            field.Append(ch);
            atFieldStart = false;
            index++;
        }

        if (inQuotes)
        {
            error = new ExternalHeaderParseDiagnostic(
                true,
                "UnterminatedQuotedField",
                $"Row {rowNumber}, column {currentRecord.Count + 1}: unterminated quoted field in {format} input.",
                rowNumber,
                currentRecord.Count);
            return false;
        }

        currentRecord.Add(field.ToString());
        records.Add(currentRecord);
        return true;
    }

    private static bool TryReadBoundedText(TextReader reader, int maxChars, out string text)
    {
        var sb = new StringBuilder();
        var buffer = new char[16_384];
        while (true)
        {
            var remaining = maxChars - sb.Length + 1;
            var toRead = Math.Min(buffer.Length, remaining);
            var read = reader.Read(buffer, 0, toRead);
            if (read == 0)
            {
                text = sb.ToString();
                return true;
            }

            if (sb.Length + read > maxChars)
            {
                text = string.Empty;
                return false;
            }

            sb.Append(buffer, 0, read);
        }
    }

    private static bool ContainsControlChars(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsControl(value[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static ExternalHeaderParseResult Failure(
        string code,
        string message,
        int? rowNumber = null,
        int? columnIndex = null) =>
        new(
            false,
            null,
            [new ExternalHeaderParseDiagnostic(true, code, message, rowNumber, columnIndex)]);
}
