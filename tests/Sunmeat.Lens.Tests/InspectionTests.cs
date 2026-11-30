using System.Collections;
using Sunmeat.Lens.Roslyn;

namespace Sunmeat.Lens.Tests;

public sealed class InspectionTests
{
    [Fact]
    public void RuntimeInspectionModelsMembersVisibilityAndGenericConstraints()
    {
        var basic = Lens.Inspect<ComplexRecord>();
        Assert.Contains("record (inferred)", basic.Modifiers);
        Assert.Contains(basic.Properties, property => property.Name == "Value" && property.ValueType!.Display.EndsWith('?'));
        Assert.Contains(basic.Properties, property => property.Name == "Item" && property.Parameters.Length == 1);
        Assert.Contains(basic.Members, member => member.Kind == LensMemberKind.Event && member.Name == "Updated");
        Assert.Contains(basic.Members, member => member.Name == "Number" && member.Constant == "8");
        Assert.DoesNotContain(basic.Members, member => member.Name == "Hidden" || member.Name.StartsWith("get_", StringComparison.Ordinal));
        var detailed = Lens.Create(new LensOptions { IncludePrivateMembers = true, IncludeInheritedMembers = true }).Inspect<ComplexRecord>();
        Assert.Contains(detailed.Members, member => member.Name == "Hidden" && member.Access == LensAccess.PrivateProtected);
        Assert.Contains(detailed.Members, member => member.Name == "ToString" && member.Modifiers.Contains("inherited"));
        var generic = Lens.Inspect(typeof(Gateway<>));
        var parameter = Assert.Single(generic.GenericParameters);
        Assert.Contains("class", parameter.Constraints);
        Assert.Contains("new()", parameter.Constraints);
        Assert.Contains(typeof(IContract).FullName!.Replace('+', '.'), parameter.Constraints);
        Assert.Equal(LensTypeKind.Delegate, Lens.Inspect<Change>().Kind);
        Assert.Equal("System.Byte", Lens.Inspect<State>().EnumStorage!.Display);
        Assert.Contains(Lens.Inspect<State>().Members, member => member.Name == "Ready" && member.Constant == "7");
    }

    [Fact]
    public void RuntimeAndMetadataAttributeInspectionDoesNotCallUserConstructors()
    {
        var attr = Assert.Single(Lens.Attributes<Decorated>(), attribute => attribute.TypeName.EndsWith("DoNotRunAttribute", StringComparison.Ordinal));
        Assert.Equal(["\"demo\"", "3"], attr.Arguments.ToArray());
        Assert.Equal(["Label = \"example\""], attr.NamedArguments.ToArray());
        var snapshot = Lens.AnalyzeAssembly(typeof(Decorated).Assembly.Location);
        var metadata = Assert.Single(snapshot.Types.Single(type => type.Name == "Decorated").Attributes,
            attribute => attribute.TypeName.EndsWith("DoNotRunAttribute", StringComparison.Ordinal));
        Assert.Equal(attr.Arguments.ToArray(), metadata.Arguments.ToArray());
        Assert.Equal(attr.NamedArguments.ToArray(), metadata.NamedArguments.ToArray());
    }

    [Fact]
    public void ObjectInspectionSkipsGettersAndLazySequencesAndRedactsBeforeReading()
    {
        var model = new Profile();
        model.Next = model;
        var result = Lens.Inspect(model);
        Assert.True(result.IsPartial);
        Assert.Equal(0, model.Reads);
        Assert.Contains(result.Root.Children, child => child.Name == "Next" && child.Kind == LensValueKind.Reference && child.Identity == result.Root.Identity);
        Assert.Contains(result.Root.Children, child => child.Name == "Password" && child.Kind == LensValueKind.Redacted);
        Assert.Contains(result.Root.Children, child => child.Name == "ReadMe" && child.Kind == LensValueKind.Skipped);
        Assert.Contains(result.Root.Children, child => child.Name == "Numbers" && child.Kind == LensValueKind.Skipped);
        Assert.DoesNotContain("not-for-the-report", result.ToText(), StringComparison.Ordinal);

        var trusted = Lens.Create(new LensOptions { ReadPropertyValues = true, EnumerateSequences = true, MaxCollectionItems = 2 }).Inspect(model);
        Assert.Equal(1, model.Reads);
        Assert.Contains(trusted.Root.Children, child => child.Name == "ReadMe" && child.Value == "ok");
        Assert.Contains(trusted.Root.Children, child => child.Name == "Fail" && child.Kind == LensValueKind.Error);
        Assert.Equal(2, trusted.Root.Children.Single(child => child.Name == "Items").Children.Length);
        Assert.True(trusted.IsPartial);
    }

    [Fact]
    public void StructuralSnapshotsBoundObjectAndTypeBudgets()
    {
        var limited = Lens.Create(new LensOptions { MaxGraphNodes = 2, MaxTypes = 1, MaxMembers = 1 });
        Assert.True(limited.Inspect(new Profile()).IsPartial);
        var result = limited.AnalyzeTypes([typeof(ComplexRecord), typeof(Profile)]);
        Assert.True(result.IsPartial);
        Assert.Single(result.Types);
        Assert.Single(result.Types[0].Members);
        Assert.Contains(result.Diagnostics, item => item.Code == "LENS1001");
        Assert.Throws<ArgumentOutOfRangeException>(() => Lens.Create(new LensOptions { MaxDepth = 65 }));
    }

