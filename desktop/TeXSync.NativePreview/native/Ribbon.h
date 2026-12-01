// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <span>

namespace ribbon {
enum Id : unsigned short {
    NoCommand = 0,
    Home = 100, Insert, Design, Layout, References, Review, View,
    MoreTabs, Fold, Undo, Redo, Cut, Copy, Paste, Export, SelectAll, Find, Replace, Paragraph, Date, Symbol,
    WordCount, FitPage, FitWidth, Font, FontSize, Bold, Italic, Underline, Strike, Lists, Numbered, DecreaseIndent, IncreaseIndent, Marks, AlignLeft, AlignCenter, AlignRight, AlignJustify, Spacing, NormalStyle, CompactStyle, HeadingStyle, Picture, Table, Equation, Theme, Watermark,
    PageColor, Margins, Orientation, Columns, TableOfContents, Footnote, Citation, Spellcheck,
    Synonyms, TrackChanges, Navigation, Ruler, Body, GroupButton = 200, MoreGroups = 210, SearchInput, SearchNext, SearchClose, SearchPrevious, SearchPanel, SearchCount, ReplaceInput, ReplaceCurrent, RenameDocument, RenameInput, RenameApply, RenameCancel,
    Save = 260, Autosave, SinglePane, SplitPane, FinalView, Comments, Settings, ZoomOut, ZoomOptions, ZoomIn, ZoomActual,
    CoverPage, BlankPage, PageBreak, DrawTable, Shape, Icons, SmartArt, Chart, Plot, Screenshot, Model3D,
    Video, Link, Bookmark, CrossReference, Header, Footer, PageNumber, TextBox, WordArt, Object, NewComment, QuickParts, DropCap, SignatureLine, ThemeColors, ThemeFonts, ParagraphSpacing, PageBorders,
    PaperSize, Breaks, LineNumbers, Hyphenation, Indentation, ObjectPosition, TextWrap, StackOrder, AlignObjects, GroupObjects,
    UpdateContents, Endnote, NavigateNotes, Sources, CitationStyle, BibliographyList, InsertCaption, IndexEntry, InsertIndex,
    ReadAloud, Accessibility, Language, Translate, ReviewComments, ShowMarkup, ReviewChanges, CompareDocuments, ProtectDocument,
    ReadView, OutlineView, FocusView, PageMovement, Gridlines, ZoomMenu, SplitViewCommand,
    DateShort, DateLong, DateIso, TimeLocal, SymbolCopyright, SymbolSection, SymbolPlusMinus,
    SymbolTimes, SymbolAlpha, SymbolPi, SymbolInfinity, SymbolBeta, SymbolDelta, SymbolLambda, SymbolOmega,
    SymbolDegrees, SymbolLessEqual, SymbolGreaterEqual, SymbolNotEqual, SymbolApproximate, SymbolSquareRoot,
    SymbolBullet, SymbolEllipsis, SymbolEmDash, SymbolRegistered, AcademicSample, ModernSample, ThesisSample, ExpandRibbon
};

struct MenuItem {
    const wchar_t* label;
    Id command = NoCommand;
    const wchar_t* detail = nullptr;
    wchar_t symbol = 0;
    const wchar_t* section = nullptr;
};

inline constexpr MenuItem Symbols[] = {
    {L"Más o menos", SymbolPlusMinus, nullptr, L'\u00b1', L"Matemáticas"},
    {L"Multiplicación", SymbolTimes, nullptr, L'\u00d7'},
    {L"Menor o igual", SymbolLessEqual, nullptr, L'\u2264'},
    {L"Mayor o igual", SymbolGreaterEqual, nullptr, L'\u2265'},
    {L"Distinto de", SymbolNotEqual, nullptr, L'\u2260'},
    {L"Aproximadamente igual", SymbolApproximate, nullptr, L'\u2248'},
    {L"Raíz cuadrada", SymbolSquareRoot, nullptr, L'\u221a'},
    {L"Infinito", SymbolInfinity, nullptr, L'\u221e'},
    {L"Grados", SymbolDegrees, nullptr, L'\u00b0'},
    {L"Alfa", SymbolAlpha, nullptr, L'\u03b1', L"Letras griegas"},
    {L"Beta", SymbolBeta, nullptr, L'\u03b2'},
    {L"Delta", SymbolDelta, nullptr, L'\u0394'},
    {L"Lambda", SymbolLambda, nullptr, L'\u03bb'},
    {L"Pi", SymbolPi, nullptr, L'\u03c0'},
    {L"Omega", SymbolOmega, nullptr, L'\u03a9'},
    {L"Derechos de autor", SymbolCopyright, nullptr, L'\u00a9', L"Signos editoriales"},
    {L"Marca registrada", SymbolRegistered, nullptr, L'\u00ae'},
    {L"Sección", SymbolSection, nullptr, L'\u00a7'},
    {L"Viñeta", SymbolBullet, nullptr, L'\u2022'},
    {L"Puntos suspensivos", SymbolEllipsis, nullptr, L'\u2026'},
    {L"Raya", SymbolEmDash, nullptr, L'\u2014'},
};
inline constexpr MenuItem Dates[] = {
    {L"Fecha corta", DateShort}, {L"Fecha larga", DateLong}, {L"Fecha ISO (AAAA-MM-DD)", DateIso},
    {L"Hora local", TimeLocal},
};
inline constexpr MenuItem ZoomChoices[] = {
    {L"100 %", ZoomActual, L"Tamaño de referencia de la hoja"},
    {L"Ajustar p\u00e1gina", FitPage, L"Ver la hoja completa"},
    {L"Ajustar ancho", FitWidth, L"Ocupar el ancho del visor"},
};
inline constexpr MenuItem Pictures[] = {
    {L"Desde este equipo", NoCommand, L"Importar una imagen al proyecto"},
    {L"Desde los recursos del proyecto", NoCommand, L"Elegir una imagen existente"},
};
inline constexpr MenuItem TableOptions[] = {
    {L"Insertar tabla", NoCommand, L"Elegir filas y columnas"},
    {L"Dibujar tabla", NoCommand, L"Definir las celdas manualmente"},
    {L"Convertir texto en tabla", NoCommand, L"Usar los separadores de la selecci\u00f3n"},
};
inline constexpr MenuItem ShapeOptions[] = {{L"L\u00edneas"}, {L"Rect\u00e1ngulos"}, {L"Formas b\u00e1sicas"}, {L"Flechas"}};
inline constexpr MenuItem Headers[] = {{L"Editar encabezado"}, {L"Quitar encabezado"}};
inline constexpr MenuItem Footers[] = {{L"Editar pie de p\u00e1gina"}, {L"Quitar pie de p\u00e1gina"}};
inline constexpr MenuItem PageNumbers[] = {{L"Principio de p\u00e1gina"}, {L"Final de p\u00e1gina"}, {L"Formato de numeraci\u00f3n"}};
inline constexpr MenuItem Equations[] = {{L"Insertar ecuaci\u00f3n"}, {L"Fracciones"}, {L"Sub\u00edndices y super\u00edndices"}};
inline constexpr MenuItem Themes[] = {{L"Acad\u00e9mico cl\u00e1sico"}, {L"Moderno Sans"}, {L"Tesis formal"}};
inline constexpr MenuItem ColorThemes[] = {{L"Paleta del documento"}, {L"Personalizar colores"}};
inline constexpr MenuItem FontThemes[] = {{L"Fuentes de t\u00edtulos y cuerpo"}, {L"Personalizar fuentes"}};
inline constexpr MenuItem SpacingOptions[] = {{L"Compacto"}, {L"Normal"}, {L"Amplio"}, {L"Espaciado personalizado"}};
inline constexpr MenuItem Watermarks[] = {{L"Borrador"}, {L"Personalizar marca de agua"}, {L"Quitar marca de agua"}};
inline constexpr MenuItem PageColors[] = {{L"Sin color"}, {L"Color del tema"}, {L"Personalizar color"}};
inline constexpr MenuItem MarginOptions[] = {{L"Normal"}, {L"Estrecho"}, {L"Ancho"}, {L"M\u00e1rgenes personalizados"}};
inline constexpr MenuItem Orientations[] = {{L"Vertical"}, {L"Horizontal"}};
inline constexpr MenuItem ColumnOptions[] = {{L"Una"}, {L"Dos"}, {L"Tres"}, {L"M\u00e1s columnas"}};
inline constexpr MenuItem PaperSizes[] = {{L"A4"}, {L"Carta"}, {L"Tama\u00f1o personalizado"}};
inline constexpr MenuItem BreakOptions[] = {{L"Nuevo p\u00e1rrafo", Paragraph}, {L"Salto de p\u00e1gina"},
                                           {L"Salto de columna"}, {L"Salto de secci\u00f3n"}};
inline constexpr MenuItem WrapOptions[] = {{L"En l\u00ednea con el texto"}, {L"Cuadrado"}, {L"Estrecho"}, {L"Arriba y abajo"}};
inline constexpr MenuItem LayerOptions[] = {{L"Traer al frente"}, {L"Enviar al fondo"}};
inline constexpr MenuItem ContentsOptions[] = {{L"Insertar tabla autom\u00e1tica"}, {L"Actualizar tabla"},
                                               {L"Quitar tabla de contenido"}};
inline constexpr MenuItem CitationOptions[] = {{L"Buscar cita del proyecto"}, {L"Agregar una fuente"}};
inline constexpr MenuItem CitationStyles[] = {{L"APA"}, {L"IEEE"}, {L"BibTeX"}};
inline constexpr MenuItem NoteOptions[] = {{L"Nota anterior"}, {L"Nota siguiente"}};
inline constexpr MenuItem LanguageOptions[] = {{L"Idioma del documento"}, {L"Idioma de la selecci\u00f3n"}};
inline constexpr MenuItem MarkupOptions[] = {{L"Todas las marcas"}, {L"Marcado sencillo"}, {L"Ocultar marcas"}};
inline constexpr MenuItem TrackOptions[] = {{L"Activar control de cambios"}, {L"Desactivar control de cambios"}};
inline constexpr MenuItem RevisionOptions[] = {{L"Aceptar cambio"}, {L"Rechazar cambio"}, {L"Cambio siguiente"}};
inline constexpr MenuItem MovementOptions[] = {{L"Vertical"}, {L"Paralelo"}};

inline constexpr MenuItem CoverOptions[] = {{L"Portada acad\u00e9mica"}, {L"Portada sencilla"}, {L"Quitar portada"}};
inline constexpr MenuItem IconOptions[] = {{L"Buscar iconos"}, {L"Desde un archivo SVG"}};
inline constexpr MenuItem ModelOptions[] = {{L"Desde un archivo"}, {L"Quitar modelo"}};
inline constexpr MenuItem CaptureOptions[] = {{L"Capturar ventana"}, {L"Recorte de pantalla"}};
inline constexpr MenuItem LinkOptions[] = {{L"Insertar v\u00ednculo"}, {L"Quitar v\u00ednculo"}};
inline constexpr MenuItem TextBoxOptions[] = {{L"Cuadro de texto sencillo"}, {L"Dibujar cuadro de texto"}};
inline constexpr MenuItem QuickPartOptions[] = {{L"Propiedad del documento"}, {L"Campo"}};
inline constexpr MenuItem DropCapOptions[] = {{L"Sin letra capital"}, {L"En el texto"}, {L"En el margen"}};
inline constexpr MenuItem LineNumberOptions[] = {{L"Ninguna"}, {L"Continua"}, {L"Reiniciar en cada p\u00e1gina"}};
inline constexpr MenuItem HyphenationOptions[] = {{L"Ninguno"}, {L"Autom\u00e1tico"}, {L"Manual"}};
inline constexpr MenuItem CommentOptions[] = {{L"Mostrar comentarios"}, {L"Comentario anterior"}, {L"Comentario siguiente"}};
inline constexpr MenuItem CompareOptions[] = {{L"Comparar documentos"}, {L"Combinar revisiones"}};

struct Action {
    Id id;
    const wchar_t* label;
    int width;
    bool implemented;
    std::span<const MenuItem> options{};
};

inline constexpr Action Actions[] = {
    {Paste, L"Pegar", 84, true},
    {Cut, L"Cortar", 76, true},
    {Copy, L"Copiar", 76, true},
    {Undo, L"Deshacer", 103, true},
    {Redo, L"Rehacer", 98, true},
    {Export, L"Exportar PDF", 112, true},
    {SelectAll, L"Seleccionar todo", 123, true},
    {Find, L"Buscar", 90, true},
    {Replace, L"Reemplazar", 108, true},
    {Paragraph, L"Nuevo párrafo", 134, true},
    {Date, L"Fecha y hora", 88, false, Dates},
    {Symbol, L"Símbolo", 96, false, Symbols},
    {WordCount, L"Contar palabras", 136, true},
    {FitPage, L"Ajustar página", 131, true},
    {FitWidth, L"Ajustar ancho", 131, true},
    {Font, L"Georgia", 101, false},
    {FontSize, L"12 pt", 45, false},
    {Bold, L"Negrita", 32, false},
    {Italic, L"Cursiva", 32, false},
    {Underline, L"Subrayado", 32, false},
    {Strike, L"Tachado", 32, false},
    {Lists, L"Viñetas", 25, false},
    {Numbered, L"Numeración", 25, false},
    {DecreaseIndent, L"Reducir sangría", 25, false},
    {IncreaseIndent, L"Aumentar sangría", 25, false},
    {Marks, L"Marcas de párrafo", 25, false},
    {AlignLeft, L"Alinear a la izquierda", 25, false},
    {AlignCenter, L"Centrar", 25, false},
    {AlignRight, L"Alinear a la derecha", 25, false},
    {AlignJustify, L"Justificar", 25, false},
    {Spacing, L"Interlineado", 25, false},
    {NormalStyle, L"Normal", 67, false},
    {CompactStyle, L"Compacto", 67, false},
    {HeadingStyle, L"Título", 67, false},
    {Picture, L"Imagen", 97, false, Pictures},
    {Table, L"Tabla", 83, false, TableOptions},
    {Equation, L"Ecuación", 104, false, Equations},
    {Theme, L"Tema", 82, false, Themes},
    {Watermark, L"Marca de agua", 132, false, Watermarks},
    {PageColor, L"Color de página", 142, false, PageColors},
    {Margins, L"Márgenes", 106, false, MarginOptions},
    {Orientation, L"Orientación", 122, false, Orientations},
    {Columns, L"Columnas", 114, false, ColumnOptions},
    {TableOfContents, L"Tabla de contenido", 165, false, ContentsOptions},
    {Footnote, L"Nota al pie", 116, false},
    {Citation, L"Insertar cita", 119, false, CitationOptions},
    {Spellcheck, L"Ortografía", 116, false},
    {Synonyms, L"Sinónimos", 115, false},
    {TrackChanges, L"Control de cambios", 163, false, TrackOptions},
    {Navigation, L"Navegación", 122, false},
    {Ruler, L"Regla", 81, false},
    {Save, L"Guardar", 85, true},
    {CoverPage, L"Portada", 92, false, CoverOptions},
    {BlankPage, L"Página en blanco", 141, false},
    {PageBreak, L"Salto de página", 126, false},
    {DrawTable, L"Dibujar tabla", 112, false},
    {Shape, L"Formas", 91, false, ShapeOptions},
    {Icons, L"Íconos", 83, false, IconOptions},
    {SmartArt, L"SmartArt", 90, false},
    {Chart, L"Gráfico", 85, false},
    {Plot, L"PGFPlots", 90, false},
    {Screenshot, L"Captura", 91, false, CaptureOptions},
    {Model3D, L"Modelo 3D", 103, false, ModelOptions},
    {Video, L"Vídeo en línea", 123, false},
    {Link, L"Vínculo", 87, false, LinkOptions},
    {Bookmark, L"Marcador", 96, false},
    {CrossReference, L"Referencia cruzada", 159, false},
    {Header, L"Encabezado", 105, false, Headers},
    {Footer, L"Pie de página", 116, false, Footers},
    {PageNumber, L"Número de página", 150, false, PageNumbers},
    {TextBox, L"Cuadro de texto", 124, false, TextBoxOptions},
    {WordArt, L"WordArt", 90, false},
    {Object, L"Objeto", 81, false},
    {QuickParts, L"Partes r\u00e1pidas", 115, false, QuickPartOptions},
    {DropCap, L"Letra capital", 105, false, DropCapOptions},
    {SignatureLine, L"L\u00ednea de firma", 120, false},
    {ThemeColors, L"Colores", 96, false, ColorThemes},
    {ThemeFonts, L"Fuentes", 96, false, FontThemes},
    {ParagraphSpacing, L"Espaciado", 102, false, SpacingOptions},
    {PageBorders, L"Bordes de p\u00e1gina", 139, false},
    {NewComment, L"Nuevo comentario", 145, false},
    {PaperSize, L"Tamaño de papel", 110, false, PaperSizes},
    {Breaks, L"Saltos", 110, false, BreakOptions},
    {LineNumbers, L"Número de líneas", 110, false, LineNumberOptions},
    {Hyphenation, L"Guiones", 110, false, HyphenationOptions},
    {Indentation, L"Sangría", 110, false},
    {ObjectPosition, L"Posición", 110, false},
    {TextWrap, L"Ajustar texto", 110, false, WrapOptions},
    {StackOrder, L"Capas", 110, false, LayerOptions},
    {AlignObjects, L"Alinear", 110, false},
    {GroupObjects, L"Agrupar", 110, false},
    {UpdateContents, L"Actualizar tabla", 110, false},
    {Endnote, L"Nota al final", 110, false},
    {NavigateNotes, L"Ir a nota", 110, false, NoteOptions},
    {Sources, L"Administrar fuentes", 110, false},
    {CitationStyle, L"Estilo de cita", 110, false, CitationStyles},
    {BibliographyList, L"Bibliografía", 110, false},
    {InsertCaption, L"Insertar título", 110, false},
    {IndexEntry, L"Marcar entrada", 110, false},
    {InsertIndex, L"Insertar índice", 110, false},
    {ReadAloud, L"Leer en voz alta", 110, false},
    {Accessibility, L"Accesibilidad", 110, false},
    {Language, L"Idioma", 110, false, LanguageOptions},
    {Translate, L"Traducir", 110, false},
    {ReviewComments, L"Ver comentarios", 110, false, CommentOptions},
    {ShowMarkup, L"Mostrar marcas", 110, false, MarkupOptions},
    {ReviewChanges, L"Revisar cambios", 110, false, RevisionOptions},
    {CompareDocuments, L"Comparar", 110, false, CompareOptions},
    {ProtectDocument, L"Restringir edición", 110, false},
    {ReadView, L"Lectura", 110, false},
    {OutlineView, L"Esquema", 110, false},
    {FocusView, L"Concentración", 110, false},
    {PageMovement, L"Desplazamiento", 110, false, MovementOptions},
    {Gridlines, L"Cuadrícula", 110, false},
    {ZoomMenu, L"Zoom", 110, false, ZoomChoices},
    {ZoomActual, L"100 %", 110, true},
    {AcademicSample, L"Acad\u00e9mico", 70, false},
    {ModernSample, L"Moderno", 70, false},
    {ThesisSample, L"Tesis", 70, false},
    {SplitViewCommand, L"Dividir vista", 110, false},
};

enum class GroupLayout { Columns, Featured, Font, Paragraph, Styles, Editing, Tiles };
enum class IconTone { Blue, Teal, Amber, Violet, Rose };
enum class CompactGroup { Automatic, KeepLabels, TilesOnly };
struct Group {
    const wchar_t* label;
    std::span<const Id> commands;
    GroupLayout layout{};
    IconTone tone = IconTone::Blue;
    CompactGroup compact = CompactGroup::Automatic;
};
struct Tab { Id id; const wchar_t* label; int width; std::span<const Group> groups; };

inline constexpr Id Clipboard[] = {Paste, Cut, Copy};
inline constexpr Id Editing[] = {Find, Replace, SelectAll};
inline constexpr Id FontCommands[] = {Font, FontSize, Bold, Italic, Underline, Strike};
inline constexpr Id ParagraphCommands[] = {Lists, Numbered, DecreaseIndent, IncreaseIndent, Marks,
                                          AlignLeft, AlignCenter, AlignRight, AlignJustify, Spacing};
inline constexpr Id StyleCommands[] = {NormalStyle, CompactStyle, HeadingStyle};
inline constexpr Id PagesInsert[] = {CoverPage, BlankPage, PageBreak, Paragraph};
inline constexpr Id TablesInsert[] = {Table, DrawTable};
inline constexpr Id VisualInsert[] = {Picture, Shape, Icons, Model3D, SmartArt, Chart, Screenshot, Plot};
inline constexpr Id MediaInsert[] = {Video};
inline constexpr Id LinksInsert[] = {Link, Bookmark, CrossReference};
inline constexpr Id CommentsInsert[] = {NewComment};
inline constexpr Id PageFieldsInsert[] = {Header, Footer, PageNumber};
inline constexpr Id TextInsert[] = {TextBox, Date, QuickParts, WordArt, DropCap, SignatureLine, Object};
inline constexpr Id SymbolInsert[] = {Symbol, Equation};
inline constexpr Id ThemeCommands[] = {Theme, AcademicSample, ModernSample, ThesisSample};
inline constexpr Id DocumentDesign[] = {ThemeColors, ThemeFonts, ParagraphSpacing};
inline constexpr Id Background[] = {Watermark, PageColor, PageBorders};
inline constexpr Id PageSetup[] = {Margins, Orientation, PaperSize, Columns, Breaks, LineNumbers, Hyphenation};
inline constexpr Id ParagraphLayout[] = {Indentation, ParagraphSpacing};
inline constexpr Id Arrange[] = {ObjectPosition, TextWrap, StackOrder, AlignObjects, GroupObjects};
inline constexpr Id Contents[] = {TableOfContents, UpdateContents};
inline constexpr Id Notes[] = {Footnote, Endnote, NavigateNotes};
inline constexpr Id Bibliography[] = {Citation, Sources, CitationStyle, BibliographyList};
inline constexpr Id Captions[] = {InsertCaption, CrossReference};
inline constexpr Id IndexCommands[] = {IndexEntry, InsertIndex};
inline constexpr Id Checking[] = {Spellcheck, Synonyms, WordCount};
inline constexpr Id AccessibilityCommands[] = {ReadAloud, Accessibility};
inline constexpr Id LanguageCommands[] = {Language, Translate};
inline constexpr Id ReviewCommentCommands[] = {NewComment, ReviewComments};
inline constexpr Id Tracking[] = {TrackChanges, ShowMarkup, ReviewChanges};
inline constexpr Id DocumentReview[] = {CompareDocuments, ProtectDocument};
inline constexpr Id ViewModes[] = {ReadView, OutlineView, FocusView};
inline constexpr Id Movement[] = {PageMovement};
inline constexpr Id ZoomCommands[] = {ZoomMenu, ZoomActual, FitPage, FitWidth};
inline constexpr Id ShowCommands[] = {Navigation, Ruler, Gridlines};
inline constexpr Id WindowCommands[] = {SplitViewCommand};

inline constexpr Group HomeGroups[] = {
    {L"Portapapeles", Clipboard, GroupLayout::Featured}, {L"Fuente", FontCommands, GroupLayout::Font},
    {L"Párrafo", ParagraphCommands, GroupLayout::Paragraph}, {L"Estilos", StyleCommands, GroupLayout::Styles}, {L"Edición", Editing, GroupLayout::Editing},
};
inline constexpr Group InsertGroups[] = {
    {L"P\u00e1ginas", PagesInsert, GroupLayout::Tiles}, {L"Tablas", TablesInsert, GroupLayout::Tiles, IconTone::Teal},
    {L"Ilustraciones", VisualInsert, GroupLayout::Tiles, IconTone::Blue, CompactGroup::KeepLabels}, {L"Multimedia", MediaInsert, GroupLayout::Tiles, IconTone::Violet},
    {L"V\u00ednculos", LinksInsert, GroupLayout::Tiles, IconTone::Teal}, {L"Comentarios", CommentsInsert, GroupLayout::Tiles, IconTone::Amber},
    {L"Encabezado y pie", PageFieldsInsert, GroupLayout::Tiles, IconTone::Amber, CompactGroup::KeepLabels}, {L"Texto", TextInsert, GroupLayout::Tiles, IconTone::Violet},
    {L"S\u00edmbolos", SymbolInsert, GroupLayout::Tiles, IconTone::Violet},
};
inline constexpr Group DesignGroups[] = {
    {L"Temas", ThemeCommands, GroupLayout::Tiles, IconTone::Violet, CompactGroup::TilesOnly}, {L"Formato del documento", DocumentDesign, GroupLayout::Tiles, IconTone::Teal},
    {L"Fondo de p\u00e1gina", Background, GroupLayout::Tiles, IconTone::Amber},
};
inline constexpr Group LayoutGroups[] = {
    {L"Configurar p\u00e1gina", PageSetup, GroupLayout::Tiles, IconTone::Blue, CompactGroup::KeepLabels}, {L"P\u00e1rrafo", ParagraphLayout, GroupLayout::Tiles, IconTone::Teal},
    {L"Organizar", Arrange, GroupLayout::Tiles, IconTone::Violet},
};
inline constexpr Group ReferenceGroups[] = {
    {L"Contenido", Contents, GroupLayout::Tiles}, {L"Notas", Notes, GroupLayout::Tiles, IconTone::Amber},
    {L"Citas y bibliograf\u00eda", Bibliography, GroupLayout::Tiles, IconTone::Teal, CompactGroup::KeepLabels}, {L"T\u00edtulos y referencias", Captions, GroupLayout::Tiles, IconTone::Violet},
    {L"\u00cdndice", IndexCommands, GroupLayout::Tiles, IconTone::Amber},
};
inline constexpr Group ReviewGroups[] = {
    {L"Correcci\u00f3n", Checking, GroupLayout::Tiles, IconTone::Teal, CompactGroup::KeepLabels}, {L"Accesibilidad", AccessibilityCommands, GroupLayout::Tiles, IconTone::Blue},
    {L"Idioma", LanguageCommands, GroupLayout::Tiles, IconTone::Violet}, {L"Comentarios", ReviewCommentCommands, GroupLayout::Tiles, IconTone::Amber},
    {L"Seguimiento", Tracking, GroupLayout::Tiles, IconTone::Rose}, {L"Comparar y proteger", DocumentReview, GroupLayout::Tiles, IconTone::Amber},
};
inline constexpr Group ViewGroups[] = {
    {L"Vistas", ViewModes, GroupLayout::Tiles}, {L"P\u00e1ginas", Movement, GroupLayout::Tiles, IconTone::Teal},
    {L"Mostrar", ShowCommands, GroupLayout::Tiles}, {L"Zoom", ZoomCommands, GroupLayout::Tiles, IconTone::Blue, CompactGroup::KeepLabels},
    {L"Ventana", WindowCommands, GroupLayout::Tiles, IconTone::Violet},
};

inline constexpr Tab Tabs[] = {
    {Home, L"Inicio", 66, HomeGroups}, {Insert, L"Insertar", 75, InsertGroups},
    {Design, L"Diseño", 69, DesignGroups}, {Layout, L"Disposición", 101, LayoutGroups},
    {References, L"Referencias", 100, ReferenceGroups}, {Review, L"Revisar", 74, ReviewGroups},
    {View, L"Vista", 59, ViewGroups},
};
}
