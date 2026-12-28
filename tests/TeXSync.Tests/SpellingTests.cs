using System.Diagnostics;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using TeXSync.Spelling;

namespace TeXSync.Tests;

/// <summary>Corrector ortográfico con los diccionarios Hunspell de LibreOffice y un lector propio de afijos.</summary>
public sealed class SpellingTests
{
    private static SpellChecker Spanish => SpellChecker.For("es-MX")!;

    private static SpellChecker English => SpellChecker.For("en-US")!;

    [Theory]
    [InlineData("casa")]
    [InlineData("casas")]
    [InlineData("Casa")]
    [InlineData("CASA")]
    [InlineData("adecuaciones")]
    [InlineData("cantábamos")]
    [InlineData("niñas")]
    [InlineData("español")]
    [InlineData("México")]
    [InlineData("dígaselo")]
    [InlineData("rapidísimo")]
    [InlineData("deshacer")]
    [InlineData("2026")]
    [InlineData("Paginación")]
    [InlineData("subsecciones")]
    [InlineData("renderizado")]
    public void Spanish_words_and_their_forms_are_correct(string word) => Assert.True(Spanish.Check(word), word);

    [Theory]
    [InlineData("cassa")]
    [InlineData("hize")]
    [InlineData("méxico")]
    [InlineData("haci")]
    [InlineData("cantábamoz")]
    public void Spanish_misspellings_are_caught(string word) => Assert.False(Spanish.Check(word), word);

    [Theory]
    [InlineData("house")]
    [InlineData("houses")]
    [InlineData("running")]
    [InlineData("unhappiness")]
    [InlineData("don't")]
    [InlineData("don’t")]
    [InlineData("London")]
    public void English_words_and_their_forms_are_correct(string word) => Assert.True(English.Check(word), word);

    [Theory]
    [InlineData("recieve")]
    [InlineData("teh")]
    [InlineData("london")]
    public void English_misspellings_are_caught(string word) => Assert.False(English.Check(word), word);

    [Theory]
    [InlineData("es-MX", "cassa", "casa")]
    [InlineData("es-MX", "aser", "hacer")]
    [InlineData("es-MX", "Mexico", "México")]
    [InlineData("es-MX", "corason", "corazón")]
    [InlineData("en-US", "recieve", "receive")]
    [InlineData("en-US", "teh", "the")]
    public void Suggestions_include_the_intended_word(string language, string word, string intended)
    {
        var suggestions = SpellChecker.For(language)!.Suggest(word);
        Assert.Contains(intended, suggestions);
    }

    [Fact]
    public void Words_skip_addresses_mail_and_paths_and_keep_apostrophes()
    {
        const string text = "Hola, don't ver www.ejemplo.com o a@b.com y C:\\ruta; fin.";
        var words = English.Words(text).Select(w => text.Substring(w.Start, w.Length)).ToList();
        Assert.Equal(["Hola", "don't", "ver", "o", "y", "fin"], words);
    }

    /// <summary>Lo que hace la app: las palabras que el diccionario del idioma no conoce.</summary>
    private static IEnumerable<(int Start, int Length)> Find(string text, string? language) =>
        SpellChecker.For(language ?? "es") is { } checker ? checker.Words(text).Where(w => !checker.Check(text.Substring(w.Start, w.Length))) : [];

