namespace Sunmeat.Lens;

/// <summary>Inspection policy, captured when the inspector is created.</summary>
public sealed record LensOptions
{
    /// <summary>Includes non-public and compiler-generated members.</summary>
    public bool IncludePrivateMembers { get; init; }
    /// <summary>Includes inherited runtime declarations.</summary>
    public bool IncludeInheritedMembers { get; init; }
    /// <summary>Opt in to invoking property getters on inspected objects.</summary>
    public bool ReadPropertyValues { get; init; }
    /// <summary>Opt in to enumerating user-defined sequences.</summary>
    public bool EnumerateSequences { get; init; }
    /// <summary>Maximum depth of an object or related-type traversal.</summary>
    public int MaxDepth { get; init; } = 5;
    /// <summary>Maximum number of types collected.</summary>
    public int MaxTypes { get; init; } = 10_000;
    /// <summary>Maximum number of members collected in one analysis.</summary>
    public int MaxMembers { get; init; } = 100_000;
    /// <summary>Maximum number of objects and values collected in one inspection.</summary>
    public int MaxGraphNodes { get; init; } = 2_000;
    /// <summary>Greatest number of entries inspected from one collection.</summary>
    public int MaxCollectionItems { get; init; } = 50;
    /// <summary>Maximum number of bytes read from a PE file.</summary>
    public long MaxAssemblyBytes { get; init; } = 128 * 1024 * 1024;
    /// <summary>Maximum number of bytes read from one source or project file.</summary>
    public int MaxSourceFileSize { get; init; } = 2 * 1024 * 1024;
    /// <summary>Maximum number of source or project files discovered per analysis.</summary>
    public int MaxSourceFiles { get; init; } = 1_000;

    internal void Validate()
    {
        Range(MaxDepth, 0, 64);
        Range(MaxTypes, 1, 100_000);
        Range(MaxMembers, 1, 1_000_000);
        Range(MaxGraphNodes, 1, 50_000);
        Range(MaxCollectionItems, 0, 10_000);
        Range(MaxAssemblyBytes, 1, 512 * 1024 * 1024);
        Range(MaxSourceFileSize, 1, 32 * 1024 * 1024);
        Range(MaxSourceFiles, 1, 20_000);
    }

    private static void Range(long value, long minimum, long maximum, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? name = null)
    {
        if (value < minimum || value > maximum) throw new ArgumentOutOfRangeException(name, value, $"Value must be between {minimum} and {maximum}.");
    }
}

/// <summary>English and Ukrainian report languages.</summary>
public enum LensLanguage
{
    /// <summary>English.</summary>
    English,
    /// <summary>Ukrainian.</summary>
    Ukrainian
}

/// <summary>Omits a field or property from object inspection.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class LensIgnoreAttribute : Attribute;

/// <summary>Redacts the value of a field or property during object inspection.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class LensSensitiveAttribute : Attribute;
