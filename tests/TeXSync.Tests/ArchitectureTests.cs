using System.Reflection;
using TeXSync.Formats.Docx;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Las fronteras entre módulos se comprueban aquí, no solo en la documentación.</summary>
public sealed class ArchitectureTests
{
    [Fact]
    public void Model_depends_on_no_other_TeXSync_module_and_no_package()
    {
        Assert.DoesNotContain(References(typeof(Document).Assembly), n => !IsFramework(n));
    }

    [Fact]
    public void Docx_format_depends_only_on_the_model()
    {
        var references = References(typeof(DocxFile).Assembly).Where(n => !IsFramework(n));

        Assert.Equal(["TeXSync.Model"], references);
    }

    private static IEnumerable<string> References(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(a => a.Name!).Order();

    private static bool IsFramework(string name) =>
        name is "netstandard" or "mscorlib" || name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal);
}
