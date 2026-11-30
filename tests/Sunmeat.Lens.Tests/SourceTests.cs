using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Sunmeat.Lens.Roslyn;

namespace Sunmeat.Lens.Tests;

public sealed class SourceTests
{
    [Fact]
    public void SemanticSourceAnalysisModelsModernConstructsLocationsAndCalls()
    {
        var model = LensSource.AnalyzeSource("""
            using System.Collections.Generic;
            namespace Store;
            /// <summary>A persistence contract.</summary>
            public interface IRepository { int Count(); }
            public sealed class MemoryRepository : IRepository { public int Count() => 3; }
            public readonly record struct Product(string Name);
            public sealed class Service(IRepository repository)
            {
                public List<Product> Products { get; } = [new Product("fixture")];
                public string? Find(bool include)
                {
                    if (include && repository.Count() > 0) return "found";
                    return null;
                }
            }
            """, "Store.cs");
        Assert.False(model.IsPartial, string.Join("; ", model.Diagnostics.Select(item => item.Message)));
        Assert.Equal(LensOrigin.Source, model.Origin);
        var product = model.Types.Single(type => type.Name == "Product");
        Assert.Equal(LensTypeKind.Struct, product.Kind);
        Assert.Contains("record", product.Modifiers);
        Assert.Contains("readonly", product.Modifiers);
        var service = model.Types.Single(type => type.Name == "Service");
        Assert.Equal("Store.cs", service.Location!.Path);
        Assert.Contains(service.Members, member => member.Kind == LensMemberKind.Constructor && member.Parameters.Length == 1);
        Assert.Contains(service.Methods, member => member.Name == "Find" && member.ValueType!.Display.EndsWith('?'));
        Assert.Contains(model.Calls, edge => edge.From == service.Id && edge.To.EndsWith("::Store.IRepository", StringComparison.Ordinal));
        Assert.Contains(model.DependencyGraph().Edges, edge => edge.Kind == LensRelationship.Implements);
        Assert.Contains(model.Metrics, metric => metric.Name == "cyclomatic-complexity" && metric.Subject.Contains("Find", StringComparison.Ordinal) && metric.Value == 3);
        Assert.Contains(model.Metrics, metric => metric.Name == "comment-lines" && metric.Value == 1);
    }

    [Fact]
    public void MissingSymbolsProducePartialResultsAndNoFabricatedCallEdges()
    {
        var model = LensSource.AnalyzeSource("""
            public class Recognized
            {
                public void Run() { MissingType.Perform(); }
            }
            """);
        Assert.True(model.IsPartial);
        Assert.Single(model.Types);
        Assert.Contains(model.Diagnostics, item => item.Severity == LensSeverity.Error && item.Location!.Path == "Source.cs");
        Assert.Empty(model.Calls);
    }

