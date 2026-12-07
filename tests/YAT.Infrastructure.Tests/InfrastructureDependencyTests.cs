using System.Xml.Linq;
using YAT.Infrastructure.Persistence.DuckDb;

namespace YAT.Infrastructure.Tests;

// Architecture guard: Infrastructure depends only on Application and Domain (no UI, App, Analytics, or Updater).
public class InfrastructureDependencyTests
{
    private static readonly string[] ForbiddenAssemblies = ["YAT.App", "YAT", "YAT.Analytics", "YAT.Updater"];

    private static readonly string[] ForbiddenAssemblyPrefixes = ["Avalonia", "SkiaSharp", "HarfBuzzSharp", "CommunityToolkit", "DocumentFormat"];

    [Fact]
    public void InfrastructureAssemblyDoesNotReferenceUiOrDrawingLayers()
    {
        var referencedNames = typeof(DuckDbProjectDatabase).Assembly.GetReferencedAssemblies().Select(name => name.Name!).ToArray();

        Assert.DoesNotContain(referencedNames, name => ForbiddenAssemblies.Contains(name));
        Assert.DoesNotContain(referencedNames, name => ForbiddenAssemblyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void InfrastructureProjectReferencesOnlyApplicationAndDomain()
    {
        var project = XDocument.Load(ProjectFile("src/YAT.Infrastructure/YAT.Infrastructure.csproj"));

        var projectReferences = project.Descendants("ProjectReference")
            .Select(reference => Path.GetFileNameWithoutExtension(((string)reference.Attribute("Include")!).Replace('\\', '/')))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["YAT.Application", "YAT.Domain"], projectReferences);
    }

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
}
