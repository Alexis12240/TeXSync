import 'dart:ui';

/// Modo de renderizado del documento en el pipeline `DisplayList` de Rust.
enum DocumentModeDto {
  word,
  powerpoint,
  pdf,
}

/// Tipo de primitiva de dibujo emitida por el motor de layout (HarfRust / OOXML).
enum DrawCommandKind {
  rect,
  text,
  math,
  image,
  line,
  bullet,
  callout,
}

/// Telemetría en vivo proveniente del núcleo Rust (CST -> IR -> Layout -> UI).
class LatencyMetricsDto {
  const LatencyMetricsDto({
    required this.cstMs,
    required this.irMs,
    required this.layoutMs,
    required this.fps,
    this.nodeCount = 0,
    this.syncEngine = 'DisplayList (HarfRust)',
  });

  final double cstMs;
  final double irMs;
  final double layoutMs;
  final double fps;
  final int nodeCount;
  final String syncEngine;

  double get totalPipelineMs => cstMs + irMs + layoutMs;

  LatencyMetricsDto copyWith({
    double? cstMs,
    double? irMs,
    double? layoutMs,
    double? fps,
    int? nodeCount,
    String? syncEngine,
  }) {
    return LatencyMetricsDto(
      cstMs: cstMs ?? this.cstMs,
      irMs: irMs ?? this.irMs,
      layoutMs: layoutMs ?? this.layoutMs,
      fps: fps ?? this.fps,
      nodeCount: nodeCount ?? this.nodeCount,
      syncEngine: syncEngine ?? this.syncEngine,
    );
  }
}

/// Comando individual de dibujo espejado de `texsync_layout::DrawCommand`.
class DrawCommandDto {
  const DrawCommandDto({
    required this.id,
    required this.nodeId,
    required this.kind,
    required this.x,
    required this.y,
    required this.width,
    required this.height,
    this.text,
    this.fontFamily = 'Georgia',
    this.fontSize = 11.0,
    this.fontWeight = 400,
    this.italic = false,
    this.fillColor,
    this.strokeColor,
    this.strokeWidth = 1.0,
    this.cornerRadius = 0.0,
    this.textAlign = 'left',
    this.sourceLine,
  });

  final String id;
  final String nodeId;
  final DrawCommandKind kind;
  final double x;
  final double y;
  final double width;
  final double height;
  final String? text;
  final String fontFamily;
  final double fontSize;
  final int fontWeight;
  final bool italic;
  final int? fillColor;
  final int? strokeColor;
  final double strokeWidth;
  final double cornerRadius;
  final String textAlign;
  final int? sourceLine;

  Rect get bounds => Rect.fromLTWH(x, y, width, height);

  bool hitTest(Offset logicalPagePoint) => bounds.contains(logicalPagePoint);

  DrawCommandDto copyWith({
    String? id,
    String? nodeId,
    DrawCommandKind? kind,
    double? x,
    double? y,
    double? width,
    double? height,
    String? text,
    String? fontFamily,
    double? fontSize,
    int? fontWeight,
    bool? italic,
    int? fillColor,
    int? strokeColor,
    double? strokeWidth,
    double? cornerRadius,
    String? textAlign,
    int? sourceLine,
  }) {
    return DrawCommandDto(
      id: id ?? this.id,
      nodeId: nodeId ?? this.nodeId,
      kind: kind ?? this.kind,
      x: x ?? this.x,
      y: y ?? this.y,
      width: width ?? this.width,
      height: height ?? this.height,
      text: text ?? this.text,
      fontFamily: fontFamily ?? this.fontFamily,
      fontSize: fontSize ?? this.fontSize,
      fontWeight: fontWeight ?? this.fontWeight,
      italic: italic ?? this.italic,
      fillColor: fillColor ?? this.fillColor,
      strokeColor: strokeColor ?? this.strokeColor,
      strokeWidth: strokeWidth ?? this.strokeWidth,
      cornerRadius: cornerRadius ?? this.cornerRadius,
      textAlign: textAlign ?? this.textAlign,
      sourceLine: sourceLine ?? this.sourceLine,
    );
  }
}

