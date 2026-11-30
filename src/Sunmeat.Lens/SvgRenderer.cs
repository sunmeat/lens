using System.Globalization;
using System.Xml.Linq;

namespace Sunmeat.Lens;

internal static class SvgRenderer
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private const int Margin = 28;
    private const int Start = 82;
    private const int Column = 338;
    private const int BoxWidth = 292;
    private const int ColumnsPerRow = 4;
    private const int Gutter = 44;
    private const int Header = 63;
    private const int RowHeight = 18;

    internal static string Render(LensDiagram diagram, LensTheme theme)
    {
        var rows = Ranks(diagram).GroupBy(pair => pair.Rank).OrderBy(group => group.Key)
            .SelectMany(group => group.OrderBy(pair => pair.Node.Group, StringComparer.Ordinal).ThenBy(pair => pair.Node.Label, StringComparer.Ordinal)
                .ThenBy(pair => pair.Node.Id, StringComparer.Ordinal).Select(pair => pair.Node).Chunk(ColumnsPerRow)).ToArray();
        var boxes = new Dictionary<string, Box>(StringComparer.Ordinal);
        var y = Start;
        var columns = Math.Max(1, rows.Select(row => row.Length).DefaultIfEmpty(0).Max());
        for (var row = 0; row < rows.Length; row++)
        {
            var top = y;
            var memberLines = rows[row].Select(node => node.Rows.SelectMany(value =>
                Wrap(value).Select(line => (Text: line, Full: value))).ToArray()).ToArray();
            var height = memberLines.Max(lines => Height(lines.Length));
            for (var col = 0; col < rows[row].Length; col++)
            {
                var node = rows[row][col];
                var lines = memberLines[col];
                boxes.Add(node.Id, new(node, Margin + col * Column, top, Height(lines.Length), row, top + height, lines));
            }
            y += height + Gutter;
        }

        var width = Margin * 2 + Column * columns + 30;
        var heightTotal = Math.Max(142, y);
        var root = new XElement(Svg + "svg", new XAttribute("viewBox", FormattableString.Invariant($"0 0 {width} {heightTotal}")),
            A("width", width), A("height", heightTotal), A("role", "img"), A("aria-label", TextSafety.Xml(diagram.Title)),
            new XElement(Svg + "title", TextSafety.Xml(diagram.Title)),
            new XElement(Svg + "desc", $"{diagram.Nodes.Length} nodes, {diagram.Edges.Length} relationships."),
            new XElement(Svg + "defs", Marker("lens-triangle", "M 1 1 L 11 6 L 1 11 Z", theme.Surface, theme.Line),
                Marker("lens-arrow", "M 2 2 L 10 6 L 2 10", "none", theme.Line)),
            new XElement(Svg + "rect", A("width", width), A("height", heightTotal), A("fill", theme.Canvas)),
            Label(Margin, 27, "SUNMEAT  /  LENS", theme.Accent, 10, bold: true),
            Label(Margin, 56, Trim(diagram.Title, 78), theme.Ink, 21, bold: true));
        var visibleEdges = diagram.Edges.GroupBy(edge => (edge.From, edge.To, edge.Kind)).Select(group => group.First());
        var slot = 0;
        foreach (var edge in visibleEdges)
        {
            var from = boxes[edge.From];
            var to = boxes[edge.To];
            var port = 30 + slot++ % 8 * 29;
            var path = Route(from, to, width - Margin - slot % 6 * 4, port);
            var vertices = new XElement(Svg + "path", A("d", path), A("fill", "none"), A("stroke", theme.Line),
                A("stroke-width", "1.25"), A("marker-end", edge.Kind is LensRelationship.Inherits or LensRelationship.Implements ?
                    "url(#lens-triangle)" : "url(#lens-arrow)"), new XElement(Svg + "title",
                    TextSafety.Xml(edge.Kind + ": " + from.Node.Label + " → " + to.Node.Label + (edge.Evidence is null ? "" : " (" + edge.Evidence + ")"))));
            if (edge.Kind is LensRelationship.Implements or LensRelationship.Dependency or LensRelationship.Calls or LensRelationship.NestedIn)
                vertices.Add(A("stroke-dasharray", "5 4"));
            root.Add(vertices);
        }
        foreach (var box in boxes.Values) root.Add(Draw(box, theme));
        if (diagram.IsPartial) root.Add(Label(width - 118, 27, "PARTIAL VIEW", theme.Muted, 10, bold: true));
        if (boxes.Count == 0) root.Add(Label(Margin, 105, "No nodes", theme.Muted, 13));
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement Draw(Box box, LensTheme theme)
    {
        var node = box.Node;
        var group = new XElement(Svg + "g", A("data-node", TextSafety.Xml(node.Id)), A("tabindex", 0), A("role", "group"),
            new XElement(Svg + "title", TextSafety.Xml(node.Label)),
            new XElement(Svg + "rect", A("x", box.X), A("y", box.Y), A("rx", 10),
                A("width", BoxWidth), A("height", box.Height), A("fill", theme.Surface), A("stroke", theme.Line)),
            new XElement(Svg + "rect", A("x", box.X + 12), A("y", box.Y + 11), A("width", 3), A("height", 43), A("rx", 1.5), A("fill", theme.Accent)),
            Label(box.X + 22, box.Y + 20, "«" + Trim(node.Stereotype, 36) + "»", theme.Accent, 10, bold: true),
            Label(box.X + 22, box.Y + 39, Trim(node.Label, 32), theme.Ink, 15, bold: true));
        if (node.Group.Length != 0) group.Add(Label(box.X + 22, box.Y + 54, Trim(node.Group, 44), theme.Muted, 9));
        if (box.Lines.Length != 0)
        {
            group.Add(new XElement(Svg + "line", A("x1", box.X), A("x2", box.X + BoxWidth), A("y1", box.Y + Header),
                A("y2", box.Y + Header), A("stroke", theme.Line), A("stroke-opacity", "0.4")));
            for (var i = 0; i < box.Lines.Length; i++)
            {
                var line = box.Lines[i];
                var label = Label(box.X + 13, box.Y + Header + 15 + i * RowHeight, line.Text, theme.Ink, 10);
                label.Add(A("font-family", "monospace"));
                group.Add(new XElement(Svg + "g", new XElement(Svg + "title", TextSafety.Xml(line.Full)), label));
            }
        }
        return group;
    }

    private static int Height(int rowCount) => Header + rowCount * RowHeight + 5;

    private static IEnumerable<string> Wrap(string value)
    {
        const int width = 42;
        for (var part = 0; part < 2; part++)
        {
            var offsets = StringInfo.ParseCombiningCharacters(value);
            if (offsets.Length <= width)
            {
                yield return value;
                yield break;
            }
            var cut = offsets[width];
            var space = value.LastIndexOf(' ', cut - 1);
            if (space > offsets[width / 2]) cut = space;
            yield return value[..cut].TrimEnd();
            value = value[cut..].TrimStart();
        }
        if (value.Length > 0) yield return Trim(value, width);
    }

    private static IEnumerable<(LensDiagramNode Node, int Rank)> Ranks(LensDiagram diagram)
    {
        var hierarchy = diagram.Edges.Where(edge => edge.Kind is LensRelationship.Inherits or LensRelationship.Implements)
            .Select(edge => (edge.From, edge.To)).Distinct().ToArray();
        var children = hierarchy.ToLookup(edge => edge.To, edge => edge.From);
        var counts = hierarchy.ToLookup(edge => edge.From);
        var predecessors = diagram.Nodes.ToDictionary(node => node.Id, node => counts[node.Id].Count(), StringComparer.Ordinal);
        var ranks = diagram.Nodes.ToDictionary(node => node.Id, _ => 0, StringComparer.Ordinal);
        var roots = new Queue<string>(diagram.Nodes.Select(node => node.Id).Where(id => predecessors[id] == 0));
        while (roots.TryDequeue(out var parent))
        {
            foreach (var child in children[parent])
            {
                ranks[child] = Math.Max(ranks[child], ranks[parent] + 1);
                if (--predecessors[child] == 0) roots.Enqueue(child);
            }
        }
        return diagram.Nodes.Select(node => (node, ranks[node.Id]));
    }

    private static string Route(Box from, Box to, int side, int port)
    {
        var fromX = from.X + port;
        var toX = to.X + port + 6;
        if (from.Row == to.Row)
        {
            var bottom = from.RowBottom + 17 + port % 13;
            return FormattableString.Invariant($"M {fromX} {from.Bottom} V {bottom} H {toX} V {to.Bottom}");
        }
        var down = from.Row < to.Row;
        var fromY = down ? from.Bottom : from.Y;
        var toY = down ? to.Y : to.Bottom;
        if (Math.Abs(from.Row - to.Row) == 1)
        {
            var gap = (down ? from.RowBottom : to.RowBottom) + 14 + port % 15;
            return FormattableString.Invariant($"M {fromX} {fromY} V {gap} H {toX} V {toY}");
        }
        var exit = down ? from.RowBottom + 12 + port % 9 : from.Y - 12 - port % 9;
        var entry = down ? to.Y - 12 - port % 9 : to.RowBottom + 12 + port % 9;
        return FormattableString.Invariant($"M {fromX} {fromY} V {exit} H {side} V {entry} H {toX} V {toY}");
    }

    private static XElement Marker(string id, string path, string fill, string line) => new(Svg + "marker",
        A("id", id), A("viewBox", "0 0 12 12"), A("markerWidth", 11), A("markerHeight", 11),
        A("refX", 11), A("refY", 6), A("orient", "auto"), A("markerUnits", "userSpaceOnUse"),
        new XElement(Svg + "path", A("d", path), A("fill", fill), A("stroke", line)));

    private static XElement Label(int x, int y, string value, string color, int size, bool bold = false)
    {
        var node = new XElement(Svg + "text", A("x", x), A("y", y), A("fill", color), A("font-size", size),
            TextSafety.Xml(value));
        if (bold) node.Add(A("font-weight", "650"));
        if (size != 10 || bold) node.Add(A("font-family", "Arial, sans-serif"));
        return node;
    }

    private static XAttribute A(string name, object value) => new(name,
        value is IFormattable number ? number.ToString(null, CultureInfo.InvariantCulture) : value);

    private static string Trim(string value, int length)
    {
        var positions = StringInfo.ParseCombiningCharacters(value);
        return positions.Length <= length ? value : value[..positions[length - 1]] + "…";
    }

    private sealed record Box(LensDiagramNode Node, int X, int Y, int Height, int Row, int RowBottom, (string Text, string Full)[] Lines)
    {
        internal int Bottom => Y + Height;
    }
}
