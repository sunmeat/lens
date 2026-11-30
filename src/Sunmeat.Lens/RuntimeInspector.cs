using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Sunmeat.Lens;

internal static class RuntimeInspector
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
        BindingFlags.Static | BindingFlags.DeclaredOnly;
    private static readonly Regex GenericArity = new("`[0-9]+", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly ConditionalWeakTable<Module, NullabilityInfoContext> Nullability = new();
    private static readonly ConditionalWeakTable<Type, TypeVariants> Cache = new();

    private sealed class TypeVariants
    {
        internal Dictionary<(bool NonPublic, bool Inherited), LensType> Snapshots { get; } = [];
    }

    internal static LensType Single(Type type, LensOptions options)
    {
        if (options.MaxMembers != 100_000) return Type(type, options, options.MaxMembers);
        var variants = Cache.GetValue(type, static _ => new());
        var variant = (options.IncludePrivateMembers, options.IncludeInheritedMembers);
        lock (variants)
        {
            if (variants.Snapshots.TryGetValue(variant, out var existing)) return existing;
            var snapshot = Type(type, options, options.MaxMembers);
            variants.Snapshots.Add(variant, snapshot);
            return snapshot;
        }
    }

    internal static LensModel Model(IEnumerable<Type> types, LensOptions options, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(types);
        var found = ImmutableArray.CreateBuilder<LensType>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var remaining = options.MaxMembers;
        var partial = false;
        foreach (var type in types)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(type);
            if (!seen.Add(Key(type, constructed: true))) continue;
            if (found.Count == options.MaxTypes)
            {
                partial = true;
                break;
            }
            var snapshot = Type(type, options, remaining);
            partial |= snapshot.IsPartial;
            remaining -= snapshot.Members.Length;
            found.Add(snapshot);
        }
        return new(LensOrigin.Runtime, found.OrderBy(t => t.Id, StringComparer.Ordinal).ToImmutableArray())
        {
            IsPartial = partial,
            Diagnostics = partial ? [new("LENS1001", LensSeverity.Warning, "The runtime type or member budget was reached.",
                MessageUk: "Досягнуто ліміту типів або членів для аналізу під час виконання.")] : []
        };
    }

    internal static LensType Type(Type type, LensOptions options, int remaining)
    {
        var name = type.IsGenericType ? RemoveArity(type.Name) + "<" + string.Join(", ", type.GetGenericArguments().Select(t => t.Name)) + ">" : type.Name;
        var kind = type.IsInterface ? LensTypeKind.Interface : type.IsEnum ? LensTypeKind.Enum :
            type.IsValueType && !type.IsGenericParameter ? LensTypeKind.Struct :
            typeof(MulticastDelegate).IsAssignableFrom(type.BaseType) ? LensTypeKind.Delegate :
            type.HasElementType || type.IsFunctionPointer || type.IsGenericParameter ? LensTypeKind.Shape : LensTypeKind.Class;
        var modifiers = ImmutableArray.CreateBuilder<string>();
        if (type.IsAbstract && type.IsSealed && kind == LensTypeKind.Class) modifiers.Add("static");
        else
        {
            if (type.IsAbstract && kind == LensTypeKind.Class) modifiers.Add("abstract");
            if (type.IsSealed && kind == LensTypeKind.Class) modifiers.Add("sealed");
        }
        if (type.IsByRefLike) modifiers.Add("ref");
        if (type.IsDefined(typeof(IsReadOnlyAttribute), false)) modifiers.Add("readonly");
        if (type.GetMethods(Declared).Any(method => method.Name == "<Clone>$")) modifiers.Add("record (inferred)");
        var access = TypeAccess(type.Attributes);
        var members = Members(type, options).Take(remaining + 1).ToArray();
        return new(Key(type, constructed: true), name, Reference(type).Display, type.Namespace ?? "",
            type.Assembly.GetName().Name ?? "", kind, access, Exposed(type))
        {
            BaseType = type.BaseType is { } parent ? Reference(parent) : null,
            Interfaces = DirectInterfaces(type).Select(Reference).OrderBy(t => t.Id, StringComparer.Ordinal).ToImmutableArray(),
            GenericParameters = type.IsGenericTypeDefinition ? type.GetGenericArguments().Select(Generic).ToImmutableArray() : [],
            IsPartial = members.Length > remaining,
            Members = members.Take(remaining).Select(item => Snapshot(item.Member, item.Access, item.Inherited))
                .OrderBy(m => m.Kind).ThenBy(m => m.Signature, StringComparer.Ordinal).ToImmutableArray(),
            Attributes = Attributes(type.GetCustomAttributesData()),
            Modifiers = modifiers.ToImmutable(),
            DeclaringTypeId = type.DeclaringType is { } declaring ? Key(declaring) : null,
            EnumStorage = type.IsEnum ? Reference(type.GetEnumUnderlyingType()) : null
        };
    }

    private static IEnumerable<(MemberInfo Member, LensAccess Access, bool Inherited)> Members(Type type, LensOptions options)
    {
        for (Type? current = type; current is not null; current = options.IncludeInheritedMembers ? current.BaseType : null)
        {
            foreach (var member in current.GetMembers(Declared).OrderBy(m => m.MetadataToken))
            {
                var access = member switch
                {
                    FieldInfo field => Access((int)field.Attributes),
                    MethodBase method => Access((int)method.Attributes),
                    PropertyInfo property => Best(property.GetMethod, property.SetMethod),
                    EventInfo @event => Best(@event.AddMethod, @event.RemoveMethod),
                    _ => LensAccess.Private
                };
                if (member is not (FieldInfo or PropertyInfo or EventInfo or MethodBase)) continue;
                if (current != type && (member is ConstructorInfo || access == LensAccess.Private)) continue;
                if (!options.IncludePrivateMembers && (!Visible(access) || member.IsDefined(typeof(CompilerGeneratedAttribute), false) && member is FieldInfo)) continue;
                if (member is MethodInfo { IsSpecialName: true } methodInfo && Accessor(methodInfo.Name)) continue;
                yield return (member, access, current != type);
            }
        }
    }

    private static LensMember Snapshot(MemberInfo member, LensAccess access, bool inherited)
    {
        var modifiers = ImmutableArray.CreateBuilder<string>();
        if (inherited) modifiers.Add("inherited");
        var kind = LensMemberKind.Constructor;
        var name = member.Name;
        LensTypeRef? value = null;
        string? constant = null;
        ImmutableArray<LensGenericParameter> generics = [];
        ImmutableArray<LensAttribute> returnAttributes = [];
        ParameterInfo[] parameters = [];
        switch (member)
        {
            case FieldInfo field:
                kind = LensMemberKind.Field;
                value = NullableReference(field.FieldType, field);
                if (field.IsStatic) modifiers.Add("static");
                if (field.IsInitOnly) modifiers.Add("readonly");
                if (field.IsLiteral)
                {
                    modifiers.Add("const");
                    constant = Scalar(field.GetRawConstantValue());
                }
                break;
            case PropertyInfo property:
                kind = LensMemberKind.Property;
                value = NullableReference(property.PropertyType, property);
                parameters = property.GetIndexParameters();
                MethodModifiers(property.GetMethod ?? property.SetMethod, modifiers);
                if (property.GetMethod is { } getter) modifiers.Add("get:" + Access((int)getter.Attributes));
                if (property.SetMethod is { } setter)
                    modifiers.Add((setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)) ? "init:" : "set:") +
                        Access((int)setter.Attributes));
                break;
            case EventInfo @event:
                kind = LensMemberKind.Event;
                value = @event.EventHandlerType is { } handler ? Reference(handler) : null;
                MethodModifiers(@event.AddMethod, modifiers);
                break;
            case MethodInfo method:
                kind = LensMemberKind.Method;
                value = NullableReference(method.ReturnType, method.ReturnParameter);
                parameters = method.GetParameters();
                generics = method.IsGenericMethodDefinition ? method.GetGenericArguments().Select(Generic).ToImmutableArray() : [];
                returnAttributes = Attributes(method.ReturnParameter.GetCustomAttributesData());
                MethodModifiers(method, modifiers);
                break;
            case ConstructorInfo constructor:
                name = constructor.DeclaringType is { } declaring ? RemoveArity(declaring.Name) : constructor.Name;
                parameters = constructor.GetParameters();
                MethodModifiers(constructor, modifiers);
                break;
        }
        return new(kind, name, access, value)
        {
            Modifiers = modifiers.ToImmutable(),
            Parameters = parameters.Select(Parameter).ToImmutableArray(),
            GenericParameters = generics,
            Attributes = Attributes(member.GetCustomAttributesData()),
            ReturnAttributes = returnAttributes,
            Constant = constant
        };
    }

    private static LensParameter Parameter(ParameterInfo parameter) => new(parameter.Name ?? "", NullableReference(parameter.ParameterType, parameter),
        parameter.ParameterType.IsByRef ? parameter.IsOut ? "out" : parameter.IsIn ? "in" : "ref" :
            parameter.IsDefined(typeof(ParamArrayAttribute), false) ? "params" : "",
        parameter.HasDefaultValue ? Scalar(parameter.RawDefaultValue) : null)
    {
        Attributes = Attributes(parameter.GetCustomAttributesData())
    };

    private static LensTypeRef NullableReference(Type type, object member)
    {
        if (type.IsByRef) type = type.GetElementType()!;
        var reference = Reference(type);
        var module = member is ParameterInfo parameter ? parameter.Member.Module : ((MemberInfo)member).Module;
        var context = Nullability.GetValue(module, static _ => new());
        lock (context)
        {
            var info = member switch
            {
                PropertyInfo p => context.Create(p),
                FieldInfo f => context.Create(f),
                ParameterInfo p => context.Create(p),
                _ => null
            };
            return info is { ReadState: NullabilityState.Nullable } && !type.IsValueType
                ? reference with { Display = reference.Display + "?" } : reference;
        }
    }

    private static void MethodModifiers(MethodBase? method, ImmutableArray<string>.Builder result)
    {
        if (method is null) return;
        if (method.IsStatic) result.Add("static");
        if (method.IsAbstract) result.Add("abstract");
        if (method.IsVirtual && !method.IsAbstract)
            result.Add((method.Attributes & MethodAttributes.NewSlot) == 0 ? "override" : "virtual");
        if (method.IsFinal && method.IsVirtual) result.Add("final");
    }

    internal static IEnumerable<Type> DirectInterfaces(Type type)
    {
        var declared = type.GetInterfaces().Except(type.BaseType?.GetInterfaces() ?? []).ToArray();
        var inherited = declared.SelectMany(t => t.GetInterfaces()).ToHashSet();
        return declared.Where(t => !inherited.Contains(t));
    }

    internal static IEnumerable<Type> Related(IEnumerable<Type> roots, int maxDepth, int maximum)
    {
        var queue = new Queue<(Type Type, int Depth)>();
        var seen = new HashSet<Type>();
        foreach (var root in roots)
        {
            if (!seen.Add(root)) continue;
            queue.Enqueue((root, 0));
            if (seen.Count == maximum) break;
        }
        while (queue.TryDequeue(out var next))
        {
            yield return next.Type;
            if (next.Depth == maxDepth || seen.Count == maximum) continue;
            foreach (var type in Referenced(next.Type))
            {
                if (!seen.Add(type)) continue;
                queue.Enqueue((type, next.Depth + 1));
                if (seen.Count == maximum) break;
            }
        }
    }

    private static IEnumerable<Type> Referenced(Type type)
    {
        var related = new List<Type?>(type.GetInterfaces()) { type.BaseType, type.DeclaringType };
        foreach (var member in type.GetMembers(Declared & ~BindingFlags.NonPublic))
        {
            switch (member)
            {
                case FieldInfo field: related.Add(field.FieldType); break;
                case PropertyInfo property: related.Add(property.PropertyType); break;
                case EventInfo @event: related.Add(@event.EventHandlerType); break;
                case MethodInfo method:
                    related.Add(method.ReturnType);
                    related.AddRange(method.GetParameters().Select(p => p.ParameterType));
                    break;
                case Type nested: related.Add(nested); break;
            }
        }
        return related.OfType<Type>().SelectMany(Expand).Where(candidate =>
            candidate.IsTypeDefinition && candidate.Assembly == type.Assembly).Distinct().OrderBy(t => Key(t), StringComparer.Ordinal);

        static IEnumerable<Type> Expand(Type shape)
        {
            if (shape.HasElementType) return Expand(shape.GetElementType()!);
            return shape.IsGenericType ? shape.GetGenericArguments().SelectMany(Expand).Prepend(shape.GetGenericTypeDefinition()) : [shape];
        }
    }

    internal static string Key(Type type, bool constructed = false)
    {
        var definition = !constructed && type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        if (type.IsFunctionPointer) return Reference(type).Id;
        if (constructed && type.IsConstructedGenericType)
            return Key(type) + "[" + string.Join(",", type.GetGenericArguments().Select(t => Key(t, true))) + "]";
        return (definition.Assembly.GetName().Name ?? "") + "::" + (definition.FullName ?? definition.Name);
    }

    internal static LensTypeRef Reference(Type type)
    {
        if (type.IsGenericParameter) return new((type.DeclaringMethod is null ? "!" : "!!") + type.GenericParameterPosition, type.Name);
        if (type.IsFunctionPointer)
        {
            var targets = type.GetFunctionPointerParameterTypes().Append(type.GetFunctionPointerReturnType()).Select(Reference).ToArray();
            return new("fn(" + string.Join(",", targets.Select(t => t.Id)) + ")", "delegate*<" +
                string.Join(", ", targets.Select(t => t.Display)) + ">")
            {
                Definitions = targets.SelectMany(t => t.Definitions).Distinct().ToImmutableArray()
            };
        }
        if (type.HasElementType)
        {
            var element = Reference(type.GetElementType()!);
            var suffix = type.IsArray ? type.IsSZArray ? "[]" : type.GetArrayRank() == 1 ? "[*]" :
                "[" + new string(',', type.GetArrayRank() - 1) + "]" : type.IsPointer ? "*" : "&";
            return new(element.Id + suffix, element.Display + suffix) { Definitions = element.Definitions };
        }
        var id = Key(type);
        var name = RemoveArity((type.IsGenericType ? type.GetGenericTypeDefinition().FullName : type.FullName) ?? type.Name).Replace('+', '.');
        if (!type.IsGenericType) return new(id, name) { Definitions = [id] };
        var arguments = type.GetGenericArguments().Select(Reference).ToArray();
        return new(id + "[" + string.Join(",", arguments.Select(t => t.Id)) + "]", name + "<" +
            string.Join(", ", arguments.Select(t => t.Display)) + ">")
        { Definitions = arguments.SelectMany(t => t.Definitions).Prepend(id).Distinct().ToImmutableArray() };
    }

    internal static LensGenericParameter Generic(Type type)
    {
        var attributes = type.GenericParameterAttributes;
        var variance = (attributes & GenericParameterAttributes.VarianceMask) switch
        {
            GenericParameterAttributes.Covariant => "out",
            GenericParameterAttributes.Contravariant => "in",
            _ => ""
        };
        var constraints = ImmutableArray.CreateBuilder<string>();
        var valueType = (attributes & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0;
        if (valueType) constraints.Add(type.IsDefined(typeof(IsUnmanagedAttribute), false) ? "unmanaged" : "struct");
        if ((attributes & GenericParameterAttributes.ReferenceTypeConstraint) != 0) constraints.Add("class");
        constraints.AddRange(type.GetGenericParameterConstraints().Where(t => !valueType || t != typeof(ValueType))
            .Select(t => Reference(t).Display).Order(StringComparer.Ordinal));
        if (!valueType && (attributes & GenericParameterAttributes.DefaultConstructorConstraint) != 0) constraints.Add("new()");
        return new(type.Name, variance, constraints.ToImmutable());
    }

    internal static ImmutableArray<LensAttribute> Attributes(IList<CustomAttributeData> data) => data
        .Select(attribute => new LensAttribute(attribute.AttributeType.FullName ?? attribute.AttributeType.Name,
            attribute.ConstructorArguments.Select(FormatArgument).ToImmutableArray(),
            attribute.NamedArguments.Select(arg => arg.MemberName + " = " + FormatArgument(arg.TypedValue))
                .Order(StringComparer.Ordinal).ToImmutableArray()))
        .OrderBy(attribute => attribute.TypeName, StringComparer.Ordinal).ToImmutableArray();

    private static string FormatArgument(CustomAttributeTypedArgument argument) => argument.Value switch
    {
        IReadOnlyCollection<CustomAttributeTypedArgument> array => "[" + string.Join(", ", array.Select(FormatArgument)) + "]",
        Type type => "typeof(" + Reference(type).Display + ")",
        _ => Scalar(argument.Value) ?? "null"
    };

    internal static string? Scalar(object? value) => value switch
    {
        null => "null",
        string text => System.Text.Json.JsonSerializer.Serialize(text),
        char character => System.Text.Json.JsonSerializer.Serialize(character.ToString()),
        bool state => state ? "true" : "false",
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or Half
            => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        _ => null
    };

    internal static bool Accessor(string name) => name.StartsWith("get_", StringComparison.Ordinal) ||
        name.StartsWith("set_", StringComparison.Ordinal) || name.StartsWith("add_", StringComparison.Ordinal) ||
        name.StartsWith("remove_", StringComparison.Ordinal) || name.StartsWith("raise_", StringComparison.Ordinal);

    internal static LensAccess Best(MethodInfo? left, MethodInfo? right) =>
        (LensAccess)Math.Max((int)(left is null ? LensAccess.Private : Access((int)left.Attributes)),
            (int)(right is null ? LensAccess.Private : Access((int)right.Attributes)));

    internal static LensAccess Access(int attributes) => (attributes & 7) switch
    {
        2 => LensAccess.PrivateProtected,
        3 => LensAccess.Internal,
        4 => LensAccess.Protected,
        5 => LensAccess.ProtectedInternal,
        6 => LensAccess.Public,
        _ => LensAccess.Private
    };

    internal static LensAccess TypeAccess(TypeAttributes attributes) => (attributes & TypeAttributes.VisibilityMask) switch
    {
        TypeAttributes.Public or TypeAttributes.NestedPublic => LensAccess.Public,
        TypeAttributes.NestedFamily => LensAccess.Protected,
        TypeAttributes.NestedFamORAssem => LensAccess.ProtectedInternal,
        TypeAttributes.NestedFamANDAssem => LensAccess.PrivateProtected,
        TypeAttributes.NotPublic or TypeAttributes.NestedAssembly => LensAccess.Internal,
        _ => LensAccess.Private
    };

    internal static bool Visible(LensAccess access) => access is LensAccess.Public or LensAccess.Protected or LensAccess.ProtectedInternal;
    private static bool Exposed(Type type) => Visible(TypeAccess(type.Attributes)) && (type.DeclaringType is null || Exposed(type.DeclaringType));
    internal static string RemoveArity(string name) => GenericArity.Replace(name, "");
}