    private static DocumentEditor Editor(string text)
    {
        Headless.Start();
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun(text, new RunFormat(Bold: true))])] };
        return new DocumentEditor(document) { FindMisspellings = Find };
    }

    [Fact]
    public void Misspelled_words_are_underlined_and_replaced_keeping_their_format()
    {
        var editor = Editor("Una cassa bonita.");
        Assert.Single(editor.MisspelledBoxes(0));

        // El clic derecho deja el cursor en la palabra.
        editor.MoveToDocumentEdge(end: false, extend: false);
        for (var i = 0; i < 6; i++)
        {
            editor.MoveHorizontal(1, extend: false);
        }

        var found = editor.MisspellingAtCaret()!.Value;
        Assert.Equal("cassa", found.Word);
        Assert.Equal("es-MX", found.Language);

        editor.ReplaceWord(found.From, found.To, "casa");
        Assert.Equal("Una casa bonita.", editor.Document.Blocks[0].PlainText);
        Assert.All(((Paragraph)editor.Document.Blocks[0]).Inlines.OfType<TextRun>(), r => Assert.True(r.Format.Bold));
        Assert.Empty(editor.MisspelledBoxes(0));

        editor.Undo();
        Assert.Equal("Una cassa bonita.", editor.Document.Blocks[0].PlainText);
    }

    [Theory]
    [InlineData("es-MX", "La portada lleva el nombre de la autora y una cassa bonita.", "es-MX")]
    [InlineData("en-US", "La portada lleva el nombre de la autora y una cassa bonita.", "es")]
    [InlineData("en-US", "Según García y Hernández (2020), los resultados del experimento mejoraron.", "es")]
    [InlineData("de-DE", "La portada lleva el nombre de la autora.", "es")]
    [InlineData("es-MX", "The results of the experiment were better than those of the previous year.", "en")]
    [InlineData("en-US", "The resutls of the experiment were better than expected.", "en-US")]
    [InlineData("de-DE", "Die Ergebnisse des Versuchs waren besser als die des vorigen Jahres.", null)]
    [InlineData("pt-BR", "A autora escreveu os resultados da pesquisa e não quis mudar nenhuma das conclusões.", null)]
    [InlineData("en-US", "Introducción", null)]
    public void The_language_is_the_one_the_text_is_written_in(string declared, string text, string? language) => Assert.Equal(language, SpellChecker.LanguageOf(text, declared));

    [Fact]
    public void Spanish_text_with_an_english_style_is_checked_in_spanish_also_in_its_headings()
    {
        Headless.Start();
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "en-US") with
        {
            Blocks = [new Paragraph(null, [new TextRun("Introducción")]), new Paragraph(null, [new TextRun("La portada lleva el nombre de la autora y una cassa bonita.")])],
        };
        var editor = new DocumentEditor(document) { LanguageOf = SpellChecker.LanguageOf, FindMisspellings = Find };
        Assert.Single(editor.MisspelledBoxes(0));

        // Cambiar un párrafo corto no lo devuelve al idioma del estilo, y las sugerencias salen en el del texto.
        editor.PlaceCaret(0, "Introducción");
        editor.Type(" jeneral ");
        Assert.Equal(2, editor.MisspelledBoxes(0).Count());
        editor.MoveHorizontal(-1, extend: false);
        Assert.Equal(("jeneral", "es"), editor.MisspellingAtCaret() is { } found ? (found.Word, found.Language) : default);
    }

    [Fact]
    public void Ignore_all_stops_marking_the_word_and_the_word_being_typed_is_not_marked()
    {
        var editor = Editor("Texto con TeXSync y cassa.");
        Assert.Equal(2, editor.MisspelledBoxes(0).Count());

        editor.IgnoreWord("TeXSync");
        Assert.Single(editor.MisspelledBoxes(0));

        // Mientras se escribe una palabra, con el cursor justo al final, no se marca.
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.Type(" escribiend");
        Assert.Single(editor.MisspelledBoxes(0));
        editor.Type(" ");
        Assert.Equal(2, editor.MisspelledBoxes(0).Count());
    }

    [Fact]
    public void Unknown_languages_have_no_checker_and_loading_is_quick()
    {
        Assert.Null(SpellChecker.For("de-DE"));
        Assert.Null(SpellChecker.For(null));

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 2000; i++)
        {
            Spanish.Check("palabra" + (char)('a' + (i % 26)));
        }

        Assert.True(watch.ElapsedMilliseconds < 3000, $"{watch.ElapsedMilliseconds} ms");

        watch.Restart();
        Assert.NotEmpty(Spanish.Suggest("electrodomesticoz"));
        Assert.True(watch.ElapsedMilliseconds < 1500, $"sugerencias en {watch.ElapsedMilliseconds} ms");
    }
}
