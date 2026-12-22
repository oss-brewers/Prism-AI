using PrismRag.Abstractions.Documents;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Layout.Onnx.Tests;

[Trait("Category", "Unit")]
public sealed class NonMaximumSuppressionTests
{
    private static readonly OnnxLayoutOptions _options = new();

    private static DetectedRegion Region(string kind, double score, double x0, double y0, double x1, double y1) => new(kind, score, new PixelBox(x0, y0, x1, y1));

    [Fact]
    public void Overlapping_boxes_of_one_class__are_reduced_to_the_best()
    {
        var kept = RegionPostProcessing.Suppress([Region("text", 0.7, 0, 0, 100, 50), Region("text", 0.9, 5, 2, 102, 52), Region("text", 0.8, 0, 200, 100, 250)], _options);

        kept.Should().HaveCount(2);
        kept.Should().ContainSingle(region => region.Score == 0.9).And.ContainSingle(region => region.Score == 0.8);
    }

    [Fact]
    public void Of_two_classes__the_more_specific_wins_unless_the_other_is_clearly_better()
    {
        var close = RegionPostProcessing.Suppress([Region("text", 0.80, 0, 0, 100, 100), Region("table", 0.78, 0, 0, 100, 100)], _options);
        var clear = RegionPostProcessing.Suppress([Region("text", 0.95, 0, 0, 100, 100), Region("table", 0.60, 0, 0, 100, 100)], _options);

        close.Should().ContainSingle().Which.Kind.Should().Be("table");
        clear.Should().ContainSingle().Which.Kind.Should().Be("text");
    }

    [Fact]
    public void A_region_lying_almost_wholly_inside_a_kept_one__is_dropped()
    {
        var kept = RegionPostProcessing.Suppress([Region("table", 0.9, 0, 0, 400, 400), Region("text", 0.8, 10, 10, 60, 30)], _options);

        kept.Should().ContainSingle().Which.Kind.Should().Be("table");
    }

    [Fact]
    public void The_threshold__keeps_a_region_at_it_and_drops_one_below__and_an_unmapped_label_is_dropped()
    {
        var map = new Dictionary<string, string> { ["text"] = "text", ["picture"] = "figure" };

        var regions = RegionPostProcessing.Apply(
            [("text", 0.4, new PixelBox(0, 0, 10, 10)), ("text", 0.3999, new PixelBox(0, 100, 10, 110)), ("picture", 0.9, new PixelBox(0, 300, 10, 310)), ("checkbox", 0.9, new PixelBox(0, 500, 10, 510))],
            map,
            _options,
            pointsPerPixel: 0.36);

        regions.Select(region => region.Kind).Should().BeEquivalentTo(["text", "figure"]);
    }

    [Fact]
    public void List_items_close_together__become_one_list__and_a_distant_one_starts_another()
    {
        var gapInPixels = 14 / 0.36;

        var regions = RegionPostProcessing.MergeListItems(
            [Region("list", 0.8, 0, 0, 200, 20), Region("list", 0.9, 0, 30, 200, 50), Region("list", 0.7, 0, 400, 200, 420), Region("text", 0.9, 0, 500, 200, 600)],
            gapInPixels);

        regions.Where(region => region.Kind == "list").Should().HaveCount(2);
        regions.Should().ContainSingle(region => region.Box == new PixelBox(0, 0, 200, 50) && region.Score == 0.9);
    }

    [Fact]
    public void A_detection_transformer_s_queries__are_scaled_to_the_page()
    {
        var found = RegionPostProcessing.DecodeDetr([1, 0, 7], [10, 20, 30, 40, 0, 0, 5, 5, 1, 1, 2, 2], [0.9f, 0.1f, 0.9f], ["text", "table"], 2, 3);

        found.Should().ContainSingle().Which.Should().Be(("table", (double)0.9f, new PixelBox(20, 60, 60, 120)));
    }

    [Fact]
    public void A_gfl_level__decodes_the_best_class_and_the_expected_distances()
    {
        // One cell of a 16-pixel-wide input at stride 8 (two columns), its second class best; every side's distribution peaks at bin 1.
        float[] scores = [0.1f, 0.8f, 0.05f, 0.05f];
        var distances = new float[2 * 4 * RegionPostProcessing.GflBins];
        for (var side = 0; side < 4; side++)
        {
            distances[(side * RegionPostProcessing.GflBins) + 1] = 50;
        }

        var found = RegionPostProcessing.DecodeGflLevel(scores, distances, 8, 16, ["text", "title"], 0.2, 1, 1);

        found.Should().ContainSingle();
        found[0].Label.Should().Be("title");
        found[0].Box.X0.Should().BeApproximately(4 - 8, 1e-6);
        found[0].Box.X1.Should().BeApproximately(4 + 8, 1e-6);
        RegionPostProcessing.ExpectedBin([0f, 0f]).Should().Be(0.5);
    }
}

