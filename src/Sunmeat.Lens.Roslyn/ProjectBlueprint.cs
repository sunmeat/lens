using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sunmeat.Lens.Roslyn;

/// <summary>A structured top-level type and its C# member declarations.</summary>
public sealed record LensBlueprintType(string Name, string Kind = "class")
{
    /// <summary>Top-level type visibility, either public or internal.</summary>
    public string Access { get; init; } = "public";

    /// <summary>Additional C# type modifiers.</summary>
    public ImmutableArray<string> Modifiers { get; init; } = [];

    /// <summary>The base type, followed by any interfaces.</summary>
    public ImmutableArray<string> BaseTypes { get; init; } = [];

    /// <summary>Generic parameter names or variance declarations.</summary>
    public ImmutableArray<string> TypeParameters { get; init; } = [];

    /// <summary>Generic constraint clauses without the where keyword.</summary>
    public ImmutableArray<string> Constraints { get; init; } = [];

    /// <summary>One C# member declaration or enum entry per item.</summary>
    public ImmutableArray<string> Members { get; init; } = [];
}

/// <summary>A project-relative C# file with captured source or editable type declarations.</summary>
public sealed record LensBlueprintFile(string Path)
{
    /// <summary>Complete C# text. Use this for full-fidelity files, including method bodies.</summary>
    public string? Source { get; init; }

    /// <summary>A file-scoped namespace for structured declarations.</summary>
    public string? Namespace { get; init; }

    /// <summary>C# using targets, such as System.Collections.Generic or Alias = System.String.</summary>
    public ImmutableArray<string> Usings { get; init; } = [];

    /// <summary>Top-level types in a structured file.</summary>
    public ImmutableArray<LensBlueprintType> Types { get; init; } = [];
}

/// <summary>A portable, versioned C# project blueprint. Captured files retain their source text.</summary>
public sealed record LensProjectBlueprint(string ProjectName)
{
    /// <summary>The format identifier.</summary>
    public const string Format = "sunmeat-lens-project";

    /// <summary>The format identifier written to JSON.</summary>
    public string Schema { get; init; } = Format;

    /// <summary>The blueprint schema revision.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>A supported target framework. The default is net10.0.</summary>
    public string TargetFramework { get; init; } = "net10.0";

    /// <summary>Library or Exe.</summary>
    public string OutputType { get; init; } = "Library";

    /// <summary>Whether the generated project permits unsafe C# declarations.</summary>
    public bool AllowUnsafe { get; init; }

    /// <summary>Preprocessor symbols for analysis and the generated project.</summary>
    public ImmutableArray<string> Defines { get; init; } = [];

    /// <summary>Optional package names and fixed versions written to the project file.</summary>
    public ImmutableArray<LensProjectReference> Packages { get; init; } = [];

    /// <summary>The project's C# files.</summary>
    public ImmutableArray<LensBlueprintFile> Files { get; init; } = [];

