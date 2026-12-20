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
    public void Nested_tables_stay_nested_inside_their_cell()
    {
        // Como lo escribe Word: la tabla de dentro (\itap2) con sus filas en \nesttableprops y su copia para lectores
        // antiguos en \nonesttables, que no se lee.
        var clipping = Read(WordHeader +
            @"\trowd\trbrdrt\brdrs \cellx3000\cellx6000" +
            @"\pard\intbl\itap1 Fuera\par" +
            @"\pard\intbl\itap2 x1\nestcell x2\nestcell{\*\nesttableprops\trowd \cellx1000\cellx2000\nestrow}{\nonesttables\par}" +
            @"\pard\intbl\itap2 y1\nestcell y2\nestcell{\*\nesttableprops\trowd \cellx1000\cellx2000\nestrow}{\nonesttables\par}" +
            @"\pard\intbl\itap1 \cell Derecha\cell{\trowd\cellx3000\cellx6000\row}" +
            @"\pard\plain Fin\par}");

        var outer = Assert.IsType<Table>(clipping.Blocks[0]);
        var cell = Assert.Single(outer.Rows).Cells[0];
        Assert.Equal("Fuera", cell.Blocks[0].PlainText);
        var inner = Assert.IsType<Table>(cell.Blocks[1]);
        Assert.Equal("x1\tx2\ny1\ty2", inner.PlainText);
        Assert.IsType<Paragraph>(cell.Blocks[^1]);
        Assert.Equal("Derecha", outer.Rows[0].Cells[1].PlainText);
        Assert.Equal("Fin", clipping.Blocks[1].PlainText);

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
    public void Copying_writes_rtf_that_brings_back_headings_lists_tables_and_pictures()
    {
        var features = Load(CorpusGenerator.Features());
        var lists = Load(CorpusGenerator.Lists());
        var all = features.Copy(new TextPosition(BlockPath.Top(0), 0), new TextPosition(BlockPath.Top(features.Blocks.Length - 1), int.MaxValue));
        var items = lists.Copy(new TextPosition(BlockPath.Top(0), 0), new TextPosition(BlockPath.Top(lists.Blocks.Length - 1), int.MaxValue));

        // Una tabla anidada en una celda, para la vuelta completa.
        var inner = new Table(null, [Length.FromInches(1), Length.FromInches(1)], default, [new TableRow([new TableCell([new Paragraph(null, [new TextRun("i1")])]), new TableCell([new Paragraph(null, [new TextRun("i2")])])])]);
        var outer = new Table(null, [Length.FromInches(3)], new BorderSet(new Border(BorderStyle.Solid)), [new TableRow([new TableCell([new Paragraph(null, [new TextRun("fuera")]), inner, new Paragraph(null, [])])])]);

        foreach (var clipping in new[] { all, items, all with { Blocks = [outer] } })
        {
            var rtf = RtfClipboard.Write(clipping);
            Assert.All(rtf, c => Assert.True(c < 128));
            var back = RtfClipboard.Read(Encoding.ASCII.GetBytes(rtf))!;
            // Las ecuaciones van como $LaTeX$, que en el modelo no son texto.
            Assert.Equal(Normalize(clipping.PlainText), Normalize(System.Text.RegularExpressions.Regex.Replace(back.PlainText, @" ?\$[^$]*\$", string.Empty)));
            Assert.Equal(Count<Table>(clipping.Blocks), Count<Table>(back.Blocks));
            Assert.Equal(
                Paragraphs(clipping.Blocks).Count(p => clipping.Styles.ListOf(p) is not null),
                Paragraphs(back.Blocks).Count(p => back.Styles.ListOf(p) is not null));
            Assert.Equal(
                Paragraphs(clipping.Blocks).Select(p => clipping.Styles.Resolve(p).HeadingLevel).Where(h => h is not null),
                Paragraphs(back.Blocks).Select(p => back.Styles.Resolve(p).HeadingLevel).Where(h => h is not null));
        }

        var pictures = RtfClipboard.Read(Encoding.ASCII.GetBytes(RtfClipboard.Write(all)))!;
        Assert.Equal(
            Paragraphs(all.Blocks).SelectMany(p => p.Inlines).OfType<Image>().Count(i => all.Resources.Find(i.ResourceId)?.ContentType is "image/png" or "image/jpeg"),
            Paragraphs(pictures.Blocks).SelectMany(p => p.Inlines).OfType<Image>().Count());
        var nested = Assert.IsType<Table>(Assert.IsType<Table>(Assert.Single(RtfClipboard.Read(Encoding.ASCII.GetBytes(RtfClipboard.Write(all with { Blocks = [outer] })))!.Blocks)).Rows[0].Cells[0].Blocks[1]);
        Assert.Equal("i1\ti2", nested.PlainText);
    }

    private static string Normalize(string text) =>
        string.Join('\n', text.Replace("\t", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));

    private static IEnumerable<Paragraph> Paragraphs(IEnumerable<Block> blocks) => blocks.SelectMany(b => b switch
    {
        Paragraph p => [p],
        Table t => Paragraphs(t.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks)),
        _ => [],
    });

    private static int Count<T>(IEnumerable<Block> blocks) => blocks.OfType<T>().Count();

    /// <summary>Una forma con sus propiedades, como la escribe Word.</summary>
    private static string Sp(string name, string value) => @"{\sp{\sn " + name + @"}{\sv " + value + "}}";

    private static Shape[] Shapes(IEnumerable<Block> blocks) =>
        [.. Paragraphs(blocks).SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>()];

    private const string Pixel = "89504E470D0A1A0A0000000D4948445200000001000000010802000000907753DE0000000C4944415408D763F8CFC0000003010100C9FE92EF0000000049454E44AE426082";

    [Fact]
    public void Shapes_groups_and_floating_pictures_come_in_and_are_saved_to_word()
    {
        var clipping = Read(WordHeader +
            @"\pard\plain \qr\f1\fs22 Antes {\shp{\*\shpinst\shpleft1440\shptop720\shpright4320\shpbottom2160\shpfhdr0\shpbxpage\shpbxignore\shpbypara\shpwr2\shpz0\shplid1026" +
            Sp("shapeType", "202") + Sp("fillColor", "65535") + Sp("lineColor", "255") + Sp("lineWidth", "25400") + Sp("anchorText", "1") +
            @"{\shptxt \pard\plain \ql\f1\fs22 Dentro {\b uno}\par \trowd\cellx1000\pard\intbl celda\cell\row\pard dos\par}}{\shprslt{\*\do\dobxcolumn}Dentro repetido\par}} después\par" +
            @"\pard\plain {\shpgrp{\*\shpinst\shpleft0\shptop0\shpright2880\shpbottom1440\shpwr3" + Sp("groupLeft", "1000") + Sp("groupTop", "0") + Sp("groupRight", "2000") + Sp("groupBottom", "500") +
            @"{\shp{\*\shpinst" + Sp("relLeft", "1000") + Sp("relTop", "0") + Sp("relRight", "1500") + Sp("relBottom", "500") + Sp("shapeType", "3") + Sp("fFilled", "0") + @"{\shptxt \pard\plain en grupo\par}}}" +
            @"{\shp{\*\shpinst" + Sp("relLeft", "1500") + Sp("relTop", "250") + Sp("relRight", "2000") + Sp("relBottom", "500") + Sp("shapeType", "20") + Sp("lineEndArrowhead", "1") + @"}}}{\shprslt nada}}\par" +
            @"\pard\plain {\shp{\*\shpinst\shpleft0\shptop0\shpright1440\shpbottom1440\shpwr1" + Sp("shapeType", "75") + Sp("pib", @"{\pict\pngblip\picwgoal100\pichgoal100 " + Pixel + "}") + Sp("posh", "2") + @"}}Fin\par}");

        Assert.Equal(["Antes  después", "", "Fin"], clipping.Blocks.Select(b => Assert.IsType<Paragraph>(b)).Select(p => string.Concat(p.Inlines.OfType<TextRun>().Select(r => r.Text))));
        Assert.Equal(ParagraphAlignment.Right, ((Paragraph)clipping.Blocks[0]).Alignment);

        var shapes = Shapes(clipping.Blocks);
        Assert.Equal(2, shapes.Length);
        var box = shapes[0];
        Assert.Equal((144d, 72d), (box.Width.Points, box.Height.Points));
        Assert.Equal(("FFFF00", "FF0000", 2d, ShapeTextAnchor.Center), (box.Fill, box.Line, box.LineWidth, box.TextAnchor));
        Assert.Equal((AnchorFrame.Page, AnchorFrame.Paragraph, TextWrap.Square), (box.Floating!.HorizontalFrame, box.Floating.VerticalFrame, box.Floating.Wrap));
        Assert.Equal((72d, 36d), (box.Floating.OffsetX!.Value.Points, box.Floating.OffsetY!.Value.Points));
        Assert.Equal("Dentro uno", box.Blocks[0].PlainText);
        Assert.IsType<Table>(box.Blocks[1]);
        Assert.Equal("dos", box.Blocks[2].PlainText);

        // El grupo, con sus coordenadas llevadas a su tamaño.
        var group = shapes[1];
        Assert.Equal((2, ShapeGeometry.Ellipse, ShapeGeometry.Line), (group.Children.Length, group.Children[0].Geometry, group.Children[1].Geometry));
        Assert.Null(group.Children[0].Fill);
        Assert.Equal((72d, 36d, 72d, 36d), (group.Children[1].X.Points, group.Children[1].Y.Points, group.Children[1].Width.Points, group.Children[1].Height.Points));
        Assert.True(group.Children[1].TailArrow);

        var picture = Assert.Single(Paragraphs(clipping.Blocks).SelectMany(p => p.Inlines).OfType<Image>());
        Assert.Equal((72d, PositionAlignment.Center, TextWrap.TopAndBottom), (picture.Width.Points, picture.Floating!.AlignX, picture.Floating.Wrap));

        // En un .docx nuevo: válido y con las formas enteras al volver a abrirlo.
        var target = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");
        var package = Save(target.Paste(target.Start()!.Value, clipping).Document);
        Assert.Equal(0, SchemaErrors(package));
        AssertSame(shapes, Shapes(Load(package).Blocks));

        // Y copiadas de vuelta como RTF.
        AssertSame(shapes, Shapes(Read(RtfClipboard.Write(clipping)).Blocks));

        static void AssertSame(Shape[] expected, Shape[] actual)
        {
            static object Look(Shape s) => (s.Geometry, s.Fill, s.Line, s.LineWidth, s.TailArrow, s.TextAnchor, s.Width, s.Height, s.X, s.Y, string.Join('|', s.Blocks.Select(b => b.PlainText)));
            Assert.Equal(expected.Select(s => s.Children.Length), actual.Select(s => s.Children.Length));
            Assert.Equal(expected.SelectMany(s => s.Leaves()).Select(Look), actual.SelectMany(s => s.Leaves()).Select(Look));
            Assert.Equal(expected.Select(s => s.Floating! with { Order = 0 }), actual.Select(s => s.Floating! with { Order = 0 }));
        }
    }

    [Fact]
    public void Windows_metafiles_come_in_are_saved_and_drawn()
    {
        // Un WMF mínimo: ventana de 100 x 100 y un rectángulo con el pincel negro.
        var records = new List<short>();
        void Record(short function, params short[] values)
        {
            records.AddRange([(short)(3 + values.Length), 0, function, .. values]);
        }

        Record(0x020B, 0, 0);
        Record(0x020C, 100, 100);
        Record(0x02FC, 0, 0, 0, 0);
        Record(0x012D, 0);
        Record(0x041B, 100, 100, 0, 0);
        Record(0);
        var wmf = new short[] { 1, 9, 0x300, (short)(9 + records.Count), 0, 1, 8, 0, 0 }.Concat(records).SelectMany(BitConverter.GetBytes).ToArray();

        var clipping = Read(@"{\rtf1\ansi \pard {\pict\wmetafile8\picw2540\pich2540\picwgoal1440\pichgoal1440 " + Convert.ToHexString(wmf) + @"}\par}");
        var image = Assert.IsType<Image>(Assert.Single(((Paragraph)Assert.Single(clipping.Blocks)).Inlines));
        Assert.Equal((72d, 72d), (image.Width.Points, image.Height.Points));
        var resource = clipping.Resources.Find(image.ResourceId)!;
        Assert.Equal("image/x-wmf", resource.ContentType);

        var target = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");
        var package = Save(target.Paste(target.Start()!.Value, clipping).Document);
        Assert.Equal(0, SchemaErrors(package));
        var saved = Load(package);
        Assert.Equal(resource.Bytes.ToArray(), saved.Resources.Find(Assert.Single(Paragraphs(saved.Blocks).SelectMany(p => p.Inlines).OfType<Image>()).ResourceId)!.Bytes.ToArray());

        // De vuelta a RTF, sin la cabecera que se añadió.
        Assert.Contains(Convert.ToHexString(wmf) + "}", RtfClipboard.Write(clipping), StringComparison.Ordinal);

        if (OperatingSystem.IsWindows())
        {
            Headless.Run(() =>
            {
                using var bitmap = Assert.IsType<Avalonia.Media.Imaging.Bitmap>(TeXSync.Rendering.GdiPicture.Draw(resource.Bytes.ToArray()));
                var pixel = new byte[4];
                CopyCenter(bitmap, pixel);
                Assert.Equal([0, 0, 0, 255], pixel);
            });
        }

        static void CopyCenter(Avalonia.Media.Imaging.Bitmap bitmap, byte[] pixel)
        {
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixel, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                bitmap.CopyPixels(new Avalonia.PixelRect(bitmap.PixelSize.Width / 2, bitmap.PixelSize.Height / 2, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
            }
            finally
            {
                handle.Free();
            }
        }
    }

    [Fact]
    public void What_is_not_rtf_or_has_nothing_is_not_read()
    {
        Assert.Null(RtfClipboard.Read(Encoding.UTF8.GetBytes("<html>hola</html>")));
        Assert.Null(RtfClipboard.Read(Encoding.Latin1.GetBytes(@"{\rtf1\ansi{\fonttbl{\f0 Arial;}}}")));
    }
}
