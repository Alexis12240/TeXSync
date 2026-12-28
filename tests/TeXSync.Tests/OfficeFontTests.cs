using System.Text.RegularExpressions;
using Avalonia.Media;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Las letras que Office tiene para sí y no instala en el sistema.</summary>
public sealed partial class OfficeFontTests
{
    public OfficeFontTests() => Headless.Start();

    [Fact]
    public void An_Office_font_is_found_the_first_time_and_from_several_threads()
    {
        // Una que ninguna otra prueba usa.
        if (OfficeFonts.Families.FirstOrDefault(f => f is "Walbaum Display" or "Raleway" or "Roboto Mono") is not { } family)
        {
            Assert.Skip("Office no ha descargado ninguna de estas letras en este equipo.");
            return;
        }

        var found = new string[8];
        Parallel.For(0, found.Length, i => found[i] = new Typeface(OfficeFonts.Family(family, "Calibri")).GlyphTypeface.FamilyName);

        Assert.All(found, name => Assert.Equal(family, name));
    }

    /// <summary>Office descarga cada variante aparte: de Montserrat puede tener solo la mediana, con otro nombre de familia dentro.</summary>
    [Theory]
    [InlineData("Montserrat")]
    [InlineData("Oswald")]
    public void A_family_with_a_single_variant_is_shown_with_it(string family)
    {
        if (!OfficeFonts.Families.Contains(family, StringComparer.OrdinalIgnoreCase))
        {
            Assert.Skip("Office no ha descargado esta letra en este equipo.");
        }

        Assert.StartsWith(family, new Typeface(OfficeFonts.Family(family, "Calibri")).GlyphTypeface.FamilyName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Los archivos de Aptos Display también dan nombre a Aptos, y Aptos Narrow solo tiene variantes estrechas: cada una se ve con
    /// sus letras, se pida antes la que se pida.
    /// </summary>
    [Fact]
    public void Sister_families_keep_their_own_letters_in_any_order()
    {
        string[] sisters = ["Aptos Display", "Aptos Narrow", "Aptos"];
        if (sisters.Except(OfficeFonts.Families).Any())
        {
            Assert.Skip("Office no ha descargado estas letras en este equipo.");
        }

        foreach (var weight in new[] { FontWeight.Normal, FontWeight.Bold })
        {
            Assert.Equal(sisters, sisters.Select(f => new Typeface(OfficeFonts.Family(f, "Calibri"), FontStyle.Normal, weight).GlyphTypeface.FamilyName));
        }

        Assert.DoesNotContain(FontManager.Current.SystemFonts, f => f.Name == "Aptos Narrow");
    }

    /// <summary>Windows agrupa Arial Black con Arial; Word la pide como familia.</summary>
    [Theory]
    [InlineData("Arial Black", "ariblk.ttf")]
    [InlineData("Segoe UI Semibold", "seguisb.ttf")]
    public void A_family_that_the_system_groups_with_another_is_found_by_its_name(string family, string file)
    {
        if (!File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file)))
        {
            Assert.Skip("Este equipo no tiene la letra.");
        }

        Assert.Equal(family, new Typeface(OfficeFonts.Family(family, "Calibri")).GlyphTypeface.FamilyName);
    }

    /// <summary>La letra de LaTeX va dentro de TeXSync: se encuentra en cualquier equipo, también su negrita y su cursiva.</summary>
    [Fact]
    public void Latin_Modern_is_always_there_in_its_four_faces()
    {
        foreach (var family in OfficeFonts.Families.Where(f => f.StartsWith("LM ", StringComparison.Ordinal)))
        {
            foreach (var (style, weight) in new[] { (FontStyle.Normal, FontWeight.Normal), (FontStyle.Normal, FontWeight.Bold), (FontStyle.Italic, FontWeight.Normal), (FontStyle.Italic, FontWeight.Bold) })
            {
                Assert.Equal(family, new Typeface(OfficeFonts.Family(family, "Calibri"), style, weight).GlyphTypeface.FamilyName);
            }
        }
    }

    /// <summary>Una letra pedida sin cargarla se queda para siempre con la que la sustituyó: solo <see cref="OfficeFonts"/> las crea.</summary>
    [Fact]
    public void Fonts_are_only_created_where_they_are_loaded()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "TeXSync.Rendering")))
        {
            root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("src");
        }

        var creators = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && Creation.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName);

        Assert.Equal(["OfficeFonts.cs"], creators);
    }

    [GeneratedRegex(@"new FontFamily\(|new Typeface\((""|font\.)")]
    private static partial Regex Creation { get; }

    /// <summary>
    /// Word cambia de letra en lo que sigue a un carácter que la suya no tiene: la que se incrusta trae los espacios de LaTeX,
    /// con su ancho y sin trazo, y no pierde nada de lo que tenía.
    /// </summary>
    [Fact]
    public void The_embedded_latex_font_has_every_space_the_reader_writes()
    {
        var latex = TeXSync.Formats.Latex.LatexFile.Load(System.Text.Encoding.UTF8.GetBytes("""
            \documentclass{article}
            \begin{document}
            Sube 12\,\% y baja 3\;m, \textbf{casi 4\,\%}\quad fin\enspace ya.
            \end{document}
            """));
        var embedded = LatinModern.Embed(latex);
        var fonts = embedded.Resources.Ids.Select(embedded.Resources.Find).Where(r => r!.ContentType == EmbeddedFont.ContentType).ToList();

        Assert.Equal(2, fonts.Count);
        var text = string.Concat(latex.Blocks.OfType<Paragraph>().Select(p => p.PlainText));
        Assert.Contains('\u202F', text);
        foreach (var font in fonts)
        {
            using var data = SkiaSharp.SKData.CreateCopy(font!.Bytes.ToArray());
            using var typeface = SkiaSharp.SKTypeface.FromData(data);
            using var large = new SkiaSharp.SKFont(typeface, 1000) { LinearMetrics = true, Subpixel = true, Hinting = SkiaSharp.SKFontHinting.None };
            Assert.All(text + "áéíóúñ«»–—“”", c => Assert.NotEqual(0, typeface.GetGlyph(c)));
            foreach (var (space, width) in new[] { ("\u202F", 167), ("\u2009", 167), ("\u2005", 250), ("\u2002", 500), ("\u2003", 1000) })
            {
                Assert.Equal(width, large.MeasureText(space), 0.5);
                Assert.True(large.GetGlyphPath(typeface.GetGlyph(space[0])) is null or { IsEmpty: true });
            }
        }
    }
}
