using System.Collections;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sunmeat.Lens.Roslyn;

namespace Sunmeat.Lens.Tests;

public sealed class TraversalTests
{
    [Fact]
    public void UmlDiscoversDeclaredTypesInGenericMembersWithinTheDepthLimit()
    {
        var shallow = Lens.Uml<Derived>(new UmlOptions { IncludeRelatedTypes = true, MaxDepth = 0 });
        Assert.Single(shallow.Nodes);
        var diagram = Lens.Uml<Derived>(new UmlOptions { IncludeRelatedTypes = true, MaxDepth = 2, ShowAttributes = true });
        Assert.Contains(diagram.Nodes, node => node.Label == nameof(Parent));
        Assert.Contains(diagram.Nodes, node => node.Label == nameof(Contract));
        Assert.Contains(diagram.Nodes, node => node.Label == nameof(Product));
        Assert.Contains(diagram.Edges, edge => edge.Kind == LensRelationship.Inherits);
        Assert.Contains(diagram.Edges, edge => edge.Kind == LensRelationship.Implements);
        var project = Lens.GetDerivedTypes<Parent>(typeof(Parent).Assembly);
        Assert.Contains(project.Types, type => type.Name == nameof(Derived));
        Assert.DoesNotContain(project.Types, type => type.Name == nameof(Parent));
    }

    [Fact]
    public void CollectionErrorsAndScalarValuesAreRepresentedWithoutEmittingAnExceptionMessage()
    {
        var model = new Values
        {
            Broken = new FailingEnumerable(),
            Identifier = Guid.Parse("7fc366ee-c3c4-4572-8a09-ea3bfbd70662"),
            Started = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            Stamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            Day = new DateOnly(2026, 1, 2),
            Time = new TimeOnly(3, 4, 5),
            Interval = TimeSpan.FromMinutes(4),
            State = ConsoleColor.Blue,
            Mark = 'q'
        };
        var safe = Lens.Create(new LensOptions { EnumerateSequences = true }).Inspect(model);
        Assert.True(safe.IsPartial);
        Assert.Contains(safe.Root.Children.Single(child => child.Name == "Broken").Children, child => child.Kind == LensValueKind.Error);
        Assert.Contains("2026-01-02T03:04:05", safe.ToText());
        Assert.Contains("7fc366ee-c3c4-4572-8a09-ea3bfbd70662", safe.ToText());
        Assert.Contains("State: Blue", safe.ToText());
        Assert.Contains("Mark: q", safe.ToText());
        Assert.DoesNotContain("untrusted detail", safe.ToText());
    }

    [Fact]
    public void SolutionProvidesEvidenceForCyclicProjectReferencesAndDuplicateAssemblyNames()
    {
        using var folder = new TempFolder();
        folder.File("A/A.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><AssemblyName>Shared</AssemblyName></PropertyGroup>
              <ItemGroup><ProjectReference Include="../B/B.csproj" /></ItemGroup>
            </Project>
            """);
        folder.File("B/B.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><AssemblyName>Shared</AssemblyName></PropertyGroup>
              <ItemGroup><ProjectReference Include="../A/A.csproj" /></ItemGroup>
            </Project>
            """);
        folder.File("A/A.cs", "public class A;");
        folder.File("B/B.cs", "public class B;");
        var path = folder.File("Sample.slnx", """<Solution><Project Path="A/A.csproj"/><Project Path="B/B.csproj"/></Solution>""");
        var model = LensSource.AnalyzeSolution(path);
        Assert.True(model.IsPartial);
        Assert.Equal(2, model.Types.Length);
        Assert.Contains(model.Diagnostics, item => item.Code == "LENS2104");
        Assert.Contains(model.Diagnostics, item => item.Code == "LENS2105");
        Assert.Equal(2, model.Types.Select(type => type.Assembly).Distinct().Count());
        var empty = LensSource.AnalyzeSolution(folder.File("Empty.slnx", "<Solution />"));
        Assert.Contains(empty.Diagnostics, item => item.Code == "LENS2103");
    }

