using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ExamOps.Infra.Import;

/// <summary>纯文本快导结果：Rows 已通过 XlsxImportRules 逐行校验，Errors 为逐块/逐行错误提示。</summary>
public sealed record TextQuestionParseResult(
    bool IsSuccess,
    IReadOnlyList<QuestionImportParsedRow> Rows,
    IReadOnlyList<string> Errors);

/// <summary>
/// 把自然粘贴的纯文本题目解析为与 XlsxImportRules/XlsxQuestionParser 完全一致的题目行，
/// 并生成工作表名为“题目”、14 列表头严格匹配模板的合规 OOXML 工作簿。
/// </summary>
public static class TextQuestionParser
{
    private static readonly XNamespace SpreadsheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace OfficeRelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentNs = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly Regex QuestionNumber = new(@"^\s*\d+\s*[.、．)）]", RegexOptions.Compiled);
    private static readonly Regex TypeTag = new(@"^\[(?<type>单选|多选|判断|单选题|多选题|判断题)\]\s*", RegexOptions.Compiled);
    private static readonly Regex FieldLine = new(@"^(?<key>题型|答案|正确答案|分值|难度|标签|解析|编码|题目编码)\s*[:：]\s*(?<value>.*)$", RegexOptions.Compiled);
    private static readonly Regex OptionLine = new(@"^(?<label>[A-Fa-f])\s*[.、:：]\s*(?<text>.*)$", RegexOptions.Compiled);

    public static TextQuestionParseResult Parse(string rawText)
    {
        var blocks = SplitBlocks(rawText);
        if (blocks.Count == 0)
            return new TextQuestionParseResult(false, [], ["未解析到任何题目，请检查粘贴内容。"]);

        var rows = new List<QuestionImportParsedRow>();
        var errors = new List<string>();
        for (var index = 0; index < blocks.Count; index++)
        {
            var blockNo = index + 1;
            var parsed = ParseBlock(blocks[index], blockNo);
            rows.Add(parsed.Row);
            if (parsed.Row.Errors.Count > 0)
                errors.Add($"第 {blockNo} 块：{string.Join("；", parsed.Row.Errors)}");
            errors.AddRange(parsed.BlockErrors.Select(error => $"第 {blockNo} 块：{error}"));
        }
        return new TextQuestionParseResult(true, rows, errors);
    }

