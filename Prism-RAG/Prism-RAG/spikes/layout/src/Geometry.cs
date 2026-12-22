namespace LayoutSpike;

/// <summary>An axis-aligned box. Page boxes are in PDF points with the origin at the top left.</summary>
public readonly record struct Box(double X0, double Y0, double X1, double Y1)
{
    public double Width => Math.Max(0, X1 - X0);

    public double Height => Math.Max(0, Y1 - Y0);

    public double Area => Width * Height;

    public double CentreX => (X0 + X1) / 2;

    public double CentreY => (Y0 + Y1) / 2;

    public static Box FromSize(double x, double y, double width, double height) => new(x, y, x + width, y + height);

    public Box Union(Box other) => new(Math.Min(X0, other.X0), Math.Min(Y0, other.Y0), Math.Max(X1, other.X1), Math.Max(Y1, other.Y1));

    public double IntersectionArea(Box other)
    {
        var width = Math.Min(X1, other.X1) - Math.Max(X0, other.X0);
        var height = Math.Min(Y1, other.Y1) - Math.Max(Y0, other.Y0);
        return width <= 0 || height <= 0 ? 0 : width * height;
    }

    public double IoU(Box other)
    {
        var intersection = IntersectionArea(other);
        var union = Area + other.Area - intersection;
        return union <= 0 ? 0 : intersection / union;
    }

    /// <summary>The share of this box that lies inside <paramref name="other"/>.</summary>
    public double CoveredBy(Box other) => Area <= 0 ? 0 : IntersectionArea(other) / Area;

    public bool Contains(double x, double y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;

    public Box Scale(double factor) => new(X0 * factor, Y0 * factor, X1 * factor, Y1 * factor);

    public Box Scale(double factorX, double factorY) => new(X0 * factorX, Y0 * factorY, X1 * factorX, Y1 * factorY);

    public Box Offset(double dx, double dy) => new(X0 + dx, Y0 + dy, X1 + dx, Y1 + dy);

    public Box Inflate(double by) => new(X0 - by, Y0 - by, X1 + by, Y1 + by);

    public Box Clamp(double width, double height) => new(Math.Clamp(X0, 0, width), Math.Clamp(Y0, 0, height), Math.Clamp(X1, 0, width), Math.Clamp(Y1, 0, height));

    public static Box UnionOf(IEnumerable<Box> boxes)
    {
        Box? result = null;
        foreach (var box in boxes)
        {
            result = result is null ? box : result.Value.Union(box);
        }

        return result ?? default;
    }

    /// <summary>The bounding box of this box after a rotation by <paramref name="degrees"/> about a centre.</summary>
    public Box Rotate(double degrees, double centreX, double centreY)
    {
        var radians = degrees * Math.PI / 180;
        var (sin, cos) = Math.SinCos(radians);
        Span<(double X, double Y)> corners = [(X0, Y0), (X1, Y0), (X1, Y1), (X0, Y1)];
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (x, y) in corners)
        {
            var dx = x - centreX;
            var dy = y - centreY;
            var rx = centreX + (dx * cos) - (dy * sin);
            var ry = centreY + (dx * sin) + (dy * cos);
            minX = Math.Min(minX, rx);
            minY = Math.Min(minY, ry);
            maxX = Math.Max(maxX, rx);
            maxY = Math.Max(maxY, ry);
        }

        return new Box(minX, minY, maxX, maxY);
    }
}
