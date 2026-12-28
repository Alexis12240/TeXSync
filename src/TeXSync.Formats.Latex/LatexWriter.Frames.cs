using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Fondo y bordes de los párrafos: los de uno o varios seguidos, con el entorno <c>bordes</c>, que el documento define; la línea
/// bajo un título, con la <c>\titlerule</c> de titlesec. El lector entiende las dos cosas.
/// </summary>
internal sealed partial class LatexWriter
{
    /// <summary>Lo que Word deja entre el texto y un borde si el borde no lo dice: arriba o abajo, y a los lados.</summary>
    private const double UsualRoom = 1, UsualSideRoom = 4;

    /// <summary>Lo que los lados de un marco salen del texto, además de ese aire.</summary>
    private const double Overhang = 1.5;

    private const string FrameEnvironment = """
        % Párrafos con fondo y bordes, como los de Word: \begin{bordes}{lados}{izquierda}{ancho}{sube}{baja}, con lados
        % fondo={color}, arriba={grosor,aire,color}, derecha, abajo e izquierda. Lo que sube y baja el texto de su línea va en puntos.
        \ExplSyntaxOn
        \keys_define:nn { bordes } { fondo .tl_set:N = \l_bordes_fondo_tl, arriba .clist_set:N = \l_bordes_arriba_clist, abajo .clist_set:N = \l_bordes_abajo_clist,
          izquierda .clist_set:N = \l_bordes_izquierda_clist, derecha .clist_set:N = \l_bordes_derecha_clist }
        \dim_new:N \l_bordes_alto_dim \dim_new:N \l_bordes_arriba_dim \dim_new:N \l_bordes_abajo_dim \dim_new:N \g_bordes_ultima_dim
        \box_new:N \l_bordes_texto_box
        \cs_new:Npn \bordes_item:Nn #1#2 { \clist_item:Nn #1 {#2} }
        \cs_new_protected:Npn \bordes_regla:Nnn #1#2#3 { \clist_if_empty:NF #1 { \color[HTML]{ \bordes_item:Nn #1 {3} } \rule { \dim_eval:n {#2} } { \dim_eval:n {#3} } } }
        \NewDocumentEnvironment { bordes } { m m m m m }
          { \par \keys_set:nn { bordes } {#1} \setbox \l_bordes_texto_box \vtop \bgroup }
          { \par \dim_gset:Nn \g_bordes_ultima_dim { \prevdepth } \egroup
            \dim_set:Nn \l_bordes_arriba_dim { \clist_if_empty:NTF \l_bordes_arriba_clist { 0pt } { \bordes_item:Nn \l_bordes_arriba_clist {1} + \bordes_item:Nn \l_bordes_arriba_clist {2} } }
            \dim_set:Nn \l_bordes_abajo_dim { \clist_if_empty:NTF \l_bordes_abajo_clist { 0pt } { \bordes_item:Nn \l_bordes_abajo_clist {1} + \bordes_item:Nn \l_bordes_abajo_clist {2} } }
            \dim_set:Nn \l_bordes_alto_dim { \box_dp:N \l_bordes_texto_box - \g_bordes_ultima_dim + #5 + \l_bordes_abajo_dim }
            \vskip \dim_eval:n { \parskip + \l_bordes_arriba_dim } \scan_stop:
            \skip_set:Nn \baselineskip { #4 + #5 }
            \hbox { \smash { \hbox_overlap_right:n { \kern #2 \scan_stop:
                \tl_if_empty:NF \l_bordes_fondo_tl { \hbox_overlap_right:n { \color[HTML]{ \l_bordes_fondo_tl } \vrule width #3 height \dim_eval:n { #4 + \l_bordes_arriba_dim } depth \l_bordes_alto_dim } }
                \clist_if_empty:NF \l_bordes_izquierda_clist { \hbox_overlap_right:n { \color[HTML]{ \bordes_item:Nn \l_bordes_izquierda_clist {3} } \kern -\bordes_item:Nn \l_bordes_izquierda_clist {1} \vrule width \bordes_item:Nn \l_bordes_izquierda_clist {1} height \dim_eval:n { #4 + \l_bordes_arriba_dim } depth \l_bordes_alto_dim } }
                \clist_if_empty:NF \l_bordes_derecha_clist { \hbox_overlap_right:n { \color[HTML]{ \bordes_item:Nn \l_bordes_derecha_clist {3} } \kern #3 \vrule width \bordes_item:Nn \l_bordes_derecha_clist {1} height \dim_eval:n { #4 + \l_bordes_arriba_dim } depth \l_bordes_alto_dim } }
                \clist_if_empty:NF \l_bordes_arriba_clist { \hbox_overlap_right:n { \color[HTML]{ \bordes_item:Nn \l_bordes_arriba_clist {3} } \vrule width #3 height \dim_eval:n { #4 + \l_bordes_arriba_dim } depth \dim_eval:n { \bordes_item:Nn \l_bordes_arriba_clist {1} - #4 - \l_bordes_arriba_dim } } }
                \clist_if_empty:NF \l_bordes_abajo_clist { \hbox_overlap_right:n { \color[HTML]{ \bordes_item:Nn \l_bordes_abajo_clist {3} } \vrule width #3 height \dim_eval:n { \bordes_item:Nn \l_bordes_abajo_clist {1} - \l_bordes_alto_dim } depth \l_bordes_alto_dim } } } }
              \box_use_drop:N \l_bordes_texto_box }
            \prevdepth \g_bordes_ultima_dim \nobreak \vskip \l_bordes_abajo_dim }
        \ExplSyntaxOff
        """;