[Trait("Category", "Unit")]
public sealed class TextDetectorPostProcessTests
{
    private static readonly TextDetectionSpec _spec = new()
    {
        Model = new ModelFileEntry { File = "d.onnx", Name = "d", Source = "https://x", Licence = "MIT", Sha256 = new string('0', 64) },
        LimitSide = 1280,
        Threshold = 0.3,
        BoxThreshold = 0.6,
        UnclipRatio = 1.5,
    };

    private static float[] Map(int width, int height, Func<int, int, bool> inLine, float value = 0.9f)
    {
        var map = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                map[(y * width) + x] = inLine(x, y) ? value : 0;
            }
        }

        return map;
    }

    [Fact]
    public void A_single_line__gives_one_level_box()
    {
        var lines = DbPostProcessor.Lines(Map(100, 40, (x, y) => x is >= 10 and < 90 && y is >= 15 and < 21), 100, 40, _spec, 1, 1);

        var line = lines.Should().ContainSingle().Subject;
        line.Angle.Should().Be(0);
        line.CentreX.Should().BeApproximately(50, 0.01);
        line.CentreY.Should().BeApproximately(18, 0.01);
        line.Score.Should().BeApproximately(0.9, 1e-6);
    }

    [Fact]
    public void Two_lines__are_separated()
    {
        var lines = DbPostProcessor.Lines(Map(100, 60, (x, y) => x is >= 10 and < 90 && (y is >= 10 and < 16 || y is >= 40 and < 46)), 100, 60, _spec, 1, 1);

        lines.Should().HaveCount(2);
        lines.Select(line => line.CentreY).Order().Should().Equal(13.0, 43.0);
    }

    [Fact]
    public void A_turned_line__gives_a_turned_box()
    {
        var slope = Math.Tan(5 * Math.PI / 180);
        var lines = DbPostProcessor.Lines(Map(300, 100, (x, y) => x is >= 20 and < 280 && Math.Abs(y - (30 + ((x - 20) * slope))) < 3), 300, 100, _spec, 1, 1);

        var line = lines.Should().ContainSingle().Subject;
        line.Angle.Should().BeApproximately(5 * Math.PI / 180, 0.01);
        line.Bounds.Height.Should().BeGreaterThan(line.HalfThickness * 2, "the upright box around a turned line is taller than the line");
    }

    [Fact]
    public void The_core_is_grown_by_the_unclip_ratio__and_scaled_to_the_page()
    {
        var lines = DbPostProcessor.Lines(Map(100, 40, (x, y) => x is >= 10 and < 90 && y is >= 15 and < 21), 100, 40, _spec, 2, 3);
        var grow = DbPostProcessor.Unclip(80, 6, 1.5);

        grow.Should().BeApproximately(80 * 6 * 1.5 / (2 * 86), 1e-9);
        lines.Single().HalfLength.Should().BeApproximately((40 + grow) * 2, 1e-6);
        lines.Single().HalfThickness.Should().BeApproximately((3 + grow) * 3, 1e-6);
    }

    [Fact]
    public void A_core_that_is_small__thin_or_unsure__is_dropped()
    {
        var small = DbPostProcessor.Lines(Map(20, 20, (x, y) => x is >= 5 and < 7 && y is >= 5 and < 7), 20, 20, _spec, 1, 1);
        var thin = DbPostProcessor.Lines(Map(100, 20, (x, y) => x is >= 5 and < 95 && y == 10), 100, 20, _spec, 1, 1);
        var unsure = DbPostProcessor.Lines(Map(100, 40, (x, y) => x is >= 10 and < 90 && y is >= 15 and < 21, value: 0.5f), 100, 40, _spec, 1, 1);

        small.Should().BeEmpty();
        thin.Should().BeEmpty();
        unsure.Should().BeEmpty();
    }

    [Fact]
    public void The_input__is_shrunk_to_the_limit_in_multiples_of_32()
    {
        DbPostProcessor.InputSize(1654, 2339, 1280).Should().Be((896, 1280));
        DbPostProcessor.InputSize(100, 50, 1280).Should().Be((96, 64));
        DbPostProcessor.InputSize(10, 10, 1280).Should().Be((32, 32));
    }

    [Fact]
    public void A_line_cut_from_a_page__is_level_and_on_white()
    {
        using var page = new SKBitmap(new SKImageInfo(100, 40, SKColorType.Bgra8888, SKAlphaType.Opaque));
        page.Erase(SKColors.Black);

        using var cut = new DetectedLine(50, 20, 30, 8, 0, 0.9).Cut(page);

        cut.Width.Should().Be(60);
        cut.Height.Should().Be(16);
        cut.GetPixel(30, 8).Should().Be(SKColors.Black);
    }
}

