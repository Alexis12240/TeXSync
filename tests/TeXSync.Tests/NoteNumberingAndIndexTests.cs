using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Números de las notas, índices de ilustraciones y alfabético y títulos numerados, en Word, en la página y en LaTeX.</summary>
public sealed class NoteNumberingAndIndexTests
{
    public NoteNumberingAndIndexTests() => Headless.Start();

    private static Document New(params Block[] blocks) => DocxFile.New(PageSetup.Default, "es-MX") with { Blocks = [.. blocks] };

    private static Paragraph P(string text, params Inline[] more) => new(null, [new TextRun(text), .. more]);

    private static Document Read(string tex) => LatexFile.Load(System.Text.Encoding.UTF8.GetBytes(tex));

    private static byte[] WithPart(byte[] package, string name, Func<string, string> edit)
    {
        using var stream = new MemoryStream();
        stream.Write(package);
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.GetEntry(name)!;
            string xml;
            using (var reader = new StreamReader(entry.Open()))
            {
                xml = edit(reader.ReadToEnd());
            }

            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(xml);
        }

        return stream.ToArray();
    }

    private static Note Foot(string text) => new([new Paragraph("FootnoteText", [new TextRun(text)])]);

    private static Paragraph Break(Paragraph paragraph, SectionStart start = SectionStart.NextPage) => paragraph with { Section = new Section(PageSetup.Default, HeaderSet.Empty, start) };

    /// <summary>Las llamadas que se ven en cada página.</summary>
    private static string Calls(Document document) =>
        string.Join(" | ", PageLayout.Paginate(document).Select(p => string.Join(' ', p.Items.OfType<NoteCallPrimitive>().Select(c => c.Layout.TextLines.SelectMany(l => l.TextRuns).Select(r => r.Text.ToString()).First().Trim()))));

    /// <summary>Dos secciones: la primera con dos páginas; hay cinco notas al pie.</summary>
    private static Document Notes(NoteNumbering first, NoteNumbering second)
    {
        var document = New(
            P("Uno", Foot("a"), new TextRun(" y dos"), Foot("b"), new TextRun(".\f")),
            Break(P("Tres", Foot("c"))),
            P("Cuatro", Foot("d"), new TextRun(" y cinco"), Foot("e")));
        return document.SetNoteNumbering(atEnd: false, first, everywhere: false, section: 1).SetNoteNumbering(atEnd: false, second, everywhere: false);
    }

    /// <summary>Lo esperado es lo que pone Word al abrir estos documentos.</summary>
    public static TheoryData<NumberFormat, int, NoteRestart, NumberFormat, int, NoteRestart, string> Numberings => new()
    {
        { NumberFormat.Arabic, 1, NoteRestart.Continuous, NumberFormat.Arabic, 1, NoteRestart.Continuous, "1 2 | 3 | 4 5" },
        { NumberFormat.LowerRoman, 4, NoteRestart.Continuous, NumberFormat.LowerRoman, 1, NoteRestart.Continuous, "iv v | vi | iv v" },
        { NumberFormat.UpperLetter, 1, NoteRestart.Continuous, NumberFormat.Arabic, 1, NoteRestart.EachSection, "A B | C | 1 2" },
        { NumberFormat.Symbols, 1, NoteRestart.Continuous, NumberFormat.Symbols, 1, NoteRestart.Continuous, "* † | ‡ | § **" },
        { NumberFormat.Arabic, 1, NoteRestart.EachPage, NumberFormat.Arabic, 1, NoteRestart.EachPage, "1 2 | 1 | 1 2" },
        { NumberFormat.LowerLetter, 3, NoteRestart.EachPage, NumberFormat.LowerLetter, 1, NoteRestart.Continuous, "a b | a | d e" },
        { NumberFormat.Arabic, 7, NoteRestart.EachSection, NumberFormat.Arabic, 1, NoteRestart.Continuous, "7 8 | 9 | 4 5" },
        { NumberFormat.Arabic, 1, NoteRestart.Continuous, NumberFormat.Arabic, 10, NoteRestart.Continuous, "1 2 | 3 | 13 14" },
        { NumberFormat.Arabic, 3, NoteRestart.Continuous, NumberFormat.Arabic, 3, NoteRestart.Continuous, "3 4 | 5 | 6 7" },
    };

    [Theory]
    [MemberData(nameof(Numberings))]
    public void Note_numbers_follow_each_section_in_the_page_in_Word_and_in_Latex(NumberFormat format, int start, NoteRestart restart, NumberFormat then, int startThen, NoteRestart restartThen, string expected)
    {
        var document = Notes(new NoteNumbering(format, start, restart), new NoteNumbering(then, startThen, restartThen));
        Assert.Equal(expected, Calls(document));

        var package = Save(document);
        Assert.Empty(SchemaErrorList(package));
        Assert.Equal(expected, Calls(Load(package)));

        var tex = LatexFile.Export(document).Tex;
        Assert.Equal(expected, Calls(Read(tex)));
        Assert.Equal(expected, string.Join(" | ", PaginationTests.Compile(document).Select(p => Marks(p.Text))));
    }

    /// <summary>Las marcas que hay entre las palabras del texto de una página compilada, sin las que abren cada nota.</summary>
    private static string Marks(string text)
    {
        var marks = System.Text.RegularExpressions.Regex.Matches(text.ReplaceLineEndings(" "), @"(?:Uno|dos|Tres|Cuatro|cinco)\s*([^\s.]+)").Select(m => m.Groups[1].Value);
        return string.Join(' ', marks);
    }

    [Fact]
    public void The_numbering_of_the_settings_is_the_one_of_the_sections_that_do_not_say_other()
    {
        var package = Save(New(P("Uno", Foot("a"))));
        package = WithPart(package, "word/settings.xml", xml => xml.Replace("</w:settings>", string.Empty, StringComparison.Ordinal) is var open && open.IndexOf("<w:compat", StringComparison.Ordinal) is > 0 and var at
            ? open.Insert(at, "<w:footnotePr><w:numFmt w:val=\"upperRoman\"/><w:numStart w:val=\"7\"/></w:footnotePr>") + "</w:settings>"
            : open + "<w:footnotePr><w:numFmt w:val=\"upperRoman\"/><w:numStart w:val=\"7\"/></w:footnotePr></w:settings>");
        Assert.Equal("VII", Calls(Load(package)));
    }

    [Fact]
    public void Editing_the_numbers_of_a_Latex_file_changes_only_their_commands()
    {
        const string tex = "\\documentclass{article}\n\\begin{document}\nUno\\footnote{a} y   dos\\footnote{b}.\n\\end{document}\n";
        var document = Read(tex).SetNoteNumbering(atEnd: false, new NoteNumbering(NumberFormat.LowerRoman, 3), everywhere: true);
        var saved = LatexFile.Export(document).Tex;
        Assert.Contains("\\renewcommand{\\thefootnote}{\\roman{footnote}}\n\\setcounter{footnote}{2}", saved, StringComparison.Ordinal);
        Assert.Contains("Uno\\footnote{a} y   dos\\footnote{b}.", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("geometry", saved, StringComparison.Ordinal);
        Assert.Equal("iii iv", Calls(Read(saved)));
        Assert.Equal(new NoteNumbering(NumberFormat.LowerRoman, 3), Read(saved).PageOf(null).Footnotes);

        var back = LatexFile.Export(Read(saved).SetNoteNumbering(atEnd: false, NoteNumbering.Footnotes, everywhere: true)).Tex;
        Assert.DoesNotContain("thefootnote", back, StringComparison.Ordinal);
    }

    [Fact]
    public void The_dialogs_give_what_they_show() => Headless.Run(() =>
    {
        var notes = new NoteNumberDialog(new NoteNumbering(NumberFormat.Symbols, 1, NoteRestart.EachPage), new NoteNumbering(NumberFormat.UpperRoman, 4, NoteRestart.EachSection));
        Assert.Equal(new NoteNumberChoice(false, new NoteNumbering(NumberFormat.Symbols, 1, NoteRestart.EachPage), true), notes.Choice());
        notes.EndnotesButton.IsChecked = true;
        Assert.Equal(new NoteNumberChoice(true, new NoteNumbering(NumberFormat.UpperRoman, 4, NoteRestart.EachSection), true), notes.Choice());

        var entry = new IndexEntryDialog("pan ");
        entry.SubtermBox.Text = "centeno";
        Assert.Equal("pan:centeno", entry.Choice(everywhere: false)!.Entry.Term);
    });

    // ---------------------------------------------------------------- Índice de ilustraciones

    private static Paragraph Caption(string label, string text) =>
        new("Caption", [new TextRun(label + " "), new TextRun("1") { Field = $"SEQ {label} \\* ARABIC" }, new TextRun(". " + text)]);

    private static List<string> Entries(Document document, string name) =>
        [.. document.Blocks.OfType<Paragraph>().Where(p => FieldCode.Parse(p.Field)?.Name == name).Select(p => p.PlainText)];

    [Fact]
    public void The_list_of_figures_is_inserted_and_goes_to_Word_and_Latex()
    {
        var editor = new DocumentEditor(New(P("Texto."), Caption("Figura", "El horno"), P("Más.\f"), Caption("Tabla", "Precios"), Caption("Figura", "La masa")));
        Assert.Equal(["Figura", "Tabla"], editor.CaptionLabels);
        editor.InsertCaptionList("Figura", "Índice de figuras");
        var entries = Entries(editor.Whole, FieldCode.Contents);
        Assert.Equal(3, entries.Count);
        Assert.Equal("Índice de figuras", entries[0]);
        Assert.Contains("El horno", entries[1], StringComparison.Ordinal);
        Assert.EndsWith("\t1", entries[1], StringComparison.Ordinal);
        Assert.EndsWith("\t2", entries[2], StringComparison.Ordinal);

        var package = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(package));
        Assert.Equal(3, Entries(Load(package), FieldCode.Contents).Count);
        Assert.Contains("\\listoffigures", LatexFile.Export(editor.Whole).Tex, StringComparison.Ordinal);
    }

    [Fact]
    public void Built_in_styles_are_found_by_name_in_a_document_of_Word_in_Spanish()
    {
        var document = New(P("Texto."), Caption("Figura", "El horno"));
        var styles = document.Styles.Paragraphs;
        document = document with { Styles = document.Styles with { Paragraphs = styles.Remove("TableofFigures").Add("Tabladeilustraciones", styles["TableofFigures"] with { Id = "Tabladeilustraciones" }) } };
        var editor = new DocumentEditor(document);
        editor.InsertCaptionList("Figura", "Índice de figuras");
        Assert.Equal("Tabladeilustraciones", editor.Whole.Blocks.OfType<Paragraph>().Last(p => p.Field is not null).StyleId);
    }

    // ---------------------------------------------------------------- Índice alfabético

    private static Document Terms() => New(
        P("El pan", new IndexEntry("pan"), new TextRun(" y el árbol"), new IndexEntry("árbol") { BoldPage = true }, new TextRun(".\f")),
        P("Otra vez pan", new IndexEntry("pan"), new TextRun(" de centeno"), new IndexEntry("pan:centeno"), new TextRun(" y zumo"), new IndexEntry("zumo") { See = "Véase bebidas" }, new TextRun(".")),
        P("Final."));

    [Fact]
    public void The_index_lists_the_marked_terms_in_order_with_their_pages()
    {
        var editor = new DocumentEditor(Terms());
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.InsertIndex();
        string[] expected = ["Índice alfabético", "árbol, 1", "pan, 1, 2", "centeno, 2", "zumo. Véase bebidas"];
        Assert.Equal(expected, Entries(editor.Whole, FieldCode.Index));

        var package = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(package));
        var xml = DocumentXml(package);
        Assert.Contains("XE \"pan:centeno\"", xml, StringComparison.Ordinal);
        Assert.Contains("INDEX \\c \"1\"", xml, StringComparison.Ordinal);
        var loaded = Load(package);
        Assert.Equal(expected, Entries(loaded, FieldCode.Index));
        Assert.Equal(["pan", "árbol", "pan", "pan:centeno", "zumo"], loaded.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<IndexEntry>().Select(e => e.Term));

        // Al volver a actualizarlo, el campo sigue entero.
        var again = new DocumentEditor(loaded.MarkIndexEntry(new TextPosition(BlockPath.Top(2), 5), new IndexEntry("final")));
        again.UpdateContents();
        var updated = Save(again.Whole);
        Assert.Empty(SchemaErrorList(updated));
        Assert.Contains("final, 2", Entries(Load(updated), FieldCode.Index));
        var marks = DocumentXml(updated);
        Assert.Equal(System.Text.RegularExpressions.Regex.Count(marks, "fldCharType=\"begin\""), System.Text.RegularExpressions.Regex.Count(marks, "fldCharType=\"end\""));
    }

    [Fact]
    public void The_columns_that_Word_puts_around_an_index_are_kept()
    {
        var two = PageSetup.Default with { Columns = new TextColumns(2, TextColumns.DefaultSpacing) };
        const string field = "INDEX \\c \"2\"";
        var document = Terms();
        document = document with
        {
            Blocks =
            [
                .. document.Blocks,
                new Paragraph(null, []) { Field = field, Section = new Section(PageSetup.Default, HeaderSet.Empty) },
                new Paragraph("Index1", [new TextRun("viejo, 9")]) { Field = field, Section = new Section(two, HeaderSet.Empty, SectionStart.Continuous) },
                P("Después."),
            ],
            LastSectionStart = SectionStart.Continuous,
        };
        var editor = new DocumentEditor(document);
        editor.UpdateContents();
        Assert.Equal(["", "árbol, 1", "pan, 1, 2", "centeno, 2", "zumo. Véase bebidas"], Entries(editor.Whole, FieldCode.Index));
        Assert.Equal([1, 2, 1], editor.Whole.SectionHeaders().Select(s => editor.Whole.PageOf(s.Section).Columns?.Count ?? 1));
        var tex = LatexFile.Export(editor.Whole).Tex;
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(tex, @"\\printindex"));
        Assert.Matches(@"\\begin\{multicols\}\{2\}\s*\\printindex\s*\\end\{multicols\}", tex);
    }

    [Fact]
    public void Index_entries_go_to_Latex_and_back()
    {
        var editor = new DocumentEditor(Terms());
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.InsertIndex();
        var tex = LatexFile.Export(editor.Whole).Tex;
        Assert.Contains("pan\\index{pan}", tex, StringComparison.Ordinal);
        Assert.Contains("\\index{arbol@árbol|textbf}", tex, StringComparison.Ordinal);
        Assert.Contains("\\index{pan!centeno}", tex, StringComparison.Ordinal);
        Assert.Contains("\\index{zumo|see{bebidas}}", tex, StringComparison.Ordinal);
        Assert.Contains("\\printindex", tex, StringComparison.Ordinal);

        var read = new DocumentEditor(Read(tex));
        Assert.Equal(["Índice alfabético", "árbol, 1", "pan, 1, 2", "centeno, 2", "zumo. véase bebidas"], Entries(read.Whole, FieldCode.Index));
        Assert.Equal(2, PaginationTests.Compile(editor.Whole).Count);
    }

    [Fact]
    public void Special_characters_of_makeindex_are_quoted_and_a_leading_entry_belongs_to_its_paragraph()
    {
        var document = New(new Paragraph(null, [new IndexEntry("a!b@c|d"), new TextRun("Texto.")]));
        var tex = LatexFile.Export(document).Tex;
        var paragraph = Assert.IsType<Paragraph>(Read(tex).Blocks[0]);
        Assert.Equal("Texto.", paragraph.PlainText);
        Assert.Equal("a!b@c|d", Assert.Single(paragraph.Inlines.OfType<IndexEntry>()).Term);
    }

    [Fact]
    public void Marking_all_marks_the_first_time_of_each_paragraph()
    {
        var editor = new DocumentEditor(New(P("pan y pan"), P("nada"), P("más pan")));
        editor.MarkIndexEntry(new IndexEntry("pan"), "pan");
        editor.MarkIndexEntry(new IndexEntry("pan"), "pan");
        Assert.Equal([1, 0, 1], editor.Whole.Blocks.OfType<Paragraph>().Select(p => p.Inlines.Count(i => i is IndexEntry)));
        Assert.Equal("pan y pan", editor.Whole.Blocks[0].PlainText);
        editor.Undo();
        Assert.DoesNotContain(editor.Whole.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines), i => i is IndexEntry);
    }

    // ---------------------------------------------------------------- Títulos numerados

    /// <summary>Títulos con una lista multinivel enlazada a sus estilos (1, 1.1, 1.1.1), y uno sin número.</summary>
    private static Document Headings()
    {
        var document = New();
        const int list = 7;
        var levels = Enumerable.Range(0, 9).Select(level => new ListLevel(NumberFormat.Arabic, string.Join('.', Enumerable.Range(1, level + 1).Select(i => "%" + i)))
        {
            StyleId = level < 3 ? $"Heading{level + 1}" : null,
            LeftIndent = 0,
            FirstLineIndent = 0,
        });
        document = document with { Styles = document.Styles with { Lists = document.Styles.Lists.Add(list, new ListDefinition(list, [.. levels])) } };
        Paragraph H(int level, string text, bool numbered = true) => new($"Heading{level}", [new TextRun(text)]) { List = numbered ? new ListItem(list, level - 1) : null };
        return document with { Blocks = [H(1, "Pan"), H(2, "Masa"), H(3, "Reposo"), H(2, "Horno"), H(1, "Vino"), H(2, "Uva"), H(1, "Anexos", numbered: false), P("Fin.")] };
    }

    private static List<string> Numbered(Document document) =>
        [.. new ReferenceIndex(document, live: true).Headings.Select(h => $"{h.Number?.TrimEnd('.')} {h.Paragraph.PlainText}".Trim())];

    [Fact]
    public void Numbered_headings_keep_their_numbers_in_Word_and_in_Latex()
    {
        string[] expected = ["1 Pan", "1.1 Masa", "1.1.1 Reposo", "1.2 Horno", "2 Vino", "2.1 Uva", "Anexos"];
        var document = Headings();
        Assert.Equal(expected, Numbered(document));

        var package = Save(document);
        Assert.Empty(SchemaErrorList(package));
        Assert.Equal(expected, Numbered(Load(package)));

        var tex = LatexFile.Export(document).Tex;
        Assert.Contains("\\section{Pan}", tex, StringComparison.Ordinal);
        Assert.Contains("\\subsubsection{Reposo}", tex, StringComparison.Ordinal);
        Assert.Contains("\\section*{Anexos}", tex, StringComparison.Ordinal);
        Assert.Equal(expected[..^1], Numbered(Read(tex)).Where(h => h != "Anexos"));

        var text = System.Text.RegularExpressions.Regex.Replace(string.Concat(PaginationTests.Compile(document).Select(p => p.Text)), @"\s+", " ");
        Assert.All(expected, heading => Assert.Contains(heading, text, StringComparison.Ordinal));
        Assert.DoesNotContain("3 Anexos", text, StringComparison.Ordinal);
    }
}
