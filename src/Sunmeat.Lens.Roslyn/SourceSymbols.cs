using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sunmeat.Lens.Roslyn;

internal sealed class SourceSymbols(CSharpCompilation compilation, LensOptions options, CancellationToken token)
{
    private static readonly SymbolDisplayFormat Display = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier |
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);
    private readonly ImmutableArray<LensDiagnostic>.Builder diagnostics = ImmutableArray.CreateBuilder<LensDiagnostic>();
    private readonly ImmutableArray<LensMetric>.Builder metrics = ImmutableArray.CreateBuilder<LensMetric>();
    private readonly HashSet<LensEdge> calls = [];
    private readonly Dictionary<string, int> features = new(StringComparer.Ordinal);
    private int remaining = options.MaxMembers;
    private bool partial;
    private bool limits;

    internal LensModel Analyze(SyntaxTree[] trees)
    {
        foreach (var diagnostic in compilation.GetDiagnostics(token).Where(item => item.Severity >= DiagnosticSeverity.Warning))
        {
            if (diagnostic.Severity == DiagnosticSeverity.Error) partial = true;
            if (diagnostics.Count == 200)
            {
                limits = true;
                break;
            }
            diagnostics.Add(new(diagnostic.Id, diagnostic.Severity == DiagnosticSeverity.Error ? LensSeverity.Error : LensSeverity.Warning,
                diagnostic.GetMessage(CultureInfo.InvariantCulture), Location: Place(diagnostic.Location)));
        }
        var result = ImmutableArray.CreateBuilder<LensType>();
        foreach (var type in Declarations())
        {
            token.ThrowIfCancellationRequested();
            if (result.Count == options.MaxTypes)
            {
                limits = true;
                break;
            }
            result.Add(Snapshot(type));
        }
        foreach (var tree in trees)
        {
            token.ThrowIfCancellationRequested();
            ReadTree(tree);
        }
        if (limits) diagnostics.Add(new("LENS2101", LensSeverity.Warning, "A source model budget was reached.",
            MessageUk: "Досягнуто ліміту моделі вихідного коду."));
        return new(LensOrigin.Source, result.OrderBy(type => type.Id, StringComparer.Ordinal).ToImmutableArray())
        {
            IsPartial = partial || limits,
            Diagnostics = diagnostics.ToImmutable(),
            Metrics = metrics.ToImmutable(),
            Calls = calls.OrderBy(edge => edge.From, StringComparer.Ordinal).ThenBy(edge => edge.To, StringComparer.Ordinal)
                .ThenBy(edge => edge.Evidence, StringComparer.Ordinal).ToImmutableArray(),
            Features = features.ToImmutableSortedDictionary(StringComparer.Ordinal)
        };
    }

    private IEnumerable<INamedTypeSymbol> Declarations()
    {
        var pending = new Stack<INamespaceOrTypeSymbol>();
        pending.Push(compilation.Assembly.GlobalNamespace);
        while (pending.TryPop(out var member))
        {
            token.ThrowIfCancellationRequested();
            if (member is INamespaceSymbol space)
            {
                foreach (var item in space.GetMembers()) pending.Push(item);
                continue;
            }
            if (member is not INamedTypeSymbol type) continue;
            if (!type.IsImplicitlyDeclared && type.Locations.Any(location => location.IsInSource)) yield return type;
            foreach (var nested in type.GetTypeMembers()) pending.Push(nested);
        }
    }

    private LensType Snapshot(INamedTypeSymbol type)
    {
        var kind = type.TypeKind switch
        {
            TypeKind.Interface => LensTypeKind.Interface,
            TypeKind.Enum => LensTypeKind.Enum,
            TypeKind.Struct => LensTypeKind.Struct,
            TypeKind.Delegate => LensTypeKind.Delegate,
            _ => LensTypeKind.Class
        };
        var modifiers = ImmutableArray.CreateBuilder<string>();
        if (type.IsStatic) modifiers.Add("static");
        else
        {
            if (kind == LensTypeKind.Class && type.IsAbstract) modifiers.Add("abstract");
            if (kind == LensTypeKind.Class && type.IsSealed) modifiers.Add("sealed");
        }
        if (type.IsRecord) modifiers.Add("record");
        if (type.IsReadOnly) modifiers.Add("readonly");
        if (type.IsRefLikeType) modifiers.Add("ref");

        var members = ImmutableArray.CreateBuilder<LensMember>();
        foreach (var member in type.GetMembers())
        {
            if (member is not (IFieldSymbol or IPropertySymbol or IEventSymbol or IMethodSymbol)) continue;
            if (member.IsImplicitlyDeclared && member is not IMethodSymbol { MethodKind: MethodKind.DelegateInvoke }) continue;
            if (member is IMethodSymbol { AssociatedSymbol: not null }) continue;
            if (!options.IncludePrivateMembers && !Visible(member.DeclaredAccessibility)) continue;
            if (remaining == 0)
            {
                limits = true;
                break;
            }
            var snapshot = Member(member);
            remaining--;
            members.Add(snapshot);
        }
        var full = type.ToDisplayString(Display);
        return new(Key(type), type.Name + (type.TypeParameters.IsEmpty ? "" : "<" + string.Join(", ", type.TypeParameters.Select(value => value.Name)) + ">"),
            full, Name(type.ContainingNamespace), type.ContainingAssembly.Name, kind, Access(type.DeclaredAccessibility), Exposed(type))
        {
            Origin = LensOrigin.Source,
            IsPartial = remaining == 0,
            BaseType = type.BaseType is { } parent ? Reference(parent) : null,
            Interfaces = type.Interfaces.Select(Reference).OrderBy(t => t.Id, StringComparer.Ordinal).ToImmutableArray(),
            GenericParameters = type.TypeParameters.Select(Generic).ToImmutableArray(),
            Members = members.OrderBy(member => member.Kind).ThenBy(member => member.Signature, StringComparer.Ordinal).ToImmutableArray(),
            Attributes = Attributes(type.GetAttributes()),
            Modifiers = modifiers.ToImmutable(),
            DeclaringTypeId = type.ContainingType is { } owner ? Key(owner) : null,
            EnumStorage = type.EnumUnderlyingType is { } storage ? Reference(storage) : null,
            Location = Place(type.Locations.FirstOrDefault(location => location.IsInSource)),
            Documentation = Documentation(type)
        };
    }

    private LensMember Member(ISymbol symbol)
    {
        token.ThrowIfCancellationRequested();
        var access = Access(symbol.DeclaredAccessibility);
        var modifiers = ImmutableArray.CreateBuilder<string>();
        if (symbol.IsStatic) modifiers.Add("static");
        if (symbol.IsAbstract) modifiers.Add("abstract");
        else if (symbol.IsOverride) modifiers.Add("override");
        else if (symbol.IsVirtual) modifiers.Add("virtual");
        if (symbol.IsSealed) modifiers.Add("final");

        LensMember member;
        switch (symbol)
        {
            case IFieldSymbol field:
                if (field.IsReadOnly) modifiers.Add("readonly");
                if (field.IsConst) modifiers.Add("const");
                member = new(LensMemberKind.Field, field.Name, access, Reference(field.Type))
                { Constant = field.HasConstantValue ? Literal(field.ConstantValue) : null };
                break;
            case IPropertySymbol property:
                if (property.GetMethod is { } getter) modifiers.Add("get:" + Access(getter.DeclaredAccessibility));
                if (property.SetMethod is { } setter) modifiers.Add((setter.IsInitOnly ? "init:" : "set:") + Access(setter.DeclaredAccessibility));
                member = new(LensMemberKind.Property, property.MetadataName, access, Reference(property.Type))
                { Parameters = property.Parameters.Select(Parameter).ToImmutableArray() };
                break;
            case IEventSymbol @event:
                member = new(LensMemberKind.Event, @event.Name, access, Reference(@event.Type));
                break;
            case IMethodSymbol method:
                var constructor = method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor;
                if (method.ReturnsByRef) modifiers.Add("ref-return");
                if (method.ReturnsByRefReadonly) modifiers.Add("ref-readonly-return");
                member = new(constructor ? LensMemberKind.Constructor : LensMemberKind.Method,
                    constructor ? method.ContainingType.Name : method.MetadataName, access, constructor ? null : Reference(method.ReturnType))
                {
                    Parameters = method.Parameters.Select(Parameter).ToImmutableArray(),
                    GenericParameters = method.TypeParameters.Select(Generic).ToImmutableArray(),
                    ReturnAttributes = Attributes(method.GetReturnTypeAttributes())
                };
                break;
            default: throw new InvalidOperationException("The source symbol is outside the supported member model.");
        }

        return member with
        {
            Modifiers = modifiers.ToImmutable(),
            Attributes = Attributes(symbol.GetAttributes()),
            Location = Place(symbol.Locations.FirstOrDefault(location => location.IsInSource)),
            Documentation = Documentation(symbol)
        };
    }

    private string? Documentation(ISymbol symbol)
    {
        var result = symbol.GetDocumentationCommentXml(expandIncludes: false, cancellationToken: token);
        return string.IsNullOrWhiteSpace(result) ? null : result.Length <= 4096 ? result : result[..4096] + "…";
    }

    private static LensParameter Parameter(IParameterSymbol parameter) => new(parameter.Name, Reference(parameter.Type),
        parameter.IsParams ? "params" : parameter.RefKind == RefKind.None ? "" : parameter.RefKind.ToString().ToLowerInvariant(),
        parameter.HasExplicitDefaultValue ? Literal(parameter.ExplicitDefaultValue) : null)
    { Attributes = Attributes(parameter.GetAttributes()) };

    private static LensGenericParameter Generic(ITypeParameterSymbol parameter)
    {
        var constraints = ImmutableArray.CreateBuilder<string>();
        if (parameter.HasUnmanagedTypeConstraint) constraints.Add("unmanaged");
        else if (parameter.HasValueTypeConstraint) constraints.Add("struct");
        else if (parameter.HasReferenceTypeConstraint) constraints.Add(parameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class");
        else if (parameter.HasNotNullConstraint) constraints.Add("notnull");
        constraints.AddRange(parameter.ConstraintTypes.Select(type => type.ToDisplayString(Display)).Order(StringComparer.Ordinal));
        if (parameter.HasConstructorConstraint) constraints.Add("new()");
        if (parameter.AllowsRefLikeType) constraints.Add("allows ref struct");
        return new(parameter.Name, parameter.Variance == VarianceKind.None ? "" : parameter.Variance.ToString().ToLowerInvariant(),
            constraints.ToImmutable());
    }

    private static ImmutableArray<LensAttribute> Attributes(ImmutableArray<AttributeData> attributes) => attributes
        .Where(attribute => attribute.AttributeClass is not null)
        .Select(attribute => new LensAttribute(attribute.AttributeClass!.ToDisplayString(Display),
            attribute.ConstructorArguments.Select(Argument).ToImmutableArray(),
            attribute.NamedArguments.Select(pair => pair.Key + " = " + Argument(pair.Value)).Order(StringComparer.Ordinal).ToImmutableArray()))
        .OrderBy(attribute => attribute.TypeName, StringComparer.Ordinal).ToImmutableArray();

    private static string Argument(TypedConstant value) => value.IsNull ? "null" : value.Kind == TypedConstantKind.Array
        ? "[" + string.Join(", ", value.Values.Select(Argument)) + "]" :
        value.Value is ITypeSymbol type ? "typeof(" + type.ToDisplayString(Display) + ")" : Literal(value.Value);

    private static string Literal(object? value) => value switch
    {
        null => "null",
        string text => JsonSerializer.Serialize(text),
        char character => JsonSerializer.Serialize(character.ToString()),
        bool state => state ? "true" : "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => ""
    };

    private static LensTypeRef Reference(ITypeSymbol type, int depth = 0)
    {
        var display = type.ToDisplayString(Display);
        if (type.TypeKind == TypeKind.Error || depth >= 32) return new("?" + display, display);
        switch (type)
        {
            case INamedTypeSymbol named:
                var key = Key(named);
                var args = named.TypeArguments.Select(argument => Reference(argument, depth + 1)).ToArray();
                return new(args.Length == 0 ? key : key + "[" + string.Join(",", args.Select(arg => arg.Id)) + "]", display)
                { Definitions = args.SelectMany(arg => arg.Definitions).Prepend(key).Distinct().ToImmutableArray() };
            case ITypeParameterSymbol parameter:
                return new((parameter.TypeParameterKind == TypeParameterKind.Method ? "!!" : "!") + parameter.Ordinal, display);
            case IArrayTypeSymbol array:
                var element = Reference(array.ElementType, depth + 1);
                return new(element.Id + "[" + new string(',', array.Rank - 1) + "]", display) { Definitions = element.Definitions };
            case IPointerTypeSymbol pointer:
                var target = Reference(pointer.PointedAtType, depth + 1);
                return new(target.Id + "*", display) { Definitions = target.Definitions };
            case IFunctionPointerTypeSymbol function:
                var types = function.Signature.Parameters.Select(parameter => parameter.Type).Append(function.Signature.ReturnType)
                    .Select(item => Reference(item, depth + 1)).ToArray();
                return new("fn(" + string.Join(",", types.Select(t => t.Id)) + ")", display)
                { Definitions = types.SelectMany(t => t.Definitions).Distinct().ToImmutableArray() };
            default: return new(display, display);
        }
    }

    private static string Key(INamedTypeSymbol type)
    {
        type = type.OriginalDefinition;
        var names = new Stack<string>();
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType) names.Push(current.MetadataName);
        var space = Name(type.ContainingNamespace);
        return type.ContainingAssembly.Name + "::" + (space.Length == 0 ? "" : space + ".") + string.Join('+', names);
    }

    private static string Name(INamespaceSymbol? space) => space is null || space.IsGlobalNamespace ? "" : space.ToDisplayString(Display);
    private static bool Visible(Accessibility access) => access is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;
    private static bool Exposed(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
            if (!Visible(current.DeclaredAccessibility)) return false;
        return true;
    }

    private static LensAccess Access(Accessibility access) => access switch
    {
        Accessibility.Public => LensAccess.Public,
        Accessibility.Protected => LensAccess.Protected,
        Accessibility.Internal => LensAccess.Internal,
        Accessibility.ProtectedOrInternal => LensAccess.ProtectedInternal,
        Accessibility.ProtectedAndInternal => LensAccess.PrivateProtected,
        _ => LensAccess.Private
    };

    private void ReadTree(SyntaxTree tree)
    {
        var semantic = compilation.GetSemanticModel(tree);
        var root = tree.GetRoot(token);
        var sourceLines = tree.GetText(token).Lines;
        var lineCount = sourceLines.Count;
        var lines = new HashSet<int>();
        foreach (var item in root.DescendantTokens())
        {
            if (item.IsMissing || item.Span.IsEmpty) continue;
            Lines(item.Span, lines);
        }
        var comments = new HashSet<int>();
        foreach (var trivia in root.DescendantTrivia().Where(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
            trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) || trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) ||
            trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))) Lines(trivia.Span, comments);

        Metric(tree.FilePath, "physical-lines", lineCount);
        Metric(tree.FilePath, "source-lines", lines.Count);
        Metric(tree.FilePath, "comment-lines", comments.Count);
        foreach (var node in root.DescendantNodes())
        {
            token.ThrowIfCancellationRequested();
            switch (node)
            {
                case BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax:
                    if (!HasBody(node)) break;
                    var symbol = semantic.GetDeclaredSymbol(node, token);
                    var complexity = 1 + node.DescendantNodes(descendIntoChildren: child => child == node ||
                        child is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)).Count(Decision);
                    Metric(symbol?.ToDisplayString(Display) ?? tree.FilePath, "cyclomatic-complexity", complexity, Place(node.GetLocation()));
                    break;
                case InvocationExpressionSyntax invocation:
                    var target = semantic.GetSymbolInfo(invocation, token).Symbol as IMethodSymbol;
                    if (target is not null) Call(semantic, invocation, target);
                    break;
                case BaseObjectCreationExpressionSyntax creation:
                    var type = semantic.GetTypeInfo(creation, token).Type;
                    if (type is INamedTypeSymbol named && IsCollection(named)) Mark("collections");
                    break;
                case TryStatementSyntax statement when statement.Catches.Count > 0: Mark("exceptionHandling"); break;
                case GlobalStatementSyntax: Mark("topLevelStatements"); break;
            }
        }

        void Lines(Microsoft.CodeAnalysis.Text.TextSpan span, HashSet<int> output)
        {
            if (span.IsEmpty) return;
            var first = sourceLines.GetLineFromPosition(span.Start).LineNumber;
            var last = sourceLines.GetLineFromPosition(span.End - 1).LineNumber;
            for (var index = first; index <= last; index++) output.Add(index);
        }
    }

    private void Call(SemanticModel semantic, InvocationExpressionSyntax invocation, IMethodSymbol target)
    {
        target = target.ReducedFrom ?? target;
        var destination = target.ContainingType;
        if (destination is null || destination.TypeKind == TypeKind.Error) return;
        var platform = destination.ContainingAssembly.Name;
        var name = destination.ToDisplayString(Display);
        if (platform.StartsWith("System.Linq", StringComparison.Ordinal) && name is "System.Linq.Enumerable" or "System.Linq.Queryable")
            Mark("linq");
        if (platform == "System.Text.Json" && name == "System.Text.Json.JsonSerializer") Mark("serialization");
        var sender = semantic.GetEnclosingSymbol(invocation.SpanStart, token)?.ContainingType;
        if (sender is null || SymbolEqualityComparer.Default.Equals(sender.OriginalDefinition, destination.OriginalDefinition)) return;
        if (calls.Count >= 50_000) { limits = true; return; }
        calls.Add(new(Key(sender), Key(destination), LensRelationship.Calls, target.Name));
    }

    private static bool IsCollection(INamedTypeSymbol type) => type.AllInterfaces.Any(contract =>
        contract.OriginalDefinition.SpecialType is SpecialType.System_Collections_Generic_IEnumerable_T or SpecialType.System_Collections_IEnumerable);

    private void Mark(string feature) => features[feature] = features.GetValueOrDefault(feature) + 1;

    private void Metric(string subject, string name, int value, LensLocation? location = null)
    {
        if (metrics.Count < 20_000) metrics.Add(new(subject, name, value, location));
        else limits = true;
    }

    private static bool HasBody(SyntaxNode node) => node switch
    {
        BaseMethodDeclarationSyntax method => method.Body is not null || method.ExpressionBody is not null,
        LocalFunctionStatementSyntax local => local.Body is not null || local.ExpressionBody is not null,
        AccessorDeclarationSyntax accessor => accessor.Body is not null || accessor.ExpressionBody is not null,
        _ => false
    };

    private static bool Decision(SyntaxNode node) => node is IfStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax or
        WhileStatementSyntax or DoStatementSyntax or SwitchExpressionArmSyntax or CaseSwitchLabelSyntax or CasePatternSwitchLabelSyntax or
        CatchClauseSyntax or ConditionalExpressionSyntax or ConditionalAccessExpressionSyntax || node.IsKind(SyntaxKind.LogicalAndExpression) ||
        node.IsKind(SyntaxKind.LogicalOrExpression) || node.IsKind(SyntaxKind.CoalesceExpression);

    private static LensLocation? Place(Location? location)
    {
        if (location is null || !location.IsInSource) return null;
        var span = location.GetLineSpan();
        return new(span.Path, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1);
    }
}
