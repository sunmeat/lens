using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sunmeat.Lens;

/// <summary>The input from which a model was derived.</summary>
public enum LensOrigin
{
    /// <summary>Already loaded CLR types.</summary>
    Runtime,
    /// <summary>PE and ECMA-335 metadata read without loading an assembly.</summary>
    Metadata,
    /// <summary>C# source and compiler symbols.</summary>
    Source
}

/// <summary>The primary kind of a type.</summary>
public enum LensTypeKind
{
    /// <summary>A reference type.</summary>
    Class,
    /// <summary>An interface contract.</summary>
    Interface,
    /// <summary>A value type.</summary>
    Struct,
    /// <summary>An enumeration.</summary>
    Enum,
    /// <summary>A delegate type.</summary>
    Delegate,
    /// <summary>A constructed shape such as an array or pointer.</summary>
    Shape
}

/// <summary>A declared member kind.</summary>
public enum LensMemberKind
{
    /// <summary>A field or enum literal.</summary>
    Field,
    /// <summary>A property or indexer.</summary>
    Property,
    /// <summary>A method or operator.</summary>
    Method,
    /// <summary>A constructor.</summary>
    Constructor,
    /// <summary>An event.</summary>
    Event
}

/// <summary>CLR visibility represented in C# terms.</summary>
public enum LensAccess
{
    /// <summary>Visible inside the declaring type.</summary>
    Private,
    /// <summary>Visible to derived types in the assembly.</summary>
    PrivateProtected,
    /// <summary>Visible in the assembly.</summary>
    Internal,
    /// <summary>Visible to derived types.</summary>
    Protected,
    /// <summary>Visible in the assembly or to derived types.</summary>
    ProtectedInternal,
    /// <summary>Publicly visible.</summary>
    Public
}

/// <summary>The significance of a diagnostic.</summary>
public enum LensSeverity
{
    /// <summary>Context for reading the analysis.</summary>
    Info,
    /// <summary>A heuristic finding or review candidate.</summary>
    Suggestion,
    /// <summary>A limitation or policy finding.</summary>
    Warning,
    /// <summary>An input or analysis error.</summary>
    Error
}

/// <summary>A one-based source position.</summary>
public sealed record LensLocation(string Path, int Line, int Column);

/// <summary>A finding with a stable identifier, optional subject and supporting evidence.</summary>
public sealed record LensDiagnostic(string Code, LensSeverity Severity, string Message,
    string? TypeId = null, string? Member = null, LensLocation? Location = null, string? Evidence = null,
    string? MessageUk = null);

/// <summary>A type reference with its definition identity, display spelling and referenced generic arguments.</summary>
public sealed record LensTypeRef(string Id, string Display)
{
    /// <summary>Defined type identities appearing in this reference.</summary>
    public ImmutableArray<string> Definitions { get; init; } = [];
}

/// <summary>An attribute read as metadata without invoking user code.</summary>
public sealed record LensAttribute(string TypeName, ImmutableArray<string> Arguments, ImmutableArray<string> NamedArguments)
{
    /// <summary>The encoded metadata when decoded values are unavailable.</summary>
    public string? MetadataHex { get; init; }
}

/// <summary>A generic parameter and its constraints.</summary>
public sealed record LensGenericParameter(string Name, string Variance, ImmutableArray<string> Constraints);

/// <summary>A parameter snapshot.</summary>
public sealed record LensParameter(string Name, LensTypeRef Type, string Passing = "", string? DefaultValue = null)
{
    /// <summary>Attributes on this parameter.</summary>
    public ImmutableArray<LensAttribute> Attributes { get; init; } = [];
}