/// Página o diapositiva individual en coordenadas lógicas (puntos tipográficos, 72 pt = 1 in).
class DisplayPageDto {
  const DisplayPageDto({
    required this.pageIndex,
    required this.title,
    required this.widthPt,
    required this.heightPt,
    this.marginTopPt = 72.0,
    this.marginBottomPt = 72.0,
    this.marginLeftPt = 72.0,
    this.marginRightPt = 72.0,
    this.backgroundColor = 0xFFFFFFFF,
    this.commands = const [],
    this.speakerNotes = '',
  });

  final int pageIndex;
  final String title;
  final double widthPt;
  final double heightPt;
  final double marginTopPt;
  final double marginBottomPt;
  final double marginLeftPt;
  final double marginRightPt;
  final int backgroundColor;
  final List<DrawCommandDto> commands;
  final String speakerNotes;

  Size get size => Size(widthPt, heightPt);

  Rect get contentRect => Rect.fromLTRB(
        marginLeftPt,
        marginTopPt,
        widthPt - marginRightPt,
        heightPt - marginBottomPt,
      );

  DisplayPageDto copyWith({
    int? pageIndex,
    String? title,
    double? widthPt,
    double? heightPt,
    double? marginTopPt,
    double? marginBottomPt,
    double? marginLeftPt,
    double? marginRightPt,
    int? backgroundColor,
    List<DrawCommandDto>? commands,
    String? speakerNotes,
  }) {
    return DisplayPageDto(
      pageIndex: pageIndex ?? this.pageIndex,
      title: title ?? this.title,
      widthPt: widthPt ?? this.widthPt,
      heightPt: heightPt ?? this.heightPt,
      marginTopPt: marginTopPt ?? this.marginTopPt,
      marginBottomPt: marginBottomPt ?? this.marginBottomPt,
      marginLeftPt: marginLeftPt ?? this.marginLeftPt,
      marginRightPt: marginRightPt ?? this.marginRightPt,
      backgroundColor: backgroundColor ?? this.backgroundColor,
      commands: commands ?? this.commands,
      speakerNotes: speakerNotes ?? this.speakerNotes,
    );
  }
}

/// Lista de despliegue completa generada por el núcleo Rust para renderizado inmediato.
class DisplayListDto {
  const DisplayListDto({
    required this.documentId,
    required this.title,
    required this.mode,
    required this.revision,
    required this.pages,
    required this.metrics,
  });

  final String documentId;
  final String title;
  final DocumentModeDto mode;
  final int revision;
  final List<DisplayPageDto> pages;
  final LatencyMetricsDto metrics;

  DisplayListDto copyWith({
    String? documentId,
    String? title,
    DocumentModeDto? mode,
    int? revision,
    List<DisplayPageDto>? pages,
    LatencyMetricsDto? metrics,
  }) {
    return DisplayListDto(
      documentId: documentId ?? this.documentId,
      title: title ?? this.title,
      mode: mode ?? this.mode,
      revision: revision ?? this.revision,
      pages: pages ?? this.pages,
      metrics: metrics ?? this.metrics,
    );
  }

