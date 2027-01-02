using Avalonia.Media;

namespace TeXSync.App;

/// <summary>
/// Los dibujos con color de los iconos grandes de la cinta, por el símbolo de Material al que sustituyen. Cada uno enseña lo que
/// hace su botón, en una cuadrícula de <see cref="Side"/> por lado.
/// </summary>
internal static class IconDrawings
{
    /// <summary>De qué color va cada pieza. Los colores concretos los pone <see cref="RibbonIcon"/>, según el tema y el formato.</summary>
    public enum Tone
    {
        None,

        /// <summary>El trazo: el color del formato del documento.</summary>
        Line,

        /// <summary>El fondo: el mismo color, muy claro. Sube al pasar el puntero.</summary>
        Tint,

        /// <summary>Lo que es de papel: la superficie de la cinta.</summary>
        Card,
        Blue,
        Sun,
        Green,
        Red,
        Violet,

        /// <summary>Blanco sobre un color, en cualquier tema.</summary>
        White,
    }

    public const double Side = 28;

    private const string Page = "M8,3 H16.5 L22.5,9 V23 A2,2 0 0 1 20.5,25 H8 A2,2 0 0 1 6,23 V5 A2,2 0 0 1 8,3 Z";
    private const string Fold = "M16.5,3 V9 H22.5";
    private const string Slide = "M4.5,4.5 H23.5 A2,2 0 0 1 25.5,6.5 V18.5 A2,2 0 0 1 23.5,20.5 H4.5 A2,2 0 0 1 2.5,18.5 V6.5 A2,2 0 0 1 4.5,4.5 Z";
    private const string Frame = "M5,4 H23 A2.5,2.5 0 0 1 25.5,6.5 V21.5 A2.5,2.5 0 0 1 23,24 H5 A2.5,2.5 0 0 1 2.5,21.5 V6.5 A2.5,2.5 0 0 1 5,4 Z";
    private const string FrameTop = "M5,4 H23 A2.5,2.5 0 0 1 25.5,6.5 V10 H2.5 V6.5 A2.5,2.5 0 0 1 5,4 Z";
    private const string Disc = "M2.8,14 A11.2,11.2 0 1 0 25.2,14 A11.2,11.2 0 1 0 2.8,14 Z";
    private const string Badge = "M14.9,20.2 A5.4,5.4 0 1 0 25.7,20.2 A5.4,5.4 0 1 0 14.9,20.2 Z";
    private const string BadgePlus = "M20.3,17.6 V22.8 M17.7,20.2 H22.9";
    private const string Pencil = "M12.6,24.4 L13.4,20.4 L21.6,10.8 A1.9,1.9 0 0 1 24.4,10.6 L25,11.2 A1.9,1.9 0 0 1 25.1,13.8 L16.8,23.3 Z";
    private const string Bubble = "M5,4 H23 A2.5,2.5 0 0 1 25.5,6.5 V17.5 A2.5,2.5 0 0 1 23,20 H12.5 L7,25 V20 H5 A2.5,2.5 0 0 1 2.5,17.5 V6.5 A2.5,2.5 0 0 1 5,4 Z";
    private const string Eye = "M2,14 C5,8.6 9.2,6 14,6 C18.8,6 23,8.6 26,14 C23,19.4 18.8,22 14,22 C9.2,22 5,19.4 2,14 Z";
    private const string Pupil = "M10,14 A4,4 0 1 0 18,14 A4,4 0 1 0 10,14 Z";

