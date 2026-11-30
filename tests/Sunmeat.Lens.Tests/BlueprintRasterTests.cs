using System.Xml.Linq;
using SkiaSharp;
using Sunmeat.Lens.Raster;
using Sunmeat.Lens.Roslyn;

namespace Sunmeat.Lens.Tests;

public sealed class BlueprintRasterTests
{
    [Fact]
    public void CapturedCSharpFilesRoundTripToANewProjectAndPreserveMethodBodiesAndRelationships()
    {
        using var folder = new TempFolder();
        const string implementation = """
            namespace Example;
            public sealed class Visitor : IPerson
            {
                public string Name => "Олена";
                public string Greet() => $"Hello, {Name}!";
            }
            """;
        folder.File("source/Contracts/IPerson.cs", "namespace Example; public interface IPerson { string Name { get; } }");
        folder.File("source/Visitor.cs", implementation);
        var blueprint = LensProjectBlueprint.FromDirectory("Sample.Project", folder.PathOf("source"), "net8.0");
        var model = blueprint.Analyze();
        Assert.False(model.IsPartial, string.Join("; ", model.Diagnostics.Select(item => item.Message)));
        Assert.Contains(model.DependencyGraph().Edges, edge => edge.Kind == LensRelationship.Implements);
        var path = folder.PathOf("class-diagram.lens.json");
        blueprint.SaveJson(path);
        var loaded = LensProjectBlueprint.LoadJson(path);
        var project = loaded.GenerateProject(folder.PathOf("generated"));
        Assert.Equal(implementation, File.ReadAllText(folder.PathOf("generated/Visitor.cs")));
        Assert.True(File.Exists(folder.PathOf("generated/Contracts/IPerson.cs")));
        Assert.Equal("net8.0", XDocument.Load(project).Descendants("TargetFramework").Single().Value);
        var recreated = LensSource.AnalyzeProject(project);
        Assert.DoesNotContain(recreated.Diagnostics, diagnostic => diagnostic.Severity == LensSeverity.Error);
        Assert.Equal(model.ToClassDiagram().ToSvg(), loaded.Analyze().ToClassDiagram().ToSvg());
        Assert.Throws<IOException>(() => loaded.GenerateProject(folder.PathOf("generated")));
    }

    [Fact]
    public void StructuredPresetCreatesARealProjectWithModifiersGenericsEnumsAndMembers()
    {
        using var folder = new TempFolder();
        var preset = folder.File("preset.lens.json", """
            {
              "schema": "sunmeat-lens-project",
              "schemaVersion": 1,
              "projectName": "Gallery",
              "files": [
                {
                  "path": "Models/Artwork.cs",
                  "namespace": "Gallery.Models",
                  "types": [
                    {
                      "name": "ILabelled", "kind": "interface",
                      "members": ["string Title { get; }"]
                    },
                    {
                      "name": "Artwork", "modifiers": ["abstract"], "baseTypes": ["ILabelled"],
                      "members": ["public abstract string Title { get; }"]
                    },
                    {
                      "name": "Painting", "modifiers": ["sealed"], "baseTypes": ["Artwork"],
                      "members": ["public Painting(string title) { Title = title; }", "public override string Title { get; }"]
                    },
                    {
                      "name": "Shelf", "typeParameters": ["T"], "constraints": ["T : Artwork"],
                      "members": ["public List<T> Items { get; } = new();"]
                    },
                    {
                      "name": "State", "kind": "enum", "baseTypes": ["byte"],
                      "members": ["Draft = 1", "Published = 4"]
                    }
                  ]
                }
              ],
              "defines": ["LENS_DEMO"]
            }
            """);
        var blueprint = LensProjectBlueprint.LoadJson(preset);
        var model = blueprint.Analyze();
        Assert.False(model.IsPartial, string.Join("; ", model.Diagnostics.Select(item => item.Message)));
        Assert.Contains(model.Types, type => type.Name == "Shelf<T>" && type.GenericParameters.Length == 1);
        Assert.Contains(model.Types, type => type.Kind == LensTypeKind.Enum && type.EnumStorage!.Display == "System.Byte");
        Assert.Contains(model.DependencyGraph().Edges, edge => edge.Kind == LensRelationship.Inherits && edge.From.EndsWith(".Painting", StringComparison.Ordinal));
        var project = XDocument.Load(blueprint.GenerateProject(folder.PathOf("project")));
        Assert.Equal("LENS_DEMO", project.Descendants("DefineConstants").Single().Value);
        Assert.Equal("Models/Artwork.cs", project.Descendants("Compile").Single().Attribute("Include")!.Value);
    }

