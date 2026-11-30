using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Sunmeat.Lens.Roslyn;

/// <summary>Entry points for optional, offline Roslyn analysis.</summary>
public static class LensSource
{
    private static readonly LensSourceInspector Default = new(new LensOptions());

    /// <summary>Creates a source analyzer with resource limits.</summary>
    public static LensSourceInspector Create(LensOptions? options = null) => new(options ?? new());

    /// <summary>Analyzes an in-memory C# source document.</summary>
    public static LensModel AnalyzeSource(string source, string name = "Source.cs", CancellationToken cancellationToken = default) =>
        Default.AnalyzeSource(source, name, cancellationToken);

    /// <summary>Analyzes a standalone C# file.</summary>
    public static LensModel AnalyzeFile(string path, CancellationToken cancellationToken = default) =>
        Default.AnalyzeFile(path, cancellationToken);

    /// <summary>Analyzes C# files in a directory without executing a build.</summary>
    public static LensModel AnalyzeDirectory(string path, CancellationToken cancellationToken = default) =>
        Default.AnalyzeDirectory(path, cancellationToken);

    /// <summary>Reads conventional SDK project declarations and analyzes local C# files.</summary>
    public static LensModel AnalyzeProject(string path, CancellationToken cancellationToken = default) =>
        Default.AnalyzeProject(path, cancellationToken);

    /// <summary>Reads a .sln or .slnx and analyzes its local C# projects.</summary>
    public static LensModel AnalyzeSolution(string path, CancellationToken cancellationToken = default) =>
        Default.AnalyzeSolution(path, cancellationToken);
}

