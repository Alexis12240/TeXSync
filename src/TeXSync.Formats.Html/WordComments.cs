using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Html;

/// <summary>
/// Los comentarios del HTML de Word. El tramo comentado empieza en <c>&lt;a style='mso-comment-reference:AL_1;...'&gt;</c>, su marca
/// es <c>[AL1]</c> en <c>&lt;a class=msocomanchor&gt;</c> y todos los textos van al final, en <c>mso-element:comment-list</c>.
/// </summary>
internal static partial class WordComments
{
    /// <summary>
    /// Lee los comentarios, por su número, y dice dónde está la lista con sus textos, que no es parte de lo copiado; vacía si no hay.
    /// </summary>
    public static (Dictionary<string, Comment> Comments, Range List) Read(string html)
    {
        var comments = new Dictionary<string, Comment>(StringComparer.Ordinal);
        if (ListStart().Match(html) is not { Success: true } start)
        {
            return (comments, 0..0);
        }

        var list = start.Index..DivEnd(html, start.Index);
        foreach (Match item in Item().Matches(html[list]))
        {
            if (Number().Match(item.Value) is not { Success: true } number)
            {
                continue;
            }

            var author = Author().Match(item.Value) is { Success: true } span
                ? HtmlReader.Css(HtmlReader.Attributes(span.Value).GetValueOrDefault("style")).GetValueOrDefault("mso-comment-author")?.Trim('"')
                : null;
            comments[number.Groups[1].Value] = new Comment(number.Groups[1].Value, [.. new HtmlReader(item.Value).Read().Blocks.Select(b => new Paragraph(null, [new TextRun(b.PlainText.Trim())]))]) { Author = author };
        }

        // Quién, cuándo y a cuál responde lo dice la etiqueta que abre el tramo.
        foreach (Match tag in Reference().Matches(html))
        {
            var css = HtmlReader.Css(HtmlReader.Attributes(tag.Value).GetValueOrDefault("style"));
            if (NumberOf(css.GetValueOrDefault("mso-comment-reference")) is { } id && comments.GetValueOrDefault(id) is { } comment)
            {
                var name = css["mso-comment-reference"];
                comments[id] = comment with
                {
                    Initials = name[..name.LastIndexOf('_')],
                    Date = DateTime.TryParseExact(css.GetValueOrDefault("mso-comment-date"), "yyyyMMdd'T'HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                        ? ReviewDate.Write(new DateTimeOffset(date, TimeSpan.Zero)) : null,
                    ParentId = css.GetValueOrDefault("mso-comment-parent"),
                    Done = css.GetValueOrDefault("mso-comment-done") == "yes",
                };
            }
        }

        return (comments, list);
    }

    /// <summary>El número de una referencia: <c>AL_1</c> es la 1.</summary>
    public static string? NumberOf(string? reference) =>
        reference?.LastIndexOf('_') is >= 0 and var at ? reference[(at + 1)..].Trim() : null;

    /// <summary>Dónde acaba el <c>div</c> que empieza en <paramref name="start"/>, con los que lleva dentro.</summary>
    private static int DivEnd(string html, int start)
    {
        var depth = 0;
        foreach (Match div in Div().Matches(html[start..]))
        {
            depth += div.Value[1] == '/' ? -1 : 1;
            if (depth == 0)
            {
                return start + div.Index + div.Length;
            }
        }

        return html.Length;
    }

    [GeneratedRegex(@"<div\s[^>]*mso-element:\s*comment-list[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListStart();

    [GeneratedRegex(@"</?div\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Div();

    [GeneratedRegex(@"<div\s[^>]*mso-element:\s*comment(?!-).*?(?=<div\s[^>]*mso-element:\s*comment(?!-)|\z)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Item();

    [GeneratedRegex(@"_(?:msocom|com)_(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Number();

    [GeneratedRegex(@"<span\s[^>]*mso-comment-author:[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Author();

    [GeneratedRegex(@"<a\s[^>]*mso-comment-reference:[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Reference();
}