[Trait("Category", "Unit")]
public sealed class CtcDecoderTests
{
    private static readonly IReadOnlyList<string> _characters = ["", "a", "b", "c", " "];

    private static float[] Steps(params (int Class, float Score)[] steps)
    {
        var scores = new float[steps.Length * _characters.Count];
        for (var step = 0; step < steps.Length; step++)
        {
            scores[(step * _characters.Count) + steps[step].Class] = steps[step].Score;
        }

        return scores;
    }

    [Fact]
    public void Repeats_and_blanks__are_collapsed()
    {
        var decoded = CtcDecoder.Decode(Steps((1, 0.9f), (1, 0.8f), (0, 0.9f), (1, 0.7f), (2, 0.6f), (2, 0.5f), (0, 1f)), _characters.Count, _characters);

        decoded.Text.Should().Be("aab");
    }

    [Fact]
    public void Classes__map_to_the_dictionary_with_the_space_last()
    {
        CtcDecoder.Decode(Steps((3, 0.9f), (4, 0.9f), (2, 0.9f)), _characters.Count, _characters).Text.Should().Be("c b");
    }

    [Fact]
    public void The_confidence__is_the_mean_of_the_characters_kept__and_nothing_kept_is_zero()
    {
        CtcDecoder.Decode(Steps((1, 0.9f), (1, 0.1f), (2, 0.5f)), _characters.Count, _characters).Confidence.Should().BeApproximately(0.7, 1e-6);
        CtcDecoder.Decode(Steps((0, 0.9f), (0, 0.9f)), _characters.Count, _characters).Should().Be(new RecognisedText("", 0));
    }

    [Fact]
    public void The_dictionary__comes_from_a_configuration_a_file_or_the_model__and_must_fit_the_model()
    {
        var configuration = RecognitionDictionary.FromConfiguration(["model:", "PostProcess:", "  character_dict:", "  - a", "  - 'it''s'", "  - \"\\u00e9\"", "  name: x", "  - later"]);
        var path = Path.Combine(Path.GetTempPath(), $"prismrag-dict-{Guid.CreateVersion7():N}.txt");
        File.WriteAllLines(path, ["x", "y"]);
        try
        {
            RecognitionDictionary.Read(path).Should().Equal("x", "y");
        }
        finally
        {
            File.Delete(path);
        }

        configuration.Should().Equal("a", "it's", "é");
        RecognitionDictionary.FromMetadata("a\nb\n").Should().Equal("a", "b");
        RecognitionDictionary.Characters(["a", "b"], 4, "rec.onnx").Should().Equal("", "a", "b", " ");
        FluentActions.Invoking(() => RecognitionDictionary.Characters(["a"], 4, "rec.onnx")).Should().Throw<ModelPackException>().WithMessage("*rec.onnx has 1 entries*4 classes*");
    }
}

[Trait("Category", "Unit")]
public sealed class TableGridBuilderTests
{
    private static TableObject Band(int kind, double low, double high, bool vertical, double score = 0.9) =>
        new(kind, score, vertical ? new PixelBox(0, low, 300, high) : new PixelBox(low, 0, high, 90));

    private static IEnumerable<TableObject> Grid(int rows, int columns) =>
        Enumerable.Range(0, rows).Select(r => Band(TableGridBuilder.Row, r * 30, (r * 30) + 30, vertical: true))
            .Concat(Enumerable.Range(0, columns).Select(c => Band(TableGridBuilder.Column, c * 100, (c * 100) + 100, vertical: false)));

