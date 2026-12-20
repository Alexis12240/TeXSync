using System.Text;
using TeXSync.Fidelity;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Rtf;
using TeXSync.Model;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Pegar el RTF del portapapeles: el de Word, el de WordPad y texto en otras páginas de códigos.</summary>
public sealed class RtfClipboardTests
{
    private static Clipping Read(string rtf) => RtfClipboard.Read(Encoding.Latin1.GetBytes(rtf))!;

    private const string WordHeader =
        @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\froman\fcharset0 Times New Roman;}{\f1\fswiss\fcharset0{\*\panose 020f0502020204030204}Calibri;}{\f2\fnil\fcharset2 Symbol;}}" +
        @"{\colortbl;\red0\green0\blue0;\red192\green0\blue0;\red221\green235\blue247;}" +
        @"{\stylesheet{\ql \f1\fs22 \snext0 Normal;}{\s1\ql \sb240\outlinelevel0 \b\f1\fs32 \sbasedon0 \snext0 heading 1;}{\*\cs10 \additive Default Paragraph Font;}}" +
        @"{\*\listtable{\list\listtemplateid1{\listlevel\levelnfc0\levelstartat1{\leveltext\'02\'00.;}{\levelnumbers\'01;}\fi-360\li720}{\listlevel\levelnfc4{\leveltext\'02\'01.;}{\levelnumbers\'01;}}\listid100}" +
        @"{\list\listtemplateid2{\listlevel\levelnfc23{\leveltext\'01\u-3913 ?;}{\levelnumbers;}\f2\fi-360\li720}\listid200}}" +
        @"{\*\listoverridetable{\listoverride\listid100\listoverridecount0\ls1}{\listoverride\listid200\listoverridecount0\ls2}}" +
        @"{\info{\title Documento}{\author Alguien}}";

    [Fact]
    public void Word_rtf_brings_headings_formatting_lists_and_special_characters()
    {
        var clipping = Read(WordHeader +
            @"\pard\plain \s1\ql \sb240\outlinelevel0 \b\f1\fs32 T\'edtulo del informe\par" +
            @"\pard\plain \ql \li360\sa120\f1\fs22 Texto con {\b negrita}, {\i cursiva}, {\ul subrayado}, {\cf2 rojo} y {\f0 otra fuente}: l\'92ap\u243\'f3strofo\line seguido{\*\bkmkstart marca}{\*\bkmkend marca}.\par" +
            @"{\listtext\pard\plain \f1 1.\tab}\pard\plain \fi-360\li720\ls1 \f1\fs22 Primero\par" +
            @"{\listtext\pard\plain \f1 a.\tab}\pard\plain \fi-360\li1440\ls1\ilvl1 \f1\fs22 Segundo\par" +
            @"{\listtext\pard\plain \f2 \'b7\tab}\pard\plain \fi-360\li720\ls2 \f1\fs22 Vi\'f1eta\par" +
            @"\pard\plain \qc \f1\fs22 {\field{\*\fldinst HYPERLINK ""https://ejemplo.org""}{\fldrslt Un v\'ednculo}}\par}");

        var paragraphs = clipping.Blocks.Cast<Paragraph>().ToList();
        Assert.Equal(["Título del informe", "Texto con negrita, cursiva, subrayado, rojo y otra fuente: l’apóstrofo\nseguido.", "Primero", "Segundo", "Viñeta", "Un vínculo"], paragraphs.Select(p => p.PlainText));
        Assert.Equal("Heading1", paragraphs[0].StyleId);
        Assert.True(clipping.Styles.Paragraphs.ContainsKey("Heading1"));

        var body = paragraphs[1];
        Assert.Equal((18d, 6d), (body.Format.LeftIndent!.Value, body.Format.SpaceAfter!.Value));
        Assert.Contains(body.Inlines, i => i is TextRun { Text: "negrita", Format: { Bold: true, Font: "Calibri", Size: 11 } });
        Assert.Contains(body.Inlines, i => i is TextRun { Text: "cursiva", Format.Italic: true });
        Assert.Contains(body.Inlines, i => i is TextRun { Text: "subrayado", Format.Underline: true });
        Assert.Contains(body.Inlines, i => i is TextRun { Text: "rojo", Format.Color: "C00000" });
        Assert.Contains(body.Inlines, i => i is TextRun { Text: "otra fuente", Format.Font: null });

        // Listas: la numerada con dos niveles y la de viñetas, cada una con su lista.
        var (first, second, bullet) = (paragraphs[2].List!.Value, paragraphs[3].List!.Value, paragraphs[4].List!.Value);
        Assert.Equal(first.List, second.List);
        Assert.Equal((0, 1), (first.Level, second.Level));
        Assert.True(clipping.Styles.Lists[first.List].IsNumbered(0));
        Assert.False(clipping.Styles.Lists[bullet.List].IsNumbered(0));
        Assert.Equal(ParagraphAlignment.Center, paragraphs[5].Alignment);
    }

    [Fact]
    public void Word_rtf_tables_keep_merged_cells_shading_and_borders()
    {
        const string Row1 =
            @"\trowd \trgaph108\trleft0\trbrdrt\brdrs\brdrw10 \clvmgf\clbrdrt\brdrs\clcbpat3 \cellx2000\clmgf\cellx4000\clmrg\cellx6000" +
            @"\pard\plain \intbl \f1\fs22 Combinada\cell Ancha\cell \cell \row";
        const string Row2 =
            @"\trowd \trgaph108\trleft0\clvmrg\clbrdrt\brdrs \cellx2000\cellx4000\clvertalc\cellx6000" +
            @"\pard\plain \intbl \f1\fs22 \cell B\par segunda l\'ednea\cell C\cell \row";
        var clipping = Read(WordHeader + Row1 + Row2 + @"\pard\plain \f1\fs22 Despu\'e9s\par}");

        var table = Assert.IsType<Table>(clipping.Blocks[0]);
        Assert.Equal(3, table.Grid.Length);
        Assert.Equal(100, table.Grid[0].Points, 3);
        Assert.Equal([2, 3], table.Rows.Select(r => r.Cells.Length));
        var (merged, wide) = (table.Rows[0].Cells[0], table.Rows[0].Cells[1]);
        Assert.Equal((VerticalMerge.Restart, "DDEBF7"), (merged.Merge, merged.Shading));
        Assert.Equal((2, "Ancha"), (wide.GridSpan, wide.PlainText));
        Assert.Equal(VerticalMerge.Continue, table.Rows[1].Cells[0].Merge);
        Assert.Equal("B\nsegunda línea", table.Rows[1].Cells[1].PlainText);
        Assert.Equal(CellAlignment.Center, table.Rows[1].Cells[2].VerticalAlignment);
        Assert.True(table.Borders.Top!.Value.IsVisible);
        Assert.Equal("Después", Assert.IsType<Paragraph>(clipping.Blocks[1]).PlainText);

        // Pegado en un documento nuevo, se guarda válido.
        var target = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");
        var (pasted, _) = target.Paste(target.Start()!.Value, clipping);
        Assert.Equal(0, SchemaErrors(Save(pasted)));
    }

    [Fact]
    public void Pictures_come_in_with_their_display_size_and_the_fallbacks_are_skipped()
    {
        var features = Load(CorpusGenerator.Features());
        var png = features.Resources.Find(features.Resources.Ids.First())!.Bytes.ToArray();
        var hex = Convert.ToHexString(png);
        var clipping = Read(WordHeader +
            @"\pard\plain \f1\fs22 Antes {\*\shppict{\pict{\*\picprop}\picscalex50\picscaley50\picw10\pich10\picwgoal2880\pichgoal1440\pngblip " + hex + @"}}" +
            @"{\nonshppict{\pict\picw10\pich10\picwgoal2880\pichgoal1440\wmetafile8 0100090000}} despu\'e9s\par}");

        var paragraph = Assert.IsType<Paragraph>(Assert.Single(clipping.Blocks));
        var image = Assert.Single(paragraph.Inlines.OfType<Image>());
        Assert.Equal((72d, 36d), (image.Width.Points, image.Height.Points));
        Assert.Equal(png, clipping.Resources.Find(image.ResourceId)!.Bytes.ToArray());
        Assert.Equal("Antes  después", string.Concat(paragraph.Inlines.OfType<TextRun>().Select(r => r.Text)));

        var target = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");
        var (pasted, _) = target.Paste(target.Start()!.Value, clipping);
        var saved = Save(pasted);
        Assert.Equal(0, SchemaErrors(saved));
        Assert.Single(Load(saved).Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());
    }

    [Fact]
    public void Wordpad_bullets_and_text_in_other_code_pages_are_read()
    {
        var clipping = Read(
            @"{\rtf1\ansi\ansicpg1252\deff0\nouicompat{\fonttbl{\f0\fnil\fcharset0 Calibri;}{\f1\fnil\fcharset2 Symbol;}{\f2\fnil\fcharset128 MS Gothic;}{\f3\fnil\fcharset204 Arial;}}" +
            @"{\*\generator Riched20 10.0.22621}\viewkind4\uc1" +
            @"\pard{\pntext\f1\'B7\tab}{\*\pn\pnlvlblt\pnf1\pnindent0{\pntxtb\'B7}}\fi-360\li720\f0\fs22 Uno\par" +
            @"{\pntext\f1\'B7\tab}Dos\par" +
            @"\pard\f2 \'82\'a0\'82\'a2 \f3\'cc\'e8\'f0 \f0\u8364?\u12354\'3f\par}");

        var paragraphs = clipping.Blocks.Cast<Paragraph>().ToList();
        Assert.Equal(["Uno", "Dos", "あい Мир €あ"], paragraphs.Select(p => p.PlainText));
        Assert.Equal(paragraphs[0].List, paragraphs[1].List);
        Assert.False(clipping.Styles.Lists[paragraphs[0].List!.Value.List].IsNumbered(0));
        Assert.Null(paragraphs[2].List);
    }

    [Fact]
    public void What_is_not_rtf_or_has_nothing_is_not_read()
    {
        Assert.Null(RtfClipboard.Read(Encoding.UTF8.GetBytes("<html>hola</html>")));
        Assert.Null(RtfClipboard.Read(Encoding.Latin1.GetBytes(@"{\rtf1\ansi{\fonttbl{\f0 Arial;}}}")));
    }
}
