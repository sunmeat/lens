using System.Collections.Immutable;
using System.Text;
using System.Xml.Linq;

namespace Sunmeat.Lens;

/// <summary>Colors for an SVG diagram. Colors use six hexadecimal RGB digits.</summary>
public sealed record LensTheme(string Canvas, string Surface, string Ink, string Muted, string Line, string Accent)
{
    /// <summary>Balanced indigo on a light canvas.</summary>
    public static LensTheme Default { get; } = new("#F4F6FD", "#FFFFFF", "#182440", "#506083", "#7887A7", "#4C52CC");
    /// <summary>A neutral light palette.</summary>
    public static LensTheme Light { get; } = new("#FAFAFB", "#FFFFFF", "#161C2B", "#4D5A71", "#708095", "#315FBB");
    /// <summary>A high-contrast dark palette.</summary>
    public static LensTheme Dark { get; } = new("#101728", "#192438", "#F2F5FF", "#BCC8E2", "#A8B5D2", "#9EA9F7");
    /// <summary>A teal-accented palette.</summary>
    public static LensTheme Modern { get; } = new("#EBF8F8", "#FFFFFF", "#18363C", "#435E68", "#577787", "#087E86");
    /// <summary>A restrained grayscale palette.</summary>
    public static LensTheme Minimal { get; } = new("#F9F9F9", "#FFFFFF", "#161616", "#515151", "#777777", "#343434");
    /// <summary>A warm paper palette.</summary>
    public static LensTheme ClassicUml { get; } = new("#FAF7E9", "#FFFDF2", "#2C2417", "#615133", "#736950", "#57401F");
    /// <summary>A violet-accented dark palette.</summary>
    public static LensTheme Dracula { get; } = new("#22212D", "#312E40", "#F7F5FD", "#C9C0E1", "#A99FBE", "#CA9DF7");
    /// <summary>A cool slate palette.</summary>
    public static LensTheme Nord { get; } = new("#2E3440", "#3B4252", "#ECEFF4", "#D8DEE9", "#AEBADB", "#88C0D0");
    /// <summary>A muted cyan and cream palette.</summary>
    public static LensTheme Solarized { get; } = new("#FDF6E3", "#FFFBED", "#193D46", "#526B70", "#647C80", "#086B74");
    /// <summary>A vivid cyan on midnight palette.</summary>
    public static LensTheme Cyberpunk { get; } = new("#100E20", "#211B39", "#F7F0FF", "#D2BFEC", "#BCA7EC", "#4DEEEA");
    /// <summary>A navy technical drawing palette.</summary>
    public static LensTheme Blueprint { get; } = new("#102C58", "#173764", "#F5F9FF", "#C9E2FD", "#A7CEF4", "#7BD8FF");
    /// <summary>A soft plum palette.</summary>
    public static LensTheme Pastel { get; } = new("#F8EFF9", "#FFFFFF", "#362741", "#675171", "#8F749A", "#823E83");
    /// <summary>A black-and-white print palette.</summary>
    public static LensTheme Monochrome { get; } = new("#FFFFFF", "#FFFFFF", "#101010", "#303030", "#262626", "#101010");
    /// <summary>A bright, high-contrast instructional palette.</summary>
    public static LensTheme Educational { get; } = new("#ECF6FF", "#FFFFFF", "#15335E", "#3F5778", "#5C7696", "#2C55C9");

    internal void Validate()
    {
        foreach (var color in new[] { Canvas, Surface, Ink, Muted, Line, Accent })
            if (color is null || color.Length != 7 || color[0] != '#' || !color.AsSpan(1).ToArray().All(Uri.IsHexDigit))
                throw new ArgumentException("Diagram colors must be six-digit hexadecimal RGB values.");
    }
}

