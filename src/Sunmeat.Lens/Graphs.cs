using System.Collections.Immutable;

namespace Sunmeat.Lens;

/// <summary>The evidence that connects two graph nodes.</summary>
public enum LensRelationship
{
    /// <summary>A declared base type or extended interface.</summary>
    Inherits,
    /// <summary>A realized interface.</summary>
    Implements,
    /// <summary>A nested type's containing type.</summary>
    NestedIn,
    /// <summary>A stored or exposed member type, without implying ownership.</summary>
    Association,
    /// <summary>A signature or grouped dependency.</summary>
    Dependency,
    /// <summary>A source invocation with a resolved target symbol.</summary>
    Calls,
    /// <summary>An observed object reference.</summary>
    Reference
}

/// <summary>A directed graph edge with optional member evidence.</summary>
public sealed record LensEdge(string From, string To, LensRelationship Kind, string? Evidence = null);

/// <summary>A bounded, deterministic directed graph.</summary>
public sealed class LensGraph
{
    internal LensGraph(IEnumerable<string> nodes, IEnumerable<LensEdge> edges, bool partial = false, int edgeBudget = 50_000)
    {
        Nodes = nodes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToImmutableArray();
        var set = Nodes.ToHashSet(StringComparer.Ordinal);
        var selected = edges.Where(e => set.Contains(e.From) && set.Contains(e.To)).Distinct().Take(edgeBudget + 1).ToArray();
        IsPartial = partial || selected.Length > edgeBudget;
        Edges = selected.Take(edgeBudget).OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal)
            .ThenBy(e => e.Kind).ThenBy(e => e.Evidence, StringComparer.Ordinal).ToImmutableArray();
    }

    /// <summary>Graph node identities.</summary>
    public ImmutableArray<string> Nodes { get; }

    /// <summary>Directed relationships observed in the input.</summary>
    public ImmutableArray<LensEdge> Edges { get; }

    /// <summary>Whether the input or the graph edge set is incomplete.</summary>
    public bool IsPartial { get; }

    /// <summary>Finds strongly connected components that contain a directed cycle.</summary>
    public ImmutableArray<ImmutableArray<string>> Cycles()
    {
        var outgoing = Neighbors(Edges.Select(e => (e.From, e.To)));
        var incoming = Neighbors(Edges.Select(e => (e.To, e.From)));
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<string>(Nodes.Length);
        foreach (var node in Nodes)
        {
            if (!visited.Add(node)) continue;
            var pending = new Stack<(string Node, int Next)>();
            pending.Push((node, 0));
            while (pending.TryPop(out var step))
            {
                var next = outgoing[step.Node];
                if (step.Next == next.Length)
                {
                    order.Add(step.Node);
                    continue;
                }
                pending.Push((step.Node, step.Next + 1));
                if (visited.Add(next[step.Next])) pending.Push((next[step.Next], 0));
            }
        }

        visited.Clear();
        var cycles = ImmutableArray.CreateBuilder<ImmutableArray<string>>();
        for (var index = order.Count - 1; index >= 0; index--)
        {
            var root = order[index];
            if (!visited.Add(root)) continue;
            var pending = new Stack<string>();
            pending.Push(root);
            var component = new List<string>();
            while (pending.TryPop(out var node))
            {
                component.Add(node);
                foreach (var parent in incoming[node])
                    if (visited.Add(parent)) pending.Push(parent);
            }
            if (component.Count > 1 || outgoing[root].Contains(root, StringComparer.Ordinal))
                cycles.Add(component.Order(StringComparer.Ordinal).ToImmutableArray());
        }
        return cycles.OrderBy(group => group[0], StringComparer.Ordinal).ToImmutableArray();
    }

    private Dictionary<string, string[]> Neighbors(IEnumerable<(string From, string To)> edges)
    {
        var groups = edges.ToLookup(edge => edge.From, edge => edge.To, StringComparer.Ordinal);
        return Nodes.ToDictionary(node => node, node => groups[node].Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);
    }

    internal static LensGraph FromModel(LensModel model)
    {
        var source = model.Types.SelectMany(type =>
        {
            IEnumerable<LensEdge> structural = type.Interfaces.Select(reference =>
                new LensEdge(type.Id, Definition(reference), type.Kind == LensTypeKind.Interface ? LensRelationship.Inherits : LensRelationship.Implements));
            if (type.BaseType is { } parent && parent.Display is not ("System.Object" or "System.ValueType" or "System.Enum" or "System.MulticastDelegate"))
                structural = structural.Append(new(type.Id, Definition(parent), LensRelationship.Inherits));
            if (type.DeclaringTypeId is { } owner) structural = structural.Append(new(type.Id, owner, LensRelationship.NestedIn));
            var memberEdges = type.Members.Where(member => !member.Modifiers.Contains("inherited")).SelectMany(member =>
            {
                var kind = member.Kind is LensMemberKind.Field or LensMemberKind.Property or LensMemberKind.Event
                    ? LensRelationship.Association : LensRelationship.Dependency;
                var targets = member.Parameters.SelectMany(parameter => parameter.Type.Definitions);
                if (member.ValueType is { } result) targets = targets.Concat(result.Definitions);
                return targets.Where(target => target != type.Id).Select(target => new LensEdge(type.Id, target, kind, member.Name));
            });
            return structural.Concat(memberEdges);
        }).Concat(model.Calls);
        return new(model.Types.Select(t => t.Id), source, model.IsPartial);

        static string Definition(LensTypeRef reference) => reference.Definitions.IsEmpty ? reference.Id : reference.Definitions[0];
    }

    internal static LensGraph Group(LensModel model, Func<LensType, string> group)
    {
        var graph = FromModel(model);
        var names = model.Types.DistinctBy(type => type.Id).ToDictionary(type => type.Id, group, StringComparer.Ordinal);
        var edges = graph.Edges.Select(e => (From: names[e.From], To: names[e.To]))
            .Where(e => e.From != e.To).Distinct().Select(e => new LensEdge(e.From, e.To, LensRelationship.Dependency));
        return new(names.Values, edges, graph.IsPartial);
    }
}