    [Fact]
    public void A_simple_grid__has_a_cell_at_every_crossing()
    {
        var grid = TableGridBuilder.FromObjects([.. Grid(3, 3)])!;

        grid.Rows.Should().Be(3);
        grid.Columns.Should().Be(3);
        grid.Cells.Should().HaveCount(9).And.OnlyContain(cell => cell.RowSpan == 1 && cell.ColumnSpan == 1 && !cell.IsHeader);
        grid.CellBoxesAreGridAreas.Should().BeTrue();
        grid.Cells[4].Box.Should().Be(new PixelBox(100, 30, 200, 60));
    }

    [Fact]
    public void A_spanning_cell__covers_a_row_span_or_a_column_span()
    {
        var rowSpan = TableGridBuilder.FromObjects([.. Grid(3, 3), new TableObject(TableGridBuilder.SpanningCell, 0.9, new PixelBox(0, 0, 100, 60))])!;
        var columnSpan = TableGridBuilder.FromObjects([.. Grid(3, 3), new TableObject(TableGridBuilder.SpanningCell, 0.9, new PixelBox(0, 60, 200, 90))])!;

        rowSpan.Cells.Should().HaveCount(8).And.ContainSingle(cell => cell.Row == 0 && cell.Column == 0 && cell.RowSpan == 2 && cell.ColumnSpan == 1);
        columnSpan.Cells.Should().ContainSingle(cell => cell.Row == 2 && cell.Column == 0 && cell.ColumnSpan == 2);
    }

    [Fact]
    public void Leading_rows_under_a_header__are_flagged__and_a_header_further_down_is_not()
    {
        var grid = TableGridBuilder.FromObjects([.. Grid(4, 2), new TableObject(TableGridBuilder.ColumnHeader, 0.9, new PixelBox(0, 0, 200, 30)), new TableObject(TableGridBuilder.ColumnHeader, 0.9, new PixelBox(0, 60, 200, 90))])!;

        grid.Cells.Where(cell => cell.IsHeader).Select(cell => cell.Row).Distinct().Should().Equal(0);
    }

    [Fact]
    public void Overlapping_bands__keep_the_best_and_meet_in_the_middle__and_no_rows_means_no_grid()
    {
        var grid = TableGridBuilder.FromObjects(
        [
            Band(TableGridBuilder.Row, 0, 34, vertical: true),
            Band(TableGridBuilder.Row, 26, 60, vertical: true),
            Band(TableGridBuilder.Row, 2, 32, vertical: true, score: 0.5),
            Band(TableGridBuilder.Column, 0, 300, vertical: false),
        ])!;

        grid.Rows.Should().Be(2);
        grid.Cells[0].Box.Y1.Should().Be(30);
        TableGridBuilder.FromObjects([Band(TableGridBuilder.Column, 0, 100, vertical: false)]).Should().BeNull();
    }

    [Fact]
    public void An_object_model_s_queries__are_decoded_with_the_softmax_and_the_threshold()
    {
        float[] logits = [0, 0, 10, 0, 0, 0, 0, /* no object */ 0, 0, 0, 0, 0, 0, 10, /* unsure */ 1, 1, 1, 1, 1, 1, 1];
        float[] boxes = [0.5f, 0.5f, 1f, 0.5f, 0, 0, 0, 0, 0, 0, 0, 0];

        var found = TableGridBuilder.DecodeObjects(logits, boxes, 0.5, 200, 100);

        found.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Class = TableGridBuilder.Row, Box = new PixelBox(0, 25, 200, 75) });
    }

    [Fact]
    public void A_sequence_model_s_tokens__give_cells_with_spans_and_header_rows()
    {
        var box = new PixelBox(1, 1, 2, 2);
        var grid = TableGridBuilder.FromSequence(
        [
            ("<thead>", box), ("<tr>", box), ("<td", box), (" colspan=\"2\"", box), (">", box), ("</thead>", box),
            ("<tr>", box), ("<td", box), (" rowspan=\"2\"", box), (">", box), ("<td></td>", box),
            ("<tr>", box), ("<td>", box), ("<td", box), (" colspan=\"x\"", box), (">", box),
        ])!;

        grid.CellBoxesAreGridAreas.Should().BeFalse();
        grid.Rows.Should().Be(3);
        grid.Columns.Should().Be(3);
        grid.Cells.Should().ContainSingle(cell => cell.Row == 0 && cell.ColumnSpan == 2 && cell.IsHeader);
        grid.Cells.Should().ContainSingle(cell => cell.Row == 1 && cell.Column == 0 && cell.RowSpan == 2);
        grid.Cells.Where(cell => cell.Row == 2).Select(cell => cell.Column).Should().Equal([1, 2], "the cell spanning two rows holds the first column");
        TableGridBuilder.FromSequence([("<tr>", box)]).Should().BeNull();
        TableGridBuilder.SequenceTokens("<thead>\n<td>\n<tr>\n").Should().Equal("sos", "<thead>", "<tr>", "<td></td>", "eos");
    }
}

