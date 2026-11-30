using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Sunmeat.Lens;
using Sunmeat.Lens.Roslyn;

BenchmarkSwitcher.FromAssembly(typeof(LensBenchmarks).Assembly).Run(args);

[MemoryDiagnoser]
public class LensBenchmarks
{
    private readonly LensInspector inspector = Lens.Create(new LensOptions { ReadPropertyValues = true });
    private readonly CatalogItem item = new("Catalogue", [1, 2, 3]);
    private readonly LensModel model = Lens.Create().AnalyzeTypes([typeof(CatalogItem), typeof(ILabel)]);
    private readonly string assemblyPath = typeof(LensBenchmarks).Assembly.Location;

    [Benchmark] public LensType RuntimeType() => Lens.Inspect<CatalogItem>();
    [Benchmark] public LensObject ObjectGraph() => inspector.Inspect(item);
    [Benchmark] public LensModel MetadataAssembly() => Lens.AnalyzeAssembly(assemblyPath);
    [Benchmark] public LensGraph DependencyGraph() => model.DependencyGraph();
    [Benchmark] public string ClassSvg() => model.ToClassDiagram().ToSvg();
    [Benchmark]
    public LensModel RoslynSource() =>
        LensSource.AnalyzeSource("public interface ILabel { string Name { get; } } public record Item(string Name) : ILabel;");

    public interface ILabel
    {
        string Name { get; }
    }

    public sealed record CatalogItem(string Name, List<int> Values) : ILabel;
}
