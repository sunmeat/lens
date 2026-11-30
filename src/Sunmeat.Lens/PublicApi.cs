using System.Collections.Immutable;
using System.Text;

namespace Sunmeat.Lens;

/// <summary>A stable API declaration and its comparison fields.</summary>
public sealed record LensApiEntry(string Id, string Owner, string Signature, string Contract, string Details, bool Abstract = false);

/// <summary>The severity of an observed API difference.</summary>
public enum LensApiImpact
{
    /// <summary>An additive declaration, subject to ordinary source compatibility review.</summary>
    Additive,
    /// <summary>A potential breaking change to an existing contract.</summary>
    Breaking,
    /// <summary>A detail with possible source or behavioral impact.</summary>
    Review
}

/// <summary>A change to an API declaration.</summary>
public sealed record LensApiChange(LensApiImpact Impact, string Id, string? Before, string? After);

/// <summary>A structural API comparison.</summary>
public sealed record LensApiDiff(ImmutableArray<LensApiChange> Changes, bool IsPartial)
{
    /// <summary>A conservative semantic version recommendation.</summary>
    public string RecommendVersionChange() => Changes.Any(change => change.Impact == LensApiImpact.Breaking) ? "Major candidate" :
        IsPartial || Changes.Any(change => change.Impact == LensApiImpact.Review) ? "Manual review required" :
        Changes.Length > 0 ? "Minor candidate" : "Patch candidate";
}

/// <summary>A deterministic, versioned public API snapshot.</summary>
public sealed record LensApi(ImmutableArray<LensApiEntry> Entries, bool IsPartial)
{
    /// <summary>API snapshot schema version.</summary>
    public int SchemaVersion => 1;

    internal static LensApi FromModel(LensModel model)
    {
        var entries = ImmutableArray.CreateBuilder<LensApiEntry>();
        foreach (var type in model.Types.Where(type => type.PublicApi))
        {
            var typeContract = string.Join("|", type.Kind, type.Access, Flags(type.Modifiers), type.BaseType?.Id,
                string.Join(",", type.Interfaces.Select(t => t.Id).Order(StringComparer.Ordinal)), Generics(type.GenericParameters), type.EnumStorage?.Id);
            entries.Add(new(type.Id, "", type.Access + " " + type.Kind + " " + type.FullName, typeContract, Attributes(type.Attributes)));
            foreach (var member in type.Members.Where(member => Visible(member.Access) && !member.Modifiers.Contains("inherited")))
            {
                var parameterIds = string.Join(",", member.Parameters.Select(parameter => parameter.Type.Id + (parameter.Passing is "ref" or "out" or "in" ? "&" : "")));
                var id = type.Id + "/" + member.Kind + ":" + member.Name + "`" + member.GenericParameters.Length + "(" + parameterIds + ")";
                var visibleFlags = Flags(member.Modifiers.Where(flag => !flag.EndsWith(":Private", StringComparison.Ordinal) &&
                    !flag.EndsWith(":Internal", StringComparison.Ordinal) && !flag.EndsWith(":PrivateProtected", StringComparison.Ordinal)));
                var contract = string.Join("|", member.Access, member.ValueType?.Id, visibleFlags, Generics(member.GenericParameters));
                var details = TextSafety.Terminal(member.Signature) + "|" + Attributes(member.Attributes) + "|" + Attributes(member.ReturnAttributes) +
                    "|" + string.Join("|", member.Parameters.Select(p => Attributes(p.Attributes)));
                entries.Add(new(id, type.Id, TextSafety.Terminal(member.Signature), contract, details, member.Modifiers.Contains("abstract")));
            }
        }
        var incomplete = model.Diagnostics.Any(d => d.Severity == LensSeverity.Error || d.Code is "LENS1104" or "LENS1106" or "LENS1001" or "LENS2101");
        return new(entries.DistinctBy(entry => entry.Id).OrderBy(entry => entry.Id, StringComparer.Ordinal).ToImmutableArray(),
            model.Origin == LensOrigin.Metadata ? incomplete : model.IsPartial);

        static bool Visible(LensAccess access) => access is LensAccess.Public or LensAccess.Protected or LensAccess.ProtectedInternal;
        static string Flags(IEnumerable<string> values) => string.Join(",", values.Where(value => value != "record (inferred)").Order(StringComparer.Ordinal));
        static string Generics(ImmutableArray<LensGenericParameter> values) => string.Join(";", values.Select(value =>
            value.Variance + ":" + string.Join(",", value.Constraints.Order(StringComparer.Ordinal))));
        static string Attributes(IEnumerable<LensAttribute> items) => string.Join(";", items.Where(a =>
            a.TypeName is "System.ObsoleteAttribute" or "System.Runtime.CompilerServices.NullableAttribute" or
                "System.Runtime.CompilerServices.NullableContextAttribute" or "System.Runtime.CompilerServices.RequiredMemberAttribute")
            .Select(a => a.TypeName + "(" + string.Join(",", a.Arguments.Concat(a.NamedArguments)) + ")" + a.MetadataHex).Order(StringComparer.Ordinal));
    }

    /// <summary>Writes a snapshot. The .json extension selects JSON, otherwise text is written.</summary>
    public void Save(string path)
    {
        if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)) LensFiles.Json(path, this);
        else File.WriteAllLines(path, Entries.Select(entry => TextSafety.Terminal(entry.Id + "  " + entry.Signature)), Encoding.UTF8);
    }

    /// <summary>Compares this baseline with a later API snapshot.</summary>
    public LensApiDiff Compare(LensApi after)
    {
        ArgumentNullException.ThrowIfNull(after);
        var beforeEntries = Entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var afterEntries = after.Entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var result = ImmutableArray.CreateBuilder<LensApiChange>();
        foreach (var id in beforeEntries.Keys.Union(afterEntries.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!beforeEntries.TryGetValue(id, out var before))
            {
                var added = afterEntries[id];
                result.Add(new(added.Abstract && beforeEntries.ContainsKey(added.Owner) ? LensApiImpact.Breaking : LensApiImpact.Additive,
                    id, null, added.Signature));
            }
            else if (!afterEntries.TryGetValue(id, out var current)) result.Add(new(LensApiImpact.Breaking, id, before.Signature, null));
            else if (before.Contract != current.Contract) result.Add(new(LensApiImpact.Breaking, id, before.Contract, current.Contract));
            else if (before.Details != current.Details) result.Add(new(LensApiImpact.Review, id, before.Details, current.Details));
        }
        return new(result.ToImmutable(), IsPartial || after.IsPartial);
    }
}
