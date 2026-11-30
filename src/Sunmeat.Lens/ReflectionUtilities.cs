using System.Collections.Immutable;
using System.Linq.Expressions;
using System.Reflection;

namespace Sunmeat.Lens;

public static partial class Lens
{
    /// <summary>Gets inspected declared properties and indexers.</summary>
    public static IEnumerable<LensMember> GetProperties<T>() => Inspect<T>().Properties;

    /// <summary>Gets inspected declared fields.</summary>
    public static IEnumerable<LensMember> GetFields<T>() => Inspect<T>().Members.Where(member => member.Kind == LensMemberKind.Field);

    /// <summary>Gets inspected declared methods.</summary>
    public static IEnumerable<LensMember> GetMethods<T>() => Inspect<T>().Methods;

    /// <summary>Lists all interfaces implemented or inherited by a runtime type.</summary>
    public static ImmutableArray<LensTypeRef> GetInterfaces<T>() => typeof(T).GetInterfaces().Select(RuntimeInspector.Reference)
        .OrderBy(reference => reference.Id, StringComparer.Ordinal).ToImmutableArray();

    /// <summary>Lists the runtime base class chain, starting with the immediate base class.</summary>
    public static ImmutableArray<LensTypeRef> GetBaseTypes<T>()
    {
        var result = ImmutableArray.CreateBuilder<LensTypeRef>();
        for (var current = typeof(T).BaseType; current is not null; current = current.BaseType)
            result.Add(RuntimeInspector.Reference(current));
        return result.ToImmutable();
    }

    /// <summary>Checks for an attribute declaration without constructing the attribute.</summary>
    public static bool HasAttribute<T, TAttribute>() where TAttribute : Attribute => typeof(T).IsDefined(typeof(TAttribute), inherit: false);

    /// <summary>Checks a closed or open generic interface contract.</summary>
    public static bool Implements<T, TContract>() => LensTypeQuery.Implements(typeof(T), typeof(TContract));

    /// <summary>Returns whether this CLR type is generic.</summary>
    public static bool IsGeneric<T>() => typeof(T).IsGenericType;

    /// <summary>Tests for the reference-record clone convention used by the C# compiler.</summary>
    public static bool IsRecord<T>() => Inspect<T>().Modifiers.Contains("record (inferred)");

    /// <summary>Starts discovery in an already loaded assembly.</summary>
    public static LensTypeQuery InAssembly(Assembly assembly, LensOptions? options = null) =>
        new(assembly ?? throw new ArgumentNullException(nameof(assembly)), Create(options), []);

    /// <summary>Finds declarations derived from a type in an already loaded assembly.</summary>
    public static LensModel GetDerivedTypes<T>(Assembly assembly) => InAssembly(assembly).DerivedFrom(typeof(T)).Find();

    /// <summary>Extracts a chain of fields or properties from an expression without compiling it.</summary>
    public static string GetMemberPath<T>(Expression<Func<T, object?>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var members = new Stack<string>();
        var current = selector.Body;
        if (current is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } conversion)
            current = conversion.Operand;
        while (current is MemberExpression { Expression: not null } member)
        {
            members.Push(member.Member.Name);
            current = member.Expression;
        }
        if (current != selector.Parameters[0] || members.Count == 0)
            throw new ArgumentException("The selector must be a chain of instance members.", nameof(selector));
        return string.Join('.', members);
    }
}

/// <summary>An immutable query over an already loaded assembly.</summary>
public sealed class LensTypeQuery
{
    private readonly Assembly assembly;
    private readonly LensInspector inspector;
    private readonly ImmutableArray<Func<Type, bool>> predicates;

    internal LensTypeQuery(Assembly assembly, LensInspector inspector, ImmutableArray<Func<Type, bool>> predicates) =>
        (this.assembly, this.inspector, this.predicates) = (assembly, inspector, predicates);

    /// <summary>Restricts the query to CLR classes.</summary>
    public LensTypeQuery Classes() => Where(type => type.IsClass && !typeof(Delegate).IsAssignableFrom(type));

    /// <summary>Restricts the query to concrete declarations.</summary>
    public LensTypeQuery Concrete() => Where(type => !type.IsAbstract && !type.IsInterface);

    /// <summary>Restricts the query to publicly visible types, including the containing types.</summary>
    public LensTypeQuery Public() => Where(type => type.IsVisible);

    /// <summary>Matches the given namespace segment and its descendants.</summary>
    public LensTypeQuery InNamespace(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Where(type => (type.Namespace ?? "") == name || type.Namespace?.StartsWith(name + ".", StringComparison.Ordinal) == true);
    }

    /// <summary>Matches a case-sensitive fragment of the type name.</summary>
    public LensTypeQuery Named(string fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        return Where(type => type.Name.Contains(fragment, StringComparison.Ordinal));
    }

    /// <summary>Matches a declared attribute without constructing it.</summary>
    public LensTypeQuery WithAttribute<TAttribute>() where TAttribute : Attribute =>
        Where(type => type.IsDefined(typeof(TAttribute), false));

    /// <summary>Matches implementations of an interface.</summary>
    public LensTypeQuery Implementing<T>() => Implementing(typeof(T));

    /// <summary>Matches implementations of a closed or open generic interface.</summary>
    public LensTypeQuery Implementing(Type contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        if (!contract.IsInterface) throw new ArgumentException("The contract must be an interface.", nameof(contract));
        return Where(type => Implements(type, contract));
    }

    /// <summary>Matches types with the specified class in their base chain.</summary>
    public LensTypeQuery DerivedFrom(Type parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (!parent.IsClass) throw new ArgumentException("The base declaration must be a class.", nameof(parent));
        return Where(type =>
        {
            for (var current = type.BaseType; current is not null; current = current.BaseType)
                if (Matches(current, parent)) return true;
            return false;
        });
    }

    /// <summary>Returns available matching declarations and reports load failures.</summary>
    public LensModel Find(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Type[] found;
        var partial = false;
        try { found = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException exception)
        {
            found = exception.Types.OfType<Type>().ToArray();
            partial = true;
        }
        var model = inspector.AnalyzeTypes(found.Where(type => predicates.All(predicate => predicate(type))), cancellationToken);
        return !partial ? model : model with
        {
            IsPartial = true,
            Diagnostics = model.Diagnostics.Add(new("LENS1002", LensSeverity.Warning, "Some runtime types could not be loaded.",
                MessageUk: "Деякі типи не вдалося завантажити під час виконання."))
        };
    }

    private LensTypeQuery Where(Func<Type, bool> predicate) => new(assembly, inspector, predicates.Add(predicate));

    internal static bool Implements(Type type, Type contract) => contract.IsInterface && type.GetInterfaces().Any(item => Matches(item, contract));
    private static bool Matches(Type type, Type contract) => type == contract ||
        (contract.IsGenericTypeDefinition && type.IsGenericType && type.GetGenericTypeDefinition() == contract);
}
