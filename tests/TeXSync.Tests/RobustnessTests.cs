using TeXSync.Fidelity;
using TeXSync.Render;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>
/// Pasada de robustez: cada documento del corpus reproducible se abre, se edita como en la app, se guarda y se vuelve a
/// abrir sin excepciones. El corpus de documentos reales se pasa con <c>TeXSync.Render edit corpus/</c>.
/// </summary>
public sealed class RobustnessTests
{
    public RobustnessTests() => Headless.Start();

    public static TheoryData<string> Generated() => ["features", "controls", "sections", "equations", "lists", "shapes"];

    [Theory]
    [MemberData(nameof(Generated))]
    public void A_generated_document_survives_an_editing_session(string name)
    {
        var package = name switch
        {
            "features" => CorpusGenerator.Features(),
            "controls" => CorpusGenerator.Controls(),
            "sections" => CorpusGenerator.Sections(),
            "equations" => CorpusGenerator.Equations(),
            "lists" => CorpusGenerator.Lists(),
            _ => CorpusGenerator.Shapes(),
        };
        Assert.Null(EditSession.Run(package));
    }

    [Fact]
    public void A_body_without_paragraphs_can_be_written_in()
    {
        var blank = Save(TeXSync.Formats.Docx.DocxFile.New(TeXSync.Model.PageSetup.ForRegion("MX"), "es-MX"));
        var xml = DocumentXml(blank);
        var start = xml.IndexOf("<w:body>", StringComparison.Ordinal) + "<w:body>".Length;
        var empty = WithDocumentXml(blank, xml[..start] + xml[xml.IndexOf("<w:sectPr", start, StringComparison.Ordinal)..]);
        Assert.Null(EditSession.Run(empty));
    }
}
