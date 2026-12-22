using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PrismRag.Evaluation;

/// <summary>
/// Writes the MVP corpus of <c>tests/fixtures/corpus</c> (design 10 §7.1: synthetic and licence-cleared): twenty fictional
/// products, each with a specification table, a user guide, warranty terms and release notes, in the P0 formats the
/// shipped parsers read (XLSX, CSV, DOCX, PDF, Markdown, HTML and plain text), 80 documents in all; and the question sets
/// drawn from the same facts, so that every expected document, passage and answer is known.
/// </summary>
public static class CorpusGenerator
{
    private static readonly string[] _products =
    [
        "Arden Field Recorder", "Bexley Air Purifier", "Calder Smart Thermostat", "Dunmore Cargo Bike", "Elstow Coffee Grinder",
        "Fenwick Label Printer", "Garston Pressure Washer", "Hatherley Baby Monitor", "Ivinghoe Desk Lamp", "Jesmond Robot Vacuum",
        "Kelsall Water Filter", "Lydney Solar Charger", "Marlow Dehumidifier", "Nantwich Survey Drone", "Oakham Smart Lock",
        "Penrith Weather Station", "Quorn Sous Vide Cooker", "Rydal Pocket Projector", "Selsey Heated Jacket", "Tenbury Bread Maker",
    ];

    // One case a line.
    private static readonly JsonSerializerOptions _line = new(EvaluationSuite.Json) { WriteIndented = false };

    private static readonly string[] _colours = ["slate grey", "forest green", "harbour blue", "chalk white", "copper red"];

    private static readonly string[] _months = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    private static readonly string[] _fixes =
    [
        "fixes a fault that stopped charging below five per cent", "fixes a clock that drifted after a power cut",
        "fixes pairing with older phones", "fixes a display that dimmed at random", "fixes a timer that ignored daylight saving",
    ];

    private static readonly string[] _features =
    [
        "a quiet night mode", "scheduling by the hour", "an energy report each week", "voice prompts in Welsh", "a child lock",
    ];

    private static readonly (string Product, string Question)[] _unanswerable =
    [
        ("Wexcombe Kettle", "How many litres does the Wexcombe Kettle boil at once?"),
        ("Yarnton Sewing Machine", "Which stitches does the Yarnton Sewing Machine sew?"),
        ("Zennor Telescope", "What magnification does the Zennor Telescope reach?"),
        ("Ashwell Rice Cooker", "How many cups of rice does the Ashwell Rice Cooker cook?"),
        ("Burford Treadmill", "What top speed does the Burford Treadmill run at?"),
        ("Cromer Fishing Reel", "Which line strength suits the Cromer Fishing Reel?"),
        ("Ditchling Easel", "How tall can a canvas on the Ditchling Easel stand?"),
        ("Exmoor Tent", "How many sleepers fit inside the Exmoor Tent?"),
        ("Frome Blender", "How fast do the Frome Blender's knives spin?"),
        ("Grasmere Kayak", "How much luggage can the Grasmere Kayak carry?"),
        ("Hexham Chess Clock", "Which tournament modes does the Hexham Chess Clock offer?"),
        ("Ilkley Sauna", "How hot does the Ilkley Sauna get?"),
        ("Jarrow Metronome", "Which tempos can the Jarrow Metronome tick?"),
        ("Kendal Climbing Rope", "How long is the Kendal Climbing Rope?"),
        ("Ludlow Pizza Oven", "Which fuels does the Ludlow Pizza Oven burn?"),
        ("Malvern Hearing Aid", "How many hearing programmes does the Malvern Hearing Aid store?"),
        ("Norham Snow Blower", "How deep a drift can the Norham Snow Blower clear?"),
        ("Orford Aquarium Pump", "How many litres per hour does the Orford Aquarium Pump move?"),
        ("Padstow Surfboard", "Which wave heights suit the Padstow Surfboard?"),
        ("Ripon Typewriter", "Which typefaces come with the Ripon Typewriter?"),
    ];

    /// <summary>The facts of one product.</summary>
    private sealed record Product(int Index, string Name, string Slug, string Code, int WeightGrams, int RuntimeHours, int PowerWatts, string Colours, int PairSeconds, int ResetSeconds, string App, int People, int WarrantyYears, int RegisterDays, int ReturnDays, string Support, string Firmware, string Month, string Fix, string Feature)
    {
        public string Pairing => $"To pair the {Name} with the {App} app, hold the pairing button for {Number(PairSeconds)} seconds until the light flashes blue.";

        public string Reset => $"To restore the factory settings of the {Name}, hold the reset button for {Number(ResetSeconds)} seconds.";

