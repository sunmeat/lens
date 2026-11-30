using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

var mode = args[0];
var root = Path.GetFullPath(args[1]);
string[] targets = ["net8.0", "net9.0", "net10.0", "net11.0"];
const string version = "1.0.0";

if (mode == "readme")
{
    CheckReadmes(root);
    await Smoke(root, null);
}
else if (mode == "package")
{
    var feed = Path.GetFullPath(args[2]);
    CheckPackage(feed, "Sunmeat.Lens", []);
    CheckPackage(feed, "Sunmeat.Lens.Roslyn", ["Microsoft.CodeAnalysis.CSharp", "Sunmeat.Lens"]);
    CheckPackage(feed, "Sunmeat.Lens.Raster", ["SkiaSharp.NativeAssets.Linux", "Sunmeat.Lens", "Svg.Skia"]);
    await Smoke(root, feed);
}
else throw new ArgumentException("Expected readme or package verification mode.");

void CheckReadmes(string directory)
{
    const string blob = "https://github.com/sunmeat/lens/blob/main/";
    const string raw = "https://raw.githubusercontent.com/sunmeat/lens/main/";
    var examples = new List<string[]>();
    var headings = new List<int>();
    foreach (var file in new[] { "README.md", "README.uk.md" })
    {
        var content = Read(directory, file);
        var blocks = Regex.Matches(content, @"(?ms)^```[^\n]*\n.*?^```$").Select(match => match.Value).ToArray();
        var markdown = Regex.Replace(content, @"(?ms)^```[^\n]*\n.*?^```$", "");
        Need(content.StartsWith("![", StringComparison.Ordinal) &&
            content.Split('\n')[0].EndsWith("(" + raw + "docs/lens.png)", StringComparison.Ordinal), file + " lacks its Markdown logo.");
        Need(content.Contains("**1.0.0**", StringComparison.Ordinal), file + " lacks the pinned version.");
        Need(!Regex.IsMatch(markdown, "<(?:/?[A-Za-z][A-Za-z0-9-]*\\b|!|\\?)"), file + " contains HTML.");
        foreach (Match match in Regex.Matches(markdown, @"\]\(([^)\n]+)\)"))
        {
            var url = match.Groups[1].Value;
            Need(Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Scheme == "https", file + " has a non-HTTPS link.");
            var prefix = url.StartsWith(blob, StringComparison.Ordinal) ? blob : url.StartsWith(raw, StringComparison.Ordinal) ? raw : null;
            if (prefix is not null)
                Need(File.Exists(Path.Combine(directory, url[prefix.Length..].Split('#', '?')[0])), file + " links to a missing file.");
        }
        foreach (var (name, url) in new[] { ("Patreon", "https://www.patreon.com/sunmeat"), ("Monobank", "https://send.monobank.ua/2YRyvEGWAn") })
            Need(Regex.IsMatch(markdown, $@"!\[{name}\]\(https://img\.shields\.io/[^)]+\)\]\({Regex.Escape(url)}\)"), file + " lacks the expected support link.");
        Need(Regex.Matches(markdown, @"\]\(https://sunmeat\.dev/support\)").Count == 2, file + " lacks the expected support buttons.");
        Need(blocks.Any(block => block.Contains("dotnet add package Sunmeat.Lens --version 1.0.0", StringComparison.Ordinal)), "Missing the install example.");
        examples.Add(blocks);
        headings.Add(Regex.Matches(markdown, "(?m)^## ").Count);
        Console.WriteLine(file + " passed link, Markdown, version and badge checks.");
    }
    Need(examples[0].SequenceEqual(examples[1]) && headings[0] == headings[1], "README structure or examples differ.");
    Need(Read(directory, ".github/FUNDING.yml").Trim() == "patreon: sunmeat\ncustom: https://send.monobank.ua/2YRyvEGWAn", "Incorrect FUNDING.yml.");
    Console.WriteLine("FUNDING.yml verified.");
}