/// <summary>The geometry and content of a bounded diagram.</summary>
public sealed record UmlOptions
{
    /// <summary>The diagram's title.</summary>
    public string Title { get; init; } = "";
    /// <summary>The SVG palette.</summary>
    public LensTheme Theme { get; init; } = LensTheme.Default;
    /// <summary>Includes non-public members.</summary>
    public bool IncludePrivateMembers { get; init; }
    /// <summary>Includes inherited runtime declarations.</summary>
    public bool IncludeInheritedMembers { get; init; }
    /// <summary>Includes related runtime types from the same assembly.</summary>
    public bool IncludeRelatedTypes { get; init; }
    /// <summary>Maximum related-type traversal depth.</summary>
    public int MaxDepth { get; init; } = 3;
    /// <summary>Maximum number of displayed nodes.</summary>
    public int MaxNodes { get; init; } = 100;
    /// <summary>Maximum number of displayed member rows per node.</summary>
    public int MaxMembersPerNode { get; init; } = 16;
    /// <summary>Includes fields.</summary>
    public bool ShowFields { get; init; } = true;
    /// <summary>Includes properties and indexers.</summary>
    public bool ShowProperties { get; init; } = true;
    /// <summary>Includes methods.</summary>
    public bool ShowMethods { get; init; } = true;
    /// <summary>Includes constructors.</summary>
    public bool ShowConstructors { get; init; } = true;
    /// <summary>Includes events.</summary>
    public bool ShowEvents { get; init; } = true;
    /// <summary>Includes type-level attribute names.</summary>
    public bool ShowAttributes { get; init; }
    /// <summary>Displays generic constraints.</summary>
    public bool ShowGenericConstraints { get; init; } = true;
    /// <summary>Filters displayed relationships. An empty array accepts all.</summary>
    public ImmutableArray<LensRelationship> Relationships { get; init; } = [];

    /// <summary>A compact public-type-and-relationships profile.</summary>
    public static UmlOptions Minimal => new() { MaxMembersPerNode = 0 };
    /// <summary>A profile with private members, attributes and more member rows.</summary>
    public static UmlOptions Detailed => new() { IncludePrivateMembers = true, ShowAttributes = true, MaxMembersPerNode = 30 };
    /// <summary>A compact teaching profile with its own palette.</summary>
    public static UmlOptions Educational => new() { Theme = LensTheme.Educational, MaxMembersPerNode = 12 };

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Theme);
        ArgumentNullException.ThrowIfNull(Title);
        Theme.Validate();
        if (MaxDepth is < 0 or > 64) throw new ArgumentOutOfRangeException(nameof(MaxDepth));
        if (MaxNodes is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(MaxNodes));
        if (MaxMembersPerNode is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(MaxMembersPerNode));
    }
}

/// <summary>The displayed contents of one diagram node.</summary>
public sealed record LensDiagramNode(string Id, string Label, string Stereotype, string Group, ImmutableArray<string> Rows);

/// <summary>A class, object or grouped diagram with several export formats.</summary>
public sealed class LensDiagram
{
    private readonly UmlOptions options;

    private LensDiagram(string title, string diagramKind, IEnumerable<LensDiagramNode> nodes, IEnumerable<LensEdge> edges,
        UmlOptions options, bool partial)
    {
        options.Validate();
        this.options = options;
        Title = options.Title.Length == 0 ? title : options.Title;
        Kind = diagramKind;
        var candidates = nodes.DistinctBy(node => node.Id).Take(options.MaxNodes + 1).ToArray();
        Nodes = candidates.Take(options.MaxNodes).ToImmutableArray();
        var graph = new LensGraph(Nodes.Select(node => node.Id), edges.Where(edge =>
            options.Relationships.IsEmpty || options.Relationships.Contains(edge.Kind)), partial || candidates.Length > options.MaxNodes, 2_500);
        Edges = graph.Edges;
        IsPartial = graph.IsPartial;
    }

