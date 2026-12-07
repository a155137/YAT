using System.Text.RegularExpressions;
using System.Xml.Linq;
using YAT.app.Composition;

namespace YAT.App.Tests;

// Architecture guard: YAT.App references only Analytics, Application, and Infrastructure (composition root only),
// while ViewModels, Views, and chart renderers never depend on Infrastructure, DuckDB, or SQL.
public partial class AppDependencyTests
{
    private static readonly string[] ForbiddenAssemblies = ["YAT.Updater"];

    private static readonly string[] ForbiddenAssemblyPrefixes = ["DuckDB"];

    [Fact]
    public void AppAssemblyDoesNotReferenceUpdaterOrDuckDbDirectly()
    {
        var referencedNames = typeof(CompositionRoot).Assembly.GetReferencedAssemblies().Select(name => name.Name!).ToArray();

        Assert.DoesNotContain(referencedNames, name => ForbiddenAssemblies.Contains(name));
        Assert.DoesNotContain(referencedNames, name => ForbiddenAssemblyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void AppProjectReferencesOnlyApprovedLayersAndNoDuckDbPackage()
    {
        var project = XDocument.Load(ProjectFile("src/YAT.App/YAT.App.csproj"));

        var projectReferences = project.Descendants("ProjectReference")
            .Select(reference => Path.GetFileNameWithoutExtension(((string)reference.Attribute("Include")!).Replace('\\', '/')))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["YAT.Analytics", "YAT.Application", "YAT.Infrastructure"], projectReferences);

        var packageReferences = project.Descendants("PackageReference")
            .Select(reference => (string)reference.Attribute("Include")!)
            .ToArray();

        Assert.DoesNotContain(packageReferences, name => name.StartsWith("DuckDB", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void InfrastructureDependencyIsIsolatedToCompositionRoot()
    {
        var appRoot = Path.GetDirectoryName(ProjectFile("src/YAT.App/YAT.App.csproj"))!;
        var compositionRoot = Path.GetFullPath(Path.Combine(appRoot, "Composition", "CompositionRoot.cs"));
        var violations = new List<string>();

        foreach (var source in AppSourceFiles(appRoot))
        {
            if (string.Equals(Path.GetFullPath(source), compositionRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var code = StripLineComments(File.ReadAllText(source));
            if (code.Contains("YAT.Infrastructure", StringComparison.Ordinal)
                || code.Contains("DuckDB", StringComparison.Ordinal)
                || code.Contains("DuckDb", StringComparison.Ordinal))
            {
                violations.Add(Path.GetRelativePath(appRoot, source));
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void ViewModelsViewsAndChartRenderersContainNoSqlOrInfrastructureReferences()
    {
        var appRoot = Path.GetDirectoryName(ProjectFile("src/YAT.App/YAT.App.csproj"))!;
        string[] guardedFolders = ["ViewModels", "Views", "Graphs"];
        var violations = new List<string>();

        foreach (var folder in guardedFolders)
        {
            var folderPath = Path.Combine(appRoot, folder);
            if (!Directory.Exists(folderPath))
            {
                continue;
            }

            foreach (var source in AppSourceFiles(folderPath))
            {
                var code = StripLineComments(File.ReadAllText(source));
                if (code.Contains("YAT.Infrastructure", StringComparison.Ordinal)
                    || SqlStatementRegex().IsMatch(code))
                {
                    violations.Add(Path.GetRelativePath(appRoot, source));
                }
            }
        }

        Assert.Empty(violations);
    }

    private static IEnumerable<string> AppSourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
                !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

    private static string StripLineComments(string content) =>
        LineCommentRegex().Replace(content, string.Empty);

    private static string ProjectFile(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "YAT.slnx")))
            {
                return Path.Combine(directory.FullName, relativePath);
            }
        }

        throw new InvalidOperationException("Repository root containing YAT.slnx was not found.");
    }

    [GeneratedRegex(@"//[^\r\n]*")]
    private static partial Regex LineCommentRegex();

    [GeneratedRegex(@"""[^""]*\b(CREATE\s+TABLE|DROP\s+TABLE|INSERT\s+INTO|DELETE\s+FROM|SELECT\s+[^.""]+\s+FROM)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SqlStatementRegex();
}