/// <summary>A configured source analyzer. Project XML is interpreted as data.</summary>
public sealed class LensSourceInspector
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(PlatformReferences);

    internal LensSourceInspector(LensOptions options) => Options = Lens.Create(options).Options;

    /// <summary>Resource limits used by this analyzer.</summary>
    public LensOptions Options { get; }

    /// <summary>Analyzes an in-memory C# source document.</summary>
    public LensModel AnalyzeSource(string source, string name = "Source.cs", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        cancellationToken.ThrowIfCancellationRequested();
        if (Encoding.UTF8.GetByteCount(source) > Options.MaxSourceFileSize)
            return Invalid("LENS2101", "The source document exceeds the byte budget.", "Документ перевищує ліміт розміру.");
        return Compile([new(name, source)], "Source", [], false, [], Options, cancellationToken).Model;
    }

    /// <summary>Analyzes a standalone C# file.</summary>
    public LensModel AnalyzeFile(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        var input = new SourceInput(Options, cancellationToken);
        var contents = input.Read(path);
        return contents is null ? input.Failure() :
            Compile([new(Path.GetFileName(path), contents)], "Source", [], false, [], Options, cancellationToken).Model;
    }

    /// <summary>Analyzes local C# files in a directory, excluding build outputs.</summary>
    public LensModel AnalyzeDirectory(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var root = Path.GetFullPath(path);
        var input = new SourceInput(Options, cancellationToken);
        var files = input.Walk(root).Select(file => input.Document(root, file)).OfType<SourceDocument>().ToImmutableArray();
        return input.Merge(Compile(files, "Source", [], false, [], Options, cancellationToken).Model);
    }

    /// <summary>Analyzes project files under the project directory. Imports and tasks are ignored.</summary>
    public LensModel AnalyzeProject(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        var input = new SourceInput(Options, cancellationToken);
        var project = input.Project(path, Path.GetDirectoryName(path)!);
        return project is null ? input.Failure() : AnalyzeProjects([project], input, cancellationToken);
    }

    /// <summary>Analyzes solution projects, resolving local source references between listed projects.</summary>
    public LensModel AnalyzeSolution(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        var root = Path.GetDirectoryName(path)!;
        var input = new SourceInput(Options, cancellationToken);
        var projects = input.Solution(path).Select(file => input.Project(file, root)).OfType<SourceProject>().ToImmutableArray();
        if (projects.IsEmpty)
        {
            input.Add("LENS2103", "No readable C# project was selected by the solution.", "Рішення не містить доступного проєкту C#.");
            return input.Failure();
        }
        return AnalyzeProjects(projects, input, cancellationToken);
    }

    private LensModel AnalyzeProjects(ImmutableArray<SourceProject> projects, SourceInput input, CancellationToken token)
    {
        var ready = new Queue<SourceProject>();
        var completed = new Dictionary<string, Compilation>(SourceInput.Paths);
        var declarations = projects.ToDictionary(project => project.AbsolutePath, SourceInput.Paths);
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var reverse = projects.SelectMany(project => project.ResolvedReferences.Where(declarations.ContainsKey)
            .Select(reference => (Reference: reference, Project: project))).ToLookup(edge => edge.Reference, edge => edge.Project, SourceInput.Paths);
        var pending = projects.ToDictionary(project => project.AbsolutePath,
            project => project.ResolvedReferences.Count(declarations.ContainsKey), SourceInput.Paths);
        foreach (var project in projects)
            if (pending[project.AbsolutePath] == 0) ready.Enqueue(project);

        var models = new List<LensModel>();
        var remainingTypes = Options.MaxTypes;
        var remainingMembers = Options.MaxMembers;
        while (ready.TryDequeue(out var project))
        {
            Run(project);
            foreach (var consumer in reverse[project.AbsolutePath])
                if (--pending[consumer.AbsolutePath] == 0) ready.Enqueue(consumer);
        }

        var unresolved = projects.Where(project => !completed.ContainsKey(project.AbsolutePath)).ToArray();
        if (unresolved.Length > 0)
        {
            input.Add("LENS2104", "Cyclic project references could not be resolved.", "Циклічні посилання проєктів не вдалося розв’язати.");
            foreach (var project in unresolved) Run(project);
        }
        input.Add("LENS2102", "Project declarations were read without MSBuild evaluation. Imports, packages, conditional items, analyzers and generators were not executed or resolved.",
            "Оголошення прочитано без обчислення MSBuild. Імпорти, пакети, умовні елементи, аналізатори й генератори не виконано й не розв’язано.");
        return input.Merge(new(LensOrigin.Source, models.SelectMany(model => model.Types).OrderBy(type => type.Id, StringComparer.Ordinal).ToImmutableArray())
        {
            IsPartial = models.Any(model => model.IsPartial),
            Projects = projects.Select(project => project.Declaration).ToImmutableArray(),
            Diagnostics = models.SelectMany(model => model.Diagnostics).Take(250).ToImmutableArray(),
            Metrics = models.SelectMany(model => model.Metrics).Take(20_000).ToImmutableArray(),
            Calls = models.SelectMany(model => model.Calls).Distinct().Take(50_000).ToImmutableArray(),
            Features = models.SelectMany(model => model.Features).GroupBy(pair => pair.Key, StringComparer.Ordinal)
                .ToImmutableSortedDictionary(group => group.Key, group => group.Sum(pair => pair.Value), StringComparer.Ordinal)
        });

        void Run(SourceProject project)
        {
            token.ThrowIfCancellationRequested();
            var assemblyName = project.Declaration.Name;
            if (!usedNames.Add(assemblyName))
            {
                input.Add("LENS2105", "A duplicate assembly name was qualified with the project path.", "Повторюване ім’я збірки доповнено шляхом проєкту.");
                assemblyName += "@" + project.Declaration.Path;
            }
            var extras = project.ResolvedReferences.Where(completed.ContainsKey).Select(reference => completed[reference].ToMetadataReference())
                .Cast<MetadataReference>().ToImmutableArray();
            var limits = Options with { MaxTypes = remainingTypes, MaxMembers = remainingMembers };
            var compiled = Compile(project.Documents, assemblyName, project.Symbols, project.ImplicitUsings, extras, limits, token);
            remainingTypes -= compiled.Model.Types.Length;
            remainingMembers -= compiled.Model.Types.Sum(type => type.Members.Length);
            completed.Add(project.AbsolutePath, compiled.Compilation);
            models.Add(compiled.Model);
        }
    }

    internal LensModel AnalyzeBlueprint(ImmutableArray<SourceDocument> documents, string name, ImmutableArray<string> symbols,
        bool executable, CancellationToken token) =>
        Compile(documents, name, symbols, true, [], Options, token, executable).Model;

    private static (LensModel Model, Compilation Compilation) Compile(ImmutableArray<SourceDocument> documents, string assemblyName,
        ImmutableArray<string> symbols, bool implicitUsings, ImmutableArray<MetadataReference> references, LensOptions options, CancellationToken token, bool executable = false)
    {
        token.ThrowIfCancellationRequested();
        var parse = new CSharpParseOptions(LanguageVersion.Latest, DocumentationMode.Parse, preprocessorSymbols: symbols);
        var trees = documents.Select(document => CSharpSyntaxTree.ParseText(document.Text, parse, document.Path, cancellationToken: token)).ToArray();
        var settings = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true,
            nullableContextOptions: NullableContextOptions.Enable, concurrentBuild: false);
        if (executable || trees.Any(tree => tree.GetRoot(token).ChildNodes().Any(node => node is Microsoft.CodeAnalysis.CSharp.Syntax.GlobalStatementSyntax)))
            settings = settings.WithOutputKind(OutputKind.ConsoleApplication);
        var compilationTrees = implicitUsings ? trees.Append(CSharpSyntaxTree.ParseText(
            "global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq;" +
            "global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;", parse)) : trees;
        var compilation = CSharpCompilation.Create(assemblyName, compilationTrees, References.Value.AddRange(references), settings);
        return (new SourceSymbols(compilation, options, token).Analyze(trees), compilation);
    }

    private static ImmutableArray<MetadataReference> PlatformReferences()
    {
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location);
        var paths = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return paths.Where(path => SourceInput.Paths.Equals(Path.GetDirectoryName(path), runtime)).Distinct(SourceInput.Paths).Order(StringComparer.Ordinal)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray();
    }

    private static LensModel Invalid(string code, string message, string ukrainian) => new(LensOrigin.Source, [])
    {
        IsPartial = true,
        Diagnostics = [new(code, LensSeverity.Error, message, MessageUk: ukrainian)]
    };
}