    private const int MaxFiles = 1_000;
    private const int MaxBytes = 64 * 1024 * 1024;
    private const int MaxSourceBytes = 2 * 1024 * 1024;
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 32,
        WriteIndented = true
    };
    private static readonly Regex PackageId = new(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,99}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Version = new(@"^[0-9]+(?:\.[0-9]+){1,3}(?:-[A-Za-z0-9.-]+)?(?:\+[A-Za-z0-9.-]+)?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>Captures explicitly selected .cs files using their file names in the new project.</summary>
    public static LensProjectBlueprint FromFiles(string projectName, IEnumerable<string> paths, string targetFramework = "net10.0",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var input = new SourceInput(new(), cancellationToken);
        var files = paths.Take(MaxFiles + 1).Select(path =>
        {
            var full = Path.GetFullPath(path);
            if (!full.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) throw Invalid("Only .cs files can be captured.");
            return new LensBlueprintFile(Path.GetFileName(full)) { Source = input.Read(full) };
        }).ToImmutableArray();
        return Capture(projectName, targetFramework, files, input, cancellationToken);
    }

    /// <summary>Captures .cs files under a directory with their relative paths, excluding links and build output.</summary>
    public static LensProjectBlueprint FromDirectory(string projectName, string directory, string targetFramework = "net10.0",
        CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(directory);
        var input = new SourceInput(new(), cancellationToken);
        var files = input.Walk(root).Select(file => new LensBlueprintFile(Path.GetRelativePath(root, file).Replace('\\', '/'))
        {
            Source = input.Read(file)
        }).ToImmutableArray();
        return Capture(projectName, targetFramework, files, input, cancellationToken);
    }

    /// <summary>Reads a supported JSON blueprint and validates the project and file declarations.</summary>
    public static LensProjectBlueprint LoadJson(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > MaxBytes) throw Invalid("The blueprint JSON exceeds 64 MiB.");
        using var json = JsonDocument.Parse(input, new JsonDocumentOptions { MaxDepth = 32 });
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String || schema.GetString() != Format ||
            !root.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number) || number != 1)
            throw Invalid("The blueprint schema or version is unsupported.");
        var value = root.Deserialize<LensProjectBlueprint>(JsonOptions) ?? throw Invalid("The blueprint JSON has no project.");
        value.Prepare();
        return value;
    }

    /// <summary>Validates and saves this project blueprint as versioned JSON.</summary>
    public void SaveJson(string path)
    {
        Prepare();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions);
        if (bytes.Length > MaxBytes) throw Invalid("The encoded blueprint JSON exceeds 64 MiB.");
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>Analyzes the same C# files that would be written to the project.</summary>
    public LensModel Analyze(LensOptions? options = null, CancellationToken cancellationToken = default) =>
        LensSource.Create(options).AnalyzeBlueprint(Prepare(cancellationToken), ProjectName, Defines, OutputType == "Exe", cancellationToken);

    /// <summary>Creates a new SDK project and returns its .csproj path.</summary>
    public string GenerateProject(string destination, CancellationToken cancellationToken = default)
    {
        var files = Prepare(cancellationToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var parent = Path.GetDirectoryName(target) ?? throw Invalid("A new project directory must be inside an existing filesystem root.");
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException("The project directory already exists. Choose a new destination.");

        Directory.CreateDirectory(parent);
        var stage = Path.Combine(parent, ".lens-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var projectFile = ProjectName + ".csproj";
        try
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = Path.Combine(stage, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, file.Text);
            }
            var settings = new XElement("PropertyGroup",
                new XElement("TargetFramework", TargetFramework),
                new XElement("OutputType", OutputType),
                new XElement("ImplicitUsings", "enable"),
                new XElement("Nullable", "enable"),
                new XElement("LangVersion", "latest"),
                new XElement("EnableDefaultCompileItems", "false"));
            if (AllowUnsafe) settings.Add(new XElement("AllowUnsafeBlocks", "true"));
            if (!Defines.IsEmpty) settings.Add(new XElement("DefineConstants", string.Join(';', Defines)));
            var project = new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"), settings,
                new XElement("ItemGroup", files.Select(file => new XElement("Compile", new XAttribute("Include", file.Path)))));
            if (!Packages.IsEmpty)
                project.Add(new XElement("ItemGroup", Packages.Select(package => new XElement("PackageReference",
                    new XAttribute("Include", package.Name), new XAttribute("Version", package.Version!)))));
            project.Save(Path.Combine(stage, projectFile));
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(stage, target);
            return Path.Combine(target, projectFile);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    private static LensProjectBlueprint Capture(string name, string framework, ImmutableArray<LensBlueprintFile> files, SourceInput input,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (files.Length > MaxFiles || input.Failure().Diagnostics.Any() || files.Any(file => file.Source is null))
            throw Invalid("Some source files could not be captured within the blueprint input limits.");
        var value = new LensProjectBlueprint(name) { TargetFramework = framework, Files = files };
        var documents = value.Prepare(token);
        var executable = false;
        var unsafeCode = false;
        foreach (var document in documents)
        {
            var tree = CSharpSyntaxTree.ParseText(document.Text, ParseOptions, document.Path, cancellationToken: token);
            var root = tree.GetCompilationUnitRoot(token);
            executable |= root.Members.Any(member => member is GlobalStatementSyntax);
            unsafeCode |= root.DescendantTokens().Any(tokenValue => tokenValue.IsKind(SyntaxKind.UnsafeKeyword));
        }
        return value with { OutputType = executable ? "Exe" : "Library", AllowUnsafe = unsafeCode };
    }

    private ImmutableArray<SourceDocument> Prepare(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (Schema != Format || SchemaVersion != 1) throw Invalid("The blueprint schema or version is unsupported.");
        if (!PortableSegment(ProjectName) || !QualifiedName(ProjectName))
            throw Invalid("The project name must be a portable, dot-separated C# name.");
        if (TargetFramework is not ("net8.0" or "net9.0" or "net10.0" or "net11.0") || OutputType is not ("Library" or "Exe"))
            throw Invalid("The selected framework or output type is unsupported.");
        if (Files.IsDefaultOrEmpty || Files.Length > MaxFiles || Defines.IsDefault || Defines.Length > 64 ||
            Defines.Any(define => !Identifier(define)) || Packages.IsDefault || Packages.Length > 100)
            throw Invalid("The blueprint file, package or preprocessor settings are invalid.");

        var packageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in Packages)
            if (package?.Name is null || package.Version is null || package.Version.Length > 96 ||
                !PackageId.IsMatch(package.Name) || !Version.IsMatch(package.Version) || !packageNames.Add(package.Name))
                throw Invalid("Package references must have unique IDs and fixed NuGet versions.");

        var knownFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var knownDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var documents = ImmutableArray.CreateBuilder<SourceDocument>();
        var total = 0;
        var parse = ParseOptions.WithPreprocessorSymbols(Defines);
        foreach (var file in Files)
        {
            token.ThrowIfCancellationRequested();
            if (file?.Path is not { Length: > 3 and <= 240 } path || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ||
                !path.Split('/').All(PortableSegment) || !knownFiles.Add(path) || knownDirectories.Contains(path))
                throw Invalid("Source files must use unique, portable relative .cs paths.");
            for (var end = path.IndexOf('/'); end >= 0; end = path.IndexOf('/', end + 1))
            {
                var directory = path[..end];
                if (knownFiles.Contains(directory)) throw Invalid("A source file collides with a directory.");
                knownDirectories.Add(directory);
            }
            var code = Render(file);
            var size = Encoding.UTF8.GetByteCount(code);
            if (size > MaxSourceBytes || total + size > MaxBytes) throw Invalid("The blueprint source exceeds its per-file or total size limit.");
            total += size;
            var tree = CSharpSyntaxTree.ParseText(code, parse, path, cancellationToken: token);
            var error = tree.GetDiagnostics(token).FirstOrDefault(item => item.Severity == DiagnosticSeverity.Error);
            if (error is not null)
                throw Invalid($"C# syntax error in {path} ({error.Id}): {error.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}");
            documents.Add(new(path, code));
        }
        return documents.ToImmutable();
    }

    private static string Render(LensBlueprintFile file)
    {
        if (file.Types.IsDefault || file.Usings.IsDefault) throw Invalid("A file has invalid type or using declarations.");
        if (file.Source is { } source)
        {
            if (file.Namespace is not null || !file.Types.IsEmpty || !file.Usings.IsEmpty)
                throw Invalid("A file must use captured source or structured declarations.");
            return source;
        }
        if (file.Types.IsEmpty || file.Types.Length > 256 || file.Usings.Length > 128 ||
            file.Namespace is { } @namespace && !QualifiedName(@namespace))
            throw Invalid("A structured file requires valid type declarations and a valid optional namespace.");

        var result = new StringBuilder();
        foreach (var import in file.Usings)
        {
            if (string.IsNullOrWhiteSpace(import)) throw Invalid("A using target is empty.");
            var statement = "using " + import + ";";
            var parsed = SyntaxFactory.ParseCompilationUnit(statement);
            if (parsed.ContainsDiagnostics || parsed.Usings.Count != 1 || parsed.Members.Count != 0 ||
                parsed.GetLastToken(includeZeroWidth: true).LeadingTrivia.Any(trivia => !trivia.IsKind(SyntaxKind.WhitespaceTrivia)))
                throw Invalid("A using target must produce exactly one C# using directive.");
            result.AppendLine(statement);
        }
        if (file.Namespace is not null) result.Append("namespace ").Append(file.Namespace).AppendLine(";").AppendLine();
        foreach (var type in file.Types) AppendType(result, type);
        return result.ToString();
    }

    private static void AppendType(StringBuilder result, LensBlueprintType type)
    {
        if (type is null || !Identifier(type.Name) || type.Access is not ("public" or "internal") ||
            type.Kind is not ("class" or "record" or "struct" or "record struct" or "interface" or "enum") ||
            type.Modifiers.IsDefault || type.BaseTypes.IsDefault || type.TypeParameters.IsDefault || type.Constraints.IsDefault || type.Members.IsDefault ||
            type.Modifiers.Any(modifier => modifier is not ("abstract" or "sealed" or "static" or "partial" or "readonly" or "ref" or "unsafe")) ||
            type.Members.Length > 2_000 || type.Members.Any(string.IsNullOrWhiteSpace) ||
            type.BaseTypes.Any(string.IsNullOrWhiteSpace) || type.TypeParameters.Any(string.IsNullOrWhiteSpace) ||
            type.Constraints.Any(string.IsNullOrWhiteSpace))
            throw Invalid("A structured type declaration is invalid.");
        var start = result.Length;
        result.Append(type.Access).Append(' ');
        if (!type.Modifiers.IsEmpty) result.AppendJoin(' ', type.Modifiers).Append(' ');
        result.Append(type.Kind).Append(' ').Append(type.Name);
        if (!type.TypeParameters.IsEmpty) result.Append('<').AppendJoin(", ", type.TypeParameters).Append('>');
        if (!type.BaseTypes.IsEmpty) result.Append(" : ").AppendJoin(", ", type.BaseTypes);
        foreach (var constraint in type.Constraints) result.Append(" where ").Append(constraint);
        result.AppendLine().AppendLine("{");
        foreach (var member in type.Members)
        {
            var declaration = member.Trim();
            if (type.Kind == "enum")
            {
                declaration = declaration.TrimEnd(',');
                var wrapper = SyntaxFactory.ParseCompilationUnit("enum Entry { " + declaration + " }", options: ParseOptions);
                if (wrapper.ContainsDiagnostics || wrapper.Members is not [EnumDeclarationSyntax { Members.Count: 1 }])
                    throw Invalid("Each enum member must contain exactly one C# enum entry.");
                declaration += ",";
            }
            else if (SyntaxFactory.ParseMemberDeclaration(declaration, options: ParseOptions, consumeFullText: true) is not
            { ContainsDiagnostics: false } memberSyntax || memberSyntax is GlobalStatementSyntax)
                throw Invalid("Each member must contain exactly one valid C# member declaration.");
            foreach (var line in declaration.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                result.Append("    ").AppendLine(line);
        }
        result.AppendLine("}").AppendLine();
        var text = result.ToString(start, result.Length - start);
        var unit = SyntaxFactory.ParseCompilationUnit(text, options: ParseOptions);
        if (unit.ContainsDiagnostics || unit.Members is not [BaseTypeDeclarationSyntax declarationType] ||
            declarationType.Identifier.ValueText != type.Name.TrimStart('@'))
            throw Invalid("A structured type must produce exactly one valid type declaration.");
    }

    private static bool PortableSegment(string? segment)
    {
        if (segment is not { Length: > 0 and <= 120 } || !char.IsLetterOrDigit(segment[0]) && segment[0] != '_' ||
            segment.EndsWith('.') || segment.EndsWith(' ') ||
            segment.Any(character => !char.IsLetterOrDigit(character) && character is not ('_' or '-' or '.' or ' '))) return false;
        var device = segment.Split('.')[0].TrimEnd().ToUpperInvariant();
        return device is not ("CON" or "PRN" or "AUX" or "NUL") &&
            !(device.Length == 4 && device[3] is >= '0' and <= '9' && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal)));
    }

    private static bool QualifiedName(string value) => value.Split('.').All(Identifier);
    private static bool Identifier(string? value) => value is { Length: > 0 and <= 120 } && SyntaxFacts.IsValidIdentifier(value);
    private static InvalidDataException Invalid(string message) => new(message);
}