[Trait("Category", "Unit")]
public sealed class ImageOpsTests
{
    private static SKBitmap Solid(int width, int height, SKColor colour)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        bitmap.Erase(colour);
        return bitmap;
    }

    [Fact]
    public void Fitting_into_a_square__keeps_the_aspect_and_leaves_the_rest_as_padding()
    {
        ImageOps.Fit(1000, 500, 488, 488).Should().Be((488, 244, 0.488));
        ImageOps.Fit(300, 900, 488, 488).Width.Should().Be(163);
        using var source = Solid(1000, 500, SKColors.Red);
        using var resized = ImageOps.Resize(source, 488, 244);
        resized.Width.Should().Be(488);
        resized.Height.Should().Be(244);
    }

    [Fact]
    public void A_pixel__is_normalised_per_channel_in_the_model_s_order()
    {
        using var bitmap = Solid(2, 1, new SKColor(255, 0, 51));
        var redFirst = new Microsoft.ML.OnnxRuntime.Tensors.DenseTensor<float>([1, 3, 1, 3]);
        var blueFirst = new Microsoft.ML.OnnxRuntime.Tensors.DenseTensor<float>([1, 3, 1, 2]);
        redFirst[0, 0, 0, 2] = -9;

        ImageOps.Fill(redFirst, 0, bitmap, PixelNormalisation.ImageNet);
        ImageOps.Fill(blueFirst, 0, bitmap, PixelNormalisation.Symmetric);

        redFirst[0, 0, 0, 0].Should().BeApproximately((1 - 0.485f) / 0.229f, 1e-4f);
        redFirst[0, 2, 0, 0].Should().BeApproximately((0.2f - 0.406f) / 0.225f, 1e-4f);
        redFirst[0, 0, 0, 2].Should().Be(-9, "a tensor wider than the image keeps its padding");
        blueFirst[0, 0, 0, 0].Should().BeApproximately((0.2f - 0.5f) / 0.5f, 1e-4f);
        blueFirst[0, 2, 0, 1].Should().BeApproximately(1, 1e-4f);
        var bytes = ImageOps.ToBytes(bitmap);
        bytes[0, 0, 0, 0].Should().Be(255);
        bytes[0, 2, 0, 0].Should().Be(51);
    }

    [Fact]
    public void Boxes__map_from_pixels_to_page_points_and_crops_stay_inside()
    {
        new PixelBox(200, 400, 600, 800).ToPoints(200).Should().Be(new BoundingBox(72, 144, 216, 288));
        new PixelBox(1, 2, 3, 4).ToPoints(0).Should().Be(new BoundingBox(1, 2, 3, 4));
        ImageOps.PixelBounds(new PixelBox(-10, -5, 500, 7.2), 100, 50).Should().Be((0, 0, 100, 8));
        ImageOps.PixelBounds(new PixelBox(99.5, 49.5, 99.6, 49.6), 100, 50).Should().Be((99, 49, 100, 50));
        using var page = Solid(100, 50, SKColors.Blue);
        using var crop = ImageOps.Crop(page, new PixelBox(90, 40, 200, 200));
        crop.Width.Should().Be(10);
        crop.Height.Should().Be(10);
    }

    [Fact]
    public void A_box__measures_and_combines()
    {
        var box = new PixelBox(0, 0, 10, 10);
        var other = new PixelBox(5, 5, 15, 15);

        box.IntersectionOverUnion(other).Should().BeApproximately(25.0 / 175, 1e-9);
        box.CoveredBy(other).Should().Be(0.25);
        new PixelBox(3, 3, 3, 3).CoveredBy(box).Should().Be(0);
        box.Union(other).Should().Be(new PixelBox(0, 0, 15, 15));
        box.Scale(2, 3).Should().Be(new PixelBox(0, 0, 20, 30));
        box.Inflate(1).Clamp(10, 10).Should().Be(box);
        box.Contains(10, 10).Should().BeTrue();
        new PixelBox(5, 5, 0, 0).Area.Should().Be(0);
        new PixelBox(0, 0, 1, 1).IntersectionOverUnion(new PixelBox(2, 2, 3, 3)).Should().Be(0);
        new PixelBox(0, 0, 0, 0).IntersectionOverUnion(new PixelBox(0, 0, 0, 0)).Should().Be(0);
    }

    [Fact]
    public void Grey_grainy_paper__is_made_white_and_ink_stays_dark()
    {
        var histogram = new long[256];
        histogram[200] = 9000;
        histogram[195] = 4000;
        histogram[205] = 4000;
        histogram[20] = 500;

        var table = ImageOps.PaperTable(histogram);
        using var page = Solid(4, 4, new SKColor(200, 200, 200));
        page.SetPixel(0, 0, new SKColor(20, 20, 20));
        using var flattened = ImageOps.FlattenPaper(page);

        table[200].Should().Be(255);
        table[20].Should().BeLessThan(40);
        flattened.GetPixel(2, 2).Should().Be(SKColors.White);
        flattened.GetPixel(0, 0).Red.Should().BeLessThan(60);
    }

    [Fact]
    public void An_encoded_image__decodes_to_four_bytes_a_pixel__and_bytes_that_are_not_an_image_are_refused()
    {
        using var source = Solid(3, 2, SKColors.Green);
        using var encoded = source.Encode(SKEncodedImageFormat.Png, 100);

        using var decoded = ImageOps.Decode(encoded.AsSpan());

        decoded.ColorType.Should().Be(SKColorType.Bgra8888);
        decoded.Width.Should().Be(3);
        FluentActions.Invoking(() => ImageOps.Decode([1, 2, 3])).Should().Throw<ArgumentException>();
    }
}

