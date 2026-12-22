using System.Globalization;
using System.Text;

namespace TeXSync.Model;

/// <summary>
/// Fecha y hora como las inserta Word: los formatos del cuadro Fecha y hora y el campo <c>DATE \@ "..."</c>, que
/// Word pone al día al abrir el documento. Las imágenes de formato de Word (<c>d 'de' MMMM 'de' yyyy</c>) son casi
/// las de .NET; solo cambian AM/PM.
/// </summary>
public static class DateFormats
{
    /// <summary>Formatos que ofrece el cuadro, en el orden de Word en español.</summary>
    public static IReadOnlyList<string> Pictures { get; } =
    [
        "dd/MM/yyyy", "dddd, d 'de' MMMM 'de' yyyy", "d 'de' MMMM 'de' yyyy", "dd/MM/yy", "yyyy-MM-dd", "d-MMM-yy", "dd.MM.yyyy",
        "d MMM. yy", "d 'de' MMMM 'de' yyyy H:mm", "MMMM 'de' yyyy", "MMM-yy", "dd/MM/yyyy H:mm", "dd/MM/yyyy H:mm:ss", "H:mm", "H:mm:ss",
        "h:mm am/pm", "h:mm:ss am/pm", "HH:mm",
    ];

    /// <summary>Una fecha escrita con una imagen de formato de Word.</summary>
    public static string Format(DateTime value, string picture, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        var net = picture.Replace("am/pm", "tt", StringComparison.OrdinalIgnoreCase);
        var text = value.ToString(net, culture);

        // En español, «a. m.»; y Word escribe los meses y días con minúscula, como la cultura.
        return text.Replace("\u00A0", " ", StringComparison.Ordinal);
    }

    /// <summary>Código del campo de Word que se pone al día con la fecha de hoy.</summary>
    public static string Field(string picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        return new StringBuilder("DATE \\@ \"").Append(picture).Append("\" \\* MERGEFORMAT").ToString();
    }
}
