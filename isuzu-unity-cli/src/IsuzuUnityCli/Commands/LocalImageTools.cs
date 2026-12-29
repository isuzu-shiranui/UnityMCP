using System.Text.Json;
using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Imaging;

namespace IsuzuUnityCli.Commands;

/// <summary>
/// <c>render_compare</c> and <c>render_sheet</c> without the Editor. They only read and write image files, and
/// inside Unity they hold its main thread while they do.
/// </summary>
/// <remarks>
/// The package keeps both tools for clients that connect over MCP, and the answers have to stay the same.
/// Whatever is not certain to come out the same here, such as an argument of another type or a JPG, is left
/// to the Editor, which also words the refusal.
/// </remarks>
public static class LocalImageTools
{
    private const int SheetGap = 8;
    private const int MaxSheetEdge = 4096;

    private sealed class Refusal(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    /// <returns>The exit code, or null when the Editor has to answer.</returns>
    public static int? Run(string tool, JsonObject args, ParsedArgs parsed, CommandContext context)
    {
        if (tool is not ("render_compare" or "render_sheet") || parsed.HasFlag("raw"))
        {
            return null;
        }

        try
        {
            var result = tool == "render_compare" ? Compare(args, parsed, context) : Sheet(args, parsed, context);

            if (result is null)
            {
                return null;
            }

            JsonOutput.Print(context.Out, result, context.Indented);
            return 0;
        }
        catch (Refusal refusal)
        {
            context.ReportError(refusal.Code, refusal.Message);
            return 1;
        }
    }

    private static JsonObject? Compare(JsonObject args, ParsedArgs parsed, CommandContext context)
    {
        if (!Only(args, "before", "after", "threshold", "grid")
            || !Text(args["before"], out var before) || !Text(args["after"], out var after)
            || !Whole(args["threshold"], 2, out var threshold) || !Whole(args["grid"], 8, out var grid)
            || Locate([before, after], parsed, context) is not { } paths || Open(paths) is not [var a, var b])
        {
            return null;
        }

        if (a.Width != b.Width || a.Height != b.Height)
        {
            throw new Refusal(
                "invalid_params",
                $"The images are different sizes ({a.Width}x{a.Height} and {b.Width}x{b.Height}). "
                + "Capture both at the same size, or the comparison means nothing.");
        }

        var cells = Math.Clamp(grid, 1, 32);

        if (PictureDifference.Between(a, b, threshold, cells) is not { } found)
        {
            return null;
        }

        var total = (long)a.Width * a.Height;

        var result = new JsonObject
        {
            ["width"] = a.Width,
            ["height"] = a.Height,
            ["totalPixels"] = total,
            ["changedPixels"] = found.Changed,
            ["changedRatio"] = Math.Round((double)found.Changed / total, 6),
            ["identical"] = found.Changed == 0,
            ["meanDelta"] = found.Changed == 0 ? 0d : Math.Round((double)found.SumDelta / found.Changed, 2),
            ["maxDelta"] = found.MaxDelta,
            ["threshold"] = threshold,
        };

        if (found.Changed == 0)
        {
            return result;
        }

        result["boundingBox"] = new JsonObject
        {
            ["x"] = found.MinX,
            ["y"] = found.MinY,
            ["width"] = found.MaxX - found.MinX + 1,
            ["height"] = found.MaxY - found.MinY + 1,
        };

        var rows = new JsonArray();

        for (var row = cells - 1; row >= 0; row--)
        {
            var columns = new JsonArray();

            for (var column = 0; column < cells; column++)
            {
                var pixels = Math.Max(1, Span(column, a.Width, cells) * Span(row, a.Height, cells));
                columns.Add((JsonNode)Math.Round((double)found.Cells[(row * cells) + column] / pixels, 3));
            }

            rows.Add((JsonNode)columns);
        }

        result["gridChangedRatio"] = rows;
        return result;
    }

    /// <summary>How many pixels the grid counts into one of its rows or columns.</summary>
    private static int Span(int index, int total, int cells) =>
        ((((index + 1) * total) + cells - 1) / cells) - (((index * total) + cells - 1) / cells);

    private static JsonObject? Sheet(JsonObject args, ParsedArgs parsed, CommandContext context)
    {
        // Without save_path the picture itself is the answer, which only the Editor's reply carries.
        if (!Only(args, "paths", "columns", "cell_width", "crop", "save_path")
            || !Texts(args["paths"], out var given) || !Text(args["save_path"], out var target)
            || !Whole(args["columns"], 0, out var asked) || (args["columns"] is not null && asked < 1)
            || !Whole(args["cell_width"], 480, out var cellWidth) || cellWidth < 1
            || !Crop(args["crop"], out var region)
            || Locate([.. given, target], parsed, context, written: 1) is not { } located)
        {
            return null;
        }

        var paths = located[..^1];
        var perRow = Math.Min(
            asked > 0 ? asked : paths.Length <= 3 ? paths.Length : (int)Math.Ceiling(Math.Sqrt(paths.Length)),
            paths.Length);
        var width = (perRow * (long)cellWidth) + ((perRow - 1) * SheetGap);
        RefuseOversized(width, 1);

        if (Open(paths) is not { } images)
        {
            return null;
        }

        // The headers give every height, so a sheet that cannot fit is refused before a pixel is read.
        var places = images.Select(image => Place(image, region, cellWidth)).ToArray();
        var rowHeights = places.Chunk(perRow).Select(row => row.Max(place => place.ToHeight)).ToArray();
        var height = rowHeights.Sum(h => (long)h) + ((rowHeights.Length - 1) * SheetGap);
        RefuseOversized(width, height);

        var sheet = new Picture((int)width, (int)height, GC.AllocateUninitializedArray<byte>((int)(width * height * 3)));
        Array.Fill(sheet.Rgb, byte.MaxValue);
        var tops = new int[rowHeights.Length];
        var top = 0;

        for (var row = 0; row < rowHeights.Length; row++)
        {
            tops[row] = top;
            top += rowHeights[row] + SheetGap;
        }

        // Decoding on threads of its own pays off for an image only while there are cores to spare.
        var threaded = images.Length * 3 <= Environment.ProcessorCount;
        var whole = true;

        Parallel.For(0, images.Length, i =>
        {
            var part = places[i];

            if (!RowScaler.Scale(
                images[i], threaded, part.Left, part.Bottom, part.Width, part.Height, sheet,
                i % perRow * (cellWidth + SheetGap), tops[i / perRow], cellWidth, part.ToHeight))
            {
                Volatile.Write(ref whole, false);
            }
        });

        if (!whole)
        {
            return null;
        }

        var file = Png.Write(sheet);
        var path = located[^1];

        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllBytes(path, file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new Refusal("save_path_unusable", $"save_path '{target}' cannot be written: {e.Message}");
        }

        return new JsonObject
        {
            ["view"] = "sheet",
            ["width"] = width,
            ["height"] = height,
            ["bytes"] = file.Length,
            ["path"] = path.Replace('\\', '/'),
            ["columns"] = perRow,
        };
    }

    private readonly record struct Region(float X, float Y, float Width, float Height);

    /// <summary>The part of an image that goes on the sheet, in pixels from its bottom left, and its height there.</summary>
    private readonly record struct Part(int Left, int Bottom, int Width, int Height, int ToHeight);

    private static Part Place(Png image, Region region, int cellWidth)
    {
        static int Round(float value) => (int)Math.Round((double)value);

        var left = Math.Min(Round(region.X * image.Width), image.Width - 1);
        var top = Math.Min(Round(region.Y * image.Height), image.Height - 1);
        var width = Math.Clamp(Round(region.Width * image.Width), 1, image.Width - left);
        var height = Math.Clamp(Round(region.Height * image.Height), 1, image.Height - top);
        var scaled = Math.Max(1L, (long)Math.Round((double)height * cellWidth / width));
        RefuseOversized(cellWidth, scaled);
        return new Part(left, image.Height - top - height, width, height, (int)scaled);
    }

    private static void RefuseOversized(long width, long height)
    {
        if (width > MaxSheetEdge || height > MaxSheetEdge)
        {
            throw new Refusal(
                "invalid_params",
                $"The sheet would pass {MaxSheetEdge} pixels ({width}x{height}). Lower 'cell_width', change "
                + "'columns', or pass fewer images.");
        }
    }

    /// <summary>
    /// Makes paths absolute the way the Editor does, whose working directory is the project folder. Null when
    /// this machine cannot follow one, as with a Windows path under WSL.
    /// </summary>
    /// <param name="written">How many paths at the end are written rather than read.</param>
    private static string[]? Locate(string[] given, ParsedArgs parsed, CommandContext context, int written = 0)
    {
        string? project = null;
        var paths = new string[given.Length];

        for (var i = 0; i < given.Length; i++)
        {
            if (!OperatingSystem.IsWindows() && given[i].Contains('\\'))
            {
                return null;
            }

            if (!Path.IsPathFullyQualified(given[i]))
            {
                // The descriptor names the Assets folder.
                project ??= Path.GetDirectoryName(context.ResolveInstance(parsed).ProjectPath.TrimEnd('/', '\\')) ?? "";

                if (!Path.IsPathFullyQualified(project))
                {
                    return null;
                }
            }

            try
            {
                paths[i] = project is null ? Path.GetFullPath(given[i]) : Path.GetFullPath(given[i], project);
            }
            catch (ArgumentException)
            {
                return null;
            }

            if (i < given.Length - written && !File.Exists(paths[i]))
            {
                throw new Refusal(
                    "not_found",
                    $"No file at '{given[i]}'. Capture one with capture_screenshot and its save_path argument.");
            }
        }

        return paths;
    }

    /// <summary>Opens every image, or answers null when one is not a plain PNG.</summary>
    private static Png[]? Open(string[] paths)
    {
        var images = new Png?[paths.Length];

        Parallel.For(0, paths.Length, i =>
        {
            try
            {
                images[i] = Png.Open(File.ReadAllBytes(paths[i]));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left null, so that the Editor words the refusal.
            }
        });

        return images.Contains(null) ? null : images.OfType<Png>().ToArray();
    }

    private static bool Only(JsonObject args, params ReadOnlySpan<string> known)
    {
        foreach (var pair in args)
        {
            if (!known.Contains(pair.Key))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Text(JsonNode? node, out string text)
    {
        text = node is JsonValue value && value.TryGetValue<string>(out var found) ? found : "";
        return !string.IsNullOrWhiteSpace(text);
    }

    private static bool Texts(JsonNode? node, out string[] texts)
    {
        texts = [];

        if (node is not JsonArray list || list.Count == 0)
        {
            // One path may arrive as a plain string. A list written inside a string is for the Editor to read.
            if (!Text(node, out var only) || only.Contains(',') || only.StartsWith('['))
            {
                return false;
            }

            texts = [only];
            return true;
        }

        texts = new string[list.Count];

        for (var i = 0; i < texts.Length; i++)
        {
            if (!Text(list[i], out texts[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Whole(JsonNode? node, int fallback, out int number)
    {
        number = fallback;
        return node is null || (node.GetValueKind() == JsonValueKind.Number && int.TryParse(node.ToJsonString(), out number));
    }

    private static bool Crop(JsonNode? node, out Region region)
    {
        region = new Region(0f, 0f, 1f, 1f);

        if (node is null)
        {
            return true;
        }

        if (node is not JsonObject crop || !Only(crop, "x", "y", "width", "height")
            || !Fraction(crop["x"], 0f, out var x) || !Fraction(crop["y"], 0f, out var y)
            || !Fraction(crop["width"], 1f - x, out var width) || !Fraction(crop["height"], 1f - y, out var height))
        {
            return false;
        }

        region = new Region(x, y, width, height);
        return x >= 0f && y >= 0f && width > 0f && height > 0f && x + width <= 1.0001f && y + height <= 1.0001f;
    }

    private static bool Fraction(JsonNode? node, float fallback, out float number)
    {
        number = fallback;
        return node is null || (node.GetValueKind() == JsonValueKind.Number
            && float.TryParse(
                node.ToJsonString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out number));
    }
}
