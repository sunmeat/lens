using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Sunmeat.Lens;

internal static class MetadataBounds
{
    internal const int MaxBlobBytes = 512;

    internal static void Signature(MetadataReader reader, BlobHandle handle, SignatureKind? kind)
    {
        var blob = reader.GetBlobReader(handle);
        if (blob.Length > MaxBlobBytes) throw Invalid();
        switch (kind)
        {
            case SignatureKind.Field:
                if (blob.ReadSignatureHeader().Kind != SignatureKind.Field) throw Invalid();
                Type(ref blob, 0);
                break;
            case null:
                Type(ref blob, 0);
                break;
            default:
                Method(ref blob, 0, kind.Value);
                break;
        }
        if (blob.RemainingBytes != 0) throw Invalid();
    }

    internal static BadImageFormatException Invalid() => new("An encoded metadata value is invalid or exceeds its inspection budget.");

    private static void Method(ref BlobReader blob, int depth, SignatureKind expected)
    {
        var header = blob.ReadSignatureHeader();
        if (header.Kind != expected) throw Invalid();
        if (header.IsGeneric && blob.ReadCompressedInteger() > MaxBlobBytes) throw Invalid();
        var parameters = Count(ref blob);
        Type(ref blob, depth);
        var sentinel = false;
        for (var i = 0; i < parameters; i++)
        {
            var tag = blob.ReadSignatureTypeCode();
            if (tag == SignatureTypeCode.Sentinel)
            {
                if (sentinel) throw Invalid();
                sentinel = true;
                tag = blob.ReadSignatureTypeCode();
            }
            Type(ref blob, depth, tag);
        }
    }

    private static void Type(ref BlobReader blob, int depth) => Type(ref blob, depth, blob.ReadSignatureTypeCode());

    private static void Type(ref BlobReader blob, int depth, SignatureTypeCode tag)
    {
        if (depth > 24) throw Invalid();
        switch (tag)
        {
            case SignatureTypeCode.Void or SignatureTypeCode.Boolean or SignatureTypeCode.Char or SignatureTypeCode.SByte or SignatureTypeCode.Byte or
                SignatureTypeCode.Int16 or SignatureTypeCode.UInt16 or SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 or SignatureTypeCode.Int64 or
                SignatureTypeCode.UInt64 or SignatureTypeCode.Single or SignatureTypeCode.Double or SignatureTypeCode.String or SignatureTypeCode.Object or
                SignatureTypeCode.IntPtr or SignatureTypeCode.UIntPtr or SignatureTypeCode.TypedReference:
                return;
            case SignatureTypeCode.Pointer or SignatureTypeCode.ByReference or SignatureTypeCode.Pinned or SignatureTypeCode.SZArray:
                Type(ref blob, depth + 1);
                return;
            case SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier:
                Handle(ref blob);
                Type(ref blob, depth + 1);
                return;
            case SignatureTypeCode.TypeHandle:
                Handle(ref blob);
                return;
            case SignatureTypeCode.GenericTypeParameter or SignatureTypeCode.GenericMethodParameter:
                blob.ReadCompressedInteger();
                return;
            case SignatureTypeCode.Array:
                Type(ref blob, depth + 1);
                var rank = blob.ReadCompressedInteger();
                if (rank is < 1 or > 32) throw Invalid();
                var sizes = Count(ref blob);
                if (sizes > rank) throw Invalid();
                for (var i = 0; i < sizes; i++) blob.ReadCompressedInteger();
                var lowerBounds = Count(ref blob);
                if (lowerBounds > rank) throw Invalid();
                for (var i = 0; i < lowerBounds; i++) blob.ReadCompressedSignedInteger();
                return;
            case SignatureTypeCode.FunctionPointer:
                Method(ref blob, depth + 1, SignatureKind.Method);
                return;
            case SignatureTypeCode.GenericTypeInstance:
                if (blob.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle) throw Invalid();
                Handle(ref blob);
                var arguments = Count(ref blob);
                if (arguments == 0) throw Invalid();
                for (var i = 0; i < arguments; i++) Type(ref blob, depth + 1);
                return;
            default:
                throw Invalid();
        }
    }

    private static void Handle(ref BlobReader blob)
    {
        if (blob.ReadTypeHandle().IsNil) throw Invalid();
    }

    private static int Count(ref BlobReader blob)
    {
        var count = blob.ReadCompressedInteger();
        if (count > blob.RemainingBytes) throw Invalid();
        return count;
    }
}

