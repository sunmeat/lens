using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;

namespace Sunmeat.Lens.Roslyn;

internal sealed record SourceDocument(string Path, string Text);

internal sealed record SourceProject(string AbsolutePath, LensProject Declaration, ImmutableArray<SourceDocument> Documents,
    ImmutableArray<string> ResolvedReferences, ImmutableArray<string> Symbols, bool ImplicitUsings);

internal sealed class SourceInput(LensOptions options, CancellationToken token)
{
    private const int TotalBytes = 64 * 1024 * 1024;
    private readonly List<LensDiagnostic> diagnostics = [];
    private int remainingBytes = TotalBytes;
    private int filesRead;

    internal static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal void Add(string code, string message, string ukrainian, LensSeverity severity = LensSeverity.Warning)
    {
        if (diagnostics.Count < 100 && !diagnostics.Any(item => item.Code == code && item.Message == message))
            diagnostics.Add(new(code, severity, message, MessageUk: ukrainian));
    }

    internal LensModel Failure() => Merge(new(LensOrigin.Source, []) { IsPartial = true });

    internal LensModel Merge(LensModel model) => model with
    {
        IsPartial = model.IsPartial || diagnostics.Count > 0,
        Diagnostics = diagnostics.Concat(model.Diagnostics).ToImmutableArray()
    };

    internal string? Read(string path)
    {
        token.ThrowIfCancellationRequested();
        if (filesRead >= options.MaxSourceFiles || remainingBytes == 0)
        {
            Limit();
            return null;
        }
        try
        {
            if (LinkInPath(path))
            {
                Add("LENS2107", "A symbolic link or reparse point was skipped.", "Символічне посилання або точку повторного аналізу пропущено.");
                return null;
            }
            using var stream = File.OpenRead(path);
            if (stream.Length > options.MaxSourceFileSize || stream.Length > remainingBytes)
            {
                Limit();
                return null;
            }
            filesRead++;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            remainingBytes -= bytes.Length;
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Add("LENS2106", "An input file could not be read.", "Не вдалося прочитати вхідний файл.", LensSeverity.Error);
            return null;
        }
    }

    internal SourceDocument? Document(string root, string file) => Read(file) is { } text ? new(Relative(root, file), text) : null;

    internal IEnumerable<string> Walk(string root)
    {
        if (!Directory.Exists(root))
        {
            Add("LENS2106", "The source directory could not be read.", "Не вдалося прочитати каталог джерел.", LensSeverity.Error);
            yield break;
        }
        try
        {
            if (LinkInPath(root))
            {
                Add("LENS2107", "A symbolic link or reparse point was skipped.", "Символічне посилання або точку повторного аналізу пропущено.");
                yield break;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Add("LENS2106", "The source directory could not be read.", "Не вдалося прочитати каталог джерел.", LensSeverity.Error);
            yield break;
        }
        var folders = new Stack<string>();
        var entriesLeft = 40_000;
        folders.Push(root);
        while (folders.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            string[] entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(folder).Take(entriesLeft + 1).Order(StringComparer.Ordinal).ToArray();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Add("LENS2106", "A source directory could not be read.", "Не вдалося прочитати один з каталогів джерел.", LensSeverity.Error);
                continue;
            }
            if (entries.Length > entriesLeft)
            {
                Limit();
                yield break;
            }
            entriesLeft -= entries.Length;
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (filesRead >= options.MaxSourceFiles || remainingBytes == 0)
                {
                    Limit();
                    yield break;
                }
                FileAttributes flags;
                try { flags = File.GetAttributes(entry); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { continue; }
                if ((flags & FileAttributes.ReparsePoint) != 0)
                {
                    Add("LENS2107", "A symbolic link or reparse point was skipped.", "Символічне посилання або точку повторного аналізу пропущено.");
                    continue;
                }
                if ((flags & FileAttributes.Directory) != 0)
                {
                    if (Path.GetFileName(entry) is not ("bin" or "obj" or ".git" or ".vs" or "artifacts")) folders.Push(entry);
                }
                else if (Path.GetExtension(entry).Equals(".cs", StringComparison.OrdinalIgnoreCase)) yield return entry;
            }
        }
    }

