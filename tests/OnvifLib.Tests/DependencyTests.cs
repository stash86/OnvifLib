using System.Text.Json;

namespace OnvifLib.Tests;

public class DependencyTests
{
  [Fact]
  public void ResolvedCryptographyPackageExcludesVersionsAffectedByCve_2026_128145()
  {
    // Check the resolved version so the direct reference can go away once WCF updates.
    var manifest = Path.ChangeExtension(typeof(DependencyTests).Assembly.Location, ".deps.json");
    using var stream = File.OpenRead(manifest);
    using var dependencies = JsonDocument.Parse(stream);
    var libraries = dependencies.RootElement.GetProperty("libraries").EnumerateObject()
      .Select(library => library.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    for (var patch = 0; patch < 16; patch++)
      Assert.DoesNotContain($"Microsoft.Bcl.Cryptography/10.0.{patch}", libraries);
    Assert.DoesNotContain("Microsoft.Bcl.Cryptography/11.0.0", libraries);
  }
}
