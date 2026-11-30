using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace Sunmeat.Lens;

internal sealed class MetadataInspector(MetadataReader reader, string assembly, LensOptions options, CancellationToken token)
{
    private readonly MetadataTypes references = new(reader, assembly);
    private readonly ImmutableArray<LensDiagnostic>.Builder diagnostics = ImmutableArray.CreateBuilder<LensDiagnostic>();
    private int remaining = options.MaxMembers;
    private bool partial;
    private bool memberLimit;

    internal static LensModel Read(string path, LensOptions options, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        token.ThrowIfCancellationRequested();
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > options.MaxAssemblyBytes)
                return Failure("LENS1101", "The file exceeds the PE inspection byte budget.", "Файл перевищує ліміт розміру для аналізу PE.");
            using var pe = new PEReader(stream, PEStreamOptions.PrefetchMetadata);
            if (!pe.HasMetadata) return Failure("LENS1102", "The PE file has no managed metadata.", "Файл PE не містить керованих метаданих.");
            var reader = pe.GetMetadataReader(MetadataReaderOptions.None);
            var name = reader.IsAssembly ? reader.GetString(reader.GetAssemblyDefinition().Name) :
                reader.GetString(reader.GetModuleDefinition().Name);
            return new MetadataInspector(reader, name, options, token).Read();
        }
        catch (BadImageFormatException)
        {
            return Failure("LENS1102", "The file does not contain readable managed PE metadata.", "Файл не містить придатних для читання керованих метаданих PE.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Failure("LENS1103", "The PE file could not be read.", "Не вдалося прочитати файл PE.");
        }
    }

    private static LensModel Failure(string code, string message, string ukrainian) => new(LensOrigin.Metadata, [])
    {
        IsPartial = true,
        Diagnostics = [new(code, LensSeverity.Error, message, MessageUk: ukrainian)]
    };

    private LensModel Read()
    {
        var result = ImmutableArray.CreateBuilder<LensType>();
        foreach (var handle in reader.TypeDefinitions)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var definition = reader.GetTypeDefinition(handle);
                if (reader.GetString(definition.Name) == "<Module>") continue;
                if (result.Count == options.MaxTypes)
                {
                    Limit();
                    break;
                }
                result.Add(Type(handle, definition));
            }
            catch (BadImageFormatException)
            {
                partial = true;
                if (diagnostics.Count < 100)
                    diagnostics.Add(new("LENS1104", LensSeverity.Warning, "A malformed or oversized type signature was omitted.",
                        MessageUk: "Некоректну або завелику сигнатуру типу пропущено."));
            }
        }
        if (memberLimit) Limit();
        var manifest = Assembly();
        if (!manifest.References.IsEmpty)
        {
            partial = true;
            diagnostics.Add(new("LENS1105", LensSeverity.Info, "External references were recorded by identity. Dependency files were not resolved.",
                MessageUk: "Ідентифікатори зовнішніх посилань записано. Файли залежностей не розв’язано."));
        }
        return new(LensOrigin.Metadata, result.OrderBy(t => t.Id, StringComparer.Ordinal).ToImmutableArray())
        { IsPartial = partial, Diagnostics = diagnostics.ToImmutable(), Assemblies = [manifest] };
    }

    private void Limit()
    {
        partial = true;
        if (!diagnostics.Any(d => d.Code == "LENS1106"))
            diagnostics.Add(new("LENS1106", LensSeverity.Warning, "The type or member inspection budget was reached.",
                MessageUk: "Досягнуто ліміту типів або членів для аналізу."));
    }

    private LensAssembly Assembly()
    {
        var module = reader.GetModuleDefinition();
        var resources = reader.ManifestResources.Select(h => reader.GetString(reader.GetManifestResource(h).Name))
            .Order(StringComparer.Ordinal).ToImmutableArray();
        var dependencies = reader.AssemblyReferences.Select(h =>
        {
            var item = reader.GetAssemblyReference(h);
            return new LensAssemblyReference(reader.GetString(item.Name), item.Version.ToString(), Convert.ToHexString(reader.GetBlobBytes(item.PublicKeyOrToken)));
        }).OrderBy(item => item.Name, StringComparer.Ordinal).ThenBy(item => item.Version, StringComparer.Ordinal).ToImmutableArray();
        if (!reader.IsAssembly)
            return new(assembly, "", null, null, "", reader.GetGuid(module.Mvid), dependencies, resources)
            { ModuleName = reader.GetString(module.Name) };
        var definition = reader.GetAssemblyDefinition();
        var attributes = Attributes(definition.GetCustomAttributes());
        return new(assembly, definition.Version.ToString(), StringAttribute("System.Runtime.Versioning.TargetFrameworkAttribute"),
            StringAttribute("System.Reflection.AssemblyFileVersionAttribute"), Convert.ToHexString(reader.GetBlobBytes(definition.PublicKey)),
            reader.GetGuid(module.Mvid), dependencies, resources)
        { Attributes = attributes, ModuleName = reader.GetString(module.Name) };

        string? StringAttribute(string name)
        {
            var data = attributes.FirstOrDefault(a => a.TypeName == name);
            return data is not null && !data.Arguments.IsEmpty && data.Arguments[0].StartsWith('"')
                ? JsonSerializer.Deserialize<string>(data.Arguments[0]) : null;
        }
    }

    private LensType Type(TypeDefinitionHandle handle, TypeDefinition definition)
    {
        var (fullName, space) = references.Definition(handle);
        var id = assembly + "::" + fullName;
        var rawName = RuntimeInspector.RemoveArity(reader.GetString(definition.Name));
        var genericHandles = definition.GetGenericParameters();
        var scope = new GenericScope(Names(genericHandles), []);
        var baseType = definition.BaseType.IsNil ? null : references.Resolve(definition.BaseType, scope);
        var access = RuntimeInspector.TypeAccess(definition.Attributes);
        var parent = definition.GetDeclaringType();
        var kind = (definition.Attributes & TypeAttributes.Interface) != 0 ? LensTypeKind.Interface : baseType?.Display switch
        {
            "System.Enum" => LensTypeKind.Enum,
            "System.ValueType" => LensTypeKind.Struct,
            "System.Delegate" or "System.MulticastDelegate" => LensTypeKind.Delegate,
            _ => LensTypeKind.Class
        };
        var attributes = Attributes(definition.GetCustomAttributes());
        var modifiers = ImmutableArray.CreateBuilder<string>();
        if (kind == LensTypeKind.Class)
        {
            var flags = definition.Attributes & (TypeAttributes.Abstract | TypeAttributes.Sealed);
            if (flags == (TypeAttributes.Abstract | TypeAttributes.Sealed)) modifiers.Add("static");
            else if (flags == TypeAttributes.Abstract) modifiers.Add("abstract");
            else if (flags == TypeAttributes.Sealed) modifiers.Add("sealed");
            if (definition.GetMethods().Any(method => reader.GetString(reader.GetMethodDefinition(method).Name) == "<Clone>$"))
                modifiers.Add("record (inferred)");
        }
        if (attributes.Any(a => a.TypeName == "System.Runtime.CompilerServices.IsByRefLikeAttribute")) modifiers.Add("ref");
        if (attributes.Any(a => a.TypeName == "System.Runtime.CompilerServices.IsReadOnlyAttribute")) modifiers.Add("readonly");
        LensTypeRef? enumStorage = null;
        var members = ImmutableArray.CreateBuilder<LensMember>();
        foreach (var memberHandle in definition.GetFields())
        {
            token.ThrowIfCancellationRequested();
            var field = reader.GetFieldDefinition(memberHandle);
            var name = reader.GetString(field.Name);
            if (kind == LensTypeKind.Enum && name == "value__")
            {
                references.Check(field.Signature, SignatureKind.Field);
                enumStorage = field.DecodeSignature(references, scope);
                continue;
            }
            var fieldAccess = RuntimeInspector.Access((int)field.Attributes);
            if (!Accept(fieldAccess)) continue;
            var memberAttributes = Attributes(field.GetCustomAttributes());
            if (!options.IncludePrivateMembers && memberAttributes.Any(a => a.TypeName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute")) continue;
            if (!Spend()) break;
            references.Check(field.Signature, SignatureKind.Field);
            var fieldModifiers = ImmutableArray.CreateBuilder<string>();
            if ((field.Attributes & FieldAttributes.Static) != 0) fieldModifiers.Add("static");
            if ((field.Attributes & FieldAttributes.InitOnly) != 0) fieldModifiers.Add("readonly");
            if ((field.Attributes & FieldAttributes.Literal) != 0) fieldModifiers.Add("const");
            members.Add(new(LensMemberKind.Field, name, fieldAccess, field.DecodeSignature(references, scope))
            { Attributes = memberAttributes, Modifiers = fieldModifiers.ToImmutable(), Constant = Constant(field.GetDefaultValue()) });
        }
        foreach (var memberHandle in definition.GetProperties())
        {
            token.ThrowIfCancellationRequested();
            var property = reader.GetPropertyDefinition(memberHandle);
            var accessors = property.GetAccessors();
            var memberAccess = Best(accessors.Getter, accessors.Setter);
            if (!Accept(memberAccess)) continue;
            if (!Spend()) break;
            references.Check(property.Signature, SignatureKind.Property);
            var signature = property.DecodeSignature(references, scope);
            var modifiersForProperty = MethodFlags(accessors.Getter.IsNil ? accessors.Setter : accessors.Getter).ToBuilder();
            if (!accessors.Getter.IsNil) modifiersForProperty.Add("get:" + Access(accessors.Getter));
            if (!accessors.Setter.IsNil)
            {
                var setter = reader.GetMethodDefinition(accessors.Setter);
                references.Check(setter.Signature, SignatureKind.Method);
                var init = setter.DecodeSignature(references, scope).ReturnType.Id.Contains("::System.Runtime.CompilerServices.IsExternalInit)", StringComparison.Ordinal);
                modifiersForProperty.Add((init ? "init:" : "set:") + Access(accessors.Setter));
            }
            var parameterSource = accessors.Getter.IsNil ? accessors.Setter : accessors.Getter;
            members.Add(new(LensMemberKind.Property, reader.GetString(property.Name), memberAccess, signature.ReturnType)
            {
                Parameters = Parameters(signature.ParameterTypes, parameterSource.IsNil ? default : reader.GetMethodDefinition(parameterSource).GetParameters()),
                Modifiers = modifiersForProperty.ToImmutable(),
                Attributes = Attributes(property.GetCustomAttributes())
            });
        }
        foreach (var memberHandle in definition.GetEvents())
        {
            token.ThrowIfCancellationRequested();
            var @event = reader.GetEventDefinition(memberHandle);
            var accessors = @event.GetAccessors();
            var memberAccess = Best(accessors.Adder, accessors.Remover);
            if (!Accept(memberAccess)) continue;
            if (!Spend()) break;
            members.Add(new(LensMemberKind.Event, reader.GetString(@event.Name), memberAccess, references.Resolve(@event.Type, scope))
            {
                Modifiers = MethodFlags(accessors.Adder),
                Attributes = Attributes(@event.GetCustomAttributes())
            });
        }
        foreach (var memberHandle in definition.GetMethods())
        {
            token.ThrowIfCancellationRequested();
            var method = reader.GetMethodDefinition(memberHandle);
            var name = reader.GetString(method.Name);
            var memberAccess = Access(memberHandle);
            if (!Accept(memberAccess) || (method.Attributes & MethodAttributes.SpecialName) != 0 && RuntimeInspector.Accessor(name)) continue;
            if (!Spend()) break;
            var methodGenerics = method.GetGenericParameters();
            var methodScope = scope with { MethodParameters = Names(methodGenerics) };
            references.Check(method.Signature, SignatureKind.Method);
            var signature = method.DecodeSignature(references, methodScope);
            var parameterHandles = method.GetParameters();
            var returnHandle = parameterHandles.FirstOrDefault(h => reader.GetParameter(h).SequenceNumber == 0);
            var constructor = name is ".ctor" or ".cctor";
            members.Add(new(constructor ? LensMemberKind.Constructor : LensMemberKind.Method,
                constructor ? rawName : name, memberAccess, constructor ? null : signature.ReturnType)
            {
                Modifiers = MethodFlags(memberHandle),
                Attributes = Attributes(method.GetCustomAttributes()),
                ReturnAttributes = returnHandle.IsNil ? [] : Attributes(reader.GetParameter(returnHandle).GetCustomAttributes()),
                GenericParameters = Generics(methodGenerics, methodScope),
                Parameters = Parameters(signature.ParameterTypes, parameterHandles),
                IlRelativeVirtualAddress = method.RelativeVirtualAddress == 0 ? null : method.RelativeVirtualAddress
            });
        }
        return new(id, scope.TypeParameters.IsEmpty ? rawName : rawName + "<" + string.Join(", ", scope.TypeParameters) + ">",
            fullName, space, assembly, kind, access, Exposed(handle))
        {
            Origin = LensOrigin.Metadata,
            IsPartial = memberLimit,
            BaseType = baseType,
            Interfaces = definition.GetInterfaceImplementations().Select(h =>
                references.Resolve(reader.GetInterfaceImplementation(h).Interface, scope)).OrderBy(t => t.Id, StringComparer.Ordinal).ToImmutableArray(),
            GenericParameters = Generics(genericHandles, scope),
            Modifiers = modifiers.ToImmutable(),
            Attributes = attributes,
            DeclaringTypeId = parent.IsNil ? null : references.Resolve(parent).Id,
            EnumStorage = enumStorage,
            Members = members.OrderBy(m => m.Kind).ThenBy(m => m.Signature, StringComparer.Ordinal).ToImmutableArray()
        };
    }

    private ImmutableArray<LensParameter> Parameters(ImmutableArray<LensTypeRef> types, ParameterHandleCollection handles)
    {
        if (types.IsEmpty) return [];
        var rows = new ParameterHandle[types.Length];
        foreach (var handle in handles)
        {
            var position = reader.GetParameter(handle).SequenceNumber;
            if (position > 0 && position <= rows.Length) rows[position - 1] = handle;
        }
        return types.Select((type, index) =>
        {
            var byRef = type.Display.EndsWith('&');
            if (byRef) type = type with { Display = type.Display[..^1] };
            if (rows[index].IsNil) return new LensParameter("arg" + (index + 1), type, byRef ? "ref" : "");
            var row = reader.GetParameter(rows[index]);
            var args = Attributes(row.GetCustomAttributes());
            var passing = byRef ? (row.Attributes & ParameterAttributes.Out) != 0 ? "out" :
                (row.Attributes & ParameterAttributes.In) != 0 ? "in" : "ref" :
                args.Any(a => a.TypeName == "System.ParamArrayAttribute") ? "params" : "";
            return new LensParameter(reader.GetString(row.Name), type, passing, Constant(row.GetDefaultValue())) { Attributes = args };
        }).ToImmutableArray();
    }

    private ImmutableArray<string> Names(GenericParameterHandleCollection handles) =>
        handles.Select(h => reader.GetString(reader.GetGenericParameter(h).Name)).ToImmutableArray();

    private ImmutableArray<LensGenericParameter> Generics(GenericParameterHandleCollection handles, GenericScope scope) =>
        handles.Select(h =>
        {
            var parameter = reader.GetGenericParameter(h);
            var flags = parameter.Attributes;
            var variance = (flags & GenericParameterAttributes.VarianceMask) switch
            {
                GenericParameterAttributes.Covariant => "out",
                GenericParameterAttributes.Contravariant => "in",
                _ => ""
            };
            var constraints = ImmutableArray.CreateBuilder<string>();
            var valueType = (flags & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0;
            if (valueType) constraints.Add(Attributes(parameter.GetCustomAttributes())
                .Any(a => a.TypeName == "System.Runtime.CompilerServices.IsUnmanagedAttribute") ? "unmanaged" : "struct");
            if ((flags & GenericParameterAttributes.ReferenceTypeConstraint) != 0) constraints.Add("class");
            constraints.AddRange(parameter.GetConstraints().Select(c => references.Resolve(reader.GetGenericParameterConstraint(c).Type, scope).Display)
                .Where(name => !valueType || name != "System.ValueType").Order(StringComparer.Ordinal));
            if (!valueType && (flags & GenericParameterAttributes.DefaultConstructorConstraint) != 0) constraints.Add("new()");
            return new LensGenericParameter(reader.GetString(parameter.Name), variance, constraints.ToImmutable());
        }).ToImmutableArray();

    private ImmutableArray<LensAttribute> Attributes(CustomAttributeHandleCollection handles)
    {
        var attributes = ImmutableArray.CreateBuilder<LensAttribute>();
        foreach (var handle in handles)
        {
            token.ThrowIfCancellationRequested();
            var attribute = reader.GetCustomAttribute(handle);
            var parent = attribute.Constructor.Kind switch
            {
                HandleKind.MethodDefinition => (EntityHandle)reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
                HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
                _ => default
            };
            if (parent.IsNil) continue;
            var name = references.Resolve(parent).Display;
            var size = reader.GetBlobReader(attribute.Value).Length;
            if (size > MetadataBounds.MaxBlobBytes)
            {
                partial = true;
                attributes.Add(new(name, [], []));
                continue;
            }
            try
            {
                var parameters = ConstructorParameters(attribute.Constructor);
                attributes.Add(MetadataAttributes.Decode(name, reader.GetBlobReader(attribute.Value), parameters));
            }
            catch (Exception exception) when (exception is BadImageFormatException or NotSupportedException)
            {
                partial = true;
                attributes.Add(new(name, [], []) { MetadataHex = Convert.ToHexString(reader.GetBlobBytes(attribute.Value)) });
            }
        }
        return attributes.OrderBy(a => a.TypeName, StringComparer.Ordinal).ToImmutableArray();
    }

    private ImmutableArray<LensTypeRef> ConstructorParameters(EntityHandle handle)
    {
        if (handle.Kind == HandleKind.MethodDefinition)
        {
            var definition = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
            references.Check(definition.Signature, SignatureKind.Method);
            return definition.DecodeSignature(references, default).ParameterTypes;
        }
        var member = reader.GetMemberReference((MemberReferenceHandle)handle);
        references.Check(member.Signature, SignatureKind.Method);
        return member.DecodeMethodSignature(references, default).ParameterTypes;
    }

    private string? Constant(ConstantHandle handle)
    {
        if (handle.IsNil) return null;
        var constant = reader.GetConstant(handle);
        if (reader.GetBlobReader(constant.Value).Length > options.MaxSourceFileSize)
        {
            partial = true;
            return null;
        }
        return RuntimeInspector.Scalar(reader.GetBlobReader(constant.Value).ReadConstant(constant.TypeCode));
    }

    private bool Exposed(TypeDefinitionHandle handle)
    {
        for (var depth = 0; !handle.IsNil && depth <= 64; depth++)
        {
            var definition = reader.GetTypeDefinition(handle);
            if (!RuntimeInspector.Visible(RuntimeInspector.TypeAccess(definition.Attributes))) return false;
            handle = definition.GetDeclaringType();
        }
        return handle.IsNil;
    }

    private LensAccess Access(MethodDefinitionHandle handle) => handle.IsNil ? LensAccess.Private :
        RuntimeInspector.Access((int)reader.GetMethodDefinition(handle).Attributes);
    private LensAccess Best(MethodDefinitionHandle left, MethodDefinitionHandle right) => (LensAccess)Math.Max((int)Access(left), (int)Access(right));
    private bool Accept(LensAccess access) => options.IncludePrivateMembers || RuntimeInspector.Visible(access);
    private bool Spend()
    {
        if (remaining == 0)
        {
            memberLimit = true;
            return false;
        }
        remaining--;
        return true;
    }

    private ImmutableArray<string> MethodFlags(MethodDefinitionHandle handle)
    {
        if (handle.IsNil) return [];
        var flags = reader.GetMethodDefinition(handle).Attributes;
        var result = ImmutableArray.CreateBuilder<string>();
        if ((flags & MethodAttributes.Static) != 0) result.Add("static");
        if ((flags & MethodAttributes.Abstract) != 0) result.Add("abstract");
        else if ((flags & MethodAttributes.Virtual) != 0) result.Add((flags & MethodAttributes.NewSlot) != 0 ? "virtual" : "override");
        if ((flags & (MethodAttributes.Virtual | MethodAttributes.Final)) == (MethodAttributes.Virtual | MethodAttributes.Final)) result.Add("final");
        return result.ToImmutable();
    }
}
