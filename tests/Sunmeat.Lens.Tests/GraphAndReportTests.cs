using System.Text.Json;
using System.Xml.Linq;
using Sunmeat.Lens.Roslyn;

namespace Sunmeat.Lens.Tests;

public sealed class GraphAndReportTests
{
    private static LensModel Fixture() => LensSource.AnalyzeSource("""
        namespace Contracts { public interface IWorker { void Run(); } }
        namespace Domain
        {
            public enum Status : byte { Draft = 2, Done = 7 }
            public abstract class Entity { protected Entity() {} }
            public sealed class Order : Entity, Contracts.IWorker
            {
                public Status State { get; init; }
                public UseCases.Handler? Handler { get; set; }
                public void Run() {}
                public class Nested {}
            }
        }
        namespace UseCases
        {
            public class Handler(Domain.Order order) { public Domain.Order Order { get; } = order; }
        }
        """);

    [Fact]
    public void GraphDistinguishesGeneralizationRealizationAssociationAndNesting()
    {
        var model = Fixture();
        var graph = model.DependencyGraph();
        Assert.Contains(graph.Edges, edge => edge.From.EndsWith(".Order", StringComparison.Ordinal) &&
            edge.To.EndsWith(".Entity", StringComparison.Ordinal) && edge.Kind == LensRelationship.Inherits);
        Assert.Contains(graph.Edges, edge => edge.To.EndsWith(".IWorker", StringComparison.Ordinal) && edge.Kind == LensRelationship.Implements);
        Assert.Contains(graph.Edges, edge => edge.From.EndsWith("+Nested", StringComparison.Ordinal) && edge.Kind == LensRelationship.NestedIn);
        Assert.Contains(graph.Edges, edge => edge.To.EndsWith(".Status", StringComparison.Ordinal) && edge.Kind == LensRelationship.Association);
        var cycle = Assert.Single(graph.Cycles());
        Assert.Equal(2, cycle.Length);
        Assert.Contains(cycle, id => id.EndsWith(".Order", StringComparison.Ordinal));
        Assert.Contains(cycle, id => id.EndsWith(".Handler", StringComparison.Ordinal));
    }

    [Fact]
    public void ArchitectureRulesRequireNamespaceBoundariesAndReportStronglyConnectedGroups()
    {
        var model = Fixture();
        var review = new LensRules().ForbidDependency("Domain", "UseCases").RequireAcyclicNamespaces()
            .ReviewInterfaceSize(0).ReviewEfferentCoupling(0).Evaluate(model);
        Assert.False(review.Passed);
        Assert.Contains(review.Findings, item => item.Code == "LENS3001" && item.Evidence!.EndsWith(".Handler", StringComparison.Ordinal));
        Assert.Equal("Domain · UseCases", Assert.Single(review.Findings, item => item.Code == "LENS3002").Evidence);
        Assert.Contains(review.Findings, item => item.Code == "LENS3101" && item.Severity == LensSeverity.Suggestion);
        Assert.Contains(review.Findings, item => item.Code == "LENS3102");
        Assert.True(new LensRules().ForbidDependency("Dom", "UseCases").Evaluate(model).Passed);
        Assert.False(new LensRules().Evaluate(model with { IsPartial = true }).Passed);
    }