[Trait("Category", "Unit")]
public sealed class LayoutAssemblyTests
{
    private static (PixelBox Box, RecognisedText Text) Line(string text, double x0, double y0, double x1, double y1) => (new PixelBox(x0, y0, x1, y1), new RecognisedText(text, 0.9));

    [Fact]
    public void A_line__goes_to_the_region_that_holds_most_of_it__the_smaller_on_a_tie__or_to_none()
    {
        DetectedRegion[] regions = [new("text", 0.9, new PixelBox(0, 0, 200, 100)), new("text", 0.9, new PixelBox(0, 0, 100, 100)), new("figure", 0.9, new PixelBox(0, 200, 200, 300))];

        var assigned = LayoutAssembly.AssignLines(regions, [Line("second", 10, 50, 90, 60), Line("first", 10, 10, 90, 20), Line("wide", 150, 10, 190, 20), Line("astride", 0, 150, 100, 220), Line("lost", 300, 300, 400, 310)], 0.5);

        assigned[1].Select(line => line.Text.Text).Should().Equal("first", "second");
        assigned[0].Select(line => line.Text.Text).Should().Equal("wide");
        assigned[2].Select(line => line.Text.Text).Should().BeEmpty("the line lies not even half inside the figure");
        LayoutAssembly.TextOf(assigned[1]).Should().Be("first\nsecond");
    }

    [Fact]
    public void The_cells_of_a_grid__take_their_lines__keep_empty_ones__and_give_boxes_in_points()
    {
        var grid = new TableGrid(1, 3, [new GridCell(0, 0, 1, 1, new PixelBox(0, 0, 100, 50), true), new GridCell(0, 1, 1, 1, new PixelBox(100, 0, 200, 50), true), new GridCell(0, 2, 1, 1, new PixelBox(200, 0, 300, 50), false)], CellBoxesAreGridAreas: true);

        var cells = LayoutAssembly.FillCells(grid, [Line("Name", 10, 10, 60, 20), Line("Total", 110, 10, 160, 20), Line("sum", 110, 25, 150, 35), Line("outside", 400, 10, 450, 20)], 144);

        cells.Select(cell => cell.Text).Should().Equal("Name", "Total sum", "outside");
        cells[0].IsHeader.Should().BeTrue();
        cells[1].Box.Should().Be(new BoundingBox(50, 0, 100, 25));
    }

    [Fact]
    public void Cells_whose_boxes_hold_their_text__take_the_line_they_overlap_most()
    {
        var grid = new TableGrid(1, 2, [new GridCell(0, 0, 1, 1, new PixelBox(0, 0, 40, 20), false), new GridCell(0, 1, 1, 1, new PixelBox(50, 0, 90, 20), false)], CellBoxesAreGridAreas: false);

        var cells = LayoutAssembly.FillCells(grid, [Line("mostly right", 30, 0, 90, 20)], 72);

        cells.Select(cell => cell.Text).Should().Equal("", "mostly right");
    }
}