    [Fact]
    public void ProjectAnalysisReadsDeclarationsAndNeverRunsTargetsOrFollowsExternalPaths()
    {
        using var folder = new TempFolder();
        folder.File("Hidden.cs", "public class UnrelatedOutsideProject;");
        var project = folder.File("Project/Example.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net8.0;net11.0</TargetFrameworks>
                <ImplicitUsings>enable</ImplicitUsings>
                <DefineConstants>LENS_FIXTURE</DefineConstants>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Example.Dependency" Version="1.2.3" />
                <Compile Remove="Excluded/**/*.cs" />
                <Compile Include="../Hidden.cs" />
              </ItemGroup>
              <Target Name="WriteMarker" BeforeTargets="Build">
                <WriteLinesToFile File="target-ran.txt" Lines="unexpected" />
              </Target>
            </Project>
            """);
        folder.File("Project/Visible.cs", """
            #if LENS_FIXTURE
            public class Visible { public List<int> Values { get; } = new List<int>(); }
            #endif
            """);
        folder.File("Project/Excluded/Nested/Excluded.cs", "public class Excluded;");
        folder.File("Project/obj/Generated.cs", "public class Generated;");
        var model = LensSource.AnalyzeProject(project);
        Assert.Equal("Visible", Assert.Single(model.Types).Name);
        Assert.True(model.IsPartial);
        Assert.Contains(model.Diagnostics, item => item.Code == "LENS2102");
        Assert.Contains(model.Diagnostics, item => item.Code == "LENS2107");
        Assert.DoesNotContain(model.Diagnostics, item => item.Code.StartsWith("CS", StringComparison.Ordinal));
        var declaration = Assert.Single(model.Projects);
        Assert.Equal(["net8.0", "net11.0"], declaration.TargetFrameworks.ToArray());
        Assert.Equal(new LensProjectReference("Example.Dependency", "1.2.3"), Assert.Single(declaration.PackageReferences));
        Assert.Equal("Visible.cs", Assert.Single(declaration.Files));
        Assert.False(File.Exists(folder.PathOf("Project/target-ran.txt")));
    }

    [Theory]
    [InlineData("Example.sln", """
        Microsoft Visual Studio Solution File, Format Version 12.00
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "App", "App\App.csproj", "{2989388D-9669-4ABC-8F94-A4B2C407753E}"
        EndProject
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Lib", "Lib\Lib.csproj", "{B20B9426-7D8A-4E57-9134-F1D0D5C2BB83}"
        EndProject
        """)]
    [InlineData("Example.slnx", """<Solution><Project Path="App/App.csproj" /><Project Path="Lib/Lib.csproj" /></Solution>""")]
    public void SolutionResolvesSourceProjectReferencesInBothFormats(string name, string content)
    {
        using var folder = new TempFolder();
        folder.File("App/App.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="../Lib/Lib.csproj" /></ItemGroup></Project>""");
        folder.File("Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk" />""");
        folder.File("App/Consumer.cs", "namespace App; public class Consumer { public Lib.Target Instance { get; } = new(); }");
        folder.File("Lib/Target.cs", "namespace Lib; public class Target;");
        var model = LensSource.AnalyzeSolution(folder.File(name, content));
        Assert.Equal(2, model.Projects.Length);
        Assert.Equal(2, model.Types.Length);
        Assert.Contains(model.DependencyGraph().Edges, edge => edge.From == "App::App.Consumer" && edge.To == "Lib::Lib.Target");
        Assert.DoesNotContain(model.Diagnostics, item => item.Severity == LensSeverity.Error);
    }

    [Fact]
    public void ExternalEntitiesLinksAndResourceOverrunsAreSkipped()
    {
        using var folder = new TempFolder();
        var file = folder.File("Source.cs", new string(' ', 255));
        Assert.Contains(LensSource.Create(new LensOptions { MaxSourceFileSize = 10 }).AnalyzeFile(file).Diagnostics, item => item.Code == "LENS2101");
        var project = folder.File("Bad.csproj", """
            <!DOCTYPE Project [<!ENTITY x SYSTEM "unreadable.xml">]>
            <Project>&x;</Project>
            """);
        Assert.Contains(LensSource.AnalyzeProject(project).Diagnostics, item => item.Code == "LENS2108");
        Assert.Throws<OperationCanceledException>(() => LensSource.AnalyzeDirectory(folder.PathOf("."), new CancellationToken(true)));
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(folder.PathOf("Link.cs"), file);
            Assert.Contains(LensSource.AnalyzeDirectory(folder.PathOf(".")).Diagnostics, item => item.Code == "LENS2107");
        }
    }

    [Fact]
    public void MetadataInspectionDoesNotLoadOrRunAModuleInitializer()
    {
        using var folder = new TempFolder();
        const string module = "LensUnloadedTestAssembly";
        var path = folder.PathOf(module + ".dll");
        var syntax = CSharpSyntaxTree.ParseText("""
            using System;
            using System.Runtime.CompilerServices;
            public static class Entry
            {
                [ModuleInitializer]
                public static void Start() => throw new InvalidOperationException("This fixture must never run.");
            }
            """);
        var build = CSharpCompilation.Create(module, [syntax], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var emitted = build.Emit(path);
        Assert.True(emitted.Success, string.Join("; ", emitted.Diagnostics));
        var model = Lens.AnalyzeAssembly(path);
        Assert.Contains(model.Types, type => type.Name == "Entry");
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetName().Name == module);
        Assert.Contains(model.Types.SelectMany(type => type.Methods), method => method.IlRelativeVirtualAddress > 0);
    }
}
