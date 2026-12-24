using System.Text.RegularExpressions;
using Avalonia.Media;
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
}
