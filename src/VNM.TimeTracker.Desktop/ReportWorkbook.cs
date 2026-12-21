using VNM.TimeTracker.Domain;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using VNM.TimeTracker.Application;

namespace VNM.TimeTracker.Desktop;

/// <summary>Two-sheet Open XML workbook. User input is always an inline string, never a formula.</summary>
public static class ReportWorkbook
{
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(
            System.Text.Unicode.UnicodeRanges.BasicLatin, System.Text.Unicode.UnicodeRanges.Cyrillic)
    };
    private const int MaxBodyRows = 1_048_576 - 4;

    public static string FileName(bool isDemo) =>
        $"{(isDemo ? "ДЕМО_" : "")}ВНМ_Трудозатраты_{DateTime.Now:yyyy-MM-dd_HH-mm}";

    public static void Save(UserRole role, string path, IReadOnlyList<OrderReport> orders, string caption, bool isDemo,
        Action<Action>? authorizeCommit = null)
    {
        Access.Demand(role, Operation.Export);
        var format = Path.GetExtension(path).ToLowerInvariant();
        if (format is not (".xlsx" or ".json" or ".xml")) throw new InvalidDataException("Неизвестный формат.");
        string prefix = isDemo ? "ДЕМО · учебные данные   /   " : "";
        long rowCount = format == ".xlsx" ? orders.Sum(o => (long)o.Rows.Count) : 0;
        if (format == ".xlsx" && (orders.Count > MaxBodyRows || rowCount > MaxBodyRows))
            throw new InvalidDataException("Слишком много строк для Excel. Сократите период или число заказов.");

        // Finish the archive before replacing any existing report.
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetRandomFileName());
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            if (format == ".json")
                System.Text.Json.JsonSerializer.Serialize(file, new
                {
                    isDemo, filter = caption, totalHours = orders.Sum(o => o.TotalHours), orders
                }, JsonOptions);
            else if (format == ".xml")
                WriteXml(file, orders, caption, isDemo);
            else using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                decimal totalHours = orders.Sum(o => o.TotalHours);
                WritePackage(zip);
                WriteSheet(zip, 1, prefix + "ВНМ   /   Трудозатраты по заказам", caption,
                    [25, 24, 46, 18, 14, 21],
                    ["№ заказа", "Обозначение", "Название", "Статус", "Работ", "Часы"],
                    orders.Select(o => new object?[] { o.Order.Number, o.Order.Designation, o.Order.Name,
                        o.Order.IsCompleted ? "Закрыт" : "Открыт", o.Rows.Count, o.TotalHours }),
                    ["Итого по выгрузке", null, null, null, rowCount, totalHours]);

                WriteSheet(zip, 2, prefix + "ВНМ   /   Завершённые работы", caption,
                    [23, 31, 42, 33, 25, 24, 17, 17, 21],
                    ["№ заказа", "Заказ", "Работа", "Исполнитель", "Подразделение", "Тип работы",
                        "Начало", "Окончание", "Часы"],
                    orders.SelectMany(o => o.Rows.Select(r => new object?[] { o.Order.Number, o.Order.Name,
                        r.Work.Name, r.EmployeeName, r.DepartmentName, r.WorkTypeName, r.Work.Started,
                        r.Work.Finished, r.Work.Hours })),
                    ["Итого по выгрузке", null, null, null, null, null, null, null, totalHours]);
            }
            void Commit() => File.Move(temp, path, overwrite: true);
            if (authorizeCommit == null) Commit();
            else authorizeCommit(Commit);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static void WriteSheet(ZipArchive zip, int index, string title, string caption,
        int[] widths, string[] headers, IEnumerable<object?[]> records, object?[] total)
    {
        using var stream = zip.CreateEntry($"xl/worksheets/sheet{index}.xml").Open();
        using var xml = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        xml.WriteStartElement("worksheet", Sheet.NamespaceName);
        new XElement(Sheet + "sheetPr", new XElement(Sheet + "pageSetUpPr",
            new XAttribute("fitToPage", 1))).WriteTo(xml);
        new XElement(Sheet + "sheetViews",
            new XElement(Sheet + "sheetView", new XAttribute("workbookViewId", 0), new XAttribute("showGridLines", 0),
                new XElement(Sheet + "pane", new XAttribute("ySplit", 3), new XAttribute("topLeftCell", "A4"),
                    new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))).WriteTo(xml);
        new XElement(Sheet + "cols", widths.Select((width, i) =>
            new XElement(Sheet + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1),
                new XAttribute("width", width), new XAttribute("customWidth", 1)))).WriteTo(xml);

        int line = 0;
        xml.WriteStartElement("sheetData", Sheet.NamespaceName);
        // Excel does not auto-fit merged cells. Allow for explicit breaks and word wrapping.
        int capacity = widths.Sum() * 2 / 3;
        int lines = caption.ReplaceLineEndings("\n").Split('\n').Sum(t => Math.Max(1, (t.Length + capacity - 1) / capacity));
        Row([title], 1, 24);
        Row([caption], 2, Math.Min(409, 8 + 17 * lines));
        Row(headers, 3, 30);
        foreach (var record in records) Row(record, 0);
        Row(total, 4, 25);
        xml.WriteEndElement();

        char last = (char)('A' + widths.Length - 1);
        new XElement(Sheet + "autoFilter", new XAttribute("ref", $"A3:{last}{line - 1}")).WriteTo(xml);
        new XElement(Sheet + "mergeCells", new XAttribute("count", 2),
            new XElement(Sheet + "mergeCell", new XAttribute("ref", $"A1:{last}1")),
            new XElement(Sheet + "mergeCell", new XAttribute("ref", $"A2:{last}2"))).WriteTo(xml);
        new XElement(Sheet + "pageSetup", new XAttribute("orientation", "landscape"),
            new XAttribute("fitToWidth", 1), new XAttribute("fitToHeight", 0)).WriteTo(xml);
        xml.WriteEndElement();

        void Row(object?[] values, int style, int height = 0)
        {
            xml.WriteStartElement("row", Sheet.NamespaceName);
            string rowNumber = XmlConvert.ToString(++line);
            xml.WriteAttributeString("r", rowNumber);
            if (height > 0)
            {
                xml.WriteAttributeString("ht", XmlConvert.ToString(height));
                xml.WriteAttributeString("customHeight", "1");
            }
            for (int i = 0; i < values.Length; i++)
            {
                xml.WriteStartElement("c", Sheet.NamespaceName);
                xml.WriteAttributeString("r", $"{(char)('A' + i)}{rowNumber}");
                object? value = values[i];
                // Body styles come in light/alternate pairs. Order numbers always remain text.
                int format = style switch
                {
                    0 => (value switch { DateOnly => 5, decimal => 9, int or long => 11, _ => 7 }) + (line & 1),
                    4 when value is decimal => 13,
                    4 when value is int or long => 14,
                    _ => style
                };
                if (value is DateOnly date)
                {
                    if (date.Year >= 1900)
                    {
                        // Excel reserves serial 60 for the nonexistent 29 February 1900.
                        value = date.DayNumber - new DateOnly(1899, 12, 31).DayNumber +
                            (date >= new DateOnly(1900, 3, 1) ? 1 : 0);
                    }
                    else value = date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                }
                xml.WriteAttributeString("s", XmlConvert.ToString(format));
                if (value is string text)
                {
                    if (text.Length > 32767)
                        throw new InvalidDataException("Текст ячейки превышает ограничение Excel в 32 767 символов.");
                    try { XmlConvert.VerifyXmlChars(text); }
                    catch (XmlException)
                    {
                        throw new InvalidDataException("Отчёт содержит недопустимые управляющие символы.");
                    }
                    xml.WriteAttributeString("t", "inlineStr");
                    xml.WriteStartElement("is", Sheet.NamespaceName);
                    xml.WriteStartElement("t", Sheet.NamespaceName);
                    xml.WriteAttributeString("xml", "space", XNamespace.Xml.NamespaceName, "preserve");
                    xml.WriteString(text);
                    xml.WriteEndElement();
                    xml.WriteEndElement();
                }
                else if (value != null)
                {
                    xml.WriteStartElement("v", Sheet.NamespaceName);
                    xml.WriteValue(value);
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
    }

    private static void WritePackage(ZipArchive zip)
    {
        void Part(string name, string content)
        {
            using var stream = zip.CreateEntry(name).Open();
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(content);
        }

        Part("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
            </Types>
            """);
        Part("_rels/.rels", $"""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="{Relations}/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        Part("xl/workbook.xml", $"""
            <workbook xmlns="{Sheet}" xmlns:r="{Relations}">
              <sheets>
                <sheet name="Заказы" sheetId="1" r:id="rId1"/>
                <sheet name="Работы" sheetId="2" r:id="rId2"/>
              </sheets>
            </workbook>
            """);
        Part("xl/_rels/workbook.xml.rels", $"""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="{Relations}/worksheet" Target="worksheets/sheet1.xml"/>
              <Relationship Id="rId2" Type="{Relations}/worksheet" Target="worksheets/sheet2.xml"/>
              <Relationship Id="rId3" Type="{Relations}/styles" Target="styles.xml"/>
            </Relationships>
            """);
        static string Style(int font, int fill, int border, int number, string alignment, bool wrap = false) => $"""
            <xf xfId="0" fontId="{font}" fillId="{fill}" borderId="{border}" numFmtId="{number}"
                applyFont="1" applyFill="1" applyBorder="1" applyNumberFormat="1" applyAlignment="1">
              <alignment horizontal="{alignment}" vertical="center" wrapText="{(wrap ? 1 : 0)}"/>
            </xf>
            """;

        Part("xl/styles.xml", $"""
            <styleSheet xmlns="{Sheet}">
              <numFmts count="1"><numFmt numFmtId="164" formatCode="dd.mm.yyyy"/></numFmts>
              <fonts count="4">
                <font><sz val="11"/><color rgb="FF142B49"/><name val="Calibri"/></font>
                <font><b/><sz val="14"/><color rgb="FF123762"/><name val="Calibri"/></font>
                <font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font>
                <font><b/><sz val="11"/><color rgb="FF104790"/><name val="Calibri"/></font>
              </fonts>
              <fills count="5">
                <fill><patternFill patternType="none"/></fill>
                <fill><patternFill patternType="gray125"/></fill>
                <fill><patternFill patternType="solid"><fgColor rgb="FF0B2449"/></patternFill></fill>
                <fill><patternFill patternType="solid"><fgColor rgb="FFF1F6FC"/></patternFill></fill>
                <fill><patternFill patternType="solid"><fgColor rgb="FFE4EFFF"/></patternFill></fill>
              </fills>
              <borders count="3">
                <border/>
                <border><bottom style="thin"><color rgb="FFD3E0ED"/></bottom></border>
                <border><top style="medium"><color rgb="FF214B79"/></top></border>
              </borders>
              <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
              <cellXfs count="15">
                <xf xfId="0" numFmtId="0" fontId="0" fillId="0" borderId="0"/>
                {Style(1, 0, 0, 0, "left")}
                {Style(0, 0, 0, 0, "left", true)}
                {Style(2, 2, 0, 0, "left", true)}
                {Style(3, 4, 2, 0, "left")}
                {Style(0, 0, 1, 164, "center")}
                {Style(0, 3, 1, 164, "center")}
                {Style(0, 0, 1, 0, "left", true)}
                {Style(0, 3, 1, 0, "left", true)}
                {Style(0, 0, 1, 2, "right")}
                {Style(0, 3, 1, 2, "right")}
                {Style(0, 0, 1, 1, "right")}
                {Style(0, 3, 1, 1, "right")}
                {Style(3, 4, 2, 2, "right")}
                {Style(3, 4, 2, 1, "right")}
              </cellXfs>
              <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """);
    }

    private static void WriteXml(Stream file, IReadOnlyList<OrderReport> orders, string caption, bool demo)
    {
        try
        {
            using var xml = XmlWriter.Create(file, new XmlWriterSettings { Indent = true, NewLineHandling = NewLineHandling.Entitize });
            xml.WriteStartElement("Report");
            xml.WriteAttributeString("isDemo", XmlConvert.ToString(demo));
            xml.WriteAttributeString("totalHours", XmlConvert.ToString(orders.Sum(o => o.TotalHours)));
            xml.WriteElementString("Filter", caption);
            foreach (var o in orders)
            {
                xml.WriteStartElement("Order");
                xml.WriteAttributeString("number", o.Order.Number);
                xml.WriteAttributeString("totalHours", XmlConvert.ToString(o.TotalHours));
                xml.WriteAttributeString("isCompleted", XmlConvert.ToString(o.Order.IsCompleted));
                xml.WriteElementString("Designation", o.Order.Designation);
                xml.WriteElementString("Name", o.Order.Name);
                foreach (var row in o.Rows)
                {
                    var w = row.Work;
                    xml.WriteStartElement("Work");
                    xml.WriteAttributeString("id", XmlConvert.ToString(w.Id));
                    xml.WriteElementString("Name", w.Name);
                    xml.WriteElementString("Employee", row.EmployeeName);
                    xml.WriteElementString("Department", row.DepartmentName);
                    xml.WriteElementString("Type", row.WorkTypeName);
                    xml.WriteElementString("Started", w.Started.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    xml.WriteElementString("Finished", w.Finished?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    xml.WriteElementString("Hours", XmlConvert.ToString(w.Hours));
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        catch (ArgumentException) { throw new InvalidDataException("Проверьте недопустимые символы XML."); }
    }
}
