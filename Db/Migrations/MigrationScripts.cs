using DbUp.Engine;

namespace CLOOPS.microservices;

/// <summary>Loads migration scripts, named by their path relative to the migrations directory.</summary>
internal static class MigrationScripts
{
    internal static SqlScript[] Load(string migrationsPath) =>
        Directory
            .EnumerateFiles(migrationsPath, "*.sql", SearchOption.AllDirectories)
            .Select(path => (Path: path, Name: Path.GetRelativePath(migrationsPath, path).Replace(Path.DirectorySeparatorChar, '/')))
            .OrderBy(script => script.Name, StringComparer.OrdinalIgnoreCase)
            .Select(script => new SqlScript(script.Name, File.ReadAllText(script.Path)))
            .ToArray();
}