        public string Sharing => $"Up to {Number(People)} people can share the {Name} in the {App} app.";

        public string Warranty => $"The {Name} is covered by a {Number(WarrantyYears)}-year warranty from the date of purchase.";

        public string Registration => $"Register the {Name} within {Number(RegisterDays)} days of purchase to activate the warranty.";

        public string Returns => $"You may return the {Name} within {Number(ReturnDays)} days for a full refund.";

        public string Claims => $"Warranty claims for the {Name} go to {Support}.";

        public string Release => $"Firmware {Firmware} for the {Name} was released in {Month} 2026.";

        public string Changes => $"The update {Fix} and adds {Feature}.";
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static Product Facts(int index)
    {
        var name = _products[index];
        var slug = new string([.. name.Select(character => character == ' ' ? '-' : char.ToLowerInvariant(character))]);
        var initials = string.Concat(name.Split(' ').Select(word => word[0]));
        return new Product(
            index,
            name,
            slug,
            $"{initials}-{Number(1000 + (37 * index))}",
            400 + (85 * index),
            4 + (index * 3 % 17),
            15 + (10 * (index % 9)),
            $"{_colours[index % _colours.Length]} and {_colours[(index + 2) % _colours.Length]}",
            3 + (index % 5),
            10 + (index % 6),
            $"{name.Split(' ')[0]} Home",
            2 + (index % 7),
            1 + (index % 4),
            30 + (15 * (index % 3)),
            14 + (7 * (index % 3)),
            $"support.{slug}@example.com",
            $"{Number(2 + (index % 3))}.{Number(index % 10)}.{Number(index * 7 % 13)}",
            _months[index % 12],
            _fixes[index % _fixes.Length],
            _features[(index + 1) % _features.Length]);
    }

    /// <summary>Writes the corpus to the folder: its documents under <c>documents</c>, and the three question sets.</summary>
    public static void Write(string folder)
    {
        var documents = Path.Combine(folder, Corpus.DocumentsFolder);
        if (Directory.Exists(documents))
        {
            Directory.Delete(documents, recursive: true);
        }

        Directory.CreateDirectory(documents);
        var retrieval = new List<RetrievalCase>();
        var answers = new List<AnswerCase>();
        foreach (var product in Enumerable.Range(0, _products.Length).Select(Facts))
        {
            var even = product.Index % 2 == 0;
            var specification = $"{product.Slug}-specifications.{(even ? "xlsx" : "csv")}";
            var guide = $"{product.Slug}-user-guide.{(even ? "docx" : "pdf")}";
            var warranty = $"{product.Slug}-warranty.md";
            var notes = $"{product.Slug}-release-notes.{(even ? "html" : "txt")}";

            string[][] table =
            [
                ["Attribute", "Value"],
                ["Product", product.Name],
                ["Model code", product.Code],
                ["Weight", $"{Number(product.WeightGrams)} grams"],
                ["Battery life", $"{Number(product.RuntimeHours)} hours"],
                ["Power draw", $"{Number(product.PowerWatts)} watts"],
                ["Colours", product.Colours],
            ];
            if (even)
            {
                WriteXlsx(Path.Combine(documents, specification), $"{product.Name} specifications", table);
            }
            else
            {
                File.WriteAllText(Path.Combine(documents, specification), string.Join("\n", table.Select(row => string.Join(",", row.Select(Csv)))) + "\n");
            }

            string[] guideText =
            [
                $"{product.Name} user guide",
                $"Thank you for choosing the {product.Name}. Read the safety notes before first use.",
                product.Pairing,
                product.Reset,
                product.Sharing,
                $"Clean the {product.Name} with a dry cloth and keep it away from water.",
            ];
            if (even)
            {
                WriteDocx(Path.Combine(documents, guide), guideText);
            }
            else
            {
                WritePdf(Path.Combine(documents, guide), guideText);
            }

            File.WriteAllText(Path.Combine(documents, warranty), $"# {product.Name} warranty\n\n{product.Warranty} {product.Registration}\n\n## Returns\n\n{product.Returns}\n\n## Claims\n\n{product.Claims} Keep the receipt as proof of purchase.\n");

            var title = $"{product.Name} release notes";
            if (even)
            {
                File.WriteAllText(Path.Combine(documents, notes), $"<!doctype html>\n<html lang=\"en-GB\"><head><meta charset=\"utf-8\"><title>{WebUtility.HtmlEncode(title)}</title></head>\n<body>\n<h1>{WebUtility.HtmlEncode(title)}</h1>\n<p>{WebUtility.HtmlEncode(product.Release)}</p>\n<p>{WebUtility.HtmlEncode(product.Changes)}</p>\n<p>Install updates from the {WebUtility.HtmlEncode(product.App)} app.</p>\n</body></html>\n");
            }
            else
            {
                File.WriteAllText(Path.Combine(documents, notes), $"{title}\n\n{product.Release}\n\n{product.Changes}\n\nInstall updates from the {product.App} app.\n");
            }

            var id = Number(product.Index + 1).PadLeft(2, '0');
            retrieval.Add(new RetrievalCase($"r{id}a", $"How much does the {product.Name} weigh?", [specification], []));
            retrieval.Add(new RetrievalCase($"r{id}b", $"How long do I hold the pairing button on the {product.Name}?", [guide], [product.Pairing]));
            retrieval.Add(new RetrievalCase($"r{id}c", $"How long is the warranty on the {product.Name}?", [warranty], [product.Warranty]));
            retrieval.Add(new RetrievalCase($"r{id}d", $"Which firmware version did the {product.Name} get in {product.Month}?", [notes], [product.Release]));
            answers.Add(new AnswerCase($"a{id}a", $"How many years does the warranty of the {product.Name} run from the date of purchase?", $"{Number(product.WarrantyYears)} years.", [warranty]));
            answers.Add(new AnswerCase($"a{id}b", $"How long must I hold the reset button to restore the factory settings of the {product.Name}?", $"{Number(product.ResetSeconds)} seconds.", [guide]));
        }

        // By product, so that a suite that takes the first cases of a set takes every kind of question about some products.
        WriteLines(Path.Combine(folder, "retrieval.jsonl"), retrieval);
        WriteLines(Path.Combine(folder, "answers.jsonl"), answers);
        WriteLines(Path.Combine(folder, "unanswerable.jsonl"), _unanswerable.Select((item, index) => new UnanswerableCase($"u{Number(index + 1).PadLeft(2, '0')}", item.Question)));
    }