    [Fact]
    public void SvgContainsActualNonOverlappingNodesAndCorrectArrowHeads()
    {
        var model = Fixture();
        var diagram = model.ToClassDiagram(new UmlOptions { Theme = LensTheme.Blueprint, Title = "Orders <demo>" });
        XNamespace ns = "http://www.w3.org/2000/svg";
        var first = diagram.ToSvg();
        Assert.Equal(first, diagram.ToSvg());
        var svg = XElement.Parse(first);
        Assert.Equal("Orders <demo>", svg.Element(ns + "title")!.Value);
        Assert.Contains(svg.Descendants(ns + "path"), path => (string?)path.Attribute("marker-end") == "url(#lens-triangle)" &&
            path.Attribute("stroke-dasharray") is null);
        Assert.Contains(svg.Descendants(ns + "path"), path => (string?)path.Attribute("marker-end") == "url(#lens-triangle)" &&
            path.Attribute("stroke-dasharray") is not null);
        var boxes = svg.Elements(ns + "g").Select(group =>
        {
            var rectangle = group.Elements(ns + "rect").First();
            return (Id: (string)group.Attribute("data-node")!, X: (int)rectangle.Attribute("x")!, Y: (int)rectangle.Attribute("y")!,
                W: (int)rectangle.Attribute("width")!, H: (int)rectangle.Attribute("height")!);
        }).ToArray();
        Assert.Equal(model.Types.Length, boxes.Length);
        Assert.True(boxes.Single(box => box.Id.EndsWith(".Entity", StringComparison.Ordinal)).Y <
            boxes.Single(box => box.Id.EndsWith(".Order", StringComparison.Ordinal)).Y);
        for (var i = 0; i < boxes.Length; i++)
            for (var j = i + 1; j < boxes.Length; j++)
            {
                var a = boxes[i];
                var b = boxes[j];
                Assert.True(a.X + a.W <= b.X || b.X + b.W <= a.X || a.Y + a.H <= b.Y || b.Y + b.H <= a.Y);
            }
    }

    [Fact]
    public void DiagramExportsAndComponentMappingsPreserveActualRelationships()
    {
        var model = Fixture();
        var diagram = model.ToClassDiagram();
        Assert.Contains("--|>", diagram.ToPlantUml());
        Assert.Contains("..|>", diagram.ToMermaid());
        Assert.Contains("Inherits", diagram.ToDot());
        var components = model.ToComponentDiagram(new Dictionary<string, string> { ["Domain"] = "Business", ["Contracts"] = "Business" });
        Assert.Equal("component", components.Kind);
        Assert.Contains(components.Edges, edge => edge.From == "UseCases" && edge.To == "Business");
        Assert.Equal("package", model.ToNamespaceDiagram().Kind);
        Assert.True(model.ToClassDiagram(new UmlOptions { MaxNodes = 1 }).IsPartial);
        using var folder = new TempFolder();
        foreach (var extension in new[] { ".svg", ".puml", ".mmd", ".dot", ".md", ".json", ".html", ".graphml", ".dgml" })
        {
            var path = folder.PathOf("classes" + extension);
            diagram.Save(path);
            Assert.True(new FileInfo(path).Length > 20);
            if (extension is ".svg" or ".graphml" or ".dgml") Assert.NotNull(XDocument.Load(path).Root);
        }
        Assert.Throws<ArgumentException>(() => diagram.WithTheme(LensTheme.Default with { Ink = "url(https://example.test/remote)" }));
    }

    [Fact]
    public void ObjectDiagramsRepresentSharedAndCyclicReferences()
    {
        var objectA = new Example();
        var objectB = new Example();
        objectA.Next = objectB;
        objectA.Alias = objectB;
        objectB.Next = objectA;
        var diagram = Lens.Inspect(objectA).ToObjectDiagram();
        Assert.Equal("object", diagram.Kind);
        Assert.Equal(2, diagram.Nodes.Length);
        Assert.Equal(3, diagram.Edges.Length);
        Assert.All(diagram.Edges, edge => Assert.Equal(LensRelationship.Reference, edge.Kind));
    }