    internal SourceProject? Project(string path, string scope)
    {
        if (!Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase) || Xml(path) is not { Root: { } root } ||
            root.Name.LocalName != "Project") return null;
        var properties = root.Elements().Where(e => e.Name.LocalName == "PropertyGroup" && Plain(e))
            .SelectMany(e => e.Elements().Where(Plain)).ToLookup(e => e.Name.LocalName, e => e.Value.Trim(), StringComparer.OrdinalIgnoreCase);
        string? Property(string name) => properties[name].LastOrDefault() is { } value && !value.Contains("$(", StringComparison.Ordinal) ? value : null;
        var projectDirectory = Path.GetDirectoryName(path)!;
        var projectPath = Relative(scope, path);
        var name = Property("AssemblyName");
        if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(path);
        var sdk = root.Attribute("Sdk") is not null || root.Elements().Any(element => element.Name.LocalName == "Sdk");
        var defaults = sdk && !string.Equals(Property("EnableDefaultCompileItems"), "false", StringComparison.OrdinalIgnoreCase);
        var items = root.Elements().Where(e => e.Name.LocalName == "ItemGroup" && Plain(e)).SelectMany(e => e.Elements().Where(Plain)).ToArray();
        var compile = items.Where(item => item.Name.LocalName == "Compile").Select(item => (
            Includes: Patterns(item.Attribute("Include")?.Value),
            Excludes: Patterns(item.Attribute("Exclude")?.Value),
            Removes: Patterns(item.Attribute("Remove")?.Value))).ToArray();
        var files = Walk(projectDirectory).Where(file =>
        {
            var relative = Relative(projectDirectory, file);
            var included = defaults;
            foreach (var item in compile)
            {
                if (Match(item.Includes, relative) && !Match(item.Excludes, relative)) included = true;
                if (Match(item.Removes, relative)) included = false;
            }
            return included;
        }).Select(file => Document(scope, file)).OfType<SourceDocument>().ToImmutableArray();
        var refs = Items("ProjectReference").ToImmutableArray();
        var resolved = refs.Select(item => Resolve(scope, projectDirectory, item.Name)).OfType<string>().Distinct(Paths).ToImmutableArray();
        var packages = Items("PackageReference").ToImmutableArray();
        var frameworks = Split(Property("TargetFrameworks") ?? Property("TargetFramework"));
        var symbols = Split(Property("DefineConstants")).Where(SyntaxFacts.IsValidIdentifier).ToImmutableArray();
        var usingSetting = Property("ImplicitUsings");
        return new(path, new(name, projectPath, frameworks, files.Select(file => file.Path).ToImmutableArray(), refs, packages),
            files, resolved, symbols, usingSetting?.ToLowerInvariant() is "enable" or "true");