void CheckPackage(string folder, string id, string[] dependencies)
{
    using var package = ZipFile.OpenRead(Path.Combine(folder, $"{id}.{version}.nupkg"));
    using var symbols = ZipFile.OpenRead(Path.Combine(folder, $"{id}.{version}.snupkg"));
    using var nuspec = Required(package, id + ".nuspec").Open();
    var document = XDocument.Load(nuspec);
    XNamespace ns = document.Root!.Name.Namespace;
    var metadata = document.Root.Element(ns + "metadata")!;
    foreach (var (element, content) in new[]
    {
        ("id", id), ("version", version), ("authors", "Олександр Загоруйко"), ("license", "MIT"),
        ("icon", "lens.png"), ("readme", "README.md"), ("projectUrl", "https://sunmeat.dev/"),
        ("copyright", "Copyright © 2026 Oleksandr Zahoruiko (sunmeat.dev)")
    })
        Need(metadata.Element(ns + element)?.Value == content, id + " has incorrect " + element + " metadata.");
    var repository = metadata.Element(ns + "repository");
    Need(repository?.Attribute("url")?.Value == "https://github.com/sunmeat/lens", "Missing repository metadata.");
    var commit = repository?.Attribute("commit")?.Value ?? "";
    Need(Regex.IsMatch(commit, "^[0-9a-f]{40}$"), "Missing the Source Link commit.");
    var assets = new[] { "README.md", "README.uk.md", "lens.png", "CHANGELOG.md", "LICENSE" };
    foreach (var file in assets)
    {
        var bytes = Bytes(Required(package, file));
        var expected = File.ReadAllBytes(Path.Combine(root, file == "lens.png" ? Path.Combine("docs", file) : file));
        Need(bytes.AsSpan().SequenceEqual(expected), id + " contains an incorrect " + file + ".");
        if (file == "lens.png")
            Need(bytes.Length >= 26 && bytes.AsSpan(16, 8).SequenceEqual(new byte[] { 0, 0, 0, 128, 0, 0, 0, 128 }) && bytes[25] is 4 or 6,
                "The icon must be a transparent 128 × 128 PNG.");
    }
    var groups = metadata.Element(ns + "dependencies")?.Elements(ns + "group").ToDictionary(group => group.Attribute("targetFramework")!.Value)
        ?? new Dictionary<string, XElement>();
    foreach (var target in targets)
    {
        Required(package, $"lib/{target}/{id}.dll");
        Required(package, $"lib/{target}/{id}.xml");
        var actual = groups.TryGetValue(target, out var group) ? group.Elements(ns + "dependency").Select(d => d.Attribute("id")!.Value)
            .Order(StringComparer.Ordinal).ToArray() : [];
        Need(actual.SequenceEqual(dependencies), id + " has unexpected dependencies on " + target + ".");
        var metadataBytes = Bytes(Required(symbols, $"lib/{target}/{id}.pdb"));
        using var portable = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(metadataBytes));
        Need(portable.GetMetadataReader().Documents.Count > 0, "Empty portable symbol data.");
        Need(Encoding.UTF8.GetString(metadataBytes).Contains("raw.githubusercontent.com/sunmeat/lens/" + commit, StringComparison.Ordinal),
            "Missing the Source Link mapping.");
    }
    Console.WriteLine($"{id} {version} package contents, four targets and symbols verified.");
}