/// <summary>A field, property, method, constructor or event and its signature.</summary>
public sealed record LensMember(LensMemberKind Kind, string Name, LensAccess Access, LensTypeRef? ValueType)
{
    /// <summary>Declared parameters, in positional order.</summary>
    public ImmutableArray<LensParameter> Parameters { get; init; } = [];
    /// <summary>Declared generic parameters.</summary>
    public ImmutableArray<LensGenericParameter> GenericParameters { get; init; } = [];
    /// <summary>Modifiers and accessor visibility.</summary>
    public ImmutableArray<string> Modifiers { get; init; } = [];
    /// <summary>Attribute metadata.</summary>
    public ImmutableArray<LensAttribute> Attributes { get; init; } = [];
    /// <summary>Attributes attached to the return value.</summary>
    public ImmutableArray<LensAttribute> ReturnAttributes { get; init; } = [];
    /// <summary>A literal constant, if present.</summary>
    public string? Constant { get; init; }
    /// <summary>Method body RVA observed in PE metadata, when present.</summary>
    public int? IlRelativeVirtualAddress { get; init; }
    /// <summary>Declaration position, when available.</summary>
    public LensLocation? Location { get; init; }
    /// <summary>Source XML documentation, when available.</summary>
    public string? Documentation { get; init; }
    /// <summary>Readable signature suitable for display.</summary>
    [JsonIgnore]
    public string Signature
    {
        get
        {
            var generics = GenericParameters.IsEmpty ? "" : "<" + string.Join(", ", GenericParameters.Select(p => p.Name)) + ">";
            var args = Kind is LensMemberKind.Method or LensMemberKind.Constructor || !Parameters.IsEmpty
                ? "(" + string.Join(", ", Parameters.Select(p => (p.Passing.Length == 0 ? "" : p.Passing + " ") + p.Type.Display + " " + p.Name +
                    (p.DefaultValue is null ? "" : " = " + p.DefaultValue))) + ")" : "";
            var constraints = string.Concat(GenericParameters.Where(p => !p.Constraints.IsEmpty)
                .Select(p => " where " + p.Name + " : " + string.Join(", ", p.Constraints)));
            return Name + generics + args + (ValueType is null ? "" : " : " + ValueType.Display) +
                (Constant is null ? "" : " = " + Constant) + constraints;
        }
    }
}

/// <summary>A snapshot of a type and its declared members.</summary>
public sealed record LensType(string Id, string Name, string FullName, string Namespace, string Assembly,
    LensTypeKind Kind, LensAccess Access, bool PublicApi)
{
    /// <summary>The frontend that produced this type.</summary>
    public LensOrigin Origin { get; init; }

    /// <summary>Whether the inspected declaration hit a resource limit.</summary>
    public bool IsPartial { get; init; }

    /// <summary>Base type, if available.</summary>
    public LensTypeRef? BaseType { get; init; }
    /// <summary>Declared or directly inferred interface edges.</summary>
    public ImmutableArray<LensTypeRef> Interfaces { get; init; } = [];
    /// <summary>Generic parameters declared here.</summary>
    public ImmutableArray<LensGenericParameter> GenericParameters { get; init; } = [];
    /// <summary>Declared members accepted by the inspection options.</summary>
    public ImmutableArray<LensMember> Members { get; init; } = [];
    /// <summary>Attributes declared on the type.</summary>
    public ImmutableArray<LensAttribute> Attributes { get; init; } = [];
    /// <summary>Type modifiers and provenance-marked language features.</summary>
    public ImmutableArray<string> Modifiers { get; init; } = [];
    /// <summary>The identity of the containing type, when nested.</summary>
    public string? DeclaringTypeId { get; init; }
    /// <summary>Enum storage type, when applicable.</summary>
    public LensTypeRef? EnumStorage { get; init; }
    /// <summary>Declaration position, when available.</summary>
    public LensLocation? Location { get; init; }
    /// <summary>Source XML documentation, when available.</summary>
    public string? Documentation { get; init; }

    /// <summary>Declared properties and indexers.</summary>
    [JsonIgnore] public IEnumerable<LensMember> Properties => Members.Where(m => m.Kind == LensMemberKind.Property);
    /// <summary>Declared methods.</summary>
    [JsonIgnore] public IEnumerable<LensMember> Methods => Members.Where(m => m.Kind == LensMemberKind.Method);

    /// <summary>Formats the type and its members as plain text.</summary>
    public string ToText() => TextSafety.Terminal(FullName + "\n" + string.Join('\n',
        Members.Select(m => $"  {m.Access} {m.Kind} {m.Signature}")));
}

/// <summary>An assembly reference, without an assertion about resolution.</summary>
public sealed record LensAssemblyReference(string Name, string Version, string PublicKeyOrToken);

/// <summary>Assembly and manifest metadata.</summary>
public sealed record LensAssembly(string Name, string Version, string? TargetFramework, string? FileVersion,
    string PublicKey, Guid ModuleVersionId, ImmutableArray<LensAssemblyReference> References, ImmutableArray<string> Resources)
{
    /// <summary>Assembly attribute metadata.</summary>
    public ImmutableArray<LensAttribute> Attributes { get; init; } = [];
    /// <summary>Module name as recorded in metadata.</summary>
    public string ModuleName { get; init; } = "";
}

/// <summary>A project reference or package declaration read from project XML.</summary>
public sealed record LensProjectReference(string Name, string? Version = null);

/// <summary>Project declarations as read by the source frontend.</summary>
public sealed record LensProject(string Name, string Path, ImmutableArray<string> TargetFrameworks,
    ImmutableArray<string> Files, ImmutableArray<LensProjectReference> ProjectReferences,
    ImmutableArray<LensProjectReference> PackageReferences);

