using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Sunmeat.Lens;

internal readonly record struct GenericScope(ImmutableArray<string> TypeParameters, ImmutableArray<string> MethodParameters);

internal sealed class MetadataTypes(MetadataReader reader, string assembly) :
    ISignatureTypeProvider<LensTypeRef, GenericScope>
{
    private readonly HashSet<TypeSpecificationHandle> active = [];

    internal void Check(BlobHandle handle, SignatureKind? kind) => MetadataBounds.Signature(reader, handle, kind);

    internal LensTypeRef Resolve(EntityHandle handle, GenericScope scope = default) => handle.Kind switch
    {
        HandleKind.TypeDefinition => GetTypeFromDefinition(reader, (TypeDefinitionHandle)handle, 0),
        HandleKind.TypeReference => GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0),
        HandleKind.TypeSpecification => GetTypeFromSpecification(reader, scope, (TypeSpecificationHandle)handle, 0),
        _ => throw new BadImageFormatException("The metadata handle is not a type.")
    };

    internal (string FullName, string Namespace) Definition(TypeDefinitionHandle handle)
    {
        var parts = new List<string>();
        while (!handle.IsNil)
        {
            if (parts.Count == 64) throw new BadImageFormatException("The nested type depth exceeds the inspection budget.");
            var definition = reader.GetTypeDefinition(handle);
            var parent = definition.GetDeclaringType();
            parts.Add(reader.GetString(definition.Name));
            if (parent.IsNil)
            {
                var space = reader.GetString(definition.Namespace);
                parts.Reverse();
                return (Prefix(space, string.Join('+', parts)), space);
            }
            handle = parent;
        }
        throw new BadImageFormatException("The type is missing its definition.");
    }

    public LensTypeRef GetTypeFromDefinition(MetadataReader metadata, TypeDefinitionHandle handle, byte rawTypeKind) =>
        Named(assembly, Definition(handle).FullName);

    public LensTypeRef GetTypeFromReference(MetadataReader metadata, TypeReferenceHandle handle, byte rawTypeKind)
    {
        var parts = new List<string>();
        while (!handle.IsNil)
        {
            if (parts.Count == 64) throw new BadImageFormatException("The type reference depth exceeds the inspection budget.");
            var reference = metadata.GetTypeReference(handle);
            parts.Add(metadata.GetString(reference.Name));
            if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
            {
                handle = (TypeReferenceHandle)reference.ResolutionScope;
                continue;
            }
            var scope = reference.ResolutionScope.Kind switch
            {
                HandleKind.AssemblyReference => metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope).Name),
                HandleKind.ModuleDefinition => assembly,
                HandleKind.ModuleReference => metadata.GetString(metadata.GetModuleReference((ModuleReferenceHandle)reference.ResolutionScope).Name),
                _ => ""
            };
            parts.Reverse();
            return Named(scope, Prefix(metadata.GetString(reference.Namespace), string.Join('+', parts)));
        }
        throw new BadImageFormatException("The type is missing its reference.");
    }

    public LensTypeRef GetTypeFromSpecification(MetadataReader metadata, GenericScope scope, TypeSpecificationHandle handle, byte rawTypeKind)
    {
        if (active.Count == 12 || !active.Add(handle)) throw new BadImageFormatException("The type specification is recursive or too deep.");
        try
        {
            var specification = metadata.GetTypeSpecification(handle);
            Check(specification.Signature, null);
            return specification.DecodeSignature(this, scope);
        }
        finally { active.Remove(handle); }
    }

    public LensTypeRef GetPrimitiveType(PrimitiveTypeCode typeCode) => Named("System.Private.CoreLib", "System." + typeCode);
    public LensTypeRef GetSZArrayType(LensTypeRef elementType) => Decorate(elementType, "[]");
    public LensTypeRef GetArrayType(LensTypeRef elementType, ArrayShape shape) => shape.Rank is < 1 or > 32
        ? throw new BadImageFormatException("The array rank is outside the supported limit.")
        : Decorate(elementType, shape.Rank == 1 ? "[*]" : "[" + new string(',', shape.Rank - 1) + "]");
    public LensTypeRef GetByReferenceType(LensTypeRef elementType) => Decorate(elementType, "&");
    public LensTypeRef GetPointerType(LensTypeRef elementType) => Decorate(elementType, "*");
    public LensTypeRef GetPinnedType(LensTypeRef elementType) => Decorate(elementType, " pinned");

    public LensTypeRef GetModifiedType(LensTypeRef modifier, LensTypeRef unmodifiedType, bool isRequired) =>
        unmodifiedType with { Id = unmodifiedType.Id + (isRequired ? " modreq(" : " modopt(") + modifier.Id + ")" };

    public LensTypeRef GetGenericMethodParameter(GenericScope scope, int index) => Parameter(scope.MethodParameters, "!!", index);
    public LensTypeRef GetGenericTypeParameter(GenericScope scope, int index) => Parameter(scope.TypeParameters, "!", index);
    public LensTypeRef GetGenericInstantiation(LensTypeRef type, ImmutableArray<LensTypeRef> arguments)
    {
        if (arguments.Sum(t => (long)t.Id.Length + t.Display.Length + 3) + type.Id.Length + type.Display.Length > 32_768)
            throw MetadataBounds.Invalid();
        var ids = string.Join(",", arguments.Select(t => t.Id));
        var display = string.Join(", ", arguments.Select(t => t.Display));
        return new(type.Id + "[" + ids + "]", type.Display + "<" + display + ">")
        {
            Definitions = type.Definitions.Concat(arguments.SelectMany(t => t.Definitions)).Distinct().ToImmutableArray()
        };
    }

    public LensTypeRef GetFunctionPointerType(MethodSignature<LensTypeRef> signature)
    {
        var elements = signature.ParameterTypes.Add(signature.ReturnType);
        if (elements.Sum(t => (long)t.Id.Length + t.Display.Length + 3) > 32_768) throw MetadataBounds.Invalid();
        return new("fn:" + signature.Header.CallingConvention + "(" + string.Join(",", elements.Select(t => t.Id)) + ")",
            "delegate*<" + string.Join(", ", elements.Select(t => t.Display)) + ">")
        { Definitions = elements.SelectMany(element => element.Definitions).Distinct().ToImmutableArray() };
    }

    private static string Prefix(string space, string name) => space.Length == 0 ? name : space + "." + name;
    private static LensTypeRef Named(string scope, string name)
    {
        var id = scope + "::" + name;
        return new(id, RuntimeInspector.RemoveArity(name).Replace('+', '.')) { Definitions = [id] };
    }

    private static LensTypeRef Decorate(LensTypeRef element, string suffix) =>
        new(element.Id + suffix, element.Display + suffix) { Definitions = element.Definitions };

    private static LensTypeRef Parameter(ImmutableArray<string> names, string prefix, int index) => new(prefix + index,
        !names.IsDefault && index >= 0 && index < names.Length ? names[index] : prefix + index);
}
