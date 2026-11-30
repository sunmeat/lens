using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace Sunmeat.Lens;

/// <summary>The review status of an educational criterion.</summary>
public enum LensRequirementStatus
{
    /// <summary>The minimum number of observations was found.</summary>
    Detected,
    /// <summary>The requested evidence was absent from the inspected scope.</summary>
    NotDetected,
    /// <summary>Some evidence was found, or the analysis was incomplete.</summary>
    Partial,
    /// <summary>Execution criteria require a separate trusted test.</summary>
    RequiresRuntimeTest,
    /// <summary>A qualitative or unrecognized criterion requires review.</summary>
    RequiresManualReview
}

/// <summary>An educational requirement and its minimum evidence count.</summary>
public sealed record LensRequirement(string Feature, int Minimum = 1);

/// <summary>One evaluated educational requirement.</summary>
public sealed record LensRequirementResult(LensRequirement Requirement, LensRequirementStatus Status, int Count);

/// <summary>Evidence for a set of educational criteria.</summary>
public sealed record LensEducationReport(ImmutableArray<LensRequirementResult> Requirements)
{
    /// <summary>Writes an offline HTML rubric with the selected display language.</summary>
    public void SaveHtml(string path, LensLanguage language = LensLanguage.English)
    {
        var uk = language == LensLanguage.Ukrainian;
        var title = uk ? "Навчальний аналіз" : "Educational review";
        var html = new StringBuilder("<section class=\"panel secondary\"><table><thead><tr>")
            .Append(uk ? "<th>Критерій</th><th>Статус</th><th>Знайдено</th>" : "<th>Criterion</th><th>Status</th><th>Observed</th>")
            .Append("</tr></thead><tbody>");
        foreach (var result in Requirements)
            html.Append("<tr><td>").Append(LensReport.E(result.Requirement.Feature)).Append("</td><td>")
                .Append(uk ? Translate(result.Status) : result.Status.ToString()).Append("</td><td>")
                .Append(result.Count).Append("</td></tr>");
        html.Append("</tbody></table></section>");
        File.WriteAllText(path, LensReport.Document(title, "Sunmeat.Lens", html.ToString(), language), Encoding.UTF8);
    }

    private static string Translate(LensRequirementStatus status) => status switch
    {
        LensRequirementStatus.Detected => "Виявлено",
        LensRequirementStatus.NotDetected => "Не виявлено",
        LensRequirementStatus.Partial => "Частково перевірено",
        LensRequirementStatus.RequiresRuntimeTest => "Потрібен тест виконання",
        _ => "Потрібна ручна перевірка"
    };
}

/// <summary>Checks objective structural and source-level educational criteria.</summary>
public sealed class LensCurriculum
{
    private readonly ImmutableArray<LensRequirement> requirements;

    /// <summary>Defines a rubric with caller-provided minimums.</summary>
    public LensCurriculum(params LensRequirement[] requirements)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        if (requirements.Length > 128 || requirements.Any(item => item is null || string.IsNullOrWhiteSpace(item.Feature) || item.Minimum < 1))
            throw new ArgumentException("The rubric contains an invalid requirement or exceeds 128 requirements.", nameof(requirements));
        this.requirements = requirements.ToImmutableArray();
    }

    /// <summary>Reads an explicit JSON rubric containing an array of feature/minimum objects.</summary>
    public static LensCurriculum FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > 64_000) throw new ArgumentException("The rubric exceeds 64,000 characters.", nameof(json));
        var values = JsonSerializer.Deserialize<LensRequirement[]>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return new LensCurriculum(values ?? throw new JsonException("A requirement array is required."));
    }

    /// <summary>Evaluates criteria against the available evidence without executing the analyzed program.</summary>
    public LensEducationReport Evaluate(LensModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new(requirements.Select(Inspect).ToImmutableArray());

        LensRequirementResult Inspect(LensRequirement item)
        {
            if (item.Feature == "execution") return new(item, LensRequirementStatus.RequiresRuntimeTest, 0);
            if (item.Feature == "designPatterns")
                return new(item, LensRequirementStatus.RequiresManualReview, LensPatterns.FindCandidates(model).Length);
            var count = item.Feature switch
            {
                "interfaces" => model.Types.Count(type => type.Kind == LensTypeKind.Interface),
                "abstractClasses" => model.Types.Count(type => type.Kind == LensTypeKind.Class && type.Modifiers.Contains("abstract")),
                "inheritance" => model.Types.Count(type => type.Kind == LensTypeKind.Class && type.BaseType is { Display: not "System.Object" }),
                "polymorphism" => model.Types.Sum(type => type.Members.Count(member => member.Modifiers.Contains("override"))),
                "delegates" => model.Types.Count(type => type.Kind == LensTypeKind.Delegate),
                "generics" => model.Types.Count(type => !type.GenericParameters.IsEmpty) +
                    model.Types.Sum(type => type.Members.Count(member => !member.GenericParameters.IsEmpty)),
                "events" => Count(member => member.Kind == LensMemberKind.Event),
                "properties" => Count(member => member.Kind == LensMemberKind.Property),
                "indexers" => Count(member => member.Kind == LensMemberKind.Property && !member.Parameters.IsEmpty),
                "operatorOverloading" => Count(member => member.Kind == LensMemberKind.Method && member.Name.StartsWith("op_", StringComparison.Ordinal)),
                "linq" or "collections" or "exceptionHandling" or "serialization" when model.Origin == LensOrigin.Source =>
                    model.Features.GetValueOrDefault(item.Feature),
                _ => -1
            };
            var status = count < 0 ? LensRequirementStatus.RequiresManualReview :
                count >= item.Minimum ? LensRequirementStatus.Detected : count > 0 || model.IsPartial ?
                LensRequirementStatus.Partial : LensRequirementStatus.NotDetected;
            return new(item, status, Math.Max(0, count));
        }

        int Count(Func<LensMember, bool> predicate) =>
            model.Types.Sum(type => type.Members.Count(member => !member.Modifiers.Contains("inherited") && predicate(member)));
    }
}
