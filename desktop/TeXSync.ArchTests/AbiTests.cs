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
    public async Task ConcurrentManagedEditsAndRendersReturnConsistentFrames()
    {
        using var document = new DocumentSession();
        const int edits = 100;
        static string TextAt(ulong revision) => $"Revisión {revision} 🐢\nSegunda línea";

        Assert.Equal(1UL, document.SetText(TextAt(1)));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = Task.Run(async () =>
        {
            await start.Task;
            for (ulong revision = 2; revision <= edits + 1; revision++)
            {
                Assert.Equal(revision, document.SetText(TextAt(revision)));
            }
        });
        var readers = Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            await start.Task;
            var previousRevision = 1UL;
            for (var read = 0; read < edits; read++)
            {
                var frame = document.Render(400);
                Assert.InRange(frame.Revision, previousRevision, (ulong)edits + 1);
                Assert.Equal(new RenderedDocument(frame.Revision, TextAt(frame.Revision), 24, 24, 352), frame);
                previousRevision = frame.Revision;
            }
        })).ToArray();

        start.SetResult();
        await Task.WhenAll(readers.Append(writer));
        Assert.Equal(new RenderedDocument(edits + 1, TextAt(edits + 1), 24, 24, 352), document.Render(400));
    }

    [Fact]
    public void DisposedHandleCannotBeUsed()
    {
        var document = new DocumentSession();
        document.Dispose();
        document.Dispose();

        Assert.Throws<ObjectDisposedException>(() => document.Render(400));
    }

    [Fact]
    public void LargeRequestsAndResponseSnapshotsSurviveSubsequentCalls()
    {
        var text = new string('á', 48 * 1024);
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAQSURBVBhXY2Bg6P7PgBUAACQMAYuLa9I5AAAAAElFTkSuQmCC");
        RenderedDocument earlier;
        AcademicElement.Figure figure;
        using (var document = new DocumentSession())
        {
            document.SetText(text);
            earlier = document.Render(400);
            document.SetText("Figura");
            document.InsertClipboardFigure(0, png);
            figure = Assert.IsType<AcademicElement.Figure>(Assert.Single(document.ReadAcademicElements()));
            var nextRead = Assert.IsType<AcademicElement.Figure>(Assert.Single(document.ReadAcademicElements()));
            nextRead.Image[0] ^= 0xff;
            document.RemoveAcademicElement(0);
            Assert.Empty(document.ReadAcademicElements());
            Assert.Equal("Figura", document.Render(400).Text);
        }
        Assert.Equal(text, earlier.Text);
        Assert.Equal(png, figure.Image);
    }

    [Fact]
    public void ManagedWordWorkflowRoundTripsWithoutChangingTheSource()
    {
        var directory = Directory.CreateTempSubdirectory("texsync-docx-");
        try
        {
            var original = Path.Combine(directory.FullName, "original.docx");
            var edited = Path.Combine(directory.FullName, "editado.docx");
            using var source = new DocumentSession();
            using var reader = new DocumentSession();
            const string text = "Introducción 🐢\n\nA & B\tC";
            source.SetText(text);
            source.SaveDocument(original);
            Assert.Equal(text, reader.ImportOfficeText(original));
            reader.SetText(text + "\nConclusiones");
            reader.SaveDocument(edited);
            Assert.Equal(text, source.ImportOfficeText(original));
            Assert.Equal(text + "\nConclusiones", source.ImportOfficeText(edited));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void InvalidWordImportLeavesTheDocumentIntact()
    {
        var directory = Directory.CreateTempSubdirectory("texsync-invalid-docx-");
        try
        {
            var path = Path.Combine(directory.FullName, "invalid.docx");
            File.WriteAllText(path, "archivo inválido");
            using var document = new DocumentSession();
            document.SetText("texto que debe conservarse");
            Assert.Equal(TsResultCode.InvalidDocument,
                Assert.Throws<TeXSyncNativeException>(() => document.ImportOfficeText(path)).ResultCode);
            Assert.Equal(new RenderedDocument(1, "texto que debe conservarse", 24, 24, 352), document.Render(400));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