        IEnumerable<LensProjectReference> Items(string kind) => items.Where(item => item.Name.LocalName == kind)
            .Select(item => new LensProjectReference(item.Attribute("Include")?.Value.Trim() ?? "",
                item.Attribute("Version")?.Value ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value.Trim()))
            .Where(item => item.Name.Length > 0).Distinct().OrderBy(item => item.Name, StringComparer.Ordinal);
    }

    internal IEnumerable<string> Solution(string path)
    {
        var scope = Path.GetDirectoryName(path)!;
        IEnumerable<string> entries;
        if (Path.GetExtension(path).Equals(".slnx", StringComparison.OrdinalIgnoreCase))
            entries = Xml(path)?.Descendants().Where(e => e.Name.LocalName == "Project").Select(e => e.Attribute("Path")?.Value).OfType<string>() ?? [];
        else if (Path.GetExtension(path).Equals(".sln", StringComparison.OrdinalIgnoreCase))
        {
            var text = Read(path);
            entries = text is null ? [] : SolutionProject().Matches(text).Select(match => match.Groups[1].Value);
        }
        else
        {
            Add("LENS2103", "The solution must use .sln or .slnx.", "Рішення має використовувати формат .sln або .slnx.");
            return [];
        }
        return entries.Where(value => value.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(value => Resolve(scope, scope, value)).OfType<string>().Distinct(Paths).Order(StringComparer.Ordinal)
            .Take(options.MaxSourceFiles);
    }

    private XDocument? Xml(string file)
    {
        if (Read(file) is not { } text) return null;
        try
        {
            using var source = new StringReader(text);
            using var reader = XmlReader.Create(source, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = options.MaxSourceFileSize
            });
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            Add("LENS2108", "Project XML could not be read. DTDs are forbidden.", "Не вдалося прочитати XML проєкту. DTD заборонено.", LensSeverity.Error);
            return null;
        }
    }

    private string? Resolve(string root, string directory, string relative)
    {
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Contains(':') || relative.Contains("$(", StringComparison.Ordinal))
        {
            Outside();
            return null;
        }
        var path = Path.GetFullPath(Path.Combine(directory, relative.Replace('\\', '/')));
        var fromRoot = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(fromRoot) || fromRoot == ".." || fromRoot.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            Outside();
            return null;
        }
        return path;
    }

    private Regex[] Patterns(string? input) => Split(input).Take(100).Select(pattern =>
    {
        var value = pattern.Replace('\\', '/').TrimStart('.');
        if (value.StartsWith('/') && !pattern.StartsWith("./", StringComparison.Ordinal) && !pattern.StartsWith(".\\", StringComparison.Ordinal) ||
            pattern.Contains("$(", StringComparison.Ordinal) || pattern.Contains(':') || pattern.Split('/', '\\').Contains(".."))
        {
            Outside();
            return null;
        }
        if (value.StartsWith('/')) value = value[1..];
        var text = new StringBuilder("^");
        for (var i = 0; i < value.Length && i < 260; i++)
        {
            if (value[i] == '*' && i + 1 < value.Length && value[i + 1] == '*')
            {
                i++;
                if (i + 1 < value.Length && value[i + 1] == '/')
                {
                    text.Append("(?:.*/)?");
                    i++;
                }
                else text.Append(".*");
            }
            else if (value[i] == '*') text.Append("[^/]*");
            else if (value[i] == '?') text.Append("[^/]");
            else text.Append(Regex.Escape(value[i].ToString()));
        }
        try
        {
            return new Regex(text.Append('$').ToString(), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking |
                (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None));
        }
        catch (NotSupportedException)
        {
            Add("LENS2109", "A compile glob exceeded the complexity limit.", "Шаблон файлів компіляції перевищив ліміт складності.");
            return null;
        }
    }).OfType<Regex>().ToArray();

    private static bool Match(Regex[] patterns, string path) => patterns.Any(pattern => pattern.IsMatch(path));
    private static bool Plain(XElement element) => string.IsNullOrWhiteSpace(element.Attribute("Condition")?.Value);
    private static ImmutableArray<string> Split(string? value) => value is null ? [] :
        value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToImmutableArray();
    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    private static bool LinkInPath(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            // Operating systems may expose the user's temporary root through a system alias.
            if (OperatingSystem.IsMacOS() && current is "/var" or "/tmp") continue;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
        }
        return false;
    }

    private void Outside() => Add("LENS2107", "A path or pattern outside the source scope was ignored.", "Шлях або шаблон поза областю джерел пропущено.");
    private void Limit() => Add("LENS2101", "A source input budget was reached.", "Досягнуто ліміту вхідних джерел.");

    private static Regex SolutionProject() => new("(?m)^Project\\([^\\r\\n]*?\\)\\s*=\\s*\"[^\"\\r\\n]*\",\\s*\"([^\"\\r\\n]+)\"",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
}
