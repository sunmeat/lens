using LensExamples.Gallery;
using Sunmeat.Lens;
using Sunmeat.Lens.Raster;
using Sunmeat.Lens.Roslyn;

if (args is ["--demo", var directory])
{
    Demo(directory);
    return;
}
if (args is ["--diagram", var source, var output])
{
    Directory.CreateDirectory(output);
    var blueprint = LensProjectBlueprint.FromFiles("LensExport", [source]);
    var diagram = blueprint.Analyze().ToClassDiagram();
    SaveDiagram(diagram, output, "classes");
    blueprint.SaveJson(Path.Combine(output, "project.lens.json"));
    return;
}
if (args is ["--blueprint", var preset, var destination])
{
    Console.WriteLine(LensProjectBlueprint.LoadJson(preset).GenerateProject(destination));
    return;
}
Console.WriteLine("Sunmeat.Lens · See beyond the code.");
Console.WriteLine("""
    1  Inspect a sample type
    2  Generate the gallery diagrams and reports
    3  Analyze a managed assembly
    4  Analyze a C# file, directory, project or solution
    5  Compare two public APIs
    0  Exit
    """);
while (true)
{
    var choice = Read("Choice");
    try
    {
        switch (choice)
        {
            case "" or "0": return;
            case "1": Console.WriteLine(Lens.Inspect<Artwork>().ToText()); break;
            case "2": Demo(Read("Output directory")); break;
            case "3": Save(Lens.AnalyzeAssembly(Read("DLL or EXE path"))); break;
            case "4":
                var path = Read("Input path");
                using (var cancel = new CancellationTokenSource())
                {
                    var model = Path.GetExtension(path).ToLowerInvariant() switch
                    {
                        ".cs" => LensSource.AnalyzeFile(path, cancel.Token),
                        ".csproj" => LensSource.AnalyzeProject(path, cancel.Token),
                        ".sln" or ".slnx" => LensSource.AnalyzeSolution(path, cancel.Token),
                        _ => LensSource.AnalyzeDirectory(path, cancel.Token)
                    };
                    Save(model);
                }
                break;
            case "5":
                var diff = Lens.CompareApi(Read("Baseline assembly"), Read("New assembly"));
                Console.WriteLine(diff.RecommendVersionChange());
                foreach (var change in diff.Changes.Take(30)) Console.WriteLine($"{change.Impact}  {change.Id}");
                break;
            default: Console.WriteLine("Choose a listed action."); break;
        }
    }
    catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
    {
        Console.WriteLine(exception.Message);
    }
}

static string Read(string prompt)
{
    Console.Write(prompt + ": ");
    return Console.ReadLine()?.Trim() ?? "";
}

static void Save(LensModel model)
{
    var file = Read("HTML output path");
    model.SaveHtml(file);
    Console.WriteLine($"Saved {model.Types.Length} types and {model.Diagnostics.Length} diagnostics.");
}

static void Demo(string directory)
{
    if (string.IsNullOrWhiteSpace(directory)) directory = "lens-demo";
    Directory.CreateDirectory(directory);
    var model = Lens.InAssembly(typeof(Artwork).Assembly).Public().Find();
    var classes = Lens.Uml(typeof(GalleryItem), typeof(Artwork), typeof(IDisplayable), typeof(Painting), typeof(Projection));
    SaveDiagram(classes, directory, "class-diagram");

    var preset = Path.Combine(AppContext.BaseDirectory, "gallery.lens.json");
    var blueprint = LensProjectBlueprint.LoadJson(preset);
    blueprint.SaveJson(Path.Combine(directory, "gallery.lens.json"));
    var generatedProject = Path.Combine(directory, "BlueprintGallery");
    if (!Directory.Exists(generatedProject)) blueprint.GenerateProject(generatedProject);
    var sourceDiagram = blueprint.Analyze().ToClassDiagram(new UmlOptions { Theme = LensTheme.Blueprint, Title = "Gallery · generated from C#" });
    SaveDiagram(sourceDiagram, directory, "blueprint-diagram");
    model.SaveHtml(Path.Combine(directory, "architecture-report.html"));
    model.SaveHtml(Path.Combine(directory, "architecture-uk.html"), LensLanguage.Ukrainian);
    model.SaveMarkdown(Path.Combine(directory, "type-reference.md"));
    model.SaveJson(Path.Combine(directory, "snapshot.json"));
    model.ToNamespaceDiagram().Save(Path.Combine(directory, "namespaces.dot"));
    model.ToComponentDiagram(new Dictionary<string, string> { ["LensExamples.Gallery"] = "Gallery catalog" })
        .Save(Path.Combine(directory, "components.svg"));
    var loan = new TravelLoan(new Painting("Meadow sketch", new Area(3))) { Venue = "North Hall" };
    Lens.Create(new LensOptions { ReadPropertyValues = true }).Inspect(loan).ToObjectDiagram()
        .Save(Path.Combine(directory, "objects.svg"));
    new LensCurriculum(new("interfaces", 2), new("abstractClasses", 3), new("inheritance", 4),
        new("events"), new("generics"), new("designPatterns"), new("execution")).Evaluate(model)
        .SaveHtml(Path.Combine(directory, "educational-review.html"), LensLanguage.Ukrainian);
    Console.WriteLine("Generated the gallery diagrams and reports in " + Path.GetFullPath(directory));
}

static void SaveDiagram(LensDiagram diagram, string directory, string name)
{
    foreach (var extension in new[] { ".svg", ".puml", ".mmd", ".dot", ".diagram.json" })
        diagram.Save(Path.Combine(directory, name + extension));
    diagram.SavePng(Path.Combine(directory, name + ".png"));
    diagram.SaveJpeg(Path.Combine(directory, name + ".jpg"));
}