internal static class MetadataAttributes
{
    internal static LensAttribute Decode(string name, BlobReader blob, ImmutableArray<LensTypeRef> parameters)
    {
        if (blob.Length > MetadataBounds.MaxBlobBytes || blob.ReadUInt16() != 1) throw MetadataBounds.Invalid();
        var values = ImmutableArray.CreateBuilder<string>();
        foreach (var parameter in parameters) values.Add(Value(ref blob, FixedType(parameter.Display, 0), 0));
        var named = ImmutableArray.CreateBuilder<string>();
        var count = blob.ReadUInt16();
        if (count > blob.RemainingBytes / 3) throw MetadataBounds.Invalid();
        for (var i = 0; i < count; i++)
        {
            if (blob.ReadByte() is not (0x53 or 0x54)) throw MetadataBounds.Invalid();
            var type = NamedType(ref blob, 0);
            var key = blob.ReadSerializedString() ?? throw MetadataBounds.Invalid();
            named.Add(key + " = " + Value(ref blob, type, 0));
        }
        if (blob.RemainingBytes != 0) throw MetadataBounds.Invalid();
        return new(name, values.ToImmutable(), named.Order(StringComparer.Ordinal).ToImmutableArray());
    }

    private sealed record AttributeType(SerializationTypeCode Code, AttributeType? Element = null);

    private static AttributeType FixedType(string type, int depth)
    {
        if (depth > 8) throw MetadataBounds.Invalid();
        if (type.EndsWith("[]", StringComparison.Ordinal))
            return new(SerializationTypeCode.SZArray, FixedType(type[..^2], depth + 1));
        return new(type switch
        {
            "System.Boolean" => SerializationTypeCode.Boolean,
            "System.Char" => SerializationTypeCode.Char,
            "System.SByte" => SerializationTypeCode.SByte,
            "System.Byte" => SerializationTypeCode.Byte,
            "System.Int16" => SerializationTypeCode.Int16,
            "System.UInt16" => SerializationTypeCode.UInt16,
            "System.Int32" => SerializationTypeCode.Int32,
            "System.UInt32" => SerializationTypeCode.UInt32,
            "System.Int64" => SerializationTypeCode.Int64,
            "System.UInt64" => SerializationTypeCode.UInt64,
            "System.Single" => SerializationTypeCode.Single,
            "System.Double" => SerializationTypeCode.Double,
            "System.String" => SerializationTypeCode.String,
            "System.Type" => SerializationTypeCode.Type,
            "System.Object" => SerializationTypeCode.TaggedObject,
            _ => EnumType(type)
        });
    }

    private static SerializationTypeCode EnumType(string? type) => (type?.Split(',')[0]) switch
    {
        "System.AttributeTargets" or "System.Diagnostics.DebuggableAttribute.DebuggingModes" or
        "System.Diagnostics.DebuggableAttribute+DebuggingModes" or "System.Runtime.InteropServices.UnmanagedType" or
        "System.Runtime.CompilerServices.MethodImplOptions" => SerializationTypeCode.Int32,
        _ => throw new NotSupportedException("The attribute enum storage type is unresolved.")
    };

    private static AttributeType NamedType(ref BlobReader blob, int depth)
    {
        if (depth > 8) throw MetadataBounds.Invalid();
        var code = blob.ReadSerializationTypeCode();
        return code switch
        {
            SerializationTypeCode.SZArray => new(code, NamedType(ref blob, depth + 1)),
            SerializationTypeCode.Enum => new(EnumType(blob.ReadSerializedString())),
            _ => new(code)
        };
    }

    private static string Value(ref BlobReader blob, AttributeType type, int depth)
    {
        if (depth > 12) throw MetadataBounds.Invalid();
        if (type.Code == SerializationTypeCode.TaggedObject)
        {
            var actual = NamedType(ref blob, 0);
            return Value(ref blob, actual, depth + 1);
        }
        if (type.Code == SerializationTypeCode.SZArray)
        {
            var count = blob.ReadInt32();
            if (count == -1) return "null";
            if (count < 0 || count > blob.RemainingBytes || type.Element is null) throw MetadataBounds.Invalid();
            var values = new string[count];
            for (var i = 0; i < count; i++) values[i] = Value(ref blob, type.Element, depth + 1);
            return "[" + string.Join(", ", values) + "]";
        }
        if (type.Code == SerializationTypeCode.Type)
        {
            var typeName = blob.ReadSerializedString();
            return typeName is null ? "null" : "typeof(" + typeName + ")";
        }
        object? value = type.Code switch
        {
            SerializationTypeCode.Boolean => blob.ReadBoolean(),
            SerializationTypeCode.Char => blob.ReadChar(),
            SerializationTypeCode.SByte => blob.ReadSByte(),
            SerializationTypeCode.Byte => blob.ReadByte(),
            SerializationTypeCode.Int16 => blob.ReadInt16(),
            SerializationTypeCode.UInt16 => blob.ReadUInt16(),
            SerializationTypeCode.Int32 => blob.ReadInt32(),
            SerializationTypeCode.UInt32 => blob.ReadUInt32(),
            SerializationTypeCode.Int64 => blob.ReadInt64(),
            SerializationTypeCode.UInt64 => blob.ReadUInt64(),
            SerializationTypeCode.Single => blob.ReadSingle(),
            SerializationTypeCode.Double => blob.ReadDouble(),
            SerializationTypeCode.String => blob.ReadSerializedString(),
            _ => throw MetadataBounds.Invalid()
        };
        return RuntimeInspector.Scalar(value) ?? "null";
    }
}