    /// <summary>The diagram title.</summary>
    public string Title { get; }
    /// <summary>The diagram type.</summary>
    public string Kind { get; }
    /// <summary>Displayed nodes.</summary>
    public ImmutableArray<LensDiagramNode> Nodes { get; }
    /// <summary>Displayed edges.</summary>
    public ImmutableArray<LensEdge> Edges { get; }
    /// <summary>Whether a result or rendering budget limits the diagram.</summary>
    public bool IsPartial { get; }
    /// <summary>Diagram JSON schema version.</summary>
    public int SchemaVersion => 1;

    /// <summary>Returns a diagram using a different SVG theme.</summary>
    public LensDiagram WithTheme(LensTheme theme) => new(Title, Kind, Nodes, Edges, options with { Theme = theme, Title = Title }, IsPartial);

    internal static LensDiagram Classes(LensModel model, UmlOptions options)
    {
        options.Validate();
        var graph = model.DependencyGraph();
        var nodes = model.Types.OrderBy(type => type.Id, StringComparer.Ordinal).Select(type =>
        {
            var rows = new List<string>();
            if (type.EnumStorage is { } storage) rows.Add("underlying: " + storage.Display);
            if (options.ShowGenericConstraints)
                rows.AddRange(type.GenericParameters.Where(p => !p.Constraints.IsEmpty)
                    .Select(p => "where " + p.Name + " : " + string.Join(", ", p.Constraints)));
            if (options.ShowAttributes) rows.AddRange(type.Attributes.Select(attribute => "[" + attribute.TypeName + "]"));
            var members = type.Members.Where(member => Visible(member, options)).ToArray();
            if (options.MaxMembersPerNode != 0)
            {
                rows.AddRange(members.Take(options.MaxMembersPerNode).Select(member =>
                    Visibility(member.Access) + " " + (member.Modifiers.Contains("static") ? "{static} " : "") +
                    (member.Kind == LensMemberKind.Event ? "event " : "") + member.Signature));
                if (members.Length > options.MaxMembersPerNode) rows.Add("… +" + (members.Length - options.MaxMembersPerNode));
            }
            var stereotype = string.Join(" ", type.Modifiers.Where(modifier => modifier != "sealed").Append(type.Kind.ToString().ToLowerInvariant()));
            return new LensDiagramNode(type.Id, type.Name, stereotype, type.Namespace, rows.ToImmutableArray());
        });
        return new("Class diagram", "class", nodes, graph.Edges, options, graph.IsPartial);
    }

    private static string Visibility(LensAccess access) => access switch
    {
        LensAccess.Public => "+",
        LensAccess.Protected or LensAccess.ProtectedInternal or LensAccess.PrivateProtected => "#",
        LensAccess.Internal => "~",
        _ => "-"
    };

    private static bool Visible(LensMember member, UmlOptions options) =>
        (options.IncludePrivateMembers || RuntimeInspector.Visible(member.Access)) &&
        (options.IncludeInheritedMembers || !member.Modifiers.Contains("inherited")) && member.Kind switch
        {
            LensMemberKind.Field => options.ShowFields,
            LensMemberKind.Property => options.ShowProperties,
            LensMemberKind.Method => options.ShowMethods,
            LensMemberKind.Constructor => options.ShowConstructors,
            LensMemberKind.Event => options.ShowEvents,
            _ => false
        };

    internal static LensDiagram Namespaces(LensModel model, UmlOptions options) =>
        Grouped(model, type => type.Namespace.Length == 0 ? "(global)" : type.Namespace, "Namespace dependencies", "package", options);

    internal static LensDiagram Grouped(LensModel model, Func<LensType, string> group, string title, string kind, UmlOptions options)
    {
        var graph = LensGraph.Group(model, group);
        return new(title, kind, graph.Nodes.Select(name => new LensDiagramNode(name, name, kind, "", [])), graph.Edges, options, graph.IsPartial);
    }