  /// Constructor demo para pruebas interactivas de documento Word (Carta 612x792 pt) sin FFI.
  factory DisplayListDto.demoWord() {
    return const DisplayListDto(
      documentId: 'doc_texsync_v4_paper',
      title: 'Control PID en Sistemas Mecatrónicos.docx',
      mode: DocumentModeDto.word,
      revision: 42,
      metrics: LatencyMetricsDto(
        cstMs: 1.4,
        irMs: 0.9,
        layoutMs: 2.3,
        fps: 60.0,
        nodeCount: 184,
        syncEngine: 'DisplayList (HarfRust)',
      ),
      pages: [
        DisplayPageDto(
          pageIndex: 0,
          title: 'Página 1 — Introducción y Modelo Dinámico',
          widthPt: 612,
          heightPt: 792,
          commands: [
            DrawCommandDto(
              id: 'w_p1_header',
              nodeId: 'header_running',
              kind: DrawCommandKind.text,
              x: 72,
              y: 36,
              width: 468,
              height: 16,
              text: 'TeXSync v4 · Borrador Técnico OOXML <-> LaTeX',
              fontFamily: 'Segoe UI',
              fontSize: 8.5,
              fillColor: 0xFF6B7280,
              textAlign: 'right',
              sourceLine: 1,
            ),
            DrawCommandDto(
              id: 'w_p1_title',
              nodeId: 'doc_title',
              kind: DrawCommandKind.text,
              x: 72,
              y: 78,
              width: 468,
              height: 52,
              text:
                  'Diseño e Implementación de Control PID Discreto en Actuadores de Corriente Continua',
              fontFamily: 'Georgia',
              fontSize: 17.5,
              fontWeight: 700,
              fillColor: 0xFF111827,
              textAlign: 'center',
              sourceLine: 5,
            ),
            DrawCommandDto(
              id: 'w_p1_authors',
              nodeId: 'doc_authors',
              kind: DrawCommandKind.text,
              x: 72,
              y: 136,
              width: 468,
              height: 22,
              text:
                  'O. A. Díaz Pérez · Ingeniería Mecatrónica, Instituto Tecnológico de Cancún',
              fontFamily: 'Georgia',
              fontSize: 10.0,
              italic: true,
              fillColor: 0xFF4B5563,
              textAlign: 'center',
              sourceLine: 7,
            ),
            DrawCommandDto(
              id: 'w_p1_rule',
              nodeId: 'title_rule',
              kind: DrawCommandKind.line,
              x: 72,
              y: 168,
              width: 468,
              height: 1,
              strokeColor: 0xFFD1D5DB,
              strokeWidth: 1.0,
              sourceLine: 9,
            ),
            DrawCommandDto(
              id: 'w_p1_abstract',
              nodeId: 'callout_abstract',
              kind: DrawCommandKind.callout,
              x: 72,
              y: 184,
              width: 468,
              height: 78,
              text:
                  'Resumen — Se presenta una arquitectura bidireccional que sincroniza ecuaciones matemáticas OMML y LaTeX en tiempo real con latencia inferior a 5 ms mediante un núcleo modular en Rust y renderizado nativo por DisplayList.',
              fontFamily: 'Georgia',
              fontSize: 9.8,
              fillColor: 0xFFF3F6FC,
              strokeColor: 0xFF1A56DB,
              cornerRadius: 6,
              sourceLine: 12,
            ),
            DrawCommandDto(
              id: 'w_p1_sec1',
              nodeId: 'sec_1_intro',
              kind: DrawCommandKind.text,
              x: 72,
              y: 282,
              width: 468,
              height: 24,
              text: '1. Formulación Dinámica del Actuador',
              fontFamily: 'Segoe UI',
              fontSize: 13.0,
              fontWeight: 700,
              fillColor: 0xFF1E3A8A,
              sourceLine: 18,
            ),
            DrawCommandDto(
              id: 'w_p1_body1',
              nodeId: 'para_1',
              kind: DrawCommandKind.text,
              x: 72,
              y: 312,
              width: 468,
              height: 74,
              text:
                  'Considerando un motor de corriente continua con caja reductora acoplada y puente H de potencia, el par electromagnético efectivo equilibra la inercia rotacional J, el amortiguamiento viscoso b y la perturbación de carga externa. La ley de control proporcional-integral-derivativa en tiempo continuo se expresa como:',
              fontFamily: 'Georgia',
              fontSize: 10.5,
              fillColor: 0xFF1F2937,
              textAlign: 'justify',
              sourceLine: 21,
            ),
            DrawCommandDto(
              id: 'w_p1_eq1',
              nodeId: 'eq_pid_law',
              kind: DrawCommandKind.math,
              x: 92,
              y: 398,
              width: 428,
              height: 54,
              text: 'u(t) = K_p e(t) + K_i ∫₀ᵗ e(τ) dτ + K_d (de(t) / dt)      (1)',
              fontFamily: 'Georgia',
              fontSize: 12.0,
              italic: true,
              fillColor: 0xFFF8FAFC,
              strokeColor: 0xFFCBD5E1,
              cornerRadius: 6,
              textAlign: 'center',
              sourceLine: 28,
            ),
            DrawCommandDto(
              id: 'w_p1_body2',
              nodeId: 'para_2',
              kind: DrawCommandKind.text,
              x: 72,
              y: 468,
              width: 468,
              height: 62,
              text:
                  'Al discretizar (1) mediante aproximación trapezoidal (Tustin) con período de muestreo T_s = 10 ms, el controlador mantiene estabilidad robusta frente a saturación PWM y elimina el error en estado estacionario [Ogata, 2010; Åström & Hägglund, 2006].',
              fontFamily: 'Georgia',
              fontSize: 10.5,
              fillColor: 0xFF1F2937,
              textAlign: 'justify',
              sourceLine: 34,
            ),
            DrawCommandDto(
              id: 'w_p1_fig1',
              nodeId: 'fig_step_response',
              kind: DrawCommandKind.image,
              x: 96,
              y: 546,
              width: 420,
              height: 146,
              text: 'Figura 1: Respuesta al escalón con anti-windup (T_s = 10 ms)',
              fontFamily: 'Segoe UI',
              fontSize: 9.5,
              fillColor: 0xFFF9FAFB,
              strokeColor: 0xFF94A3B8,
              cornerRadius: 6,
              sourceLine: 41,
            ),
            DrawCommandDto(
              id: 'w_p1_footer',
              nodeId: 'footer_p1',
              kind: DrawCommandKind.text,
              x: 72,
              y: 744,
              width: 468,
              height: 16,
              text: '1',
              fontFamily: 'Segoe UI',
              fontSize: 9.0,
              fillColor: 0xFF6B7280,
              textAlign: 'center',
            ),
          ],
        ),
        DisplayPageDto(
          pageIndex: 1,
          title: 'Página 2 — Resultados y Referencias',
          widthPt: 612,
          heightPt: 792,
          commands: [
            DrawCommandDto(
              id: 'w_p2_sec2',
              nodeId: 'sec_2_results',
              kind: DrawCommandKind.text,
              x: 72,
              y: 78,
              width: 468,
              height: 24,
              text: '2. Validación Experimental y Métricas de Sincronización',
              fontFamily: 'Segoe UI',
              fontSize: 13.0,
              fontWeight: 700,
              fillColor: 0xFF1E3A8A,
              sourceLine: 52,
            ),
            DrawCommandDto(
              id: 'w_p2_b1',
              nodeId: 'bullet_1',
              kind: DrawCommandKind.bullet,
              x: 84,
              y: 114,
              width: 456,
              height: 28,
              text: 'Sobrepaso máximo reducido de 18.4% a 3.1% con derivada filtrada.',
              fontFamily: 'Georgia',
              fontSize: 10.5,
              fillColor: 0xFF1F2937,
              sourceLine: 55,
            ),
            DrawCommandDto(
              id: 'w_p2_b2',
              nodeId: 'bullet_2',
              kind: DrawCommandKind.bullet,
              x: 84,
              y: 146,
              width: 456,
              height: 28,
              text: 'Tiempo de asentamiento t_s = 0.42 s bajo carga nominal de 2.5 kg·cm.',
              fontFamily: 'Georgia',
              fontSize: 10.5,
              fillColor: 0xFF1F2937,
              sourceLine: 56,
            ),
            DrawCommandDto(
              id: 'w_p2_b3',
              nodeId: 'bullet_3',
              kind: DrawCommandKind.bullet,
              x: 84,
              y: 178,
              width: 456,
              height: 28,
              text: 'Conversión LaTeX -> OMML sin pérdida de estructura en 1.4 ms.',
              fontFamily: 'Georgia',
              fontSize: 10.5,
              fillColor: 0xFF1F2937,
              sourceLine: 57,
            ),
            DrawCommandDto(
              id: 'w_p2_sec3',
              nodeId: 'sec_3_refs',
              kind: DrawCommandKind.text,
              x: 72,
              y: 230,
              width: 468,
              height: 24,
              text: '3. Referencias',
              fontFamily: 'Segoe UI',
              fontSize: 13.0,
              fontWeight: 700,
              fillColor: 0xFF1E3A8A,
              sourceLine: 64,
            ),
            DrawCommandDto(
              id: 'w_p2_ref1',
              nodeId: 'ref_ogata',
              kind: DrawCommandKind.text,
              x: 72,
              y: 262,
              width: 468,
              height: 36,
              text:
                  '[1] K. Ogata, Modern Control Engineering, 5th ed. Upper Saddle River, NJ: Prentice Hall, 2010.',
              fontFamily: 'Georgia',
              fontSize: 9.8,
              fillColor: 0xFF374151,
              sourceLine: 66,
            ),
            DrawCommandDto(
              id: 'w_p2_ref2',
              nodeId: 'ref_astrom',
              kind: DrawCommandKind.text,
              x: 72,
              y: 302,
              width: 468,
              height: 36,
              text:
                  '[2] K. J. Åström and T. Hägglund, Advanced PID Control. Research Triangle Park, NC: ISA, 2006.',
              fontFamily: 'Georgia',
              fontSize: 9.8,
              fillColor: 0xFF374151,
              sourceLine: 67,
            ),
            DrawCommandDto(
              id: 'w_p2_footer',
              nodeId: 'footer_p2',
              kind: DrawCommandKind.text,
              x: 72,
              y: 744,
              width: 468,
              height: 16,
              text: '2',
              fontFamily: 'Segoe UI',
              fontSize: 9.0,
              fillColor: 0xFF6B7280,
              textAlign: 'center',
            ),
          ],
        ),
      ],
    );
  }