/// <summary>Named measurements for a source type or file.</summary>
public sealed record LensMetric(string Subject, string Name, int Value, LensLocation? Location = null);

/// <summary>An immutable inspection snapshot shared by the analysis and reporting frontends.</summary>
public sealed record LensModel(LensOrigin Origin, ImmutableArray<LensType> Types)
{
    /// <summary>Exported snapshot schema version.</summary>
    public int SchemaVersion => 1;
    /// <summary>True when observed omissions or errors limit the result.</summary>
    public bool IsPartial { get; init; }
    /// <summary>Read and analysis diagnostics.</summary>
    public ImmutableArray<LensDiagnostic> Diagnostics { get; init; } = [];
    /// <summary>Manifest metadata.</summary>
    public ImmutableArray<LensAssembly> Assemblies { get; init; } = [];
    /// <summary>Project declarations.</summary>
    public ImmutableArray<LensProject> Projects { get; init; } = [];
    /// <summary>Available source measures.</summary>
    public ImmutableArray<LensMetric> Metrics { get; init; } = [];
    /// <summary>Observed source features, with occurrence counts.</summary>
    public ImmutableSortedDictionary<string, int> Features { get; init; } = ImmutableSortedDictionary.Create<string, int>(StringComparer.Ordinal);
    /// <summary>Semantically resolved source calls recorded between modeled types.</summary>
    public ImmutableArray<LensEdge> Calls { get; init; } = [];

    /// <summary>Builds a class diagram with the selected settings.</summary>
    public LensDiagram ToClassDiagram(UmlOptions? options = null) => LensDiagram.Classes(this, options ?? new());
    /// <summary>Builds the graph among modeled types.</summary>
    public LensGraph DependencyGraph() => LensGraph.FromModel(this);
    /// <summary>Builds a namespace dependency diagram.</summary>
    public LensDiagram ToNamespaceDiagram(UmlOptions? options = null) => LensDiagram.Namespaces(this, options ?? new());
    /// <summary>Builds a component diagram with explicit namespace mappings.</summary>
    public LensDiagram ToComponentDiagram(IReadOnlyDictionary<string, string> components, UmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(components);
        return LensDiagram.Grouped(this, type => components.TryGetValue(type.Namespace, out var component)
            ? component : type.Namespace.Length == 0 ? "(global)" : type.Namespace, "Component dependencies", "component", options ?? new());
    }

    /// <summary>Extracts a deterministic public API snapshot.</summary>
    public LensApi PublicApi() => LensApi.FromModel(this);
    /// <summary>Reads a supported JSON snapshot without running any analysis.</summary>
    public static LensModel LoadJson(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 64 * 1024 * 1024) throw new InvalidDataException("The snapshot exceeds 64 MiB.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(nameof(SchemaVersion), out var schema) ||
            schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1)
            throw new InvalidDataException("The snapshot schema version is unsupported.");
        var model = root.Deserialize<LensModel>(LensFiles.JsonOptions) ?? throw new InvalidDataException("The snapshot has no model.");
        if (model.Types.IsDefault || model.Types.Length > 100_000 || model.Types.Sum(type => (long)type.Members.Length) > 1_000_000)
            throw new InvalidDataException("The snapshot exceeds the type or member limit.");
        return model;
    }

    /// <summary>Writes a versioned JSON snapshot.</summary>
    public void SaveJson(string path) => LensFiles.Json(path, this);
    /// <summary>Writes a standalone, localized HTML architecture report.</summary>
    public void SaveHtml(string path, LensLanguage language = LensLanguage.English) =>
        File.WriteAllText(path, LensReport.Html(this, language), Encoding.UTF8);
    /// <summary>Writes a Markdown type and member reference.</summary>
    public void SaveMarkdown(string path) => File.WriteAllText(path, LensReport.Markdown(this), Encoding.UTF8);
}

internal static class LensFiles
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static void Json<T>(string path, T value)
    {
        using var stream = File.Create(path);
        JsonSerializer.Serialize(stream, value, JsonOptions);
    }
}

internal static class TextSafety
{
    internal static string Terminal(string value)
    {
        var result = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format && rune.Value != '\n')
                result.Append($"\\u{rune.Value:X4}");
            else
                result.Append(rune);
        }
        return result.ToString();
    }

    internal static string Xml(string value) => string.Concat(value.EnumerateRunes()
        .Select(rune => rune.Value is 9 or 10 or 13 or >= 32 and <= 0xd7ff or >= 0xe000 and <= 0xfffd or >= 0x10000 ? rune.ToString() : "�"));
}
