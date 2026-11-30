using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Sunmeat.Lens;

/// <summary>The status of an inspected object value.</summary>
public enum LensValueKind
{
    /// <summary>A null reference.</summary>
    Null,
    /// <summary>A scalar value rendered without a custom formatter.</summary>
    Scalar,
    /// <summary>An object instance.</summary>
    Object,
    /// <summary>A collection or dictionary.</summary>
    Collection,
    /// <summary>A previously seen object identity.</summary>
    Reference,
    /// <summary>A value suppressed by the redaction policy.</summary>
    Redacted,
    /// <summary>A value omitted by policy or a resource limit.</summary>
    Skipped,
    /// <summary>An opted-in operation failed.</summary>
    Error
}

/// <summary>An object graph node. Repeated references point to an existing identity.</summary>
public sealed record LensValue(string Name, LensValueKind Kind, string? Type = null, string? Value = null, int? Identity = null)
{
    /// <summary>Child fields, properties or collection values.</summary>
    public ImmutableArray<LensValue> Children { get; init; } = [];
}

/// <summary>A bounded object inspection snapshot.</summary>
public sealed record LensObject(LensValue Root, bool IsPartial)
{
    /// <summary>Formats object values and reference identities as plain text.</summary>
    public string ToText() => TextSafety.Terminal(string.Join('\n', Lines(Root, 0)));

    /// <summary>Writes a JSON representation of the inspected graph.</summary>
    public void SaveJson(string path) => LensFiles.Json(path, this);

    /// <summary>Writes a standalone object inspection report.</summary>
    public void SaveHtml(string path, LensLanguage language = LensLanguage.English) =>
        File.WriteAllText(path, LensReport.ObjectHtml(this, language), Encoding.UTF8);

    /// <summary>Builds an object diagram of the observed references.</summary>
    public LensDiagram ToObjectDiagram(UmlOptions? options = null) => LensDiagram.Objects(this, options ?? new());

    private static IEnumerable<string> Lines(LensValue node, int level)
    {
        yield return new string(' ', level * 2) + node.Name + ": " +
            (node.Value ?? node.Type ?? node.Kind.ToString()) + (node.Identity is int identity ? $" #{identity}" : "");
        foreach (var child in node.Children)
            foreach (var line in Lines(child, level + 1))
                yield return line;
    }
}

internal sealed class ObjectInspector(LensOptions options)
{
    private readonly Dictionary<object, int> seen = new(ReferenceEqualityComparer.Instance);
    private int nodes;
    private bool partial;

    internal static LensObject Read(object? value, LensOptions options)
    {
        var session = new ObjectInspector(options);
        var node = session.Value("Root", value, 0);
        return new(node, session.partial);
    }

