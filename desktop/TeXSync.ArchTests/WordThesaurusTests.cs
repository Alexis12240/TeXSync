// SPDX-License-Identifier: Apache-2.0
using System.Text;
using TeXSync.Core.Services;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class WordThesaurusTests
{
    [Fact]
    public void SpanishDictionaryPreservesAccentsAndDeduplicatesAcrossSenses()
    {
        var data = Encoding.Latin1.GetBytes("ISO8859-1\nrápido|2\n-|veloz|ágil\n-|Rápido|exprés|Veloz\nraro|1\n-|inusual\n");

        Assert.Equal(["veloz", "ágil", "exprés"], WordThesaurusService.Find(data, "RA\u0301PIDO"));
        Assert.Empty(WordThesaurusService.Find(data, "rapido"));
        Assert.NotNull(WordThesaurusService.ForLanguage("es-MX"));
        Assert.NotNull(WordThesaurusService.ForLanguage("en-US"));
        Assert.Null(WordThesaurusService.ForLanguage("fr-FR"));
    }

    [Fact]
    public void EnglishDictionaryExcludesExplicitAntonymsAndGenericTerms()
    {
        var data = Encoding.UTF8.GetBytes("UTF-8\nquick|1\n(adj)|rapid|fast (similar term)|slow (antonym)|speed (generic term)|haste (related term)\n");

        Assert.Equal(["rapid", "fast"], WordThesaurusService.Find(data, "quick"));
    }

    [Theory]
    [InlineData("Es 'rápido'.", 6, 0, 4, 6)]
    [InlineData("a  buen día ", 1, 11, 3, 8)]
    [InlineData("¡!", 1, 0, 1, 0)]
    public void ResolvesWordAtCaretOrTrimsTheSelection(string text, int start, int length, int expectedStart, int expectedLength)
    {
        Assert.Equal((expectedStart, expectedLength), WordThesaurusService.FindTerm(text, start, length));
    }
}
