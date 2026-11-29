using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class AbiTests
{
    [Fact]
    public void ManagedCommandsAndNativeDisplayListsRoundTrip()
    {
        using var first = new DocumentSession();
        using var second = new DocumentSession();
        const string text = "Edición en español 🐢\nSegunda línea";

        Assert.Equal(1UL, first.SetText(text));
        Assert.Equal(1UL, first.SetText(text));
        var frame = first.Render(400);
        Assert.Equal(new RenderedDocument(1, text, 24, 24, 352), frame);
        Assert.Equal(string.Empty, second.Render(400).Text);

        Assert.Equal(2UL, first.SetText(""));
        Assert.Equal(string.Empty, first.Render(400).Text);
    }

    [Fact]
    public void DisposedHandleCannotBeUsed()
    {
        var document = new DocumentSession();
        document.Dispose();
        document.Dispose();

        Assert.Throws<ObjectDisposedException>(() => document.Render(400));
    }
}