    private static string Csv(string value) => value.Contains(',', StringComparison.Ordinal) ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;

    private static void WriteLines<T>(string path, IEnumerable<T> items) =>
        File.WriteAllText(path, string.Concat(items.Select(item => JsonSerializer.Serialize(item, _line) + "\n")));

    private static void WriteXlsx(string path, string sheet, string[][] rows)
    {
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbook = document.AddWorkbookPart();
        workbook.Workbook = new Workbook();
        var worksheet = workbook.AddNewPart<WorksheetPart>();
        var data = new SheetData();
        foreach (var row in rows)
        {
            data.Append(new Row(row.Select(value => new Cell { DataType = CellValues.InlineString, InlineString = new InlineString(new Text(value)) })));
        }

        worksheet.Worksheet = new Worksheet(data);
        workbook.Workbook.AppendChild(new Sheets(new Sheet { Id = workbook.GetIdOfPart(worksheet), SheetId = 1, Name = sheet.Length > 31 ? sheet[..31] : sheet }));
    }

    private static void WriteDocx(string path, IReadOnlyList<string> paragraphs)
    {
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = document.AddMainDocumentPart();
        var body = new W.Body();
        foreach (var (text, index) in paragraphs.Select((text, index) => (text, index)))
        {
            var run = new W.Run(new W.Text(text) { Space = SpaceProcessingModeValues.Preserve });
            if (index == 0)
            {
                run.PrependChild(new W.RunProperties(new W.Bold(), new W.FontSize { Val = "32" }));
            }

            body.Append(new W.Paragraph(run));
        }

        main.Document = new W.Document(body);
    }

    private static void WritePdf(string path, IReadOnlyList<string> paragraphs)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var bold = builder.AddStandard14Font(Standard14Font.HelveticaBold);
        var page = builder.AddPage(PageSize.A4);
        var y = 780.0;
        foreach (var (text, index) in paragraphs.Select((text, index) => (text, index)))
        {
            var size = index == 0 ? 18 : 11;
            foreach (var line in Wrap(text, index == 0 ? 60 : 90))
            {
                page.AddText(line, size, new PdfPoint(56, y), index == 0 ? bold : font);
                y -= size * 1.5;
            }

            y -= 10;
        }

        File.WriteAllBytes(path, builder.Build());
    }

    private static IEnumerable<string> Wrap(string text, int width)
    {
        var line = new StringBuilder();
        foreach (var word in text.Split(' '))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width)
            {
                yield return line.ToString();
                line.Clear();
            }

            line.Append(line.Length > 0 ? " " : string.Empty).Append(word);
        }

        if (line.Length > 0)
        {
            yield return line.ToString();
        }
    }
}