    private static bool IsFramed(ParagraphStyle style) =>
        style.Shading is not null || style.Borders.Top is { IsVisible: true } || style.Borders.Bottom is { IsVisible: true }
        || style.Borders.Left is { IsVisible: true } || style.Borders.Right is { IsVisible: true };

    private void Warn(ParagraphStyle style)
    {
        if (IsFramed(style))
        {
            Warn("sombreado o bordes de párrafo: en LaTeX el párrafo va sin ellos");
        }
    }

    /// <summary>¿Van los dos en el mismo marco? Los que tienen los mismos bordes y sangrías, y no son títulos ni elementos de lista.</summary>
    private bool SharesFrame(IReadOnlyList<Block> blocks, int first, int second) =>
        first >= 0 && second < blocks.Count && blocks[first] is Paragraph one && blocks[second] is Paragraph other && IsPlainText(one) && IsPlainText(other)
        && _styles.Resolve(one) is var a && _styles.Resolve(other) is var b && IsFramed(a) && a.Borders == b.Borders && a.Shading == b.Shading
        && a.LeftIndent == b.LeftIndent && a.RightIndent == b.RightIndent && one.Section is null && !(other.Format.PageBreakBefore ?? b.PageBreakBefore);

    private bool IsPlainText(Paragraph paragraph) => HeadingOf(paragraph) is null && ItemOf(paragraph) is null && paragraph.PlainText.Trim().Length > 0;

    private string OpenFrame(IReadOnlyList<Block> blocks, int at)
    {
        var paragraph = (Paragraph)blocks[at];
        var style = Uniform(paragraph);
        if (!IsFramed(style) || SharesFrame(blocks, at - 1, at))
        {
            return string.Empty;
        }

        Use("xcolor");
        Define(FrameEnvironment);
        var sides = new List<string>();
        if (style.Shading is { } fill && IsColor(fill))
        {
            sides.Add("fondo=" + fill.ToUpperInvariant());
        }

        double Side(string name, Border? border, double usual)
        {
            if (border is not { IsVisible: true } line)
            {
                return 0;
            }

            var color = line.Color is { } own && IsColor(own) ? own.ToUpperInvariant() : "000000";
            sides.Add(Invariant($"{name}={{{Number(line.Thickness)}bp,{Number(line.Space ?? usual)}bp,{color}}}"));
            return line.Space ?? usual;
        }

        Side("arriba", style.Borders.Top, UsualRoom);
        var right = style.RightIndent - Overhang - Side("derecha", style.Borders.Right, UsualSideRoom);
        Side("abajo", style.Borders.Bottom, UsualRoom);
        var left = style.TextLeft - Overhang - Side("izquierda", style.Borders.Left, UsualSideRoom);
        return Invariant($"\\begin{{bordes}}{{{string.Join(',', sides)}}}{{{Number(left)}bp}}{{{Number(_textWidth - left - right)}bp}}{{{Number(AscentOf(style))}bp}}{{{Number(LinePitch(style) - AscentOf(style))}bp}}\n");
    }

    private string CloseFrame(IReadOnlyList<Block> blocks, int at) =>
        IsFramed(_styles.Resolve((Paragraph)blocks[at])) && !SharesFrame(blocks, at, at + 1) ? "\\end{bordes}\n\n" : string.Empty;

    /// <summary>La línea bajo los títulos de un estilo, para el final de <c>\titleformat</c>, y lo que ya baja de ellos sin contarla.</summary>
    private static (string Line, double Room) HeadingRule(ParagraphStyle style)
    {
        if (style.Borders.Bottom is not { IsVisible: true } line)
        {
            return (string.Empty, 0);
        }

        // titlesec acaba el título con un puntal que baja tres décimas del renglón.
        var below = LinePitch(style) - AscentOf(style);
        var color = line.Color is { } own && IsColor(own) && own != "000000" ? "\\color[HTML]{" + own.ToUpperInvariant() + "}" : string.Empty;
        return (Invariant($"[{{\\vspace{{{Number(below + (line.Space ?? UsualRoom) - (0.3 * LinePitch(style)))}bp}}{color}\\titlerule[{Number(line.Thickness)}bp]\\prevdepth=0pt}}]"), below);
    }

    /// <summary>Lo que va entre el número de un título y su texto: el punto y la separación de su lista.</summary>
    private string HeadingMark(int depth)
    {
        var definition = _document.Blocks.OfType<Paragraph>().Where(p => HeadingOf(p) == depth + 1).Select(p => _styles.ListOf(p)).OfType<ListItem>().Select(i => _styles.Lists.GetValueOrDefault(i.List)).FirstOrDefault();
        if (definition?.Level(depth) is not { } level)
        {
            return "}{0.6em}{}";
        }

        var text = level.Text.TrimEnd(' ');
        var mark = text.EndsWith('.') ? "." : string.Empty;
        return mark + "}{" + (level.Suffix switch { ListSuffix.Space => Number(0.25 * (1 + level.Text.Length - text.Length)), ListSuffix.Nothing => "0", _ => "0.6" }) + "em}{}";
    }
}
