namespace TeXSync.Formats.Latex;

/// <summary>Palabras que LaTeX escribe por su cuenta (con <c>babel</c>), en el idioma del documento.</summary>
internal sealed record LatexWords(
    string Contents, string Figures, string Tables, string Figure, string Table, string References, string Bibliography, string Abstract, string Proof,
    string Section, string Equation, string Theorem, string Page, string Item, string And, string In, string Index, string See, string Chapter = "Chapter", string Appendix = "Appendix")
{
    private static readonly LatexWords English = new(
        "Contents", "List of Figures", "List of Tables", "Figure", "Table", "References", "Bibliography", "Abstract", "Proof",
        "Section", "Equation", "Theorem", "page", "item", "and", "In", "Index", "see");

    private static readonly LatexWords Spanish = new(
        "Índice", "Índice de figuras", "Índice de cuadros", "Figura", "Cuadro", "Referencias", "Bibliografía", "Resumen", "Demostración",
        "Sección", "Ecuación", "Teorema", "página", "ítem", "y", "En", "Índice alfabético", "véase", "Capítulo", "Apéndice");

    public static LatexWords For(string? language) => language?.Split('-', '_')[0].ToLowerInvariant() switch
    {
        "es" => Spanish,
        "fr" => new("Table des matières", "Table des figures", "Liste des tableaux", "Figure", "Table", "Références", "Bibliographie", "Résumé", "Démonstration",
            "Section", "Équation", "Théorème", "page", "point", "et", "Dans", "Index", "voir", "Chapitre", "Annexe"),
        "de" => new("Inhaltsverzeichnis", "Abbildungsverzeichnis", "Tabellenverzeichnis", "Abbildung", "Tabelle", "Literatur", "Literaturverzeichnis", "Zusammenfassung", "Beweis",
            "Abschnitt", "Gleichung", "Satz", "Seite", "Punkt", "und", "In", "Index", "siehe", "Kapitel", "Anhang"),
        "it" => new("Indice", "Elenco delle figure", "Elenco delle tabelle", "Figura", "Tabella", "Riferimenti bibliografici", "Bibliografia", "Sommario", "Dimostrazione",
            "Sezione", "Equazione", "Teorema", "pagina", "punto", "e", "In", "Indice analitico", "vedi", "Capitolo", "Appendice"),
        "pt" => new("Conteúdo", "Lista de Figuras", "Lista de Tabelas", "Figura", "Tabela", "Referências", "Bibliografia", "Resumo", "Demonstração",
            "Seção", "Equação", "Teorema", "página", "item", "e", "Em", "Índice Remissivo", "ver", "Capítulo", "Apêndice"),
        "ca" => new("Índex", "Índex de figures", "Índex de taules", "Figura", "Taula", "Referències", "Bibliografia", "Resum", "Demostració",
            "Secció", "Equació", "Teorema", "pàgina", "ítem", "i", "En", "Índex alfabètic", "vegeu", "Capítol", "Apèndix"),
        "gl" => new("Índice", "Índice de figuras", "Índice de táboas", "Figura", "Táboa", "Referencias", "Bibliografía", "Resumo", "Demostración",
            "Sección", "Ecuación", "Teorema", "páxina", "ítem", "e", "En", "Índice alfabético", "véxase", "Capítulo", "Apéndice"),
        _ => English,
    };
}