    private LensValue Value(string name, object? value, int depth)
    {
        nodes++;
        if (value is null) return new(name, LensValueKind.Null, Value: "null");
        var type = value.GetType();
        var label = RuntimeInspector.Reference(type).Display;
        if (Scalar(value) is { } scalar)
            return new(name, LensValueKind.Scalar, label, scalar.Length <= 4096 ? scalar : scalar[..4096] + "…");
        if (seen.TryGetValue(value, out var existing)) return new(name, LensValueKind.Reference, label, Identity: existing);
        if (depth >= options.MaxDepth)
        {
            partial = true;
            return new(name, LensValueKind.Skipped, label, "Depth limit");
        }

        var identity = seen.Count + 1;
        seen.Add(value, identity);
        if (value is IEnumerable sequence)
        {
            var generic = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
            var trusted = type.IsArray || generic == typeof(List<>) || generic == typeof(Dictionary<,>) || generic == typeof(HashSet<>);
            if (!trusted && !options.EnumerateSequences)
            {
                partial = true;
                return new(name, LensValueKind.Skipped, label, "Enumeration disabled", identity);
            }
            return new(name, LensValueKind.Collection, label, Identity: identity)
            { Children = Collection(sequence, depth) };
        }

        var children = ImmutableArray.CreateBuilder<LensValue>();
        var flags = BindingFlags.Instance | BindingFlags.Public;
        if (options.IncludePrivateMembers) flags |= BindingFlags.NonPublic;
        var members = type.GetMembers(flags).Where(member => member is FieldInfo or PropertyInfo)
            .OrderBy(member => member.Name, StringComparer.Ordinal).ThenBy(member => member.DeclaringType?.FullName, StringComparer.Ordinal);
        foreach (var member in members)
        {
            if (member.IsDefined(typeof(LensIgnoreAttribute), false) ||
                member is FieldInfo && member.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false)) continue;
            if (!Room()) break;
            if (Sensitive(member.Name) || member.IsDefined(typeof(LensSensitiveAttribute), false))
            {
                children.Add(Status(member.Name, LensValueKind.Redacted, "[redacted]"));
                continue;
            }
            if (member is PropertyInfo property)
            {
                var getter = property.GetMethod;
                if (getter is null || property.GetIndexParameters().Length != 0 || (!getter.IsPublic && !options.IncludePrivateMembers)) continue;
                if (!options.ReadPropertyValues)
                {
                    partial = true;
                    children.Add(Status(member.Name, LensValueKind.Skipped, "Getter disabled"));
                }
                else children.Add(ReadValue(member.Name, () => property.GetValue(value), depth));
            }
            else if (member is FieldInfo field)
                children.Add(ReadValue(member.Name, () => field.GetValue(value), depth));
        }
        return new(name, LensValueKind.Object, label, Identity: identity) { Children = children.ToImmutable() };
    }

    private ImmutableArray<LensValue> Collection(IEnumerable sequence, int depth)
    {
        var result = ImmutableArray.CreateBuilder<LensValue>();
        var index = 0;
        try
        {
            var iterator = sequence is IDictionary dictionary ? dictionary.GetEnumerator() : sequence.GetEnumerator();
            try
            {
                while (index < options.MaxCollectionItems && Room() && iterator.MoveNext())
                {
                    var label = $"[{index++}]";
                    if (iterator is IDictionaryEnumerator entries)
                    {
                        label = entries.Key is string key ? ShortKey(key) : label;
                        var redact = entries.Key is string secret && Sensitive(secret);
                        result.Add(redact ? Status(label, LensValueKind.Redacted, "[redacted]") : Value(label, entries.Value, depth + 1));
                    }
                    else result.Add(Value(label, iterator.Current, depth + 1));
                }
                if (index == options.MaxCollectionItems && (sequence is not ICollection collection || collection.Count > index))
                    partial = true;
            }
            finally { (iterator as IDisposable)?.Dispose(); }
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or StackOverflowException or OperationCanceledException))
        {
            partial = true;
            if (Room()) result.Add(Status("Enumerator", LensValueKind.Error, "Enumeration failed"));
        }
        return result.ToImmutable();
    }

    private LensValue ReadValue(string name, Func<object?> read, int depth)
    {
        try { return Value(name, read(), depth + 1); }
        catch (Exception exception) when (exception is MemberAccessException or TargetInvocationException or NotSupportedException)
        {
            partial = true;
            return Status(name, LensValueKind.Error, "Value unavailable");
        }
    }

    private bool Room()
    {
        if (nodes < options.MaxGraphNodes) return true;
        partial = true;
        return false;
    }

    private LensValue Status(string name, LensValueKind kind, string text)
    {
        nodes++;
        return new(name, kind, Value: text);
    }

    private static string ShortKey(string key) => "[" + (key.Length <= 128 ? key : key[..128] + "…") + "]";
    private static bool Sensitive(string name)
    {
        var normalized = string.Concat(name.Where(char.IsLetterOrDigit));
        return new[] { "password", "passwd", "secret", "token", "apikey", "credential", "authorization", "connectionstring", "privatekey" }
            .Any(term => normalized.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Scalar(object value) => value switch
    {
        string text => text,
        char character => character.ToString(),
        Guid guid => guid.ToString("D"),
        DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan span => span.ToString("c", CultureInfo.InvariantCulture),
        Enum item => Enum.Format(item.GetType(), item, "G"),
        _ => RuntimeInspector.Scalar(value)
    };
}