    [Theory]
    [InlineData("../Escaped.cs")]
    [InlineData("/Outside.cs")]
    [InlineData("A\\File.cs")]
    [InlineData("NUL.cs")]
    [InlineData("a.csproj")]
    public void UnsafeOrNonSourcePathsAreRefusedBeforeCreatingTheProject(string path)
    {
        using var folder = new TempFolder();
        var blueprint = new LensProjectBlueprint("Demo") { Files = [new(path) { Source = "public class C;" }] };
        Assert.Throws<InvalidDataException>(() => blueprint.GenerateProject(folder.PathOf("generated")));
        Assert.False(Directory.Exists(folder.PathOf("generated")));
    }

    [Fact]
    public void BlueprintRejectsMissingVersionSyntaxErrorsAndCaseInsensitiveCollisions()
    {
        using var folder = new TempFolder();
        var invalid = folder.File("invalid.json", """{"projectName":"Gallery","files":[]}""");
        Assert.Throws<InvalidDataException>(() => LensProjectBlueprint.LoadJson(invalid));
        var malformed = new LensProjectBlueprint("Gallery") { Files = [new("Invalid.cs") { Source = "public class" }] };
        Assert.Throws<InvalidDataException>(() => malformed.Analyze());
        var collision = new LensProjectBlueprint("Gallery")
        {
            Files = [new("A.cs") { Source = "class A;" }, new("a.cs") { Source = "class B;" }]
        };
        Assert.Throws<InvalidDataException>(() => collision.GenerateProject(folder.PathOf("generated")));
        Assert.Throws<OperationCanceledException>(() => collision.GenerateProject(folder.PathOf("generated"), new CancellationToken(true)));
    }

    [Fact]
    public void RasterOutputsDecodeAtThreeTimesTheVectorResolution()
    {
        using var folder = new TempFolder();
        var code = folder.File("Client.cs", "public interface IClient { string DisplayName { get; } } public class Client : IClient { public string DisplayName => \"Олена\"; }");
        var model = LensSource.AnalyzeFile(code);
        var diagram = model.ToClassDiagram(new UmlOptions { Theme = LensTheme.Dark });
        var svg = XElement.Parse(diagram.ToSvg());
        XNamespace ns = "http://www.w3.org/2000/svg";
        Assert.All(svg.Descendants(ns + "text"), label => Assert.Null(label.Element(ns + "title")));
        var width = (int)svg.Attribute("width")!;
        var height = (int)svg.Attribute("height")!;
        var png = folder.PathOf("model.png");
        var jpg = folder.PathOf("model.jpeg");
        diagram.SavePng(png);
        diagram.SaveRaster(jpg, new LensRasterOptions { JpegQuality = 98 });
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, File.ReadAllBytes(png)[..8]);
        Assert.Equal(new byte[] { 255, 216 }, File.ReadAllBytes(jpg)[..2]);
        using var bitmap = SKBitmap.Decode(png);
        using var jpeg = SKBitmap.Decode(jpg);
        Assert.Equal(width * 3, bitmap.Width);
        Assert.Equal(height * 3, bitmap.Height);
        Assert.Equal(bitmap.Width, jpeg.Width);
        Assert.Equal(bitmap.Height, jpeg.Height);
        Assert.Equal(SKColor.Parse(LensTheme.Dark.Canvas), bitmap.GetPixel(12, 12));
        Assert.True(bitmap.Pixels.Distinct().Take(20).Count() >= 20);
        Assert.Throws<ArgumentException>(() => diagram.SaveRaster(folder.PathOf("unsupported.webp")));
        Assert.Throws<ArgumentOutOfRangeException>(() => diagram.SavePng(png, new LensRasterOptions { Scale = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => diagram.SaveJpeg(jpg, new LensRasterOptions { JpegQuality = 0 }));
    }
}
