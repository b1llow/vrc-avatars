using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

var changes = JsonSerializer.Deserialize<Change[]>(Console.In.ReadToEnd())!;
var failures = 0;
if (args.Length is 2 or 3)
{
    string root = args.Length == 3 ? Path.GetFullPath(args[2]) : Path.GetDirectoryName(Path.GetFullPath(args[0]))!;
    foreach (var issue in CheckReleaseCatalog(File.ReadAllText(args[0]), File.ReadAllText(args[1]))
        .Concat(CheckAvatarDependencies(root)))
    {
        Console.Error.WriteLine(issue);
        failures++;
    }
}
foreach (var change in changes)
{
    var old = Inspect(change.Before, change.Path).CountBy(issue => issue.Message).ToDictionary();
    foreach (var issue in Inspect(change.After, change.Path))
    {
        if (old.TryGetValue(issue.Message, out int remaining) && remaining > 0)
        {
            old[issue.Message]--;
            continue;
        }
        Console.Error.WriteLine($"{change.Path}:{issue.Line}: {issue.Message}");
        failures++;
    }
}
return failures == 0 ? 0 : 1;

static IEnumerable<string> CheckReleaseCatalog(string source, string manifest)
{
    var root = CSharpSyntaxTree.ParseText(source).GetRoot();
    var names = root.DescendantNodes().OfType<ClassDeclarationSyntax>()
        .Where(type => type.Identifier.ValueText == "SelestiaOutfitVariants")
        .SelectMany(type => type.Members.OfType<FieldDeclarationSyntax>())
        .SelectMany(field => field.Declaration.Variables)
        .SingleOrDefault(variable => variable.Identifier.ValueText == "Names");
    var initializer = (names?.Initializer?.Value as BaseObjectCreationExpressionSyntax)?.Initializer;
    if (initializer is null)
    {
        yield return "Cannot read SelestiaOutfitVariants.Names to validate the release catalog";
        yield break;
    }
    var maintained = new HashSet<string>(StringComparer.Ordinal);
    foreach (var item in initializer.Expressions)
    {
        if (item is not InitializerExpressionSyntax pair || pair.Expressions.Count != 2
            || pair.Expressions[0] is not LiteralExpressionSyntax key || !key.IsKind(SyntaxKind.StringLiteralExpression))
        {
            yield return "Cannot read a maintained variant key in SelestiaOutfitVariants.Names";
            yield break;
        }
        maintained.Add(key.Token.ValueText);
    }
    using var document = JsonDocument.Parse(manifest);
    var published = document.RootElement.GetProperty("targets").EnumerateArray()
        .Select(target => target.GetProperty("key").GetString()!).ToHashSet(StringComparer.Ordinal);
    foreach (string key in maintained.Except(published))
        yield return $"The canonical release manifest is missing maintained variant {key}";
    foreach (string key in published.Except(maintained))
        yield return $"The canonical release manifest lists unknown variant {key}";
}

// Resolve types across the entire project, including files moved without any text changes.
// Common/Avatar holds shared types. Only <model>/Avatar owns a model's compositions.
static IEnumerable<string> CheckAvatarDependencies(string root)
{
    static (string Owner, string Layer) Location(SyntaxTree tree)
    {
        string[] parts = tree.FilePath.Split('/');
        // Files directly under a model directory define paths shared by all of its modules.
        return (parts[0], parts.Length >= 3 ? parts[1] : "Base");
    }

    static bool CanReference((string Owner, string Layer) source, (string Owner, string Layer) target)
    {
        if (source == ("Tools", "Validation")) return true;
        // Regression commands may inspect their own model. No build or release path can import them.
        if (target.Layer == "Validation") return source == target;
        if (target.Owner == "Common") return true;
        if (source.Owner == "Common") return false;
        if (target.Owner == "Tools")
            return target.Layer == "AvatarRelease" && (source.Owner == "Tools" || source.Layer is "Avatar" or "Validation");
        if (source.Owner != target.Owner) return false;
        if (source.Layer is "Avatar" or "Validation" || target.Layer == "Base") return true;
        if (source.Layer == "Base" || target.Layer == "Avatar") return false;
        return target.Layer != "Outfit" || source.Layer == "Outfit";
    }

    var options = new CSharpParseOptions(preprocessorSymbols: new[] { "UNITY_EDITOR", "UNITY_EDITOR_WIN", "UNITY_STANDALONE_WIN" });
    var trees = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
        .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), options, Path.GetRelativePath(root, file).Replace('\\', '/')))
        .ToArray();
    var compilation = CSharpCompilation.Create("AvatarLayers", trees);
    var locations = trees.ToDictionary(tree => tree, Location);
    foreach (var tree in trees)
    {
        string file = tree.FilePath;
        var model = compilation.GetSemanticModel(tree);
        var rootNode = tree.GetRoot();
        // A partial type spanning a release and a test file would bypass ordinary reference checks.
        foreach (var declaration in rootNode.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (!declaration.Modifiers.Any(SyntaxKind.PartialKeyword)) continue;
            var symbol = model.GetDeclaredSymbol(declaration);
            if (symbol != null && symbol.DeclaringSyntaxReferences.Any(r => locations[r.SyntaxTree] != locations[tree]))
                yield return $"{file}: partial type {symbol.Name} spans different project layers";
        }
        foreach (var node in rootNode.DescendantNodes().OfType<SimpleNameSyntax>())
        {
            if (model.GetSymbolInfo(node).Symbol is not INamedTypeSymbol type) continue;
            var target = type.DeclaringSyntaxReferences.FirstOrDefault()?.SyntaxTree;
            if (target != null && target != tree && !CanReference(locations[tree], locations[target]))
            {
                int line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                yield return $"{file}:{line}: invalid avatar dependency on {type.Name} in {target.FilePath}";
            }
        }
    }
}