    [Fact]
    public void HtmlAndSvgKeepUntrustedTextInDataAndSnapshotsCanBeRegenerated()
    {
        using var folder = new TempFolder();
        const string hostileLabel = "</script><x-lens-test>";
        var snapshot = Fixture();
        var type = snapshot.Types[0] with { Name = hostileLabel, FullName = hostileLabel };
        snapshot = snapshot with
        {
            Types = snapshot.Types.SetItem(0, type),
            Diagnostics = [new("TEST", LensSeverity.Warning, hostileLabel, MessageUk: hostileLabel)]
        };
        var path = folder.PathOf("report.html");
        snapshot.SaveHtml(path, LensLanguage.Ukrainian);
        var html = File.ReadAllText(path);
        Assert.Contains("lang=\"uk\"", html);
        Assert.Contains("Огляд архітектури", html);
        Assert.Contains("default-src 'none'", html);
        Assert.DoesNotContain(hostileLabel, html);
        Assert.Contains("&lt;/script&gt;", html);
        Assert.Contains(hostileLabel, XElement.Parse(snapshot.ToClassDiagram().ToSvg()).Value);
        var snapshotPath = folder.PathOf("model.json");
        snapshot.SaveJson(snapshotPath);
        var restored = LensModel.LoadJson(snapshotPath);
        Assert.Equal(snapshot.ToClassDiagram().ToSvg(), restored.ToClassDiagram().ToSvg());
        Assert.Throws<InvalidDataException>(() => LensModel.LoadJson(folder.File("future.json", """{"SchemaVersion":500}""")));
    }

    [Fact]
    public void ApiComparisonSeparatesStructuralBreaksAdditionsAndReview()
    {
        var before = LensSource.AnalyzeSource("""
            public interface IRule { int Apply(int count = 3); }
            public class A { public int Value { get; } }
            """).PublicApi();
        var after = LensSource.AnalyzeSource("""
            public interface IRule { int Apply(int count = 4); void Reset(); }
            public class A { public string Value { get; } = ""; }
            public sealed class Added;
            """).PublicApi();
        var report = before.Compare(after);
        Assert.Equal("Major candidate", report.RecommendVersionChange());
        Assert.Contains(report.Changes, change => change.Id.Contains(":Reset", StringComparison.Ordinal) && change.Impact == LensApiImpact.Breaking);
        Assert.Contains(report.Changes, change => change.Id.Contains(":Value", StringComparison.Ordinal) && change.Impact == LensApiImpact.Breaking);
        Assert.Contains(report.Changes, change => change.Id.Contains(":Apply", StringComparison.Ordinal) && change.Impact == LensApiImpact.Review);
        Assert.Contains(report.Changes, change => change.Id == "Source::Added" && change.Impact == LensApiImpact.Additive);
        Assert.Equal("Patch candidate", before.Compare(before).RecommendVersionChange());
        using var folder = new TempFolder();
        after.Save(folder.PathOf("api.txt"));
        after.Save(folder.PathOf("api.json"));
        using var json = JsonDocument.Parse(File.ReadAllBytes(folder.PathOf("api.json")));
        Assert.Equal(1, json.RootElement.GetProperty("SchemaVersion").GetInt32());
    }

    [Fact]
    public void EducationalRubricUsesEvidenceAndRequiresSeparateJudgmentForQualitativeCriteria()
    {
        var model = LensSource.AnalyzeSource("""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            public interface ICourse { int Evaluate(); }
            public class Course : ICourse
            {
                public int Evaluate()
                {
                    try { return new List<int> { 1, 2, 3 }.Where(x => x > 0).Count(); }
                    catch (Exception) { return -1; }
                }
            }
            """);
        var rubric = LensCurriculum.FromJson("""
            [{"feature":"interfaces","minimum":2},{"feature":"linq"},{"feature":"collections"},
             {"feature":"exceptionHandling"},{"feature":"execution"},{"feature":"designPatterns"},{"feature":"delegates"}]
            """).Evaluate(model);
        Assert.Equal([
            LensRequirementStatus.Partial, LensRequirementStatus.Detected, LensRequirementStatus.Detected,
            LensRequirementStatus.Detected, LensRequirementStatus.RequiresRuntimeTest, LensRequirementStatus.RequiresManualReview,
            LensRequirementStatus.NotDetected
        ], rubric.Requirements.Select(result => result.Status).ToArray());
        using var folder = new TempFolder();
        var path = folder.PathOf("rubric.html");
        rubric.SaveHtml(path, LensLanguage.Ukrainian);
        Assert.Contains("Потрібна ручна перевірка", File.ReadAllText(path));
    }

    public sealed class Example
    {
        public Example? Next;
        public Example? Alias;
    }
}
