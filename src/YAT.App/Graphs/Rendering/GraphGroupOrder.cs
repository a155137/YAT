using System.Globalization;
using YAT.Application.Graphs;
using YAT.Domain.Enums;

namespace YAT.app.Graphs.Rendering;

// The order a graph's groups are drawn in (Task #059): one order for its legend, its colours and which series is drawn
// over which, since all three follow a series' place. Groups of a text column keep the order they are first seen in the
// rows; groups of a numeric column go from the smallest value up, whatever order the rows hold them in, with the
// "(Missing)" group of rows without a value last. Groups of a text SITE column (FT-S01) sort numeric SITE strings by
// numeric value (preserving distinct strings/leading zeros and first-seen order on ties), followed by non-numeric
// values in first-seen order, with "(Missing)" last. Every builder that splits observations by group puts the groups
// it found in this order, so the graph types, the statistics panel and the panels of a graph (Task #058) agree.
//
// Only the groups found are ordered - a group is still one with observations the graph keeps - and the order is the same
// for the same groups however the rows were filtered or sorted.
public static class GraphGroupOrder
{
    public static bool IsSiteColumn(GraphColumnInfo? column) =>
        column?.SemanticType == ColumnSemanticType.Site;

    public static bool TryParseSiteNumber(string? text, out double number)
    {
        if (!string.IsNullOrWhiteSpace(text)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            && double.IsFinite(number))
        {
            return true;
        }

        number = 0;
        return false;
    }

    // The groups found, in the order they are drawn. byNumber holds each number's group, and is null unless the groups
    // were numbers; missing is the group of rows without a value, if there was one. Without numbers nothing moves.
    public static List<T> Arrange<T>(List<T> found, IReadOnlyDictionary<double, T>? byNumber, T? missing)
        where T : class =>
        Arrange(found, byNumber, missing, groupColumn: null, labelOf: null);

    public static List<T> Arrange<T>(
        List<T> found,
        IReadOnlyDictionary<double, T>? byNumber,
        T? missing,
        GraphColumnInfo? groupColumn,
        Func<T, string>? labelOf)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(found);
        if (byNumber is not null)
        {
            List<T> ordered = [.. byNumber.OrderBy(entry => entry.Key).Select(entry => entry.Value)];
            if (missing is not null)
            {
                ordered.Add(missing);
            }

            return ordered;
        }

        if (IsSiteColumn(groupColumn) && labelOf is not null && found.Count > 1)
        {
            var missingIndex = missing is null ? -1 : found.IndexOf(missing);
            var labels = found.Select(labelOf).ToArray();
            var order = OrderSiteText(labels, missingIndex);
            return [.. order.Select(i => found[i])];
        }

        return found;
    }

    // The same for groups found as places 0..count-1 (byNumber: each number's place, missing: the missing group's place
    // or -1): the places in the order they are drawn.
    public static int[] Order(int count, IReadOnlyDictionary<double, int>? byNumber, int missing) =>
        Order(count, byNumber, missing, groupColumn: null, labels: null);

    public static int[] Order(
        int count,
        IReadOnlyDictionary<double, int>? byNumber,
        int missing,
        GraphColumnInfo? groupColumn,
        IReadOnlyList<string>? labels)
    {
        if (byNumber is not null)
        {
            int[] ordered = [.. byNumber.OrderBy(entry => entry.Key).Select(entry => entry.Value), .. missing >= 0 ? [missing] : Array.Empty<int>()];
            return ordered;
        }

        if (IsSiteColumn(groupColumn) && labels is not null && labels.Count == count && count > 1)
        {
            return OrderSiteText(labels, missing);
        }

        return [.. Enumerable.Range(0, count)];
    }

    public static int[] OrderSiteText(IReadOnlyList<string> labels, int missing)
    {
        var numeric = new List<(double Number, int FirstSeen, int Index)>();
        var nonNumeric = new List<int>();
        for (var i = 0; i < labels.Count; i++)
        {
            if (i == missing)
            {
                continue;
            }

            if (TryParseSiteNumber(labels[i], out var number))
            {
                numeric.Add((number, i, i));
            }
            else
            {
                nonNumeric.Add(i);
            }
        }

        numeric.Sort(static (a, b) =>
        {
            var cmp = a.Number.CompareTo(b.Number);
            return cmp != 0 ? cmp : a.FirstSeen.CompareTo(b.FirstSeen);
        });

        var result = new List<int>(labels.Count);
        foreach (var item in numeric)
        {
            result.Add(item.Index);
        }
        result.AddRange(nonNumeric);
        if (missing >= 0)
        {
            result.Add(missing);
        }

        return [.. result];
    }
}