    [Fact]
    public void DiscoveryMatchesOpenGenericInterfacesAndParsesMemberPaths()
    {
        var found = Lens.InAssembly(typeof(InspectionTests).Assembly).Classes().Concrete().Implementing(typeof(IHandler<>)).Find();
        Assert.Contains(found.Types, type => type.Name == "Handler<T>");
        Assert.DoesNotContain(found.Types, type => type.Kind == LensTypeKind.Interface);
        Assert.Equal("Nested.Id", Lens.GetMemberPath<PathShape>(shape => shape.Nested.Id));
        Assert.Throws<ArgumentException>(() => Lens.GetMemberPath<PathShape>(shape => shape.Nested.ToString()));
        Assert.True(Lens.Implements<Handler<int>, IHandler<int>>());
        Assert.True(Lens.HasAttribute<Decorated, DoNotRunAttribute>());
        Assert.True(Lens.IsRecord<ComplexRecord>());
    }

    [Fact]
    public void ManagedMetadataReportsManifestAndFailsGracefullyForUnreadableFiles()
    {
        using var folder = new TempFolder();
        var malformed = folder.File("broken.dll", "not a PE");
        Assert.Contains(Lens.AnalyzeAssembly(malformed).Diagnostics, diagnostic => diagnostic.Code == "LENS1102");
        Assert.Contains(Lens.AnalyzeAssembly(folder.PathOf("missing.dll")).Diagnostics, diagnostic => diagnostic.Code == "LENS1103");
        var file = typeof(InspectionTests).Assembly.Location;
        var model = Lens.AnalyzeAssembly(file);
        var manifest = Assert.Single(model.Assemblies);
        Assert.Equal("Sunmeat.Lens.Tests", manifest.Name);
        Assert.StartsWith(".NETCoreApp", manifest.TargetFramework!, StringComparison.Ordinal);
        Assert.NotEqual(Guid.Empty, manifest.ModuleVersionId);
        Assert.Contains(manifest.References, reference => reference.Name == "Sunmeat.Lens");
        Assert.Contains(model.Diagnostics, diagnostic => diagnostic.Code == "LENS1105");
        Assert.Contains(model.Types, type => type.Name == "InspectionTests");
        Assert.Contains(Lens.Create(new LensOptions { MaxAssemblyBytes = 1 }).AnalyzeAssembly(file).Diagnostics,
            diagnostic => diagnostic.Code == "LENS1101");
        Assert.Throws<OperationCanceledException>(() => Lens.AnalyzeAssembly(file, new CancellationToken(true)));
    }

    [Fact]
    public void BoundedRandomNonPeInputsDoNotProduceSuccessfulMetadata()
    {
        using var folder = new TempFolder();
        var file = folder.PathOf("sample.dll");
        var random = new Random(52);
        for (var i = 0; i < 32; i++)
        {
            byte[] bytes = new byte[i * 19];
            random.NextBytes(bytes);
            File.WriteAllBytes(file, bytes);
            var model = Lens.AnalyzeAssembly(file);
            Assert.True(model.IsPartial);
            Assert.Empty(model.Types);
        }
    }

    [Fact]
    public void ParallelRuntimeSnapshotsAndRoslynCallsGiveDeterministicSignatures()
    {
        var signatures = new string[16];
        Parallel.For(0, signatures.Length, i => signatures[i] = i % 2 == 0
            ? Lens.Inspect<ComplexRecord>().ToText()
            : LensSource.AnalyzeSource("public class A { public int X { get; set; } }").Types[0].ToText());
        Assert.Single(signatures.Where((_, index) => index % 2 == 0).Distinct());
        Assert.Single(signatures.Where((_, index) => index % 2 == 1).Distinct());
    }

    public interface IContract;
    public interface IHandler<T>;
    public sealed class Handler<T> : IHandler<T>;
    public sealed class Gateway<T> where T : class, IContract, new();
    public delegate void Change(string data);
    public enum State : byte { Waiting = 1, Ready = 7 }
    public record ComplexRecord(string? Value)
    {
        public const int Number = 8;
        private protected int Hidden => 4;
        public int this[int index] => index;
        public event Change? Updated;
        public void Fire() => Updated?.Invoke("");
    }

    [DoNotRun("demo", 3, Label = "example")]
    public sealed class Decorated;

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class DoNotRunAttribute : Attribute
    {
        public DoNotRunAttribute(string name, int id) => throw new InvalidOperationException(name + id);
        public string Label { get; set; } = "";
    }

    public sealed class PathShape
    {
        public NestedShape Nested { get; } = new();
    }

    public sealed class NestedShape
    {
        public int Id { get; }
    }

    private sealed class Profile
    {
        public int Reads;
        public Profile? Next;
        public List<int> Items = [1, 2, 3, 4];
        public readonly IEnumerable Numbers = Enumerable.Range(1, int.MaxValue);
        public string Password => "not-for-the-report";
        public string ReadMe { get { Reads++; return "ok"; } }
        public string Fail => throw new InvalidOperationException("private detail");
    }
}

internal sealed class TempFolder : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("lens-test-");

    internal string PathOf(string relative) => Path.Combine(folder.FullName, relative);

    internal string File(string relative, string text)
    {
        var path = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    public void Dispose() => folder.Delete(recursive: true);
}
