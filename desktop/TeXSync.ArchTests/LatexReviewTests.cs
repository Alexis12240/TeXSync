using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class LatexReviewTests
{
    [Fact]
    public void MissingReviewerReturnsReasonWithoutModifyingTheActiveDocument()
    {
        using var document = new DocumentSession();
        document.SetText("Texto original.");
        var before = document.ReadLatexSource();
        var error = Assert.Throws<InvalidOperationException>(() =>
            DocumentSession.ReviewLatexSource(before.Source, "chktex.exe", null, "es"));
        Assert.Contains("ejecutable del revisor", error.Message);
        Assert.Equal(before, document.ReadLatexSource());
    }
}