async Task Smoke(string directory, string? feed)
{
    var work = Directory.CreateTempSubdirectory("lens-verify-").FullName;
    try
    {
        var frameworks = feed is null ? "<TargetFramework>net11.0</TargetFramework>" :
            "<TargetFrameworks>" + string.Join(';', targets) + "</TargetFrameworks>";
        var runtime = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;

        string Example(IEnumerable<string> modules)
        {
            var references = string.Concat(modules.Select(module => feed is null
                ? "<ProjectReference Include=\"" + SecurityElement.Escape(Path.Combine(directory, "src", module, module + ".csproj")) + "\"/>"
                : $"<PackageReference Include=\"{module}\" Version=\"[{version}]\" />"));
            return $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    {frameworks}
                    <RuntimeIdentifier>{runtime}</RuntimeIdentifier>
                    <SelfContained>false</SelfContained>
                    <CheckEolTargetFramework>false</CheckEolTargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>{references}</ItemGroup>
                </Project>
                """;
        }

        if (feed is null)
        {
            var text = Read(directory, "README.md");
            var code = Regex.Matches(text, @"(?ms)^```csharp\n(.*?)^```$").Select(match => match.Groups[1].Value).ToArray();
            Need(code.Length > 0, "Missing executable README examples.");
            for (var i = 0; i < code.Length; i++)
            {
                var path = Directory.CreateDirectory(Path.Combine(work, "Example" + i)).FullName;
                var modules = new List<string> { "Sunmeat.Lens" };
                if (code[i].Contains("using Sunmeat.Lens.Roslyn;", StringComparison.Ordinal)) modules.Add("Sunmeat.Lens.Roslyn");
                if (code[i].Contains("using Sunmeat.Lens.Raster;", StringComparison.Ordinal)) modules.Add("Sunmeat.Lens.Raster");
                await File.WriteAllTextAsync(Path.Combine(path, "Example.csproj"), Example(modules));
                await File.WriteAllTextAsync(Path.Combine(path, "Program.cs"), code[i]);
                await Dotnet(path, null, "run", "--project", "Example.csproj", "-c", "Release");
                Directory.Delete(path, recursive: true);
            }
            Console.WriteLine($"Both READMEs passed all {code.Length} shared C# examples.");
            return;
        }

        await File.WriteAllTextAsync(Path.Combine(work, "Smoke.csproj"), Example(["Sunmeat.Lens.Roslyn", "Sunmeat.Lens.Raster"]));
        await File.WriteAllTextAsync(Path.Combine(work, "NuGet.Config"), $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="local" value="{SecurityElement.Escape(feed)}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="local"><package pattern="Sunmeat.Lens" /><package pattern="Sunmeat.Lens.*" /></packageSource>
                <packageSource key="nuget.org"><package pattern="*" /></packageSource>
              </packageSourceMapping>
            </configuration>
            """);
        await File.WriteAllTextAsync(Path.Combine(work, "Program.cs"), """
            using System.Reflection;
            using System.Xml.Linq;
            using Sunmeat.Lens;
            using Sunmeat.Lens.Roslyn;
            using Sunmeat.Lens.Raster;
            var info = Lens.Inspect<Person>();
            if (!info.ToText().Contains("Name")) throw new InvalidOperationException("Type inspection failed.");
            var package = typeof(LensOptions).Assembly;
            if (package.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company != "sunmeat.dev")
                throw new InvalidOperationException("Unexpected package company.");
            Lens.Uml<Person>().Save("person.svg");
            XNamespace svg = "http://www.w3.org/2000/svg";
            var image = XDocument.Load("person.svg");
            if (image.Root?.Name != svg + "svg" || !image.Root.Value.Contains("Person"))
                throw new InvalidOperationException("The installed package did not produce a class diagram.");
            var model = LensSource.AnalyzeSource("public record Message(string Content);");
            if (model.IsPartial || model.Types.Single().Name != "Message")
                throw new InvalidOperationException("Roslyn inspection failed.");
            model.SaveHtml("report.html", LensLanguage.Ukrainian);
            if (!File.ReadAllText("report.html").Contains("Огляд архітектури"))
                throw new InvalidOperationException("The offline Ukrainian report was not saved.");
            var major = Environment.Version.Major;
            var blueprint = new LensProjectBlueprint("Recreated")
            {
                TargetFramework = $"net{major}.0",
                Files = [new("Models/Item.cs")
                {
                    Namespace = "Models",
                    Types = [new("Item") { Members = ["public int Number() => 7;"] }]
                }]
            };
            blueprint.SaveJson("source.lens.json");
            var loaded = LensProjectBlueprint.LoadJson("source.lens.json");
            var classes = loaded.Analyze().ToClassDiagram();
            classes.SavePng("classes.png");
            classes.SaveJpeg("classes.jpg");
            if (File.ReadAllBytes("classes.png")[0] != 137 || File.ReadAllBytes("classes.jpg")[0] != 255)
                throw new InvalidOperationException("An installed raster exporter produced an invalid file.");
            loaded.GenerateProject("generated-" + major);
            public sealed class Person { public string Name { get; set; } = ""; }
            """);
        var cache = Path.Combine(work, "packages");
        await Dotnet(work, cache, "restore", "Smoke.csproj", "--configfile", "NuGet.Config");
        await Dotnet(work, cache, "build", "Smoke.csproj", "-c", "Release", "--no-restore");
        foreach (var target in targets)
        {
            await Dotnet(work, cache, "run", "--project", "Smoke.csproj", "-f", target, "-c", "Release", "--no-build");
            var major = target[3..target.IndexOf('.')];
            await Dotnet(work, cache, "build", Path.Combine("generated-" + major, "Recreated.csproj"), "-c", "Release", "-p:CheckEolTargetFramework=false");
        }
        Console.WriteLine("Local-feed smoke tests, raster exports and regenerated project builds passed on all four .NET versions.");
    }
    finally { Directory.Delete(work, true); }
}

static async Task Dotnet(string directory, string? cache, params string[] arguments)
{
    var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory };
    if (cache is not null) start.Environment["NUGET_PACKAGES"] = cache;
    foreach (var arg in arguments) start.ArgumentList.Add(arg);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start dotnet.");
    await process.WaitForExitAsync();
    Need(process.ExitCode == 0, "dotnet returned " + process.ExitCode + ".");
}

static ZipArchiveEntry Required(ZipArchive archive, string entry) =>
    archive.GetEntry(entry) ?? throw new InvalidDataException("Missing package entry " + entry + ".");

static byte[] Bytes(ZipArchiveEntry entry)
{
    using var file = entry.Open();
    using var output = new MemoryStream();
    file.CopyTo(output);
    return output.ToArray();
}

static string Read(string root, string name) => File.ReadAllText(Path.Combine(root, name)).Replace("\r\n", "\n", StringComparison.Ordinal);
static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}
