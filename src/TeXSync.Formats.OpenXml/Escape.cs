using System.Text;

namespace TeXSync.Formats.OpenXml;

internal static class Escape
{
    public static string Text(string value) => Replace(value, quotes: false);

    public static string Attribute(string value) => Replace(value, quotes: true);

    private static string Replace(string value, bool quotes)
    {
        if (value.AsSpan().IndexOfAny("&<>\"") < 0)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length + 16);
        foreach (var c in value)
        {
            builder.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' when quotes => "&quot;",
                _ => c.ToString(),
            });
        }

        return builder.ToString();
    }
}
