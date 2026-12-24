using TeXSync.Formats.Docx;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Reparaciones de esquema al guardar: tocan solo el elemento defectuoso.</summary>
public sealed class DocxRepairTests
{
    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    [Theory]
    [InlineData(
        "<w:p><w:smartTag w:uri=\"u\" w:element=\"place\"><w:smartTagPr><w:attr w:name=\"a\" w:val=\"b\"/></w:smartTagPr><w:r><w:t>Praga</w:t></w:r></w:smartTag></w:p>",
        "<w:p><w:r><w:t>Praga</w:t></w:r></w:p>")]
    [InlineData("<w:tbl><w:tblPr><w:jc w:val=\"start\"/></w:tblPr><w:tblGrid/></w:tbl><w:p><w:pPr><w:jc w:val=\"start\"/></w:pPr></w:p>",
        "<w:tbl><w:tblPr><w:jc w:val=\"left\"/></w:tblPr><w:tblGrid/></w:tbl><w:p><w:pPr><w:jc w:val=\"start\"/></w:pPr></w:p>")]
    [InlineData("<w:sectPr><w:headerReference w:type=\"odd\" r:id=\"rId7\"/><w:docGrid w:charSpace=\"4294961151\"/></w:sectPr>",
        "<w:sectPr><w:headerReference w:type=\"default\" r:id=\"rId7\"/><w:docGrid w:charSpace=\"-6145\"/></w:sectPr>")]
    [InlineData("<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/></w:tblPr><w:tr/></w:tbl>",
        "<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/></w:tblPr><w:tblGrid/><w:tr/></w:tbl>")]
    [InlineData("<w:p><w:r><w:t>uno</w:t></w:r></w:p></w:body>\n<w:body><w:p><w:r><w:t>dos</w:t></w:r></w:p>",
        "<w:p><w:r><w:t>uno</w:t></w:r></w:p><w:p><w:r><w:t>dos</w:t></w:r></w:p>")]
    public void Repairs_only_the_defective_element(string body, string expected)
    {
        Assert.Equal(Document(expected), DocxRepair.Text("word/document.xml", Document(body)));
    }

    [Fact]
    public void A_missing_move_date_is_added()
    {
        var repaired = DocxRepair.Text("word/document.xml", Document("<w:p><w:moveToRangeStart w:author=\"A\" w:name=\"m\" w:id=\"2\"/></w:p>"));

        Assert.Matches("<w:moveToRangeStart w:author=\"A\" w:name=\"m\" w:id=\"2\" w:date=\"\\d{4}-\\d\\d-\\d\\dT[\\d:]+Z\"/>", repaired);
    }

    [Fact]
    public void Style_children_are_put_in_schema_order()
    {
        var styles = $"<w:styles {W}><w:style w:type=\"paragraph\" w:styleId=\"B\"><w:name w:val=\"B\"/><w:uiPriority w:val=\"99\"/>" +
            "<w:link w:val=\"C\"/><w:rsid w:val=\"1\"/><w:basedOn w:val=\"Normal\"/><w:pPr></w:pPr><w:rPr><w:sz w:val=\"16\"/></w:rPr></w:style>" +
            "<w:docDefaults><w:pPrDefault><w:pPr><w:spacing w:before=\"-1\" w:beforeAutospacing=\"1\" w:after=\"-1\"/></w:pPr></w:pPrDefault></w:docDefaults></w:styles>";

        var repaired = DocxRepair.Text("word/styles.xml", styles);

        Assert.Contains("<w:name w:val=\"B\"/><w:basedOn w:val=\"Normal\"/><w:link w:val=\"C\"/><w:uiPriority w:val=\"99\"/><w:rsid w:val=\"1\"/><w:pPr></w:pPr><w:rPr>", repaired, StringComparison.Ordinal);
        Assert.Contains("<w:spacing w:before=\"0\" w:beforeAutospacing=\"1\" w:after=\"0\"/>", repaired, StringComparison.Ordinal);
    }

    [Fact]
    public void Valid_parts_keep_every_byte()
    {
        var xml = Document("<w:p><w:r><w:t>Nada que reparar</w:t></w:r></w:p>");
        Assert.Same(xml, DocxRepair.Text("word/document.xml", xml));
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(xml)];
        Assert.Same(bytes, DocxRepair.Part("word/document.xml", bytes));
    }

    [Fact]
    public void Every_body_of_a_document_with_several_is_read_and_saved()
    {
        var package = Packages.WithDocumentXml(CorpusGenerator(), Document(
            "<w:p><w:r><w:t>uno</w:t></w:r></w:p></w:body><w:body><w:p><w:r><w:t>dos</w:t></w:r></w:p></w:body><w:body><w:p><w:r><w:t>tres</w:t></w:r></w:p>"));
        var document = Packages.Load(package);
        Assert.Equal("uno\ndos\ntres", document.PlainText);
        Assert.Equal(package, Packages.Save(document));

        var edited = document.ReplaceBlock(2, new Paragraph(null, [new TextRun("TRES")]));
        var bytes = Packages.Save(edited);

        Assert.Equal("uno\ndos\nTRES", Packages.Load(bytes).PlainText);
        Assert.Equal(1, Packages.DocumentXml(bytes).Split("<w:body>").Length - 1);
        Assert.Equal(0, Packages.SchemaErrors(bytes));
    }

    private static byte[] CorpusGenerator() => TeXSync.Fidelity.CorpusGenerator.Controls();

    private static string Document(string body) =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document {W} xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><w:body>{body}</w:body></w:document>";
}