    internal static LensDiagram Objects(LensObject model, UmlOptions options)
    {
        options.Validate();
        var nodes = new List<LensDiagramNode>();
        var edges = new List<LensEdge>();
        var pending = new Stack<(LensValue Node, int? Parent)>();
        pending.Push((model.Root, null));
        while (pending.TryPop(out var entry) && nodes.Count <= options.MaxNodes)
        {
            var node = entry.Node;
            if (node.Identity is not int id) continue;
            if (entry.Parent is int parent)
                edges.Add(new(Id(parent), Id(id), LensRelationship.Reference, node.Name));
            if (node.Kind == LensValueKind.Reference) continue;
            nodes.Add(new(Id(id), node.Name + " : " + node.Type, "object", "",
                node.Children.Where(child => child.Identity is null).Take(options.MaxMembersPerNode)
                    .Select(child => child.Name + " = " + (child.Value ?? child.Kind.ToString())).ToImmutableArray()));
            foreach (var child in node.Children.Reverse()) pending.Push((child, id));
        }
        if (nodes.Count == 0) nodes.Add(new("root", model.Root.Name, "object", "", [model.Root.Value ?? model.Root.Kind.ToString()]));
        return new("Object diagram", "object", nodes, edges, options, model.IsPartial);

        static string Id(int value) => "object-" + value;
    }

    /// <summary>Renders standalone SVG without using an external renderer.</summary>
    public string ToSvg() => SvgRenderer.Render(this, options.Theme);

    /// <summary>Exports editable PlantUML syntax with stable aliases.</summary>
    public string ToPlantUml()
    {
        var aliases = Aliases("T");
        var text = new StringBuilder("@startuml\n");
        foreach (var node in Nodes)
        {
            var keyword = Kind == "object" ? "object" : Kind == "package" ? "package" : Kind == "component" ? "component" :
                node.Stereotype.EndsWith("interface", StringComparison.Ordinal) ? "interface" :
                node.Stereotype.EndsWith("enum", StringComparison.Ordinal) ? "enum" : "class";
            text.Append(keyword).Append(" \"").Append(DiagramSyntax.Safe(node.Label)).Append("\" as ").Append(aliases[node.Id]);
            if (node.Rows.IsEmpty) text.Append('\n');
            else text.Append(" {\n  ").AppendJoin("\n  ", node.Rows.Select(DiagramSyntax.Safe)).Append("\n}\n");
        }
        foreach (var edge in Edges)
            text.Append(aliases[edge.From]).Append(' ').Append(DiagramSyntax.Arrow(edge.Kind)).Append(' ').Append(aliases[edge.To]).Append('\n');
        return text.Append("@enduml\n").ToString();
    }

    /// <summary>Exports Mermaid class or flowchart syntax.</summary>
    public string ToMermaid()
    {
        var aliases = Aliases("T");
        var text = new StringBuilder(Kind == "class" ? "classDiagram\n" : "flowchart TD\n");
        foreach (var node in Nodes)
        {
            var label = DiagramSyntax.Safe(node.Label);
            if (Kind == "class")
            {
                text.Append("  class ").Append(aliases[node.Id]).Append("[\"").Append(label).Append("\"]");
                if (node.Rows.IsEmpty) text.Append('\n');
                else text.Append(" {\n    ").AppendJoin("\n    ", node.Rows.Select(DiagramSyntax.Safe)).Append("\n  }\n");
            }
            else text.Append("  ").Append(aliases[node.Id]).Append("[\"").Append(label).Append("\"]\n");
        }
        foreach (var edge in Edges)
            text.Append("  ").Append(aliases[edge.From]).Append(' ').Append(Kind == "class" ? DiagramSyntax.Arrow(edge.Kind) : "-->")
                .Append(' ').Append(aliases[edge.To]).Append('\n');
        return text.ToString();
    }

    /// <summary>Exports a Graphviz DOT dependency graph.</summary>
    public string ToDot()
    {
        var aliases = Aliases("n");
        var text = new StringBuilder("digraph Lens {\n  node [shape=box];\n");
        foreach (var node in Nodes)
            text.Append("  ").Append(aliases[node.Id]).Append(" [label=\"").Append(DiagramSyntax.Dot(node.Label)).Append("\"];\n");
        foreach (var edge in Edges)
            text.Append("  ").Append(aliases[edge.From]).Append(" -> ").Append(aliases[edge.To]).Append(" [label=\"").Append(edge.Kind).Append("\"];\n");
        return text.Append("}\n").ToString();
    }