    [Fact]
    public void SourceAnalysisReadsMemberShapesAndRetainsVersionedDocumentationOutput()
    {
        using var folder = new TempFolder();
        var file = folder.File("Shapes.cs", """
            using System;
            using System.Text.Json;
            namespace Samples;
            public delegate void Change(char value);
            public enum Status : ulong { Active = 2 }
            public interface ISequence<out T> where T : class { T Read(); }
            public unsafe class Example<T> where T : unmanaged
            {
                [Obsolete("demonstration")]
                public readonly T* Pointer;
                public event Change Changed { add {} remove {} }
                public const char Letter = 'b';
                public Status[] Choices { get; init; } = [Status.Active];
                public void Notify(ref int count, params string[] labels) => count += labels.Length;
                public string Encode() => JsonSerializer.Serialize(Choices);
            }
            public class NoticeAttribute(Type type) : Attribute { public string[] Keys { get; set; } = []; }
            [Notice(typeof(Status), Keys = new[] { "alpha", "beta" })]
            public class Notice;
            """);
        var model = LensSource.AnalyzeFile(file);
        Assert.False(model.IsPartial, string.Join("; ", model.Diagnostics.Select(item => item.Message)));
        var type = model.Types.Single(candidate => candidate.Name == "Example<T>");
        Assert.Contains("unmanaged", Assert.Single(type.GenericParameters).Constraints);
        Assert.Contains(type.Members, member => member.Kind == LensMemberKind.Event && member.Name == "Changed");
        Assert.Contains(type.Members, member => member.Name == "Pointer" && member.ValueType!.Display.EndsWith('*'));
        Assert.Contains(type.Methods, member => member.Name == "Notify" && member.Parameters[0].Passing == "ref");
        Assert.Equal(1, model.Features["serialization"]);
        var path = folder.PathOf("types.md");
        model.SaveMarkdown(path);
        Assert.Contains("Pointer", File.ReadAllText(path));

        var limited = LensSource.Create(new LensOptions { MaxTypes = 1, MaxMembers = 1 }).AnalyzeFile(file);
        Assert.True(limited.IsPartial);
        Assert.Single(limited.Types);
        Assert.Contains(limited.Diagnostics, item => item.Code == "LENS2101");
    }

    [Fact]
    public void PeReadsMultidimensionalArraysPointersAndFunctionPointers()
    {
        using var folder = new TempFolder();
        var file = folder.PathOf("Shapes.dll");
        var source = CSharpSyntaxTree.ParseText("""
            public unsafe class Shapes
            {
                public int[,] Table = new int[1, 2];
                public int* Pointer;
                public delegate*<int, void> Callback;
                public ref int ByReference(ref int value) => ref value;
            }
            """);
        var assembly = CSharpCompilation.Create("Shapes", [source], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        var emitted = assembly.Emit(file);
        Assert.True(emitted.Success, string.Join("; ", emitted.Diagnostics));
        var model = Lens.AnalyzeAssembly(file);
        var type = Assert.Single(model.Types);
        Assert.Contains(type.Members, member => member.Name == "Table" && member.ValueType!.Display == "System.Int32[,]");
        Assert.Contains(type.Members, member => member.Name == "Pointer" && member.ValueType!.Display == "System.Int32*");
        Assert.Contains(type.Members, member => member.Name == "Callback" && member.ValueType!.Display.StartsWith("delegate*", StringComparison.Ordinal));
        Assert.Contains(type.Methods, member => member.Name == "ByReference" && member.Parameters[0].Passing == "ref");
        var limited = Lens.Create(new LensOptions { MaxMembers = 1 }).AnalyzeAssembly(file);
        Assert.Contains(limited.Diagnostics, item => item.Code == "LENS1106");
        Assert.True(limited.PublicApi().IsPartial);
    }

    public interface Contract;

    public abstract class Parent
    {
        public abstract Product Find();
    }

    public sealed class Derived : Parent, Contract
    {
        public List<Product> Items { get; } = [];
        public override Product Find() => new();
    }

    public sealed class Product;

    private sealed class FailingEnumerable : IEnumerable
    {
        public IEnumerator GetEnumerator() => throw new InvalidOperationException("untrusted detail");
    }

    private sealed class Values
    {
        public IEnumerable? Broken;
        public Guid Identifier;
        public DateTime Started;
        public DateTimeOffset Stamp;
        public DateOnly Day;
        public TimeOnly Time;
        public TimeSpan Interval;
        public ConsoleColor State;
        public char Mark;
    }
}
