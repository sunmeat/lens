using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Sunmeat.Lens.Roslyn;

namespace Sunmeat.Lens.Tests;

public sealed class AdditionalCoverageTests
{
    [Fact]
    public void StructuralPoliciesRedactDictionaryValuesAndNeverReadIgnoredMembers()
    {
        var model = new PolicyFixture();
        var inspected = Lens.Create(new LensOptions { ReadPropertyValues = true, MaxCollectionItems = 3 }).Inspect(model);
        Assert.DoesNotContain(inspected.Root.Children, child => child.Name == "Hidden");
        Assert.Contains(inspected.Root.Children, child => child.Name == "PlainName" && child.Kind == LensValueKind.Redacted);
        var dictionary = inspected.Root.Children.Single(child => child.Name == "Values");
        Assert.Contains(dictionary.Children, child => child.Name == "[apiKey]" && child.Kind == LensValueKind.Redacted);
        Assert.Contains(dictionary.Children, child => child.Name == "[a]" && child.Value == "visible");
        Assert.DoesNotContain("secret value", inspected.ToText());
        using var folder = new TempFolder();
        var objectPath = folder.PathOf("object.html");
        inspected.SaveHtml(objectPath, LensLanguage.Ukrainian);
        inspected.SaveJson(folder.PathOf("object.json"));
        Assert.Contains("Огляд об’єкта", File.ReadAllText(objectPath));
        using var document = JsonDocument.Parse(File.ReadAllBytes(folder.PathOf("object.json")));
        Assert.Equal("Object", document.RootElement.GetProperty("Root").GetProperty("Kind").GetString());
    }

    [Fact]
    public void TypeShapesAndUtilitiesDescribeClrDeclarations()
    {
        Assert.Equal(LensTypeKind.Shape, Lens.Inspect(typeof(PolicyFixture[])).Kind);
        Assert.True(Lens.IsGeneric<List<int>>());
        Assert.Equal("System.Object", Assert.Single(Lens.GetBaseTypes<PolicyFixture>()).Display);
        Assert.Contains(Lens.GetInterfaces<List<int>>(), item => item.Display.StartsWith("System.Collections.Generic.IList", StringComparison.Ordinal));
        Assert.Contains(Lens.GetProperties<PolicyFixture>(), item => item.Name == "PlainName");
        Assert.Contains(Lens.GetFields<PolicyFixture>(), item => item.Name == "Values");
        Assert.DoesNotContain(Lens.GetMethods<PolicyFixture>(), item => item.Name.StartsWith("get_", StringComparison.Ordinal));
        var nested = Lens.InAssembly(typeof(PolicyFixture).Assembly).Named("PolicyFixture").InNamespace("Sunmeat.Lens.Tests").Find();
        Assert.Single(nested.Types);
        Assert.Throws<ArgumentException>(() => Lens.InAssembly(typeof(PolicyFixture).Assembly).Implementing(typeof(PolicyFixture)));
        Assert.Throws<ArgumentException>(() => Lens.InAssembly(typeof(PolicyFixture).Assembly).DerivedFrom(typeof(IDisposable)));
    }

    [Fact]
    public void AllBuiltInPalettesRenderSafeSvgAndDotStartsWithoutABom()
    {
        var diagram = Lens.Uml<PolicyFixture>();
        var themes = typeof(LensTheme).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Select(property => (LensTheme)property.GetValue(null)!).ToArray();
        Assert.Equal(14, themes.Length);
        Assert.Equal(14, themes.Distinct().Count());
        foreach (var theme in themes)
        {
            var svg = XElement.Parse(diagram.WithTheme(theme).ToSvg());
            Assert.Contains(svg.Elements(), element => (string?)element.Attribute("fill") == theme.Canvas);
        }
        using var folder = new TempFolder();
        var path = folder.PathOf("graph.dot");
        diagram.Save(path);
        Assert.Equal((byte)'d', File.ReadAllBytes(path)[0]);
        Assert.Throws<ArgumentException>(() => diagram.Save(folder.PathOf("graph.png")));
    }

    [Fact]
    public void PatternsReturnEvidenceWithoutClaimingBehavior()
    {
        var model = LensSource.AnalyzeSource("""
            public interface IStrategy { void Act(); }
            public sealed class First : IStrategy { public void Act() {} }
            public sealed class Second : IStrategy { public void Act() {} }
            public abstract class Creator { public abstract IStrategy Create(); }
            public class Controller { public IStrategy? Strategy { get; init; } }
            """);
        var candidates = LensPatterns.FindCandidates(model);
        var strategy = Assert.Single(candidates, candidate => candidate.Pattern == "Strategy");
        Assert.Equal(2, strategy.Evidence.Length);
        var factory = Assert.Single(candidates, candidate => candidate.Pattern == "Factory Method");
        Assert.Contains("Create", Assert.Single(factory.Evidence));
        Assert.False(model.IsPartial);
    }

    [Fact]
    public void MetadataDecodesBoundedArrayTypeAndNamedArguments()
    {
        var assembly = Lens.AnalyzeAssembly(typeof(Demonstration).Assembly.Location);
        var type = Assert.Single(assembly.Types, candidate => candidate.Name == "Demonstration");
        var attribute = Assert.Single(type.Attributes, item => item.TypeName.EndsWith("DemoAttribute", StringComparison.Ordinal));
        Assert.Equal(LensOrigin.Metadata, type.Origin);
        Assert.Equal("[1, 9]", Assert.Single(attribute.Arguments));
        Assert.Contains("Enabled = true", attribute.NamedArguments);
        Assert.Contains("Labels = [\"east\", \"west\"]", attribute.NamedArguments);
        Assert.Contains(attribute.NamedArguments, value => value.StartsWith("Owner = typeof(", StringComparison.Ordinal));
    }

    [Fact]
    public void StableCompilerAcceptsExtensionBlocksAndReportsFunctionPointerShapes()
    {
        var model = LensSource.AnalyzeSource("""
            public static class Essentials
            {
                extension(string value)
                {
                    public int Characters => value.Length;
                }
            }
            public unsafe class Pointers
            {
                public delegate*<int, void> Callback;
            }
            """);
        Assert.False(model.IsPartial, string.Join(" | ", model.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var pointer = model.Types.Single(type => type.Name == "Pointers").Members.Single(member => member.Name == "Callback");
        Assert.Contains("delegate*", pointer.ValueType!.Display);
    }

    public sealed class PolicyFixture
    {
        public readonly Dictionary<string, string> Values = new()
        {
            ["a"] = "visible",
            ["apiKey"] = "secret value"
        };

        [LensIgnore]
        public string Hidden => throw new InvalidOperationException();

        [LensSensitive]
        public string PlainName => throw new InvalidOperationException();
    }

    [Demo(new byte[] { 1, 9 }, Enabled = true, Labels = new[] { "east", "west" }, Owner = typeof(PolicyFixture))]
    public sealed class Demonstration;

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class DemoAttribute(params byte[] numbers) : Attribute
    {
        public byte[] Numbers => numbers;
        public string[] Labels { get; init; } = [];
        public Type? Owner { get; init; }
        public bool Enabled { get; init; }
    }
}
