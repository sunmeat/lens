using System.Collections.Immutable;

namespace Sunmeat.Lens;

/// <summary>A caller-supplied rule or analyzer. Implementations run as trusted code.</summary>
public interface ILensAnalyzer
{
    /// <summary>Checks the model and returns evidence-backed diagnostics.</summary>
    IEnumerable<LensDiagnostic> Analyze(LensModel model, CancellationToken cancellationToken);
}

/// <summary>The outcome of an architecture policy or a heuristic review.</summary>
public sealed record LensArchitectureResult(ImmutableArray<LensDiagnostic> Findings, bool IsPartial)
{
    /// <summary>True when the analysis was complete and no warning or error was reported.</summary>
    public bool Passed => !IsPartial && Findings.All(finding => finding.Severity < LensSeverity.Warning);
}

/// <summary>Composable, explicitly configured architecture checks.</summary>
public sealed class LensRules
{
    private readonly List<ILensAnalyzer> analyzers = [];

    /// <summary>Forbids edges from one namespace prefix to another, using namespace segments.</summary>
    public LensRules ForbidDependency(string fromNamespace, string toNamespace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fromNamespace);
        ArgumentException.ThrowIfNullOrWhiteSpace(toNamespace);
        return Add(new Forbidden(fromNamespace, toNamespace));
    }

    /// <summary>Reports cycles in the observed namespace dependency graph.</summary>
    public LensRules RequireAcyclicNamespaces() => Add(new NamespaceCycles());

    /// <summary>Flags interfaces with more declared contract members than the threshold.</summary>
    public LensRules ReviewInterfaceSize(int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximum);
        return Add(new InterfaceSize(maximum));
    }

    /// <summary>Flags types with more than the selected number of distinct namespace dependencies.</summary>
    public LensRules ReviewEfferentCoupling(int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximum);
        return Add(new Coupling(maximum));
    }

    /// <summary>Registers a trusted analyzer supplied by the caller.</summary>
    public LensRules Add(ILensAnalyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(analyzer);
        analyzers.Add(analyzer);
        return this;
    }

    /// <summary>Evaluates the registered analyzers against one model.</summary>
    public LensArchitectureResult Evaluate(LensModel model, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var result = ImmutableArray.CreateBuilder<LensDiagnostic>();
        foreach (var analyzer in analyzers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var finding in analyzer.Analyze(model, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(finding);
            }
        }
        return new(result.OrderBy(finding => finding.Code, StringComparer.Ordinal).ThenBy(finding => finding.TypeId, StringComparer.Ordinal)
            .ThenBy(finding => finding.Evidence, StringComparer.Ordinal).ToImmutableArray(), model.DependencyGraph().IsPartial);
    }

    private sealed record Forbidden(string From, string To) : ILensAnalyzer
    {
        public IEnumerable<LensDiagnostic> Analyze(LensModel model, CancellationToken cancellationToken)
        {
            var types = model.Types.DistinctBy(t => t.Id).ToDictionary(type => type.Id, StringComparer.Ordinal);
            foreach (var edge in model.DependencyGraph().Edges)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Matches(types[edge.From].Namespace, From) && Matches(types[edge.To].Namespace, To))
                    yield return new("LENS3001", LensSeverity.Error, "A configured namespace dependency is forbidden.",
                        edge.From, edge.Evidence, types[edge.From].Location, edge.To, "Налаштування забороняє цю залежність між просторами імен.");
            }
        }

        private static bool Matches(string value, string prefix) => value == prefix || value.StartsWith(prefix + ".", StringComparison.Ordinal);
    }

    private sealed class NamespaceCycles : ILensAnalyzer
    {
        public IEnumerable<LensDiagnostic> Analyze(LensModel model, CancellationToken cancellationToken)
        {
            foreach (var cycle in LensGraph.Group(model, type => type.Namespace).Cycles())
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new("LENS3002", LensSeverity.Error, "A group of namespaces has cyclic dependencies.",
                    Evidence: string.Join(" · ", cycle), MessageUk: "Між просторами імен виявлено циклічні залежності.");
            }
        }
    }

    private sealed record InterfaceSize(int Maximum) : ILensAnalyzer
    {
        public IEnumerable<LensDiagnostic> Analyze(LensModel model, CancellationToken cancellationToken)
        {
            foreach (var type in model.Types.Where(type => type.Kind == LensTypeKind.Interface))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var size = type.Members.Count(member => member.Access == LensAccess.Public && !member.Modifiers.Contains("inherited"));
                if (size > Maximum)
                    yield return new("LENS3101", LensSeverity.Suggestion, "Review the size of this interface contract.", type.Id,
                        Location: type.Location, Evidence: $"{size} > {Maximum}",
                        MessageUk: "Перегляньте розмір контракту цього інтерфейсу.");
            }
        }
    }

    private sealed record Coupling(int Maximum) : ILensAnalyzer
    {
        public IEnumerable<LensDiagnostic> Analyze(LensModel model, CancellationToken cancellationToken)
        {
            var types = model.Types.DistinctBy(t => t.Id).ToDictionary(type => type.Id, StringComparer.Ordinal);
            foreach (var edges in model.DependencyGraph().Edges.GroupBy(edge => edge.From))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var type = types[edges.Key];
                var count = edges.Select(edge => types[edge.To].Namespace).Where(space => space != type.Namespace).Distinct(StringComparer.Ordinal).Count();
                if (count > Maximum)
                    yield return new("LENS3102", LensSeverity.Suggestion, "Review the number of namespaces used by this type.",
                        type.Id, Location: type.Location, Evidence: $"{count} > {Maximum}",
                        MessageUk: "Перегляньте кількість просторів імен, які використовує цей тип.");
            }
        }
    }
}

/// <summary>Evidence of a possible design pattern.</summary>
public sealed record LensPatternCandidate(string Pattern, string TypeId, ImmutableArray<string> Evidence);

/// <summary>Conservative structural checks that offer candidates for human review.</summary>
public static class LensPatterns
{
    /// <summary>Finds interface-based strategy candidates and abstract factory-method candidates.</summary>
    public static ImmutableArray<LensPatternCandidate> FindCandidates(LensModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var result = ImmutableArray.CreateBuilder<LensPatternCandidate>();
        var graph = model.DependencyGraph();
        var realizations = graph.Edges.Where(edge => edge.Kind == LensRelationship.Implements).ToLookup(edge => edge.To, edge => edge.From);
        var interfaces = model.Types.Where(type => type.Kind == LensTypeKind.Interface).Select(type => type.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var type in model.Types)
        {
            var variants = realizations[type.Id].Distinct().Order(StringComparer.Ordinal).ToImmutableArray();
            if (type.Kind == LensTypeKind.Interface && variants.Length >= 2 &&
                graph.Edges.Any(edge => edge.To == type.Id && edge.Kind == LensRelationship.Association))
                result.Add(new("Strategy", type.Id, variants));
            var creators = type.Members.Where(member => member.Kind == LensMemberKind.Method && member.Modifiers.Contains("abstract") &&
                member.ValueType is { } value && value.Definitions.Length > 0 && interfaces.Contains(value.Definitions[0]))
                .Select(member => member.Signature).ToImmutableArray();
            if (creators.Length > 0) result.Add(new("Factory Method", type.Id, creators));
        }
        return result.OrderBy(candidate => candidate.TypeId, StringComparer.Ordinal).ThenBy(candidate => candidate.Pattern, StringComparer.Ordinal)
            .ToImmutableArray();
    }
}