static List<Issue> Inspect(string source, string path)
{
    var issues = new List<Issue>();
    var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(
        preprocessorSymbols: new[] { "UNITY_EDITOR", "UNITY_EDITOR_WIN", "UNITY_STANDALONE_WIN" }));
    var root = tree.GetRoot();
    var lines = tree.GetText().Lines;
    var topTypes = root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
        .Where(type => type.Parent is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
        .ToArray();
    if (topTypes.Length > 0 && topTypes.Any(type => type.Identifier.ValueText.StartsWith("Selestia"))
        != Path.GetFileName(path).StartsWith("Selestia", StringComparison.Ordinal))
        issues.Add(new(1, "Use the Selestia prefix for a Selestia type and its file"));
    int Line(SyntaxToken token) => lines.GetLineFromPosition(token.SpanStart).LineNumber;
    void Name(SyntaxToken token, bool upper)
    {
        var name = token.ValueText;
        if (name.Length == 0 || name == "_" || (upper ? char.IsUpper(name[0]) : char.IsLower(name[0])))
            return;
        issues.Add(new(Line(token) + 1, $"Use {(upper ? "PascalCase" : "camelCase")} for {name}"));
    }
    void OpeningBrace(SyntaxToken token, string name)
    {
        if (token.RawKind != 0 && (Line(token.GetPreviousToken()) == Line(token)
                || Line(token.GetNextToken()) == Line(token)))
            issues.Add(new(Line(token) + 1, $"Place the opening brace of {name} on its own line"));
    }

    bool hasHex = false, hasDecimal = false;
    foreach (var token in root.DescendantTokens())
    {
        int row = Line(token);
        var prefix = source.AsSpan(lines[row].Start, token.SpanStart - lines[row].Start);
        if (!prefix.IsEmpty && prefix.Trim().IsEmpty)
        {
            if (prefix.Contains('\t'))
                issues.Add(new(row + 1, "Use spaces for indentation"));
            else if (prefix.Length % 4 != 0 && token.Parent!.AncestorsAndSelf().Any(node =>
                node is MemberDeclarationSyntax or StatementSyntax && node.GetFirstToken() == token))
                issues.Add(new(row + 1, "Use four-space indentation for declarations and statements"));
        }
        if (token.IsKind(SyntaxKind.NumericLiteralToken))
        {
            if (token.Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hasHex = true;
            else if (!token.Text.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) hasDecimal = true;
        }
    }
    if (hasHex && hasDecimal)
        issues.Add(new(1, "Use a consistent numeric base for decimal and hexadecimal literals in this file"));

    foreach (var node in root.DescendantNodes())
    {
        switch (node)
        {
            case BaseTypeDeclarationSyntax type:
                Name(type.Identifier, true);
                OpeningBrace(type.OpenBraceToken, type.Identifier.ValueText);
                break;
            case BaseMethodDeclarationSyntax method:
                if (method is MethodDeclarationSyntax named) Name(named.Identifier, true);
                if (method.Body is {} body)
                    OpeningBrace(body.OpenBraceToken, method.ParameterList.GetFirstToken().GetPreviousToken().ValueText);
                break;
            case LocalFunctionStatementSyntax local:
                Name(local.Identifier, true);
                if (local.Body is {} localBody) OpeningBrace(localBody.OpenBraceToken, local.Identifier.ValueText);
                break;
            case ParameterSyntax parameter:
                Name(parameter.Identifier, false);
                break;
            case VariableDeclaratorSyntax variable when variable.Parent?.Parent is LocalDeclarationStatementSyntax or ForStatementSyntax or UsingStatementSyntax:
                Name(variable.Identifier, false);
                break;
            case ForEachStatementSyntax loop:
                Name(loop.Identifier, false);
                break;
        }
    }
    return issues;
}

record Change(string Path, string Before, string After);
record Issue(int Line, string Message);