    private static readonly Dictionary<string, (string Path, Tone Fill, Tone Line)[]> Sources = new(StringComparer.Ordinal)
    {
        // ---- Inicio ----
        // Pegar
        ["\ue14f"] = [("M6.5,5 H18.5 A2,2 0 0 1 20.5,7 V22 A2,2 0 0 1 18.5,24 H6.5 A2,2 0 0 1 4.5,22 V7 A2,2 0 0 1 6.5,5 Z", Tone.Sun, Tone.None), ("M9.4,3 H15.6 V7.2 H9.4 Z", Tone.Card, Tone.Line), ("M11.5,11 H24.5 V25.4 H11.5 Z", Tone.Card, Tone.Line), ("M14.6,15.2 H21.4 M14.6,18.4 H21.4 M14.6,21.6 H18.6", Tone.None, Tone.Blue)],
        // Nueva diapositiva
        ["\ue02e"] = [(Slide, Tone.Tint, Tone.Line), ("M7,9 H15 M7,13 H12", Tone.None, Tone.Line), (Badge, Tone.Green, Tone.None), (BadgePlus, Tone.None, Tone.White)],
        // Presentar
        ["\ue41b"] = [(Slide, Tone.Tint, Tone.Line), ("M11.4,8 L18.4,12.5 L11.4,17 Z", Tone.Sun, Tone.Sun), ("M14,20.5 V25 M9.5,25 H18.5", Tone.None, Tone.Line)],
        // Compilar, y presentar desde el principio
        ["\ue037"] = [(Disc, Tone.Green, Tone.None), ("M11,8.8 L19.6,14 L11,19.2 Z", Tone.White, Tone.White)],
        // PDF
        ["\ue415"] = [(Page, Tone.Tint, Tone.Line), (Fold, Tone.None, Tone.Line), ("M3,13 H19.4 V21 H3 Z", Tone.Red, Tone.None), ("M5.4,19 V15 H6.9 A1.15,1.15 0 0 1 6.9,17.3 H5.4 M10.2,15 V19 H11 A2,2 0 0 0 11,15 Z M15.4,19 V15 H17.6 M15.4,17 H17.2", Tone.None, Tone.White)],

        // ---- Imagen ----
        // Recortar
        ["\ue3be"] = [("M8,8 H20 V20 H8 Z", Tone.Tint, Tone.None), ("M8,2.8 V20 H25.2", Tone.None, Tone.Line), ("M2.8,8 H20 V25.2", Tone.None, Tone.Blue)],
        // Marco
        ["\ue3d9"] = [("M3.5,3.5 H24.5 V24.5 H3.5 Z", Tone.Card, Tone.Line), ("M7.6,7.6 H20.4 V20.4 H7.6 Z", Tone.Tint, Tone.None), ("M10.4,11.6 H17.6 M10.4,14.4 H17.6 M10.4,17.2 H14.6", Tone.None, Tone.Blue)],

        // ---- Insertar ----
        // Ecuación
        ["\ue24a"] = [("M2.6,15.4 L5.6,14 L9.4,23.4 L13.6,5 H25.4", Tone.None, Tone.Line), ("M16.6,12.4 L23,21.6 M23,12.4 L16.6,21.6", Tone.None, Tone.Red)],
        // Fórmulas
        ["\uea5f"] = [(Frame, Tone.Tint, Tone.Line), ("M6.2,9.4 H11.4 M8.8,6.8 V12", Tone.None, Tone.Blue), ("M16.6,9.4 H21.8", Tone.None, Tone.Red), ("M7,16.6 L10.8,20.4 M10.8,16.6 L7,20.4", Tone.None, Tone.Green), ("M16.6,17.2 H21.8 M16.6,20 H21.8", Tone.None, Tone.Violet)],
        // Tabla
        ["\uf191"] = [(Frame, Tone.Card, Tone.None), (FrameTop, Tone.Blue, Tone.None), ("M2.5,10 H25.5 M2.5,17 H25.5 M10.2,10 V24 M17.8,10 V24", Tone.None, Tone.Line), (Frame, Tone.None, Tone.Line)],
        // Imagen
        ["\ue3f4"] = [(Frame, Tone.Tint, Tone.None), ("M17.2,9.6 A2.3,2.3 0 1 0 21.8,9.6 A2.3,2.3 0 1 0 17.2,9.6 Z", Tone.Sun, Tone.None), ("M3,21.6 L10,12.2 L14.8,18.6 L17.4,15.6 L25,22.4 Q24.4,24 23,24 H5 Q3.2,24 3,21.6 Z", Tone.Green, Tone.None), (Frame, Tone.None, Tone.Line)],
        // Formas
        ["\ue602"] = [("M13,12.5 H23.9 A1.7,1.7 0 0 1 25.6,14.2 V23.9 A1.7,1.7 0 0 1 23.9,25.6 H14.2 A1.7,1.7 0 0 1 12.5,23.9 V12.5 Z", Tone.Tint, Tone.Line), ("M2.4,10.4 A7.9,7.9 0 1 0 18.2,10.4 A7.9,7.9 0 1 0 2.4,10.4 Z", Tone.Sun, Tone.None)],
        // Gráfico
        ["\ue26b"] = [("M4,14 H8.6 V24 H4 Z", Tone.Blue, Tone.None), ("M11.7,4.5 H16.3 V24 H11.7 Z", Tone.Sun, Tone.None), ("M19.4,10 H24 V24 H19.4 Z", Tone.Green, Tone.None), ("M2.4,25.2 H25.6", Tone.None, Tone.Line)],
        // SmartArt
        ["\ue97a"] = [("M14,9.5 V14 M6.5,18 V14 H21.5 V18", Tone.None, Tone.Line), ("M9.6,3 H18.4 V10 H9.6 Z", Tone.Blue, Tone.None), ("M2.4,18 H10.8 V25 H2.4 Z", Tone.Green, Tone.None), ("M17.2,18 H25.6 V25 H17.2 Z", Tone.Sun, Tone.None)],
        // Cuadro de texto
        ["\ue262"] = [("M4,5 H24 V23 H4 Z", Tone.Tint, Tone.Line), ("M9,9.6 H19 M14,9.6 V19", Tone.None, Tone.Line), ("M2.4,3.4 H5.6 V6.6 H2.4 Z M22.4,3.4 H25.6 V6.6 H22.4 Z M2.4,21.4 H5.6 V24.6 H2.4 Z M22.4,21.4 H25.6 V24.6 H22.4 Z", Tone.Blue, Tone.None)],
        // Símbolo
        ["Ω"] = [(Disc, Tone.Tint, Tone.None), ("M7.6,21 H11.6 V18.6 C8.8,17.2 7.8,15.2 7.8,13 C7.8,9.2 10.4,6.8 14,6.8 C17.6,6.8 20.2,9.2 20.2,13 C20.2,15.2 19.2,17.2 16.4,18.6 V21 H20.4", Tone.None, Tone.Line)],

        // ---- Disposición, Documento y Diseño ----
        // Clase del artículo
        ["\uef42"] = [(Page, Tone.Tint, Tone.Line), (Fold, Tone.None, Tone.Line), ("M9.5,8 H13", Tone.None, Tone.Blue), ("M9.5,13.2 H19 M9.5,16.8 H19 M9.5,20.4 H15.5", Tone.None, Tone.Line)],
        // Paquetes
        ["\ue72c"] = [("M14,2.8 L24.6,8.2 V19.8 L14,25.2 L3.4,19.8 V8.2 Z", Tone.Sun, Tone.None), ("M3.4,8.2 L14,13.6 L24.6,8.2 V19.8 L14,25.2 L3.4,19.8 Z M14,13.6 V25.2", Tone.None, Tone.Line), ("M14,2.8 L24.6,8.2 L14,13.6 L3.4,8.2 Z", Tone.Card, Tone.Line), ("M8.7,5.5 L19.3,10.9", Tone.None, Tone.Sun)],
        // Márgenes
        ["\ue9c8"] = [("M5,3 H23 V25 H5 Z", Tone.Tint, Tone.Line), ("M9.6,7.4 H18.4 V20.6 H9.6 Z", Tone.Card, Tone.Blue)],
        // Orientación
        ["\ue3c5"] = [("M3.5,3 H14.5 V18.5 H3.5 Z", Tone.Tint, Tone.Line), ("M9.5,14 H25 V25 H9.5 Z", Tone.Blue, Tone.None), ("M18.5,5 C21.6,5 23,6.6 23,10 M20.6,8 L23,10.6 L25.4,8", Tone.None, Tone.Sun)],
        // Tamaño de la página
        ["\ue873"] = [("M9,3 H25 V19 H9 Z", Tone.Tint, Tone.Line), ("M4.4,3.6 V18.4 M2.4,5.6 L4.4,3.4 L6.4,5.6 M2.4,16.4 L4.4,18.6 L6.4,16.4 M9.6,23.6 H24.4 M11.6,21.6 L9.4,23.6 L11.6,25.6 M22.4,21.6 L24.6,23.6 L22.4,25.6", Tone.None, Tone.Blue)],
        // Columnas
        ["\ue8ec"] = [("M4,3 H24 V25 H4 Z", Tone.Tint, Tone.Line), ("M7.6,8 H12 M7.6,11.8 H12 M7.6,15.6 H12 M7.6,19.4 H12", Tone.None, Tone.Blue), ("M16,8 H20.4 M16,11.8 H20.4 M16,15.6 H20.4 M16,19.4 H18.6", Tone.None, Tone.Green)],

        // ---- Presentar ----
        // Ocultar la diapositiva o las notas
        ["\ue8f5"] = [(Eye, Tone.Tint, Tone.Line), (Pupil, Tone.Blue, Tone.None), ("M4.5,24 L23.5,4", Tone.None, Tone.Red)],
        // Notas
        ["\uf1fc"] = [("M6,3.5 H22 A2.5,2.5 0 0 1 24.5,6 V16.5 L16.5,24.5 H6 A2.5,2.5 0 0 1 3.5,22 V6 A2.5,2.5 0 0 1 6,3.5 Z", Tone.Sun, Tone.None), ("M24.5,16.5 H18.5 A2,2 0 0 0 16.5,18.5 V24.5 Z", Tone.Card, Tone.Line), ("M8,9 H20 M8,13 H17", Tone.None, Tone.Line)],

        // ---- Referencias ----
        // Tabla de contenido
        ["\ue8de"] = [("M4,3 H24 V25 H4 Z", Tone.Tint, Tone.Line), ("M7,7 H10 V10 H7 Z", Tone.Blue, Tone.None), ("M7,12.5 H10 V15.5 H7 Z", Tone.Green, Tone.None), ("M7,18 H10 V21 H7 Z", Tone.Sun, Tone.None), ("M13,8.5 H20.6 M13,14 H20.6 M13,19.5 H20.6", Tone.None, Tone.Line)],
        // Nota al pie
        ["\ue26c"] = [("M4,3 H24 V25 H4 Z", Tone.Tint, Tone.Line), ("M7.6,7.6 H20.4 M7.6,11.2 H15.4", Tone.None, Tone.Line), ("M4,16.6 H24 V25 H4 Z", Tone.Blue, Tone.Line), ("M8,20 L9.4,19 V22.6 M12.6,21 H20.4", Tone.None, Tone.White)],
        // Insertar cita
        ["\ue244"] = [(Bubble, Tone.Tint, Tone.Line), ("M8,9 H12.4 V13.4 L10.4,16 H8.4 L9.6,13.4 H8 Z M15.4,9 H19.8 V13.4 L17.8,16 H15.8 L17,13.4 H15.4 Z", Tone.Violet, Tone.None)],
        // Marcar una entrada del índice
        ["\ue893"] = [("M4.5,6 H16.6 A2,2 0 0 1 18.2,6.8 L24.6,14 L18.2,21.2 A2,2 0 0 1 16.6,22 H4.5 A2,2 0 0 1 2.5,20 V8 A2,2 0 0 1 4.5,6 Z", Tone.Sun, Tone.None), ("M6.8,11.6 H15 M6.8,16.4 H12.4", Tone.None, Tone.Line), ("M18,14 A1.4,1.4 0 1 0 20.8,14 A1.4,1.4 0 1 0 18,14 Z", Tone.Card, Tone.None)],

        // ---- Revisar ----
        // Problemas
        ["\ue868"] = [("M9.4,8.4 L6.6,5.6 M18.6,8.4 L21.4,5.6 M7.6,12.4 H3 M7.6,17 H3 M20.4,12.4 H25 M20.4,17 H25 M8.8,21 L5.6,24 M19.2,21 L22.4,24", Tone.None, Tone.Line), ("M7.4,13.4 A6.6,6.8 0 0 1 20.6,13.4 V17.4 A6.6,6.8 0 0 1 7.4,17.4 Z", Tone.Red, Tone.None), ("M14,9.4 V21.6", Tone.None, Tone.White)],
        // Nuevo comentario
        ["\ue266"] = [(Bubble, Tone.Tint, Tone.Line), ("M14,7.8 V16.2 M9.8,12 H18.2", Tone.None, Tone.Green)],
        // Control de cambios
        ["\ue3c9"] = [("M4,3 H20 V25 H4 Z", Tone.Tint, Tone.Line), ("M7.4,8 H16.6", Tone.None, Tone.Red), ("M7.4,12 H14 M7.4,16 H11.6", Tone.None, Tone.Green), (Pencil, Tone.Sun, Tone.Line)],
        // Aceptar
        ["\ue876"] = [(Disc, Tone.Green, Tone.None), ("M8.4,14.4 L12.4,18.4 L19.8,10.4", Tone.None, Tone.White)],
        // Rechazar, cerrar
        ["\ue5cd"] = [(Disc, Tone.Red, Tone.None), ("M9.8,9.8 L18.2,18.2 M18.2,9.8 L9.8,18.2", Tone.None, Tone.White)],

        // ---- Vista ----
        // Regla
        ["\ue41c"] = [("M2.5,9.5 H25.5 V18.5 H2.5 Z", Tone.Sun, Tone.None), ("M2.5,9.5 H25.5 V18.5 H2.5 Z M6.4,9.5 V13 M10.2,9.5 V14.6 M14,9.5 V13 M17.8,9.5 V14.6 M21.6,9.5 V13", Tone.None, Tone.Line)],
        // Marcas de formato
        ["¶"] = [("M15,4.5 H11.6 A5.3,5.3 0 0 0 11.6,15.1 H15 Z", Tone.Blue, Tone.None), ("M22.4,4.5 H11.6 A5.3,5.3 0 0 0 11.6,15.1 H15 M15,4.5 V24.4 M19.8,4.5 V24.4", Tone.None, Tone.Line)],
        // Editar
        ["\ue745"] = [("M4,3 H20 V25 H4 Z", Tone.Tint, Tone.Line), ("M7.4,8 H16.6 M7.4,12 H14 M7.4,16 H11.6", Tone.None, Tone.Line), (Pencil, Tone.Sun, Tone.Line)],
        // Dividida
        ["\uf675"] = [(Frame, Tone.Tint, Tone.None), ("M14,4 H23 A2.5,2.5 0 0 1 25.5,6.5 V21.5 A2.5,2.5 0 0 1 23,24 H14 Z", Tone.Blue, Tone.None), ("M14,4 V24", Tone.None, Tone.Line), (Frame, Tone.None, Tone.Line), ("M6,9.4 H10.4 M6,13 H10.4 M6,16.6 H9", Tone.None, Tone.Line), ("M17.6,9.4 H22 M17.6,13 H22 M17.6,16.6 H20.6", Tone.None, Tone.White)],
        // Vista previa
        ["\ue8f4"] = [(Eye, Tone.Tint, Tone.Line), (Pupil, Tone.Blue, Tone.None), ("M14,12.6 A1.3,1.3 0 1 0 16.6,12.6 A1.3,1.3 0 1 0 14,12.6 Z", Tone.White, Tone.None)],
        // Forma de la cinta
        ["\ue8f0"] = [(Frame, Tone.Tint, Tone.None), ("M5,4 H23 A2.5,2.5 0 0 1 25.5,6.5 V12 H2.5 V6.5 A2.5,2.5 0 0 1 5,4 Z", Tone.Blue, Tone.None), ("M6.4,8 H9 M12.7,8 H15.3 M19,8 H21.6", Tone.None, Tone.White), (Frame, Tone.None, Tone.Line)],
        // Tema, estilos
        ["\ue40a"] = [("M14,2.8 A11.2,11.2 0 1 0 14,25.2 C16.6,25.2 16.6,22.8 15.8,21.6 C14.8,19.8 16.2,18 18.2,18 H21 A4.4,4.4 0 0 0 25.2,13.4 C25.2,7.4 20.2,2.8 14,2.8 Z", Tone.Tint, Tone.Line), ("M5.6,14 A1.9,1.9 0 1 0 9.4,14 A1.9,1.9 0 1 0 5.6,14 Z", Tone.Green, Tone.None), ("M8.2,8.8 A1.9,1.9 0 1 0 12,8.8 A1.9,1.9 0 1 0 8.2,8.8 Z", Tone.Blue, Tone.None), ("M14.6,7.8 A1.9,1.9 0 1 0 18.4,7.8 A1.9,1.9 0 1 0 14.6,7.8 Z", Tone.Red, Tone.None), ("M18.8,12 A1.9,1.9 0 1 0 22.6,12 A1.9,1.9 0 1 0 18.8,12 Z", Tone.Sun, Tone.None)],
        // Zoom
        ["\ue8ff"] = [("M18.4,18.4 L24.8,24.8", Tone.None, Tone.Sun), ("M3,11.8 A8.8,8.8 0 1 0 20.6,11.8 A8.8,8.8 0 1 0 3,11.8 Z", Tone.Tint, Tone.Line), ("M11.8,8 V15.6 M8,11.8 H15.6", Tone.None, Tone.Blue)],

        // ---- Formas, imágenes y gráficos ----
        // Editar los datos
        ["\ue265"] = [("M3,3 H21 V21 H3 Z", Tone.Card, Tone.None), ("M3,3 H21 V8.6 H3 Z", Tone.Green, Tone.None), ("M3,3 H21 V21 H3 Z M3,8.6 H21 M3,14.8 H21 M9,8.6 V21 M15,8.6 V21", Tone.None, Tone.Line), (Pencil, Tone.Sun, Tone.Line)],
        // Relleno
        ["\ue23a"] = [("M11.6,3.4 L21.8,13.6 L13.2,22.2 A2.2,2.2 0 0 1 10.1,22.2 L3.8,15.9 A2.2,2.2 0 0 1 3.8,12.8 L11.6,5", Tone.Tint, Tone.Line), ("M3.6,14.4 L21,14.4 L13.2,22.2 A2.2,2.2 0 0 1 10.1,22.2 Z", Tone.Blue, Tone.None), ("M23.6,17 C25.2,19.2 26,20.5 26,21.8 A2.4,2.4 0 0 1 21.2,21.8 C21.2,20.5 22,19.2 23.6,17 Z", Tone.Blue, Tone.None)],
        // Contorno
        ["\ue22b"] = [("M4,4 H20 V20 H4 Z", Tone.Tint, Tone.None), ("M4,4 H20 V20 H4 Z M5.2,5.2 H18.8 V18.8 H5.2 Z", Tone.None, Tone.Red), (Pencil, Tone.Sun, Tone.Line)],
        // Ajustar el texto
        ["\ue25b"] = [("M3,4.6 H25 M17,10 H25 M17,14 H25 M17,18 H25 M3,23.4 H25", Tone.None, Tone.Line), ("M3,9 H13.4 V19 H3 Z", Tone.Green, Tone.None), ("M4.4,17.4 L7.4,13.4 L9.4,15.8 L10.6,14.6 L12.2,17.4", Tone.None, Tone.White)],
        // Traer adelante
        ["\ue883"] = [("M11,11 H25 V25 H11 Z", Tone.Tint, Tone.Line), ("M3,3 H18 V18 H3 Z", Tone.Blue, Tone.None), ("M10.5,14 V7.4 M7.6,10 L10.5,7 L13.4,10", Tone.None, Tone.White)],
        // Enviar atrás
        ["\ue882"] = [("M3,3 H18 V18 H3 Z", Tone.Blue, Tone.None), ("M10,10 H25 V25 H10 Z", Tone.Card, Tone.Line), ("M17.5,13.8 V20.6 M14.6,18 L17.5,21 L20.4,18", Tone.None, Tone.Line)],
        // Agrupar
        ["\ue65b"] = [("M4,4 H24 V24 H4 Z", Tone.None, Tone.Line), ("M8,8 H15.4 V15.4 H8 Z", Tone.Blue, Tone.None), ("M12.4,16.6 A4,4 0 1 0 20.4,16.6 A4,4 0 1 0 12.4,16.6 Z", Tone.Sun, Tone.None), ("M2.4,2.4 H5.6 V5.6 H2.4 Z M22.4,2.4 H25.6 V5.6 H22.4 Z M2.4,22.4 H5.6 V25.6 H2.4 Z M22.4,22.4 H25.6 V25.6 H22.4 Z", Tone.Card, Tone.Line)],

        // ---- Encabezado y pie ----
        // Número de página
        ["\ue9ef"] = [(Page, Tone.Tint, Tone.Line), (Fold, Tone.None, Tone.Line), ("M12.2,12.4 L11.2,21 M16.8,12.4 L15.8,21 M9.8,15.2 H18.6 M9.4,18.4 H18.2", Tone.None, Tone.Blue)],
        // Ir al encabezado
        ["\ue25a"] = [("M4,3 H24 V25 H4 Z", Tone.Tint, Tone.None), ("M4,3 H24 V9 H4 Z", Tone.Blue, Tone.None), ("M4,3 H24 V25 H4 Z", Tone.None, Tone.Line), ("M14,21.4 V12.8 M10.4,16 L14,12.4 L17.6,16", Tone.None, Tone.Green)],
        // Ir al pie
        ["\ue258"] = [("M4,3 H24 V25 H4 Z", Tone.Tint, Tone.None), ("M4,19 H24 V25 H4 Z", Tone.Blue, Tone.None), ("M4,3 H24 V25 H4 Z", Tone.None, Tone.Line), ("M14,6.6 V15.2 M10.4,12 L14,15.6 L17.6,12", Tone.None, Tone.Green)],
        // Vincular al anterior
        ["\ue157"] = [("M12.4,19.4 L10.4,21.4 A4.6,4.6 0 0 1 3.9,14.9 L8.2,10.6 A4.6,4.6 0 0 1 14.7,10.6", Tone.None, Tone.Line), ("M15.6,8.6 L17.6,6.6 A4.6,4.6 0 0 1 24.1,13.1 L19.8,17.4 A4.6,4.6 0 0 1 13.3,17.4", Tone.None, Tone.Blue)],

        // ---- Tablas ----
        // Bordes
        ["\ue228"] = [("M4,4 H24 V24 H4 Z", Tone.Tint, Tone.None), ("M14,4 V24 M4,14 H24", Tone.None, Tone.Blue), ("M4,4 H24 V24 H4 Z", Tone.None, Tone.Line)],
        // Seleccionar
        ["\ue3ec"] = [("M3.5,8 V3.5 H8 M12,3.5 H16 M20,3.5 H24.5 V8 M24.5,12 V14 M3.5,12 V16 M3.5,20 V24.5 H8", Tone.None, Tone.Line), ("M11.4,10.6 L24.6,15.4 L19.2,18 L24.2,23 L21.8,25.4 L16.8,20.4 L14.4,25 Z", Tone.Blue, Tone.None)],
        // Eliminar
        ["\ue872"] = [("M6,8.6 H22 L20.8,23.4 A1.8,1.8 0 0 1 19,25 H9 A1.8,1.8 0 0 1 7.2,23.4 Z", Tone.Tint, Tone.Line), ("M11.6,12.6 V21 M16.4,12.6 V21", Tone.None, Tone.Line), ("M3.6,5 H24.4 V8.6 H3.6 Z M10.6,2.6 H17.4 V5 H10.6 Z", Tone.Red, Tone.None)],
        // Insertar arriba
        ["\uf423"] = [("M3,12 H25 V25 H3 Z", Tone.Card, Tone.None), ("M3,12 H25 V25 H3 Z M3,18.5 H25 M14,12 V25", Tone.None, Tone.Line), ("M3,3 H25 V9.4 H3 Z", Tone.Green, Tone.None), ("M14,4.2 V8.2 M12,6.2 H16", Tone.None, Tone.White)],
        // Ordenar
        ["\ue164"] = [("M3,12 L6.8,3.4 L10.6,12 M4.3,9.2 H9.3", Tone.None, Tone.Blue), ("M3.4,16 H10.2 L3.4,24.6 H10.2", Tone.None, Tone.Red), ("M19,4 V24 M14.8,19.8 L19,24.2 L23.2,19.8", Tone.None, Tone.Line)],
        // Repetir las filas de título
        ["\ue8ee"] = [("M3,3 H25 V25 H3 Z", Tone.Card, Tone.None), ("M3,3 H25 V8 H3 Z M3,15 H25 V20 H3 Z", Tone.Blue, Tone.None), ("M3,3 H25 V25 H3 Z M3,8 H25 M3,15 H25 M3,20 H25", Tone.None, Tone.Line)],
        // Fórmula de la tabla
        ["\ue429"] = [("M13,4 C9.6,3.4 9,5.8 8.6,8.4 L6.4,21 C6,23.6 5,24.8 2.6,24.2 M4.6,11 H12", Tone.None, Tone.Line), ("M15.6,12.6 L23.8,22.6 M23.8,12.6 L15.6,22.6", Tone.None, Tone.Red)],

        // ---- PDF ----
        // Resaltar
        ["\ue6d1"] = [("M3,21.4 H25 V25.4 H3 Z", Tone.Sun, Tone.None), ("M8.2,18.4 L6.6,14.4 L17,3.6 L23.6,10.2 L12.8,20.4 Z", Tone.Tint, Tone.Line), ("M6.6,14.4 L12.8,20.4 L8.6,20.4 L5.4,18.6 Z", Tone.Sun, Tone.Line)],
        // Editar el original
        ["\uf1c3"] = [(Page, Tone.Tint, Tone.Line), (Fold, Tone.None, Tone.Line), ("M9.4,13 H13.6 M9.4,16.6 H12", Tone.None, Tone.Blue), (Pencil, Tone.Sun, Tone.Line)],
        // Rehacer como documento
        ["\ue5d5"] = [(Page, Tone.Tint, Tone.Line), (Fold, Tone.None, Tone.Line), ("M18.4,15.4 A4.6,4.6 0 1 0 18.6,18.6 M18.8,12 V15.8 H15", Tone.None, Tone.Green)],
        // Dibujo a mano
        ["\ue746"] = [("M3,22 C6,12 9,12 9.4,17 C9.8,22 13,20.6 14,17.4", Tone.None, Tone.Blue), (Pencil, Tone.Sun, Tone.Line)],
        // Página en blanco
        ["\ue89c"] = [(Page, Tone.Tint, Tone.Line), (Fold, Tone.None, Tone.Line), (Badge, Tone.Green, Tone.None), (BadgePlus, Tone.None, Tone.White)],
        // Páginas de otro PDF
        ["\ueaf3"] = [("M11,3 H25 V20 H11 Z", Tone.Red, Tone.None), ("M4,8 H18 V25 H4 Z", Tone.Card, Tone.Line), ("M11,12.4 V20.6 M6.9,16.5 H15.1", Tone.None, Tone.Green)],
        // Girar
        ["\ue41a"] = [("M4,11 H17 V25 H4 Z", Tone.Tint, Tone.Line), ("M11,5.6 H15.6 A7,7 0 0 1 22.6,12.6 V17 M19,13.8 L22.6,17.4 L26.2,13.8", Tone.None, Tone.Green)],
        // Unir
        ["\ueb98"] = [("M3,3 H14 V14 H3 Z", Tone.Blue, Tone.None), ("M14,14 H25 V25 H14 Z", Tone.Sun, Tone.None), ("M24,4 L17.6,10.4 M17.6,5.6 V10.4 H22.4 M4,24 L10.4,17.6 M10.4,22.4 V17.6 H5.6", Tone.None, Tone.Line)],
        // Extraer
        ["\ue0b6"] = [("M4,3 H18 V25 H4 Z", Tone.Tint, Tone.Line), ("M11,14 H25 M21,10 L25.2,14 L21,18", Tone.None, Tone.Green)],
        // Llenar los campos
        ["\ue890"] = [("M2.5,8 H25.5 V20 H2.5 Z", Tone.Tint, Tone.Line), ("M6.4,14 H12.6", Tone.None, Tone.Line), ("M17,4.4 H21 M17,23.6 H21 M19,4.4 V23.6", Tone.None, Tone.Blue)],
        // Marca
        ["\ue5ca"] = [("M4,4 H24 V24 H4 Z", Tone.Tint, Tone.Line), ("M8.6,14.4 L12.6,18.4 L20,9.6", Tone.None, Tone.Green)],
    };

    private static readonly Dictionary<string, (Geometry Shape, Tone Fill, Tone Line)[]> Ready = new(StringComparer.Ordinal);

    /// <summary>Las piezas de un dibujo, de atrás adelante; <c>null</c> si ese símbolo no tiene.</summary>
    public static IReadOnlyList<(Geometry Shape, Tone Fill, Tone Line)>? Of(string? symbol) =>
        symbol is null || !Sources.TryGetValue(symbol, out var parts) ? null
        : Ready.TryGetValue(symbol, out var ready) ? ready
        : Ready[symbol] = [.. parts.Select(p => ((Geometry)StreamGeometry.Parse(p.Path), p.Fill, p.Line))];
}
