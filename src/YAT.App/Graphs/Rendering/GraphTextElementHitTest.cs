using SkiaSharp;
using YAT.Application.Graphs;

namespace YAT.app.Graphs.Rendering;

public sealed record GraphTextElementGeometry(GraphFontElement Element, SKRect Bounds);

public static class GraphTextElementHitTest
{
    public const float Padding = 2f;

    public static GraphFontElement? Find(IReadOnlyList<GraphTextElementGeometry> elements, SKPoint point)
    {
        ArgumentNullException.ThrowIfNull(elements);

        foreach (var element in elements)
        {
            var hit = element.Bounds;
            hit.Inflate(Padding, Padding);
            if (hit.Contains(point))
            {
                return element.Element;
            }
        }

        return null;
    }
}
