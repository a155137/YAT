using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using YAT.Application.Abstractions.Persistence;
using YAT.Application.Exceptions;
using YAT.Application.Export;
using YAT.Domain.Enums;

namespace YAT.app.Export;

public sealed class OpenXmlWorksheetExcelWriter : IExcelWorkbookWriter
{
    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string ContentTypesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string WorksheetRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet";
    private const string StylesRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles";
    private const string OfficeDocRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";

    private const int ProgressUpdateStride = 4_096;
    private const int FileBufferSize = 65_536;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly XmlWriterSettings XmlSettings = new()
    {
        Encoding = Utf8NoBom,
        Indent = false,
        CloseOutput = false,
        CheckCharacters = true
    };

    private readonly int _maxDataRowsPerSheet;

    public OpenXmlWorksheetExcelWriter()
        : this(ExcelLimits.MaxDataRowsPerSheet)
    {
    }

    internal OpenXmlWorksheetExcelWriter(int maxDataRowsPerSheet)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDataRowsPerSheet, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxDataRowsPerSheet, ExcelLimits.MaxDataRowsPerSheet);
        _maxDataRowsPerSheet = maxDataRowsPerSheet;
    }

    // Test-only hook for simulating package finalization failure before publication. Always null in production.
    internal Action? BeforeFinalizeHook { get; set; }

    public ExcelExportResult WriteWorkbook(
        string destinationPath,
        IWorksheetExportReadSession readSession,
        IProgress<ExcelExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(readSession);

        var fullPath = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("Destination directory could not be determined.", nameof(destinationPath));
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var totalDataRows = readSession.Worksheets.Sum(w => w.RowCount);
            var totalWorksheets = readSession.Worksheets.Count;
            var sheetNameAllocator = new ExcelSheetNameAllocator();
            var sheetInfos = new List<(string RelId, uint SheetId, string SheetName, string EntryPath)>();

            long exportedDataRows = 0;
            var generatedSheetCount = 0;
            uint nextSheetId = 1;

            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, FileBufferSize))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Utf8NoBom))
            {
                WriteRootRelationships(archive);
                WriteMinimalStylesheet(archive);

                for (var wsIndex = 0; wsIndex < totalWorksheets; wsIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var snapshot = readSession.Worksheets[wsIndex];
                    var wsName = snapshot.Worksheet.Name;
                    var columns = snapshot.Columns;
                    var columnRefs = BuildColumnLetters(columns.Count);

                    progress?.Report(new ExcelExportProgress(
                        exportedDataRows,
                        totalDataRows,
                        wsIndex,
                        totalWorksheets,
                        wsName));

                    if (snapshot.RowCount == 0 || columns.Count == 0)
                    {
                        var sheetNumber = nextSheetId++;
                        var sheetName = sheetNameAllocator.Allocate(wsName, partIndex: 1);
                        var entryPath = $"xl/worksheets/sheet{sheetNumber}.xml";
                        sheetInfos.Add(($"rId{sheetNumber}", sheetNumber, sheetName, entryPath));
                        generatedSheetCount++;

                        WriteEmptyOrHeaderOnlySheet(archive, entryPath, wsName, columns, columnRefs, cancellationToken);
                        continue;
                    }

                    using var cursor = readSession.OpenRowCursor(snapshot.Worksheet.Id, cancellationToken);
                    var partIndex = 1;
                    long rowsInCurrentSheet = 0;
                    Stream? entryStream = null;
                    XmlWriter? writer = null;

                    try
                    {
                        while (cursor.MoveNext())
                        {
                            if (rowsInCurrentSheet % ProgressUpdateStride == 0)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                            }

                            if (writer is null || rowsInCurrentSheet >= _maxDataRowsPerSheet)
                            {
                                if (writer is not null)
                                {
                                    CloseSheetStream(writer, entryStream!);
                                    writer = null;
                                    entryStream = null;
                                    partIndex++;
                                }

                                var sheetNumber = nextSheetId++;
                                var sheetName = sheetNameAllocator.Allocate(wsName, partIndex);
                                var entryPath = $"xl/worksheets/sheet{sheetNumber}.xml";
                                sheetInfos.Add(($"rId{sheetNumber}", sheetNumber, sheetName, entryPath));
                                generatedSheetCount++;

                                (entryStream, writer) = BeginSheetStream(archive, entryPath, wsName, columns, columnRefs, cancellationToken);
                                rowsInCurrentSheet = 0;
                            }

                            var excelRowNumber = (uint)(rowsInCurrentSheet + 2);
                            var dataRowNumber = cursor.CurrentRowIndex + 1;
                            WriteDataRow(writer, wsName, columns, columnRefs, cursor, excelRowNumber, dataRowNumber);

                            rowsInCurrentSheet++;
                            exportedDataRows++;

                            if (exportedDataRows % ProgressUpdateStride == 0)
                            {
                                progress?.Report(new ExcelExportProgress(
                                    exportedDataRows,
                                    totalDataRows,
                                    wsIndex,
                                    totalWorksheets,
                                    wsName));
                            }
                        }

                        if (writer is null)
                        {
                            var sheetNumber = nextSheetId++;
                            var sheetName = sheetNameAllocator.Allocate(wsName, partIndex: 1);
                            var entryPath = $"xl/worksheets/sheet{sheetNumber}.xml";
                            sheetInfos.Add(($"rId{sheetNumber}", sheetNumber, sheetName, entryPath));
                            generatedSheetCount++;
                            WriteEmptyOrHeaderOnlySheet(archive, entryPath, wsName, columns, columnRefs, cancellationToken);
                        }
                        else
                        {
                            CloseSheetStream(writer, entryStream!);
                            writer = null;
                            entryStream = null;
                        }
                    }
                    finally
                    {
                        writer?.Dispose();
                        entryStream?.Dispose();
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                WriteWorkbookXml(archive, sheetInfos);
                WriteWorkbookRelationships(archive, sheetInfos);
                WriteContentTypes(archive, sheetInfos);

                BeforeFinalizeHook?.Invoke();
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, fullPath, overwrite: true);

            progress?.Report(new ExcelExportProgress(
                exportedDataRows,
                totalDataRows,
                totalWorksheets,
                totalWorksheets,
                readSession.Worksheets[^1].Worksheet.Name));

            return new ExcelExportResult(fullPath, totalWorksheets, generatedSheetCount, exportedDataRows);
        }
        finally
        {
            TryDeleteTempFile(tempPath);
        }
    }

    private static void WriteRootRelationships(ZipArchive archive)
    {
        var entry = archive.CreateEntry("_rels/.rels", CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, XmlSettings);
        writer.WriteStartDocument(standalone: true);
        writer.WriteStartElement("Relationships", PkgRelNs);
        writer.WriteStartElement("Relationship", PkgRelNs);
        writer.WriteAttributeString("Id", "rId1");
        writer.WriteAttributeString("Type", OfficeDocRelType);
        writer.WriteAttributeString("Target", "xl/workbook.xml");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteMinimalStylesheet(ZipArchive archive)
    {
        var entry = archive.CreateEntry("xl/styles.xml", CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, XmlSettings);
        writer.WriteStartDocument(standalone: true);
        writer.WriteStartElement("styleSheet", MainNs);

        // fonts: 0 = regular Calibri 11, 1 = bold Calibri 11
        writer.WriteStartElement("fonts", MainNs);
        writer.WriteAttributeString("count", "2");
        writer.WriteStartElement("font", MainNs);
        writer.WriteStartElement("sz", MainNs);
        writer.WriteAttributeString("val", "11");
        writer.WriteEndElement();
        writer.WriteStartElement("name", MainNs);
        writer.WriteAttributeString("val", "Calibri");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("font", MainNs);
        writer.WriteElementString("b", MainNs, null);
        writer.WriteStartElement("sz", MainNs);
        writer.WriteAttributeString("val", "11");
        writer.WriteEndElement();
        writer.WriteStartElement("name", MainNs);
        writer.WriteAttributeString("val", "Calibri");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();

        // fills: 0 = none, 1 = gray125 (required by Excel)
        writer.WriteStartElement("fills", MainNs);
        writer.WriteAttributeString("count", "2");
        writer.WriteStartElement("fill", MainNs);
        writer.WriteStartElement("patternFill", MainNs);
        writer.WriteAttributeString("patternType", "none");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("fill", MainNs);
        writer.WriteStartElement("patternFill", MainNs);
        writer.WriteAttributeString("patternType", "gray125");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();

        // borders: 0 = empty
        writer.WriteStartElement("borders", MainNs);
        writer.WriteAttributeString("count", "1");
        writer.WriteStartElement("border", MainNs);
        writer.WriteElementString("left", MainNs, null);
        writer.WriteElementString("right", MainNs, null);
        writer.WriteElementString("top", MainNs, null);
        writer.WriteElementString("bottom", MainNs, null);
        writer.WriteElementString("diagonal", MainNs, null);
        writer.WriteEndElement();
        writer.WriteEndElement();

        // cellStyleXfs
        writer.WriteStartElement("cellStyleXfs", MainNs);
        writer.WriteAttributeString("count", "1");
        writer.WriteStartElement("xf", MainNs);
        writer.WriteAttributeString("numFmtId", "0");
        writer.WriteAttributeString("fontId", "0");
        writer.WriteAttributeString("fillId", "0");
        writer.WriteAttributeString("borderId", "0");
        writer.WriteEndElement();
        writer.WriteEndElement();

        // cellXfs: 0 = default, 1 = bold header
        writer.WriteStartElement("cellXfs", MainNs);
        writer.WriteAttributeString("count", "2");
        writer.WriteStartElement("xf", MainNs);
        writer.WriteAttributeString("numFmtId", "0");
        writer.WriteAttributeString("fontId", "0");
        writer.WriteAttributeString("fillId", "0");
        writer.WriteAttributeString("borderId", "0");
        writer.WriteAttributeString("xfId", "0");
        writer.WriteEndElement();
        writer.WriteStartElement("xf", MainNs);
        writer.WriteAttributeString("numFmtId", "0");
        writer.WriteAttributeString("fontId", "1");
        writer.WriteAttributeString("fillId", "0");
        writer.WriteAttributeString("borderId", "0");
        writer.WriteAttributeString("xfId", "0");
        writer.WriteAttributeString("applyFont", "1");
        writer.WriteEndElement();
        writer.WriteEndElement();

        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteWorkbookXml(
        ZipArchive archive,
        IReadOnlyList<(string RelId, uint SheetId, string SheetName, string EntryPath)> sheetInfos)
    {
        var entry = archive.CreateEntry("xl/workbook.xml", CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, XmlSettings);
        writer.WriteStartDocument(standalone: true);
        writer.WriteStartElement("workbook", MainNs);
        writer.WriteAttributeString("xmlns", "r", null, RelNs);
        writer.WriteStartElement("sheets", MainNs);
        foreach (var (relId, sheetId, sheetName, _) in sheetInfos)
        {
            writer.WriteStartElement("sheet", MainNs);
            writer.WriteAttributeString("name", sheetName);
            writer.WriteAttributeString("sheetId", sheetId.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("id", RelNs, relId);
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteWorkbookRelationships(
        ZipArchive archive,
        IReadOnlyList<(string RelId, uint SheetId, string SheetName, string EntryPath)> sheetInfos)
    {
        var entry = archive.CreateEntry("xl/_rels/workbook.xml.rels", CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, XmlSettings);
        writer.WriteStartDocument(standalone: true);
        writer.WriteStartElement("Relationships", PkgRelNs);

        foreach (var (relId, _, _, entryPath) in sheetInfos)
        {
            writer.WriteStartElement("Relationship", PkgRelNs);
            writer.WriteAttributeString("Id", relId);
            writer.WriteAttributeString("Type", WorksheetRelType);
            writer.WriteAttributeString("Target", entryPath["xl/".Length..]);
            writer.WriteEndElement();
        }

        writer.WriteStartElement("Relationship", PkgRelNs);
        writer.WriteAttributeString("Id", $"rIdStyles");
        writer.WriteAttributeString("Type", StylesRelType);
        writer.WriteAttributeString("Target", "styles.xml");
        writer.WriteEndElement();

        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteContentTypes(
        ZipArchive archive,
        IReadOnlyList<(string RelId, uint SheetId, string SheetName, string EntryPath)> sheetInfos)
    {
        var entry = archive.CreateEntry("[Content_Types].xml", CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, XmlSettings);
        writer.WriteStartDocument(standalone: true);
        writer.WriteStartElement("Types", ContentTypesNs);

        WriteDefaultContentType(writer, "rels", "application/vnd.openxmlformats-package.relationships+xml");
        WriteDefaultContentType(writer, "xml", "application/xml");
        WriteOverrideContentType(writer, "/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
        WriteOverrideContentType(writer, "/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");

        foreach (var (_, _, _, entryPath) in sheetInfos)
        {
            WriteOverrideContentType(writer, "/" + entryPath, "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
        }

        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteDefaultContentType(XmlWriter writer, string extension, string contentType)
    {
        writer.WriteStartElement("Default", ContentTypesNs);
        writer.WriteAttributeString("Extension", extension);
        writer.WriteAttributeString("ContentType", contentType);
        writer.WriteEndElement();
    }

    private static void WriteOverrideContentType(XmlWriter writer, string partName, string contentType)
    {
        writer.WriteStartElement("Override", ContentTypesNs);
        writer.WriteAttributeString("PartName", partName);
        writer.WriteAttributeString("ContentType", contentType);
        writer.WriteEndElement();
    }

    private static void WriteEmptyOrHeaderOnlySheet(
        ZipArchive archive,
        string entryPath,
        string worksheetName,
        IReadOnlyList<YAT.Domain.Entities.WorksheetColumn> columns,
        string[] columnRefs,
        CancellationToken cancellationToken)
    {
        var (stream, writer) = BeginSheetStream(archive, entryPath, worksheetName, columns, columnRefs, cancellationToken);
        CloseSheetStream(writer, stream);
    }

    private static (Stream Stream, XmlWriter Writer) BeginSheetStream(
        ZipArchive archive,
        string entryPath,
        string worksheetName,
        IReadOnlyList<YAT.Domain.Entities.WorksheetColumn> columns,
        string[] columnRefs,
        CancellationToken cancellationToken)
    {
        var entry = archive.CreateEntry(entryPath, CompressionLevel.Fastest);
        var stream = entry.Open();
        XmlWriter? writer = null;
        try
        {
            writer = XmlWriter.Create(stream, XmlSettings);
            writer.WriteStartDocument(standalone: true);
            writer.WriteStartElement("worksheet", MainNs);
            writer.WriteStartElement("sheetData", MainNs);

            if (columns.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.WriteStartElement("row", MainNs);
                writer.WriteAttributeString("r", "1");
                for (var c = 0; c < columns.Count; c++)
                {
                    var header = columns[c].Name;
                    ValidateText(header, worksheetName, rowNumberOneBased: 0, header);
                    WriteInlineStringCell(writer, columnRefs[c] + "1", header, styleAttr: "1");
                }

                writer.WriteEndElement();
            }

            return (stream, writer);
        }
        catch
        {
            writer?.Dispose();
            stream.Dispose();
            throw;
        }
    }

    private static void CloseSheetStream(XmlWriter writer, Stream stream)
    {
        writer.WriteEndElement(); // </sheetData>
        writer.WriteEndElement(); // </worksheet>
        writer.WriteEndDocument();
        writer.Dispose();
        stream.Dispose();
    }

    private static void WriteDataRow(
        XmlWriter writer,
        string worksheetName,
        IReadOnlyList<YAT.Domain.Entities.WorksheetColumn> columns,
        string[] columnRefs,
        IWorksheetExportRowCursor cursor,
        uint excelRowNumber,
        long dataRowNumber)
    {
        var rowSuffix = excelRowNumber.ToString(CultureInfo.InvariantCulture);
        writer.WriteStartElement("row", MainNs);
        writer.WriteAttributeString("r", rowSuffix);

        for (var c = 0; c < columns.Count; c++)
        {
            if (cursor.IsNull(c))
            {
                continue;
            }

            var cellRef = columnRefs[c] + rowSuffix;
            var col = columns[c];
            if (col.DataType == WorksheetDataType.Numeric)
            {
                var value = cursor.GetDouble(c);
                ValidateNumeric(value, worksheetName, dataRowNumber, col.Name);
                writer.WriteStartElement("c", MainNs);
                writer.WriteAttributeString("r", cellRef);
                writer.WriteAttributeString("t", "n");
                writer.WriteElementString("v", MainNs, value.ToString("R", CultureInfo.InvariantCulture));
                writer.WriteEndElement();
            }
            else
            {
                var text = cursor.GetString(c);
                ValidateText(text, worksheetName, dataRowNumber, col.Name);
                WriteInlineStringCell(writer, cellRef, text, styleAttr: null);
            }
        }

        writer.WriteEndElement();
    }

    private static void WriteInlineStringCell(
        XmlWriter writer,
        string cellRef,
        string text,
        string? styleAttr)
    {
        writer.WriteStartElement("c", MainNs);
        writer.WriteAttributeString("r", cellRef);
        if (styleAttr is not null)
        {
            writer.WriteAttributeString("s", styleAttr);
        }

        writer.WriteAttributeString("t", "inlineStr");
        writer.WriteStartElement("is", MainNs);
        writer.WriteStartElement("t", MainNs);
        writer.WriteAttributeString("xml", "space", null, "preserve");
        writer.WriteString(EncodeOoXmlEscapes(text));
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static string EncodeOoXmlEscapes(string text)
    {
        var first = text.IndexOf("_x", StringComparison.Ordinal);
        if (first < 0)
        {
            return text;
        }

        StringBuilder? sb = null;
        var lastCopied = 0;
        for (var i = first; i <= text.Length - 7; i++)
        {
            if (text[i] == '_'
                && text[i + 1] == 'x'
                && IsHexDigit(text[i + 2])
                && IsHexDigit(text[i + 3])
                && IsHexDigit(text[i + 4])
                && IsHexDigit(text[i + 5])
                && text[i + 6] == '_')
            {
                sb ??= new StringBuilder(text.Length + 16);
                sb.Append(text, lastCopied, i - lastCopied);
                sb.Append("_x005F_");
                lastCopied = i + 1;
            }
        }

        if (sb is null)
        {
            return text;
        }

        sb.Append(text, lastCopied, text.Length - lastCopied);
        return sb.ToString();
    }

    private static bool IsHexDigit(char c) =>
        (uint)(c - '0') <= 9u || (uint)(c - 'A') <= 5u || (uint)(c - 'a') <= 5u;

    private static void ValidateNumeric(double value, string worksheetName, long dataRowNumber, string columnName)
    {
        if (!double.IsFinite(value))
        {
            throw new ValidationException(
                $"Worksheet '{worksheetName}' row {dataRowNumber} column '{columnName}' contains non-finite numeric value '{value}'.");
        }

        if (double.IsSubnormal(value))
        {
            throw new ValidationException(
                $"Worksheet '{worksheetName}' row {dataRowNumber} column '{columnName}' contains subnormal numeric value {value.ToString("R", CultureInfo.InvariantCulture)} outside Excel's supported numeric range.");
        }

        if (Math.Abs(value) > ExcelLimits.MaxNumericMagnitude)
        {
            throw new ValidationException(
                $"Worksheet '{worksheetName}' row {dataRowNumber} column '{columnName}' contains numeric value {value.ToString("R", CultureInfo.InvariantCulture)} outside Excel's supported range.");
        }
    }

    private static void ValidateText(string text, string worksheetName, long rowNumberOneBased, string columnName)
    {
        if (text.Length > ExcelLimits.MaxCellTextLength)
        {
            throw new ValidationException(
                $"Worksheet '{worksheetName}' row {rowNumberOneBased} column '{columnName}' exceeds Excel's maximum cell text length of {ExcelLimits.MaxCellTextLength} characters.");
        }

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch < 0x20 && ch != '\t' && ch != '\n' && ch != '\r')
            {
                throw new ValidationException(
                    $"Worksheet '{worksheetName}' row {rowNumberOneBased} column '{columnName}' contains unsupported XML control character U+{(int)ch:X4}.");
            }

            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    throw new ValidationException(
                        $"Worksheet '{worksheetName}' row {rowNumberOneBased} column '{columnName}' contains an unpaired UTF-16 surrogate character.");
                }

                i++;
            }
            else if (char.IsLowSurrogate(ch))
            {
                throw new ValidationException(
                    $"Worksheet '{worksheetName}' row {rowNumberOneBased} column '{columnName}' contains an unpaired UTF-16 surrogate character.");
            }
        }
    }

    private static string[] BuildColumnLetters(int columnCount)
    {
        var refs = new string[columnCount];
        for (var i = 0; i < columnCount; i++)
        {
            refs[i] = ColumnLetters(i);
        }

        return refs;
    }

    private static string ColumnLetters(int zeroBasedIndex)
    {
        Span<char> buffer = stackalloc char[4];
        var pos = buffer.Length;
        var n = zeroBasedIndex + 1;
        while (n > 0)
        {
            n--;
            buffer[--pos] = (char)('A' + (n % 26));
            n /= 26;
        }

        return new string(buffer[pos..]);
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