    /// <summary>Writes an SVG, PlantUML, Mermaid, DOT, JSON, Markdown, HTML, GraphML or DGML file.</summary>
    public void Save(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".json")
        {
            LensFiles.Json(path, this);
            return;
        }
        var content = extension switch
        {
            ".svg" => ToSvg(),
            ".puml" => ToPlantUml(),
            ".mmd" => ToMermaid(),
            ".dot" => ToDot(),
            ".md" => "```mermaid\n" + ToMermaid() + "```\n",
            ".html" => LensReport.DiagramHtml(this),
            ".graphml" => GraphXml(false),
            ".dgml" => GraphXml(true),
            _ => throw new ArgumentException("The file extension does not select a supported diagram format.", nameof(path))
        };
        File.WriteAllText(path, content);
    }

    private Dictionary<string, string> Aliases(string prefix) => Nodes.Select((node, index) => (node.Id, Name: prefix + index))
        .ToDictionary(item => item.Id, item => item.Name, StringComparer.Ordinal);

    private string GraphXml(bool dgml)
    {
        var aliases = Aliases("n");
        XNamespace ns = dgml ? "http://schemas.microsoft.com/vs/2009/dgml" : "http://graphml.graphdrawing.org/xmlns";
        if (dgml)
            return new XElement(ns + "DirectedGraph",
                new XElement(ns + "Nodes", Nodes.Select(node => new XElement(ns + "Node",
                    new XAttribute("Id", aliases[node.Id]), new XAttribute("Label", TextSafety.Xml(node.Label))))),
                new XElement(ns + "Links", Edges.Select(edge => new XElement(ns + "Link", new XAttribute("Source", aliases[edge.From]),
                    new XAttribute("Target", aliases[edge.To]), new XAttribute("Label", edge.Kind))))).ToString();
        return new XElement(ns + "graphml", new XElement(ns + "key", new XAttribute("id", "label"), new XAttribute("for", "node"),
                new XAttribute("attr.name", "label"), new XAttribute("attr.type", "string")),
            new XElement(ns + "key", new XAttribute("id", "kind"), new XAttribute("for", "edge"),
                new XAttribute("attr.name", "kind"), new XAttribute("attr.type", "string")),
            new XElement(ns + "graph", new XAttribute("id", "lens"), new XAttribute("edgedefault", "directed"),
                Nodes.Select(node => new XElement(ns + "node", new XAttribute("id", aliases[node.Id]),
                    new XElement(ns + "data", new XAttribute("key", "label"), TextSafety.Xml(node.Label)))),
                Edges.Select(edge => new XElement(ns + "edge", new XAttribute("source", aliases[edge.From]),
                    new XAttribute("target", aliases[edge.To]), new XElement(ns + "data", new XAttribute("key", "kind"), edge.Kind))))).ToString();
    }
}

internal static class DiagramSyntax
{
    internal static string Arrow(LensRelationship kind) => kind switch
    {
        LensRelationship.Inherits => "--|>",
        LensRelationship.Implements => "..|>",
        LensRelationship.Dependency or LensRelationship.Calls => "..>",
        LensRelationship.NestedIn => "..>",
        _ => "-->"
    };

    internal static string Safe(string value) => string.Concat(TextSafety.Terminal(value).Replace("\n", " ", StringComparison.Ordinal)
        .Replace("<", "‹", StringComparison.Ordinal).Replace(">", "›", StringComparison.Ordinal)
        .Where(ch => ch is not ('!' or '@' or '{' or '}' or '[' or ']' or '|' or '"' or '\\' or '`' or '#')));

    internal static string Dot(string value) => TextSafety.Terminal(value).Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
}