  /// Constructor demo para diapositivas PowerPoint / Beamer 16:9 (960x540 pt).
  factory DisplayListDto.demoPowerPoint() {
    return const DisplayListDto(
      documentId: 'deck_texsync_v4_beamer',
      title: 'TeXSync_v4_Arquitectura.pptx',
      mode: DocumentModeDto.powerpoint,
      revision: 17,
      metrics: LatencyMetricsDto(
        cstMs: 1.1,
        irMs: 0.7,
        layoutMs: 1.9,
        fps: 60.0,
        nodeCount: 96,
        syncEngine: 'DisplayList (Beamer <-> PPTX)',
      ),
      pages: [
        DisplayPageDto(
          pageIndex: 0,
          title: 'Portada — TeXSync v4',
          widthPt: 960,
          heightPt: 540,
          marginTopPt: 36,
          marginBottomPt: 36,
          marginLeftPt: 48,
          marginRightPt: 48,
          backgroundColor: 0xFF0F172A,
          speakerNotes:
              r'\note{Presentar el objetivo central de TeXSync v4: edición bidireccional en tiempo real entre LaTeX, Word y PowerPoint sin perder fidelidad tipográfica.}',
          commands: [
            DrawCommandDto(
              id: 's1_accent',
              nodeId: 'slide1_bar',
              kind: DrawCommandKind.rect,
              x: 0,
              y: 0,
              width: 14,
              height: 540,
              fillColor: 0xFF3B82F6,
            ),
            DrawCommandDto(
              id: 's1_kicker',
              nodeId: 'slide1_kicker',
              kind: DrawCommandKind.text,
              x: 68,
              y: 120,
              width: 820,
              height: 28,
              text: 'ARQUITECTURA MODULAR RUST 2024 + FLUTTER MATERIAL 3',
              fontFamily: 'Segoe UI',
              fontSize: 13,
              fontWeight: 600,
              fillColor: 0xFF93C5FD,
              sourceLine: 10,
            ),
            DrawCommandDto(
              id: 's1_title',
              nodeId: 'slide1_title',
              kind: DrawCommandKind.text,
              x: 68,
              y: 162,
              width: 820,
              height: 112,
              text: 'TeXSync v4: Sincronización Nativa\nLaTeX · Word · PowerPoint',
              fontFamily: 'Segoe UI',
              fontSize: 38,
              fontWeight: 700,
              fillColor: 0xFFF8FAFC,
              sourceLine: 12,
            ),
            DrawCommandDto(
              id: 's1_subtitle',
              nodeId: 'slide1_sub',
              kind: DrawCommandKind.text,
              x: 68,
              y: 298,
              width: 760,
              height: 54,
              text:
                  'Pipeline incremental CST -> IR -> DisplayList con latencia sub-5 ms y soporte completo de ecuaciones OMML.',
              fontFamily: 'Segoe UI',
              fontSize: 18,
              fillColor: 0xFFCBD5E1,
              sourceLine: 15,
            ),
            DrawCommandDto(
              id: 's1_footer',
              nodeId: 'slide1_footer',
              kind: DrawCommandKind.text,
              x: 68,
              y: 468,
              width: 820,
              height: 24,
              text: 'Instituto Tecnológico de Cancún · Diciembre 2026',
              fontFamily: 'Segoe UI',
              fontSize: 12.5,
              fillColor: 0xFF94A3B8,
            ),
          ],
        ),
        DisplayPageDto(
          pageIndex: 1,
          title: 'Pipeline de 8 Crates en Rust',
          widthPt: 960,
          heightPt: 540,
          marginTopPt: 36,
          marginBottomPt: 36,
          marginLeftPt: 48,
          marginRightPt: 48,
          backgroundColor: 0xFFFFFFFF,
          speakerNotes:
              r'\note{Destacar que tree-sitter-latex y automerge permiten ediciones incrementales sin reparsear el documento completo.}',
          commands: [
            DrawCommandDto(
              id: 's2_header_bar',
              nodeId: 'slide2_header',
              kind: DrawCommandKind.rect,
              x: 0,
              y: 0,
              width: 960,
              height: 76,
              fillColor: 0xFF1E3A8A,
            ),
            DrawCommandDto(
              id: 's2_title',
              nodeId: 'slide2_title',
              kind: DrawCommandKind.text,
              x: 48,
              y: 22,
              width: 864,
              height: 36,
              text: 'Pipeline Incremental: CST -> IR -> DisplayList',
              fontFamily: 'Segoe UI',
              fontSize: 24,
              fontWeight: 700,
              fillColor: 0xFFFFFFFF,
              sourceLine: 26,
            ),
            DrawCommandDto(
              id: 's2_card1',
              nodeId: 'slide2_card_parser',
              kind: DrawCommandKind.callout,
              x: 48,
              y: 112,
              width: 270,
              height: 170,
              text:
                  '1. Parser Incremental\n\ntree-sitter-latex analiza cambios en 1.1 ms preservando comentarios y macros.',
              fontFamily: 'Segoe UI',
              fontSize: 14,
              fillColor: 0xFFEFF6FF,
              strokeColor: 0xFF2563EB,
              cornerRadius: 10,
              sourceLine: 30,
            ),
            DrawCommandDto(
              id: 's2_card2',
              nodeId: 'slide2_card_ir',
              kind: DrawCommandKind.callout,
              x: 345,
              y: 112,
              width: 270,
              height: 170,
              text:
                  '2. IR + CRDT (Automerge)\n\nUnifica nodos OOXML, OMML y Beamer con resolución libre de conflictos.',
              fontFamily: 'Segoe UI',
              fontSize: 14,
              fillColor: 0xFFF0FDF4,
              strokeColor: 0xFF16A34A,
              cornerRadius: 10,
              sourceLine: 33,
            ),
            DrawCommandDto(
              id: 's2_card3',
              nodeId: 'slide2_card_layout',
              kind: DrawCommandKind.callout,
              x: 642,
              y: 112,
              width: 270,
              height: 170,
              text:
                  '3. HarfRust DisplayList\n\nEmite primitivas listas para CustomPainter a 60 FPS vía flutter_rust_bridge.',
              fontFamily: 'Segoe UI',
              fontSize: 14,
              fillColor: 0xFFFAF5FF,
              strokeColor: 0xFF7C3AED,
              cornerRadius: 10,
              sourceLine: 36,
            ),
            DrawCommandDto(
              id: 's2_eq',
              nodeId: 'slide2_math',
              kind: DrawCommandKind.math,
              x: 110,
              y: 330,
              width: 740,
              height: 82,
              text: 'T_total = T_CST (1.1 ms) + T_IR (0.7 ms) + T_Layout (1.9 ms) < 16.6 ms',
              fontFamily: 'Georgia',
              fontSize: 18,
              italic: true,
              fillColor: 0xFFF8FAFC,
              strokeColor: 0xFFCBD5E1,
              cornerRadius: 8,
              textAlign: 'center',
              sourceLine: 40,
            ),
            DrawCommandDto(
              id: 's2_footer',
              nodeId: 'slide2_footer',
              kind: DrawCommandKind.text,
              x: 48,
              y: 492,
              width: 864,
              height: 22,
              text: 'TeXSync v4 · Diapositiva 2 / 3',
              fontFamily: 'Segoe UI',
              fontSize: 11,
              fillColor: 0xFF64748B,
              textAlign: 'right',
            ),
          ],
        ),
        DisplayPageDto(
          pageIndex: 2,
          title: 'Comparativa de Motores PDF',
          widthPt: 960,
          heightPt: 540,
          marginTopPt: 36,
          marginBottomPt: 36,
          marginLeftPt: 48,
          marginRightPt: 48,
          backgroundColor: 0xFFFFFFFF,
          speakerNotes:
              r'\note{Explicar cuándo conviene Office Fiel (DisplayList) frente a Office COM o TinyTeX pdfLaTeX para entregas finales.}',
          commands: [
            DrawCommandDto(
              id: 's3_header_bar',
              nodeId: 'slide3_header',
              kind: DrawCommandKind.rect,
              x: 0,
              y: 0,
              width: 960,
              height: 76,
              fillColor: 0xFF0F766E,
            ),
            DrawCommandDto(
              id: 's3_title',
              nodeId: 'slide3_title',
              kind: DrawCommandKind.text,
              x: 48,
              y: 22,
              width: 864,
              height: 36,
              text: 'Motores de Salida y SyncTeX Bidireccional',
              fontFamily: 'Segoe UI',
              fontSize: 24,
              fontWeight: 700,
              fillColor: 0xFFFFFFFF,
              sourceLine: 48,
            ),
            DrawCommandDto(
              id: 's3_b1',
              nodeId: 'slide3_b1',
              kind: DrawCommandKind.bullet,
              x: 64,
              y: 124,
              width: 820,
              height: 44,
              text:
                  'Office Fiel (DisplayList): vista previa instantánea multiplataforma con hitTest por nodo.',
              fontFamily: 'Segoe UI',
              fontSize: 17,
              fillColor: 0xFF0F172A,
              sourceLine: 51,
            ),
            DrawCommandDto(
              id: 's3_b2',
              nodeId: 'slide3_b2',
              kind: DrawCommandKind.bullet,
              x: 64,
              y: 184,
              width: 820,
              height: 44,
              text:
                  'Office COM: exportación fiel en Windows usando el motor nativo de Microsoft Office.',
              fontFamily: 'Segoe UI',
              fontSize: 17,
              fillColor: 0xFF0F172A,
              sourceLine: 53,
            ),
            DrawCommandDto(
              id: 's3_b3',
              nodeId: 'slide3_b3',
              kind: DrawCommandKind.bullet,
              x: 64,
              y: 244,
              width: 820,
              height: 44,
              text:
                  'TinyTeX (pdfLaTeX / LuaLaTeX): compilación académica lista para publicación con SyncTeX.',
              fontFamily: 'Segoe UI',
              fontSize: 17,
              fillColor: 0xFF0F172A,
              sourceLine: 55,
            ),
            DrawCommandDto(
              id: 's3_img',
              nodeId: 'slide3_diagram',
              kind: DrawCommandKind.image,
              x: 160,
              y: 316,
              width: 640,
              height: 150,
              text: 'Diagrama de sincronización SyncTeX <-> DisplayList',
              fontFamily: 'Segoe UI',
              fontSize: 13,
              fillColor: 0xFFF8FAFC,
              strokeColor: 0xFF94A3B8,
              cornerRadius: 8,
              sourceLine: 58,
            ),
            DrawCommandDto(
              id: 's3_footer',
              nodeId: 'slide3_footer',
              kind: DrawCommandKind.text,
              x: 48,
              y: 492,
              width: 864,
              height: 22,
              text: 'TeXSync v4 · Diapositiva 3 / 3',
              fontFamily: 'Segoe UI',
              fontSize: 11,
              fillColor: 0xFF64748B,
              textAlign: 'right',
            ),
          ],
        ),
      ],
    );
  }

  /// Constructor demo para el visor PDF con soporte SyncTeX.
  factory DisplayListDto.demoPdf() {
    final word = DisplayListDto.demoWord();
    return word.copyWith(
      documentId: 'pdf_texsync_v4_preview',
      title: 'Control_PID_Mecatronica.pdf',
      mode: DocumentModeDto.pdf,
      metrics: word.metrics.copyWith(syncEngine: 'Office Fiel (DisplayList)'),
    );
  }
}