    public static MemoryStream BuildXlsxFromParsedRows(IReadOnlyList<QuestionImportParsedRow> rows)
    {
        var sheetData = new XElement(SpreadsheetNs + "sheetData");
        sheetData.Add(RowElement(1, XlsxImportRules.HeaderNames.Select((header, index) =>
            TextCell($"{ColumnName(index + 1)}1", header))));
        for (var index = 0; index < rows.Count; index++)
        {
            var rowNo = index + 2;
            var cells = ToCells(rows[index]);
            sheetData.Add(RowElement(rowNo, cells.Select((value, column) => string.IsNullOrEmpty(value)
                ? null : TextCell($"{ColumnName(column + 1)}{rowNo}", value)).Where(cell => cell is not null).Select(cell => cell!)));
        }

        var worksheet = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(SpreadsheetNs + "worksheet", sheetData));
        var workbook = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(SpreadsheetNs + "workbook",
                new XAttribute(XNamespace.Xmlns + "r", OfficeRelNs.NamespaceName),
                new XElement(SpreadsheetNs + "sheets",
                    new XElement(SpreadsheetNs + "sheet",
                        new XAttribute("name", "题目"), new XAttribute("sheetId", 1),
                        new XAttribute(OfficeRelNs + "id", "rId1")))));
        var workbookRels = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(PackageRelNs + "Relationships",
                new XElement(PackageRelNs + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", OfficeRelNs.NamespaceName + "/worksheet"),
                    new XAttribute("Target", "worksheets/sheet1.xml"))));
        var packageRels = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(PackageRelNs + "Relationships",
                new XElement(PackageRelNs + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", OfficeRelNs.NamespaceName + "/officeDocument"),
                    new XAttribute("Target", "xl/workbook.xml"))));
        var contentTypes = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(ContentNs + "Types",
                new XElement(ContentNs + "Default", new XAttribute("Extension", "rels"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(ContentNs + "Default", new XAttribute("Extension", "xml"),
                    new XAttribute("ContentType", "application/xml")),
                new XElement(ContentNs + "Override", new XAttribute("PartName", "/xl/workbook.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                new XElement(ContentNs + "Override", new XAttribute("PartName", "/xl/worksheets/sheet1.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))));

        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, "[Content_Types].xml", contentTypes);
            Write(archive, "_rels/.rels", packageRels);
            Write(archive, "xl/workbook.xml", workbook);
            Write(archive, "xl/_rels/workbook.xml.rels", workbookRels);
            Write(archive, "xl/worksheets/sheet1.xml", worksheet);
        }
        stream.Position = 0;
        return stream;
    }

    private static List<List<string>> SplitBlocks(string? rawText)
    {
        var blocks = new List<List<string>>();
        List<string>? current = null;
        foreach (var rawLine in (rawText ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
            {
                if (current is { Count: > 0 }) { blocks.Add(current); current = null; }
                continue;
            }
            if (QuestionNumber.IsMatch(line.TrimStart()) && current is { Count: > 0 })
            {
                blocks.Add(current);
                current = null;
            }
            current ??= [];
            current.Add(line);
        }
        if (current is { Count: > 0 }) blocks.Add(current);
        return blocks;
    }

    private static (QuestionImportParsedRow Row, IReadOnlyList<string> BlockErrors) ParseBlock(List<string> lines, int blockNo)
    {
        var stemParts = new List<string>();
        var options = new Dictionary<char, string>();
        string? type = null, answer = null, score = null, difficulty = null, tags = null, analysis = null, code = null;
        var blockErrors = new List<string>();

        foreach (var rawLine in lines)
        {
            var content = QuestionNumber.Replace(rawLine.Trim(), "").TrimStart();
            var typeMatch = TypeTag.Match(content);
            if (typeMatch.Success)
            {
                type = NormalizeType(typeMatch.Groups["type"].Value);
                content = content[typeMatch.Length..].Trim();
            }
            var field = FieldLine.Match(content);
            if (field.Success)
            {
                var value = field.Groups["value"].Value.Trim();
                switch (field.Groups["key"].Value)
                {
                    case "题型": type = NormalizeType(value); break;
                    case "答案":
                    case "正确答案": answer = value; break;
                    case "分值": score = value; break;
                    case "难度": difficulty = value; break;
                    case "标签": tags = value; break;
                    case "解析": analysis = value; break;
                    case "编码":
                    case "题目编码": code = value; break;
                }
                continue;
            }
            var option = OptionLine.Match(content);
            if (option.Success)
            {
                var label = char.ToUpperInvariant(option.Groups["label"].Value[0]);
                if (!options.TryAdd(label, option.Groups["text"].Value.Trim()))
                    blockErrors.Add($"选项 {label} 重复，已保留首条。");
                continue;
            }
            if (content.Length > 0) stemParts.Add(content);
        }

        var normalizedAnswer = NormalizeAnswer(answer, options.Count, type);
        var displayType = type ?? InferType(normalizedAnswer, options.Count);
        var cells = new string[XlsxImportRules.HeaderNames.Length];
        Array.Fill(cells, "");
        cells[0] = string.IsNullOrWhiteSpace(code) ? $"TXT-{blockNo:000}" : code.Trim();
        cells[1] = displayType;
        cells[2] = string.Join(" ", stemParts).Trim();
        foreach (var option in options)
        {
            var column = option.Key - 'A';
            if (column is >= 0 and < 6) cells[3 + column] = option.Value;
        }
        cells[9] = BuildAnswerCell(displayType, normalizedAnswer);
        cells[10] = string.IsNullOrWhiteSpace(score) ? "5" : score.Trim();
        cells[11] = string.IsNullOrWhiteSpace(difficulty) ? "中" : difficulty.Trim();
        cells[12] = tags ?? "";
        cells[13] = analysis ?? "";

        if (cells[2].Length == 0) blockErrors.Add("缺少题干文本。");
        var row = XlsxImportRules.ValidateRow(blockNo + 1, cells);
        return (row, blockErrors);
    }

    private static string NormalizeType(string raw) => raw.Trim() switch
    {
        "单选" or "单选题" => "单选",
        "多选" or "多选题" => "多选",
        "判断" or "判断题" => "判断",
        _ => raw.Trim()
    };

    private static string InferType(string answer, int optionCount)
    {
        if (answer is "正确" or "错误") return "判断";
        var letters = answer.Where(char.IsAsciiLetterUpper).ToArray();
        if (letters.Length > 1) return "多选";
        return optionCount > 1 && answer.Length > 1 ? "多选" : "单选";
    }

    private static string NormalizeAnswer(string? raw, int optionCount, string? explicitType)
    {
        var value = (raw ?? string.Empty).Trim();
        var judgment = explicitType == "判断" || optionCount == 0;
        return value.ToLowerInvariant() switch
        {
            "对" or "正确" or "true" or "√" or "是" => "正确",
            "错" or "错误" or "false" or "×" or "否" => "错误",
            "t" when judgment => "正确",
            "f" when judgment => "错误",
            _ => new string(value.Where(char.IsAsciiLetter).Select(char.ToUpperInvariant).ToArray())
        };
    }

    private static string BuildAnswerCell(string type, string answer) => type switch
    {
        "判断" => answer,
        "多选" => string.Join(",", answer.Where(char.IsAsciiLetterUpper).Distinct().OrderBy(c => c)),
        _ => answer.ToUpperInvariant()
    };

    private static string[] ToCells(QuestionImportParsedRow row)
    {
        var cells = new string[XlsxImportRules.HeaderNames.Length];
        Array.Fill(cells, "");
        cells[0] = row.ExternalCode ?? "";
        cells[1] = row.Type switch
        {
            "SingleChoice" => "单选", "MultipleChoice" => "多选", "TrueFalse" => "判断", _ => ""
        };
        cells[2] = row.Stem;
        foreach (var option in row.Options)
        {
            var column = option.Label.Length == 1 && option.Label[0] is >= 'A' and <= 'F' ? option.Label[0] - 'A' : -1;
            if (column >= 0) cells[3 + column] = option.Text;
        }
        cells[9] = row.Type == "TrueFalse"
            ? (row.TrueFalseAnswer ? "正确" : "错误")
            : row.Type == "SingleChoice" ? row.AnswerValue ?? "" : string.Join(",", row.AnswerValues);
        cells[10] = row.DefaultScore.ToString("0.##", CultureInfo.InvariantCulture);
        cells[11] = row.Difficulty switch
        {
            "Easy" => "易", "Hard" => "难", _ => "中"
        };
        cells[12] = string.Join(",", row.TagNames);
        cells[13] = row.Analysis ?? "";
        return cells;
    }

    private static XElement RowElement(int rowNo, IEnumerable<XElement> cells)
        => new(SpreadsheetNs + "row", new XAttribute("r", rowNo), cells);

    private static XElement TextCell(string reference, string value)
        => new(SpreadsheetNs + "c", new XAttribute("r", reference), new XAttribute("t", "inlineStr"),
            new XElement(SpreadsheetNs + "is",
                new XElement(SpreadsheetNs + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value)));

    private static void Write(ZipArchive archive, string path, XDocument document)
    {
        using var entryStream = archive.CreateEntry(path).Open();
        var bytes = new UTF8Encoding(false).GetBytes(document.ToString());
        entryStream.Write(bytes);
    }

    private static string ColumnName(int index)
    {
        var name = "";
        while (index > 0)
        {
            index--;
            name = (char)('A' + index % 26) + name;
            index /= 26;
        }
        return name;
    }
}
