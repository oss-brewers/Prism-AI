using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>An axis-aligned box in pixels of an image, with the origin at the top left.</summary>
/// <param name="X0">The left edge.</param>
/// <param name="Y0">The top edge.</param>
/// <param name="X1">The right edge.</param>
/// <param name="Y1">The bottom edge.</param>
public readonly record struct PixelBox(double X0, double Y0, double X1, double Y1)
{
    /// <summary>The width, never negative.</summary>
    public double Width => Math.Max(0, X1 - X0);

    /// <summary>The height, never negative.</summary>
    public double Height => Math.Max(0, Y1 - Y0);

    /// <summary>The area.</summary>
    public double Area => Width * Height;

    /// <summary>The horizontal centre.</summary>
    public double CentreX => (X0 + X1) / 2;

    /// <summary>The vertical centre.</summary>
    public double CentreY => (Y0 + Y1) / 2;

    /// <summary>The smallest box holding both.</summary>
    public PixelBox Union(PixelBox other) => new(Math.Min(X0, other.X0), Math.Min(Y0, other.Y0), Math.Max(X1, other.X1), Math.Max(Y1, other.Y1));

    /// <summary>The area both boxes cover.</summary>
    public double IntersectionArea(PixelBox other)
    {
        var width = Math.Min(X1, other.X1) - Math.Max(X0, other.X0);
        var height = Math.Min(Y1, other.Y1) - Math.Max(Y0, other.Y0);
        return width <= 0 || height <= 0 ? 0 : width * height;
    }

    /// <summary>The intersection over the union.</summary>
    public double IntersectionOverUnion(PixelBox other)
    {
        var intersection = IntersectionArea(other);
        var union = Area + other.Area - intersection;
        return union <= 0 ? 0 : intersection / union;
    }

    /// <summary>The share of this box that lies inside the other.</summary>
    public double CoveredBy(PixelBox other) => Area <= 0 ? 0 : IntersectionArea(other) / Area;

    /// <summary>True when the point lies inside.</summary>
    public bool Contains(double x, double y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;

    /// <summary>The box scaled by a factor on each axis.</summary>
    public PixelBox Scale(double factorX, double factorY) => new(X0 * factorX, Y0 * factorY, X1 * factorX, Y1 * factorY);

    /// <summary>The box moved.</summary>
    public PixelBox Offset(double dx, double dy) => new(X0 + dx, Y0 + dy, X1 + dx, Y1 + dy);

    /// <summary>The box grown on every side.</summary>
    public PixelBox Inflate(double by) => new(X0 - by, Y0 - by, X1 + by, Y1 + by);

    /// <summary>The box held inside an image of the size.</summary>
    public PixelBox Clamp(double width, double height) => new(Math.Clamp(X0, 0, width), Math.Clamp(Y0, 0, height), Math.Clamp(X1, 0, width), Math.Clamp(Y1, 0, height));

    /// <summary>The box in page points, for an image rendered at the resolution; a resolution of 0 keeps pixels.</summary>
    public BoundingBox ToPoints(int dpi)
    {
        var factor = dpi > 0 ? 72.0 / dpi : 1.0;
        return new BoundingBox(X0 * factor, Y0 * factor, X1 * factor, Y1 * factor);
    }
}
