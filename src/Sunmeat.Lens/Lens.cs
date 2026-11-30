namespace Sunmeat.Lens;

/// <summary>Entry points for reflection, metadata and UML inspection.</summary>
public static partial class Lens
{
    private static readonly LensInspector Default = new(new LensOptions());

    /// <summary>Creates an independent inspector with the selected policies.</summary>
    public static LensInspector Create(LensOptions? options = null) => new(options ?? new());

    /// <summary>Inspects the runtime declaration of a type.</summary>
    public static LensType Inspect<T>() => Default.Inspect(typeof(T));

    /// <summary>Inspects the runtime declaration of a type.</summary>
    public static LensType Inspect(Type type) => Default.Inspect(type);

    /// <summary>Inspects an object graph without invoking getters by default.</summary>
    public static LensObject Inspect(object? value) => Default.Inspect(value);

    /// <summary>Reads a managed PE file without loading the target assembly.</summary>
    public static LensModel AnalyzeAssembly(string path, CancellationToken cancellationToken = default) =>
        Default.AnalyzeAssembly(path, cancellationToken);

    /// <summary>Gets a type's declared attribute metadata.</summary>
    public static IReadOnlyList<LensAttribute> Attributes<T>() => Inspect<T>().Attributes;

    /// <summary>Creates a class diagram for a runtime type.</summary>
    public static LensDiagram Uml<T>(UmlOptions? options = null) => Default.Uml(options, typeof(T));

    /// <summary>Creates a class diagram for the specified runtime types.</summary>
    public static LensDiagram Uml(params Type[] types) => Default.Uml(null, types);

    /// <summary>Extracts public and protected declarations from a managed PE.</summary>
    public static LensApi PublicApi(string path, CancellationToken cancellationToken = default) =>
        AnalyzeAssembly(path, cancellationToken).PublicApi();

    /// <summary>Compares public API declarations from two managed PE files.</summary>
    public static LensApiDiff CompareApi(string before, string after, CancellationToken cancellationToken = default) =>
        PublicApi(before, cancellationToken).Compare(PublicApi(after, cancellationToken));
}

/// <summary>An independent, configured Lens inspection frontend.</summary>
public sealed class LensInspector
{
    internal LensInspector(LensOptions options)
    {
        options.Validate();
        Options = options;
    }

    /// <summary>The inspection policies.</summary>
    public LensOptions Options { get; }

    /// <summary>Inspects the runtime declaration of a type.</summary>
    public LensType Inspect<T>() => Inspect(typeof(T));

    /// <summary>Inspects the runtime declaration of a type.</summary>
    public LensType Inspect(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return RuntimeInspector.Single(type, Options);
    }

    /// <summary>Inspects an object graph.</summary>
    public LensObject Inspect(object? value) => ObjectInspector.Read(value, Options);

    /// <summary>Reads a managed PE file without loading the target assembly.</summary>
    public LensModel AnalyzeAssembly(string path, CancellationToken cancellationToken = default) =>
        MetadataInspector.Read(path, Options, cancellationToken);

    /// <summary>Builds a runtime model from a bounded set of types.</summary>
    public LensModel AnalyzeTypes(IEnumerable<Type> types, CancellationToken cancellationToken = default) =>
        RuntimeInspector.Model(types, Options, cancellationToken);

    /// <summary>Creates a class diagram and optionally discovers related runtime types.</summary>
    public LensDiagram Uml(UmlOptions? options, params Type[] types)
    {
        options ??= new();
        options.Validate();
        var inspection = Options with
        {
            IncludePrivateMembers = Options.IncludePrivateMembers || options.IncludePrivateMembers,
            IncludeInheritedMembers = Options.IncludeInheritedMembers || options.IncludeInheritedMembers
        };
        var selection = options.IncludeRelatedTypes
            ? RuntimeInspector.Related(types, Math.Min(Options.MaxDepth, options.MaxDepth), Options.MaxTypes + 1)
            : types;
        return RuntimeInspector.Model(selection, inspection, default).ToClassDiagram(options with
        {
            IncludePrivateMembers = inspection.IncludePrivateMembers
        });
    }
}
