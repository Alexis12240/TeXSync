import 'package:flutter/material.dart';
import '../../theme/texsync_theme.dart';

/// Altura fija uniforme de la tarjeta Fluent Ribbon en todas las pestañas.
const double kTeXSyncRibbonBarHeight = 98.0;

/// Superficie documental activa en el panel enfocado.
enum TeXSyncSurfaceKind {
  word('Word (.docx)'),
  latex('LaTeX (.tex)'),
  pdf('PDF (.pdf)'),
  pptx('PowerPoint (.pptx)');

  const TeXSyncSurfaceKind(this.label);
  final String label;

  bool get isPresentation => this == TeXSyncSurfaceKind.pptx;
}

/// Pestañas disponibles en la cinta contextual (se filtran automáticamente según el modo).
enum TeXSyncRibbonTab {
  inicio('Inicio', false),
  insertar('Insertar', false),
  diseno('Diseño', false),
  disposicion('Disposición', false),
  referencias('Referencias', false),
  transiciones('Transiciones', true),
  animaciones('Animaciones', true),
  presentacion('Presentación', true),
  revisar('Revisar', false),
  vista('Vista', false);

  const TeXSyncRibbonTab(this.label, this.isPresentationOnly);
  final String label;
  final bool isPresentationOnly;
}

/// Comando estructurado emitido por cualquier botón, submenú o stepper de la cinta.
@immutable
class TeXSyncRibbonCommand {
  const TeXSyncRibbonCommand(this.id, {this.payload});
  final String id;
  final Object? payload;
}

/// Estado visual actual reflejado por los controles de la cinta (conectado a TeXSyncController).
@immutable
class TeXSyncRibbonState {
  const TeXSyncRibbonState({
    this.activeSurface = TeXSyncSurfaceKind.word,
    this.fontFamily = 'Newsreader',
    this.fontSize = 15,
    this.bold = false,
    this.italic = false,
    this.underline = false,
    this.strike = false,
    this.align = 'left',
    this.docStyle = 'academico',
    this.docClass = 'article',
    this.margin = 'normal',
    this.orientation = 'portrait',
    this.pageSize = 'A4',
    this.columns = 1,
    this.indentLeftCm = 0.0,
    this.indentRightCm = 0.0,
    this.spaceBeforePt = 0,
    this.spaceAfterPt = 10,
    this.watermark = '',
    this.pageColor = '',
    this.pageBorder = 'none',
    this.citeStyle = 'APA 7',
    this.showHeader = false,
    this.showFooter = false,
    this.showRuler = true,
    this.showGrid = false,
    this.showNav = true,
    this.showComments = false,
    this.trackChanges = false,
    this.showCaption = true,
    this.slideTheme = 'clean',
    this.slideRatio = '16:9',
    this.slideTransition = 'Desvanecer',
    this.zoomPercent = 100,
  });

  final TeXSyncSurfaceKind activeSurface;
  final String fontFamily;
  final int fontSize;
  final bool bold;
  final bool italic;
  final bool underline;
  final bool strike;
  final String align;
  final String docStyle;
  final String docClass;
  final String margin;
  final String orientation;
  final String pageSize;
  final int columns;
  final double indentLeftCm;
  final double indentRightCm;
  final int spaceBeforePt;
  final int spaceAfterPt;
  final String watermark;
  final String pageColor;
  final String pageBorder;
  final String citeStyle;
  final bool showHeader;
  final bool showFooter;
  final bool showRuler;
  final bool showGrid;
  final bool showNav;
  final bool showComments;
  final bool trackChanges;
  final bool showCaption;
  final String slideTheme;
  final String slideRatio;
  final String slideTransition;
  final int zoomPercent;
}

/// Cinta Fluent Ribbon contextual de altura fija uniforme (98px).
/// Se adapta automáticamente entre modo Documento (Word/LaTeX/PDF) y Presentación (PowerPoint).
class TeXSyncFluentRibbon extends StatefulWidget {
  const TeXSyncFluentRibbon({
    super.key,
    required this.ribbonState,
    required this.onCommand,
    this.initialTab = TeXSyncRibbonTab.inicio,
  });

  final TeXSyncRibbonState ribbonState;
  final ValueChanged<TeXSyncRibbonCommand> onCommand;
  final TeXSyncRibbonTab initialTab;

  @override
  State<TeXSyncFluentRibbon> createState() => _TeXSyncFluentRibbonState();
}

class _TeXSyncFluentRibbonState extends State<TeXSyncFluentRibbon> {
  late TeXSyncRibbonTab _activeTab;
  bool _collapsed = false;

  @override
  void initState() {
    super.initState();
    _activeTab = widget.initialTab;
  }

  List<TeXSyncRibbonTab> get _visibleTabs {
    if (widget.ribbonState.activeSurface.isPresentation) {
      return const [
        TeXSyncRibbonTab.inicio,
        TeXSyncRibbonTab.insertar,
        TeXSyncRibbonTab.diseno,
        TeXSyncRibbonTab.transiciones,
        TeXSyncRibbonTab.animaciones,
        TeXSyncRibbonTab.presentacion,
        TeXSyncRibbonTab.revisar,
        TeXSyncRibbonTab.vista,
      ];
    }
    return const [
      TeXSyncRibbonTab.inicio,
      TeXSyncRibbonTab.insertar,
      TeXSyncRibbonTab.diseno,
      TeXSyncRibbonTab.disposicion,
      TeXSyncRibbonTab.referencias,
      TeXSyncRibbonTab.revisar,
      TeXSyncRibbonTab.vista,
    ];
  }

  void _emit(String id, [Object? payload]) {
    widget.onCommand(TeXSyncRibbonCommand(id, payload: payload));
  }

  @override
  Widget build(BuildContext context) {
    final tokens = context.tsTokens;
    final tabs = _visibleTabs;
    final effectiveTab = tabs.contains(_activeTab) ? _activeTab : TeXSyncRibbonTab.inicio;
    final isSlides = widget.ribbonState.activeSurface.isPresentation;

    return Container(
      decoration: BoxDecoration(
        color: tokens.bgChrome,
        border: Border(
          bottom: BorderSide(color: tokens.borderHairline, width: 1),
        ),
      ),
      padding: const EdgeInsets.fromLTRB(10, 2, 10, 8),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          // --- FILA DE PESTAÑAS + PILL DE MODO ACTIVO ---
          Padding(
            padding: const EdgeInsets.fromLTRB(4, 0, 4, 5),
            child: Row(
              children: [
                Expanded(
                  child: SingleChildScrollView(
                    scrollDirection: Axis.horizontal,
                    child: Row(
                      children: tabs.map((tab) {
                        final active = tab == effectiveTab;
                        return _RibbonTabButton(
                          tokens: tokens,
                          label: tab.label,
                          active: active,
                          contextual: tab.isPresentationOnly,
                          onTap: () => setState(() {
                            _activeTab = tab;
                            _collapsed = false;
                          }),
                        );
                      }).toList(),
                    ),
                  ),
                ),
                const SizedBox(width: 8),
                Container(
                  padding: const EdgeInsets.symmetric(horizontal: 9, vertical: 3),
                  decoration: BoxDecoration(
                    color: tokens.accentSoft,
                    borderRadius: BorderRadius.circular(999),
                  ),
                  child: Text(
                    isSlides
                        ? 'Modo: Presentación (PowerPoint)'
                        : 'Modo: Documento (${widget.ribbonState.activeSurface.label})',
                    style: TextStyle(
                      fontFamily: tokens.uiFontFamily,
                      fontSize: 11.5,
                      fontWeight: FontWeight.w600,
                      color: tokens.accentPrimary,
                    ),
                  ),
                ),
                const SizedBox(width: 6),
                _RibbonSmallButton(
                  tokens: tokens,
                  label: _collapsed ? 'Expandir' : 'Contraer',
                  onTap: () => setState(() => _collapsed = !_collapsed),
                ),
              ],
            ),
          ),

          // --- TARJETA FLOTANTE FLUENT RIBBON (ALTURA FIJA EXACTA: 98px) ---
          if (!_collapsed)
            Container(
              height: kTeXSyncRibbonBarHeight,
              width: double.infinity,
              decoration: BoxDecoration(
                color: tokens.bgSurface,
                borderRadius: BorderRadius.circular(8),
                border: Border.all(color: tokens.borderHairline, width: 1),
                boxShadow: tokens.ribbonShadow,
              ),
              padding: const EdgeInsets.fromLTRB(10, 6, 10, 5),
              child: SingleChildScrollView(
                scrollDirection: Axis.horizontal,
                child: Row(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: _buildGroupsForTab(tokens, effectiveTab, isSlides),
                ),
              ),
            ),
        ],
      ),
    );
  }

  List<Widget> _buildGroupsForTab(
    TeXSyncThemeTokens t,
    TeXSyncRibbonTab tab,
    bool slides,
  ) {
    final s = widget.ribbonState;

    switch (tab) {
      case TeXSyncRibbonTab.inicio:
        return [
          _RibbonGroup(
            tokens: t,
            label: 'Portapapeles',
            isFirst: true,
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.content_paste_rounded, label: 'Pegar', onTap: () => _emit('paste')),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.content_cut_rounded, label: 'Cortar', onTap: () => _emit('cut')),
                    _RibbonSmallButton(tokens: t, icon: Icons.content_copy_rounded, label: 'Copiar', onTap: () => _emit('copy')),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_paint_outlined, label: 'Formato', onTap: () => _emit('format-painter')),
                  ],
                ),
              ],
            ),
          ),
          if (slides)
            _RibbonGroup(
              tokens: t,
              label: 'Diapositivas',
              child: Row(
                children: [
                  _RibbonLargeButton(tokens: t, icon: Icons.slideshow_outlined, label: 'Nueva diapo', onTap: () => _emit('add-slide')),
                  Column(
                    mainAxisAlignment: MainAxisAlignment.center,
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      _RibbonSmallButton(tokens: t, icon: Icons.dashboard_outlined, label: 'Diseño', onTap: () => _emit('slide-layout')),
                      _RibbonSmallButton(tokens: t, icon: Icons.restore_rounded, label: 'Restablecer', onTap: () => _emit('slide-reset')),
                    ],
                  ),
                ],
              ),
            ),
          _RibbonGroup(
            tokens: t,
            label: 'Fuente',
            child: Column(
              mainAxisAlignment: MainAxisAlignment.center,
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    _RibbonDropdownChip<String>(
                      tokens: t,
                      valueLabel: s.fontFamily,
                      items: const ['Newsreader', 'Source Serif 4', 'Inter', 'Georgia', 'Times New Roman', 'Calibri', 'Cambria', 'JetBrains Mono']
                          .map((f) => _RibbonMenuChoice(f, f, active: s.fontFamily == f))
                          .toList(),
                      onSelected: (v) => _emit('font-family', v),
                    ),
                    const SizedBox(width: 4),
                    _RibbonDropdownChip<int>(
                      tokens: t,
                      valueLabel: '${s.fontSize}',
                      items: const [11, 12, 13, 14, 15, 16, 18, 20, 24]
                          .map((sz) => _RibbonMenuChoice(sz, '$sz pt', active: s.fontSize == sz))
                          .toList(),
                      onSelected: (v) => _emit('font-size', v),
                    ),
                    _RibbonSmallButton(tokens: t, label: 'A↑', onTap: () => _emit('font-up')),
                    _RibbonSmallButton(tokens: t, label: 'A↓', onTap: () => _emit('font-down')),
                  ],
                ),
                const SizedBox(height: 3),
                Row(
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.format_bold_rounded, active: s.bold, onTap: () => _emit('bold')),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_italic_rounded, active: s.italic, onTap: () => _emit('italic')),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_underlined_rounded, active: s.underline, onTap: () => _emit('underline')),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_strikethrough_rounded, active: s.strike, onTap: () => _emit('strike')),
                    _RibbonSmallButton(tokens: t, label: 'x₂', onTap: () => _emit('sub')),
                    _RibbonSmallButton(tokens: t, label: 'x²', onTap: () => _emit('sup')),
                    _RibbonSmallButton(tokens: t, icon: Icons.border_color_outlined, onTap: () => _emit('highlight')),
                  ],
                ),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Párrafo',
            child: Column(
              mainAxisAlignment: MainAxisAlignment.center,
              children: [
                Row(
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.format_list_bulleted_rounded, onTap: () => _emit('bullets')),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_list_numbered_rounded, onTap: () => _emit('numbering')),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_indent_decrease_rounded, onTap: () => _emit('indent-dec')),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_indent_increase_rounded, onTap: () => _emit('indent-inc')),
                  ],
                ),
                const SizedBox(height: 3),
                Row(
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.format_align_left_rounded, active: s.align == 'left', onTap: () => _emit('align', 'left')),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_align_center_rounded, active: s.align == 'center', onTap: () => _emit('align', 'center')),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_align_right_rounded, active: s.align == 'right', onTap: () => _emit('align', 'right')),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_align_justify_rounded, active: s.align == 'justify', onTap: () => _emit('align', 'justify')),
                  ],
                ),
              ],
            ),
          ),
          if (!slides)
            _RibbonGroup(
              tokens: t,
              label: 'Estilos',
              child: Row(
                children: [
                  _StyleChip(tokens: t, preview: 'AaBbCc', label: 'Normal', active: !s.bold && !s.italic, onTap: () => _emit('style', 'normal')),
                  const SizedBox(width: 4),
                  _StyleChip(tokens: t, preview: 'AaBbCc', label: 'Título 1', bold: true, accent: true, active: s.bold, onTap: () => _emit('style', 'h1')),
                  const SizedBox(width: 4),
                  _StyleChip(tokens: t, preview: 'AaBbCc', label: 'Cita', italic: true, active: s.italic && !s.bold, onTap: () => _emit('style', 'quote')),
                ],
              ),
            )
          else
            _RibbonGroup(
              tokens: t,
              label: 'Dibujo',
              child: Row(
                children: [
                  _RibbonLargeButton(tokens: t, icon: Icons.category_outlined, label: 'Formas', onTap: () => _emit('insert-shape')),
                  _RibbonLargeButton(tokens: t, icon: Icons.layers_outlined, label: 'Organizar', onTap: () => _emit('align-obj')),
                ],
              ),
            ),
          _RibbonGroup(
            tokens: t,
            label: 'Edición',
            isLast: true,
            child: Column(
              mainAxisAlignment: MainAxisAlignment.center,
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                _RibbonSmallButton(tokens: t, icon: Icons.search_rounded, label: 'Buscar', onTap: () => _emit('toggle-find')),
                _RibbonSmallButton(tokens: t, icon: Icons.find_replace_rounded, label: 'Reemplazar', onTap: () => _emit('toggle-find')),
              ],
            ),
          ),
        ];

      case TeXSyncRibbonTab.insertar:
        if (slides) {
          return [
            _RibbonGroup(
              tokens: t,
              label: 'Diapositivas y Tablas',
              isFirst: true,
              child: Row(
                children: [
                  _RibbonLargeButton(tokens: t, icon: Icons.slideshow_outlined, label: 'Nueva diapo', onTap: () => _emit('add-slide')),
                  _RibbonLargeButton(tokens: t, icon: Icons.table_chart_outlined, label: 'Tabla', onTap: () => _emit('insert-table')),
                ],
              ),
            ),
            _RibbonGroup(
              tokens: t,
              label: 'Ilustraciones',
              child: Row(
                children: [
                  _RibbonLargeButton(tokens: t, icon: Icons.image_outlined, label: 'Imágenes', onTap: () => _emit('insert-figure')),
                  _RibbonLargeButton(tokens: t, icon: Icons.category_outlined, label: 'Formas', onTap: () => _emit('insert-shape')),
                  _RibbonLargeButton(tokens: t, icon: Icons.account_tree_outlined, label: 'SmartArt', onTap: () => _emit('insert-smartart')),
                  _RibbonLargeButton(tokens: t, icon: Icons.bar_chart_rounded, label: 'Gráfico', onTap: () => _emit('insert-chart')),
                ],
              ),
            ),
            _RibbonGroup(
              tokens: t,
              label: 'Texto y Multimedia',
              isLast: true,
              child: Row(
                children: [
                  _RibbonLargeButton(tokens: t, icon: Icons.text_fields_rounded, label: 'Cuadro texto', onTap: () => _emit('insert-textbox')),
                  _RibbonLargeButton(tokens: t, icon: Icons.functions_rounded, label: 'Ecuación', onTap: () => _emit('insert-eq')),
                  _RibbonLargeButton(tokens: t, icon: Icons.videocam_outlined, label: 'Multimedia', onTap: () => _emit('insert-video')),
                ],
              ),
            ),
          ];
        }
        return [
          _RibbonGroup(
            tokens: t,
            label: 'Páginas',
            isFirst: true,
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.menu_book_outlined, label: 'Portada', onTap: () => _emit('insert-cover')),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.insert_drive_file_outlined, label: 'Pág. en blanco', onTap: () => _emit('insert-blank')),
                    _RibbonSmallMenuButton<String>(
                      tokens: t,
                      icon: Icons.horizontal_rule_rounded,
                      label: 'Saltos ▾',
                      choices: const [
                        _RibbonMenuChoice('page', 'Salto de página', subtitle: '\\newpage'),
                        _RibbonMenuChoice('column', 'Salto de columna', subtitle: '\\columnbreak'),
                        _RibbonMenuChoice('section', 'Salto de sección'),
                      ],
                      onSelected: (v) => _emit('insert-break', v),
                    ),
                  ],
                ),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Tablas e Ilustraciones',
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.table_chart_outlined, label: 'Tabla', onTap: () => _emit('insert-table')),
                _RibbonLargeButton(tokens: t, icon: Icons.image_outlined, label: 'Imágenes', onTap: () => _emit('insert-figure')),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.category_outlined, label: 'Formas', onTap: () => _emit('insert-shape')),
                    _RibbonSmallButton(tokens: t, icon: Icons.account_tree_outlined, label: 'SmartArt', onTap: () => _emit('insert-smartart')),
                    _RibbonSmallButton(tokens: t, icon: Icons.bar_chart_rounded, label: 'Gráfico', onTap: () => _emit('insert-chart')),
                  ],
                ),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Vínculos y Comentarios',
            child: Row(
              children: [
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.link_rounded, label: 'Vínculo', onTap: () => _emit('insert-link')),
                    _RibbonSmallButton(tokens: t, icon: Icons.bookmark_border_rounded, label: 'Marcador', onTap: () => _emit('insert-bookmark')),
                  ],
                ),
                _RibbonLargeButton(tokens: t, icon: Icons.add_comment_outlined, label: 'Comentario', onTap: () => _emit('toggle-comments')),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Encabezado y pie',
            child: Column(
              mainAxisAlignment: MainAxisAlignment.center,
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                _RibbonSmallButton(tokens: t, icon: Icons.vertical_align_top_rounded, label: 'Encabezado', active: s.showHeader, onTap: () => _emit('toggle-header')),
                _RibbonSmallButton(tokens: t, icon: Icons.vertical_align_bottom_rounded, label: 'Pie y Núm. pág.', active: s.showFooter, onTap: () => _emit('toggle-footer')),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Texto y Símbolos',
            isLast: true,
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.text_fields_rounded, label: 'Cuadro texto', onTap: () => _emit('insert-textbox')),
                _RibbonLargeButton(tokens: t, icon: Icons.functions_rounded, label: 'Ecuación', onTap: () => _emit('insert-eq')),
                _RibbonLargeButton(tokens: t, icon: Icons.calculate_outlined, label: 'Símbolo', onTap: () => _emit('insert-sym')),
              ],
            ),
          ),
        ];

      case TeXSyncRibbonTab.diseno:
        if (slides) {
          return [
            _RibbonGroup(
              tokens: t,
              label: 'Temas de diapositiva',
              isFirst: true,
              child: Row(
                children: [
                  _PresetCard(tokens: t, title: 'Editorial Claro', sub: '16:9', active: s.slideTheme == 'clean', onTap: () => _emit('slide-theme', 'clean')),
                  const SizedBox(width: 6),
                  _PresetCard(tokens: t, title: 'Pizarra Pro', sub: 'Oscuro', active: s.slideTheme == 'slate', onTap: () => _emit('slide-theme', 'slate')),
                  const SizedBox(width: 6),
                  _PresetCard(tokens: t, title: 'Marfil', sub: 'Académico', active: s.slideTheme == 'ivory', onTap: () => _emit('slide-theme', 'ivory')),
                  const SizedBox(width: 6),
                  _PresetCard(tokens: t, title: 'Teal Pro', sub: 'Ingeniería', active: s.slideTheme == 'teal', onTap: () => _emit('slide-theme', 'teal')),
                ],
              ),
            ),
            _RibbonGroup(
              tokens: t,
              label: 'Tamaño de diapositiva',
              isLast: true,
              child: Row(
                children: [
                  _RibbonSmallButton(tokens: t, label: 'Panorámica 16:9', active: s.slideRatio == '16:9', onTap: () => _emit('slide-ratio', '16:9')),
                  _RibbonSmallButton(tokens: t, label: 'Estándar 4:3', active: s.slideRatio == '4:3', onTap: () => _emit('slide-ratio', '4:3')),
                ],
              ),
            ),
          ];
        }
        return [
          _RibbonGroup(
            tokens: t,
            label: 'Formato del documento',
            isFirst: true,
            child: Row(
              children: [
                _PresetCard(tokens: t, title: 'Académico', sub: 'Serif · Clásico', active: s.docStyle == 'academico', onTap: () => _emit('doc-style', 'academico')),
                const SizedBox(width: 6),
                _PresetCard(tokens: t, title: 'IEEE 2 Col', sub: 'Compacto', active: s.docStyle == 'ieee', onTap: () => _emit('doc-style', 'ieee')),
                const SizedBox(width: 6),
                _PresetCard(tokens: t, title: 'Editorial', sub: 'Amplio', active: s.docStyle == 'editorial', onTap: () => _emit('doc-style', 'editorial')),
                const SizedBox(width: 6),
                _PresetCard(tokens: t, title: 'Moderno', sub: 'Sans limpio', active: s.docStyle == 'moderno', onTap: () => _emit('doc-style', 'moderno')),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Estilos base',
            child: Row(
              children: [
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  children: [
                    _RibbonSmallButton(tokens: t, label: 'article', active: s.docClass == 'article', onTap: () => _emit('doc-class', 'article')),
                    _RibbonSmallButton(tokens: t, label: 'report / book', active: s.docClass == 'report', onTap: () => _emit('doc-class', 'report')),
                  ],
                ),
                _RibbonLargeButton(tokens: t, icon: Icons.check_circle_outline_rounded, label: 'Predeterminar', onTap: () => _emit('set-default-style')),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Fondo de página',
            isLast: true,
            child: Row(
              children: [
                _RibbonLargeMenuButton<String>(
                  tokens: t,
                  icon: Icons.branding_watermark_outlined,
                  label: 'Marca agua ▾',
                  active: s.watermark.isNotEmpty,
                  choices: [
                    _RibbonMenuChoice('', 'Sin marca de agua', active: s.watermark.isEmpty),
                    _RibbonMenuChoice('BORRADOR', 'BORRADOR', active: s.watermark == 'BORRADOR'),
                    _RibbonMenuChoice('CONFIDENCIAL', 'CONFIDENCIAL', active: s.watermark == 'CONFIDENCIAL'),
                    _RibbonMenuChoice('NO COPIAR', 'NO COPIAR', active: s.watermark == 'NO COPIAR'),
                  ],
                  onSelected: (v) => _emit('watermark', v),
                ),
                _RibbonLargeMenuButton<String>(
                  tokens: t,
                  icon: Icons.format_color_fill_rounded,
                  label: 'Color pág. ▾',
                  active: s.pageColor.isNotEmpty,
                  choices: [
                    _RibbonMenuChoice('', 'Blanco estándar', active: s.pageColor.isEmpty),
                    _RibbonMenuChoice('#FDFBF5', 'Marfil editorial', active: s.pageColor == '#FDFBF5'),
                    _RibbonMenuChoice('#F4F5F7', 'Gris papel técnico', active: s.pageColor == '#F4F5F7'),
                    _RibbonMenuChoice('#F3F7FF', 'Azul tenue', active: s.pageColor == '#F3F7FF'),
                  ],
                  onSelected: (v) => _emit('page-color', v),
                ),
                _RibbonLargeMenuButton<String>(
                  tokens: t,
                  icon: Icons.border_outer_rounded,
                  label: 'Bordes ▾',
                  active: s.pageBorder != 'none',
                  choices: [
                    _RibbonMenuChoice('none', 'Sin borde', active: s.pageBorder == 'none'),
                    _RibbonMenuChoice('single', 'Cuadro simple', active: s.pageBorder == 'single'),
                    _RibbonMenuChoice('double', 'Marco doble académico', active: s.pageBorder == 'double'),
                  ],
                  onSelected: (v) => _emit('page-border', v),
                ),
              ],
            ),
          ),
        ];

      case TeXSyncRibbonTab.disposicion:
        return [
          _RibbonGroup(
            tokens: t,
            label: 'Configurar página',
            isFirst: true,
            child: Row(
              children: [
                _RibbonLargeMenuButton<String>(
                  tokens: t,
                  icon: Icons.crop_free_rounded,
                  label: 'Márgenes ▾',
                  choices: [
                    _RibbonMenuChoice('normal', 'Normal', subtitle: '2.54 cm', active: s.margin == 'normal'),
                    _RibbonMenuChoice('narrow', 'Estrecho', subtitle: '1.27 cm', active: s.margin == 'narrow'),
                    _RibbonMenuChoice('moderate', 'Moderado', subtitle: '2.54 / 1.91 cm', active: s.margin == 'moderate'),
                    _RibbonMenuChoice('wide', 'Ancho', subtitle: '2.54 / 5.08 cm', active: s.margin == 'wide'),
                    _RibbonMenuChoice('mirrored', 'Reflejado', subtitle: 'Encuadernación', active: s.margin == 'mirrored'),
                    const _RibbonMenuChoice('custom', 'Márgenes personalizados…', subtitle: 'geometry'),
                  ],
                  onSelected: (v) => _emit('margin', v),
                ),
                _RibbonLargeMenuButton<String>(
                  tokens: t,
                  icon: Icons.screen_rotation_alt_rounded,
                  label: 'Orientación ▾',
                  active: s.orientation == 'landscape',
                  choices: [
                    _RibbonMenuChoice('portrait', 'Vertical', subtitle: 'Portrait', active: s.orientation == 'portrait'),
                    _RibbonMenuChoice('landscape', 'Horizontal', subtitle: 'Landscape', active: s.orientation == 'landscape'),
                  ],
                  onSelected: (v) => _emit('orientation', v),
                ),
                _RibbonLargeMenuButton<String>(
                  tokens: t,
                  icon: Icons.aspect_ratio_rounded,
                  label: 'Tamaño ▾',
                  choices: [
                    _RibbonMenuChoice('Letter', 'Carta (Letter)', subtitle: '21.59 × 27.94 cm', active: s.pageSize == 'Letter'),
                    _RibbonMenuChoice('Legal', 'Oficio (Legal)', subtitle: '21.59 × 35.56 cm', active: s.pageSize == 'Legal'),
                    _RibbonMenuChoice('Tabloid', 'Tabloide', subtitle: '27.94 × 43.18 cm', active: s.pageSize == 'Tabloid'),
                    _RibbonMenuChoice('A3', 'A3', subtitle: '29.7 × 42.0 cm', active: s.pageSize == 'A3'),
                    _RibbonMenuChoice('A4', 'A4', subtitle: '21.0 × 29.7 cm', active: s.pageSize == 'A4'),
                    _RibbonMenuChoice('A5', 'A5', subtitle: '14.8 × 21.0 cm', active: s.pageSize == 'A5'),
                    _RibbonMenuChoice('B5', 'B5', subtitle: '17.6 × 25.0 cm', active: s.pageSize == 'B5'),
                    _RibbonMenuChoice('Executive', 'Ejecutivo', subtitle: '18.41 × 26.67 cm', active: s.pageSize == 'Executive'),
                  ],
                  onSelected: (v) => _emit('page-size', v),
                ),
                _RibbonLargeMenuButton<int>(
                  tokens: t,
                  icon: Icons.view_column_outlined,
                  label: 'Columnas ▾',
                  active: s.columns > 1,
                  choices: [
                    _RibbonMenuChoice(1, 'Una columna', active: s.columns == 1),
                    _RibbonMenuChoice(2, 'Dos columnas', subtitle: 'IEEE', active: s.columns == 2),
                    _RibbonMenuChoice(3, 'Tres columnas', active: s.columns == 3),
                  ],
                  onSelected: (v) => _emit('columns', v),
                ),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallMenuButton<String>(
                      tokens: t,
                      icon: Icons.horizontal_rule_rounded,
                      label: 'Saltos ▾',
                      choices: const [
                        _RibbonMenuChoice('page', 'Salto de página', subtitle: '\\newpage'),
                        _RibbonMenuChoice('column', 'Salto de columna', subtitle: '\\columnbreak'),
                        _RibbonMenuChoice('section', 'Sección siguiente'),
                      ],
                      onSelected: (v) => _emit('insert-break', v),
                    ),
                    _RibbonSmallButton(tokens: t, icon: Icons.format_list_numbered_rounded, label: 'Núm. línea', onTap: () => _emit('line-nums')),
                    _RibbonSmallButton(tokens: t, icon: Icons.remove_rounded, label: 'Guiones', onTap: () => _emit('hyphenation')),
                  ],
                ),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Párrafo (Sangría y Espaciado)',
            child: Row(
              children: [
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  children: [
                    _NumericStepper(tokens: t, label: 'Izq', valueText: '${s.indentLeftCm.toStringAsFixed(1)} cm', onDec: () => _emit('indent-left', (s.indentLeftCm - 0.5).clamp(0.0, 4.0)), onInc: () => _emit('indent-left', (s.indentLeftCm + 0.5).clamp(0.0, 4.0))),
                    const SizedBox(height: 4),
                    _NumericStepper(tokens: t, label: 'Der', valueText: '${s.indentRightCm.toStringAsFixed(1)} cm', onDec: () => _emit('indent-right', (s.indentRightCm - 0.5).clamp(0.0, 4.0)), onInc: () => _emit('indent-right', (s.indentRightCm + 0.5).clamp(0.0, 4.0))),
                  ],
                ),
                const SizedBox(width: 8),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  children: [
                    _NumericStepper(tokens: t, label: 'Antes', valueText: '${s.spaceBeforePt} pt', onDec: () => _emit('space-before', (s.spaceBeforePt - 2).clamp(0, 36)), onInc: () => _emit('space-before', (s.spaceBeforePt + 2).clamp(0, 36))),
                    const SizedBox(height: 4),
                    _NumericStepper(tokens: t, label: 'Desp.', valueText: '${s.spaceAfterPt} pt', onDec: () => _emit('space-after', (s.spaceAfterPt - 2).clamp(0, 36)), onInc: () => _emit('space-after', (s.spaceAfterPt + 2).clamp(0, 36))),
                  ],
                ),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Organizar',
            isLast: true,
            child: Row(
              children: [
                _RibbonLargeMenuButton<String>(
                  tokens: t,
                  icon: Icons.grid_view_outlined,
                  label: 'Posición ▾',
                  choices: const [
                    _RibbonMenuChoice('inline', 'En línea con el texto'),
                    _RibbonMenuChoice('left', 'Alineado a la izquierda', subtitle: '\\raggedright'),
                    _RibbonMenuChoice('center', 'Centrado', subtitle: '\\centering'),
                    _RibbonMenuChoice('right', 'Alineado a la derecha', subtitle: '\\raggedleft'),
                    _RibbonMenuChoice('top', 'Parte superior', subtitle: '[t]'),
                    _RibbonMenuChoice('bottom', 'Parte inferior', subtitle: '[b]'),
                  ],
                  onSelected: (v) => _emit('object-position', v),
                ),
                _RibbonLargeMenuButton<String>(
                  tokens: t,
                  icon: Icons.wrap_text_rounded,
                  label: 'Ajustar texto ▾',
                  choices: const [
                    _RibbonMenuChoice('inline', 'En línea con el texto'),
                    _RibbonMenuChoice('square', 'Cuadrado (wrapfigure)'),
                    _RibbonMenuChoice('tight', 'Estrecho'),
                    _RibbonMenuChoice('behind', 'Detrás del texto'),
                    _RibbonMenuChoice('front', 'Delante del texto'),
                  ],
                  onSelected: (v) => _emit('text-wrap', v),
                ),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallMenuButton<String>(
                      tokens: t,
                      icon: Icons.flip_to_front_rounded,
                      label: 'Traer adelante ▾',
                      choices: const [
                        _RibbonMenuChoice('forward', 'Traer adelante', subtitle: '+1 capa'),
                        _RibbonMenuChoice('front', 'Traer al frente', subtitle: 'Superior'),
                      ],
                      onSelected: (v) => _emit('z-order', v),
                    ),
                    _RibbonSmallMenuButton<String>(
                      tokens: t,
                      icon: Icons.flip_to_back_rounded,
                      label: 'Enviar atrás ▾',
                      choices: const [
                        _RibbonMenuChoice('backward', 'Enviar atrás', subtitle: '-1 capa'),
                        _RibbonMenuChoice('back', 'Enviar al fondo', subtitle: 'Inferior'),
                      ],
                      onSelected: (v) => _emit('z-order', v),
                    ),
                    _RibbonSmallButton(tokens: t, icon: Icons.align_horizontal_center_rounded, label: 'Alinear y Girar', onTap: () => _emit('align-obj')),
                  ],
                ),
              ],
            ),
          ),
        ];

      case TeXSyncRibbonTab.referencias:
        return [
          _RibbonGroup(
            tokens: t,
            label: 'Tabla de contenido',
            isFirst: true,
            child: Row(
              children: [
                _RibbonLargeMenuButton<String>(
                  tokens: t,
                  icon: Icons.toc_rounded,
                  label: 'Tabla cont. ▾',
                  choices: const [
                    _RibbonMenuChoice('auto1', 'Tabla automática 1', subtitle: '\\tableofcontents'),
                    _RibbonMenuChoice('auto2', 'Tabla numerada'),
                    _RibbonMenuChoice('lof', 'Lista de figuras', subtitle: '\\listoffigures'),
                  ],
                  onSelected: (v) => _emit('insert-toc', v),
                ),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.add_rounded, label: 'Agregar texto', onTap: () => _emit('toc-add')),
                    _RibbonSmallButton(tokens: t, icon: Icons.refresh_rounded, label: 'Actualizar tabla', onTap: () => _emit('toc-update')),
                  ],
                ),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Notas al pie',
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.notes_rounded, label: 'Nota al pie', onTap: () => _emit('insert-footnote')),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallButton(tokens: t, label: 'Nota al final', onTap: () => _emit('insert-endnote')),
                    _RibbonSmallButton(tokens: t, label: 'Mostrar notas', onTap: () => _emit('show-notes')),
                  ],
                ),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Citas y bibliografía',
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.menu_book_rounded, label: 'Insertar cita', onTap: () => _emit('insert-cite')),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonDropdownChip<String>(
                      tokens: t,
                      valueLabel: 'Estilo: ${s.citeStyle}',
                      items: const ['APA 7', 'IEEE', 'Chicago', 'Vancouver', 'BibTeX']
                          .map((c) => _RibbonMenuChoice(c, c, active: s.citeStyle == c))
                          .toList(),
                      onSelected: (v) => _emit('cite-style', v),
                    ),
                    const SizedBox(height: 3),
                    _RibbonSmallButton(tokens: t, label: 'Administrar fuentes', onTap: () => _emit('open-cites')),
                  ],
                ),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Títulos e Índice',
            isLast: true,
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.subtitles_outlined, label: 'Insertar título', active: s.showCaption, onTap: () => _emit('toggle-caption')),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.link_rounded, label: 'Ref. cruzada', onTap: () => _emit('insert-xref')),
                    _RibbonSmallButton(tokens: t, icon: Icons.label_outline_rounded, label: 'Marcar entrada', onTap: () => _emit('mark-index')),
                  ],
                ),
              ],
            ),
          ),
        ];

      case TeXSyncRibbonTab.revisar:
        return [
          _RibbonGroup(
            tokens: t,
            label: 'Revisión',
            isFirst: true,
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.spellcheck_rounded, label: 'Ortografía', onTap: () => _emit('run-spell')),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.menu_book_outlined, label: 'Sinónimos', onTap: () => _emit('synonyms')),
                    _RibbonSmallButton(tokens: t, icon: Icons.tag_rounded, label: 'Contar palabras', onTap: () => _emit('word-count')),
                  ],
                ),
                _RibbonLargeButton(tokens: t, icon: Icons.verified_user_outlined, label: 'Validar LaTeX', onTap: () => _emit('run-check')),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Comentarios y Seguimiento',
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.chat_bubble_outline_rounded, label: 'Comentarios', active: s.showComments, onTap: () => _emit('toggle-comments')),
                _RibbonLargeButton(tokens: t, icon: Icons.compare_arrows_rounded, label: 'Control cambios', active: s.trackChanges, onTap: () => _emit('toggle-track')),
                Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _RibbonSmallButton(tokens: t, icon: Icons.check_rounded, label: 'Aceptar', onTap: () => _emit('accept-change')),
                    _RibbonSmallButton(tokens: t, icon: Icons.close_rounded, label: 'Rechazar', onTap: () => _emit('reject-change')),
                  ],
                ),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Comparar y Proteger',
            isLast: true,
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.file_copy_outlined, label: 'Comparar', onTap: () => _emit('compare-docs')),
                _RibbonLargeButton(tokens: t, icon: Icons.lock_outline_rounded, label: 'Proteger', onTap: () => _emit('protect-doc')),
              ],
            ),
          ),
        ];

      case TeXSyncRibbonTab.transiciones:
        return [
          _RibbonGroup(
            tokens: t,
            label: 'Transición a esta diapositiva',
            isFirst: true,
            isLast: true,
            child: Row(
              children: ['Ninguna', 'Desvanecer', 'Empuje', 'Transformación', 'Barrido'].map((tr) {
                return _RibbonSmallButton(
                  tokens: t,
                  label: tr,
                  active: s.slideTransition == tr,
                  onTap: () => _emit('slide-transition', tr),
                );
              }).toList(),
            ),
          ),
        ];

      case TeXSyncRibbonTab.animaciones:
        return [
          _RibbonGroup(
            tokens: t,
            label: 'Animación de objeto (Beamer overlay)',
            isFirst: true,
            isLast: true,
            child: Row(
              children: [
                _RibbonSmallButton(tokens: t, label: 'Aparecer', active: true, onTap: () => _emit('anim', 'appear')),
                _RibbonSmallButton(tokens: t, label: 'Desvanecer', onTap: () => _emit('anim', 'fade')),
                _RibbonSmallButton(tokens: t, label: 'Zoom', onTap: () => _emit('anim', 'zoom')),
              ],
            ),
          ),
        ];

      case TeXSyncRibbonTab.presentacion:
        return [
          _RibbonGroup(
            tokens: t,
            label: 'Iniciar presentación',
            isFirst: true,
            isLast: true,
            child: Row(
              children: [
                _RibbonLargeButton(tokens: t, icon: Icons.play_circle_outline_rounded, label: 'Desde inicio', onTap: () => _emit('present-start')),
                _RibbonLargeButton(tokens: t, icon: Icons.airplay_rounded, label: 'Diapo actual', onTap: () => _emit('present-current')),
              ],
            ),
          ),
        ];

      case TeXSyncRibbonTab.vista:
        return [
          _RibbonGroup(
            tokens: t,
            label: 'Superficie del panel activo',
            isFirst: true,
            child: Row(
              children: TeXSyncSurfaceKind.values.map((kind) {
                return _RibbonSmallButton(
                  tokens: t,
                  label: kind.name.toUpperCase(),
                  active: s.activeSurface == kind,
                  onTap: () => _emit('set-surface', kind),
                );
              }).toList(),
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Mostrar',
            child: Row(
              children: [
                _RibbonSmallButton(tokens: t, icon: Icons.straighten_rounded, label: 'Regla', active: s.showRuler, onTap: () => _emit('toggle-ruler')),
                _RibbonSmallButton(tokens: t, icon: Icons.grid_on_rounded, label: 'Cuadrícula', active: s.showGrid, onTap: () => _emit('toggle-grid')),
                _RibbonSmallButton(tokens: t, icon: Icons.view_sidebar_outlined, label: 'Navegación', active: s.showNav, onTap: () => _emit('toggle-nav')),
              ],
            ),
          ),
          _RibbonGroup(
            tokens: t,
            label: 'Zoom',
            isLast: true,
            child: Row(
              children: [
                _RibbonSmallButton(tokens: t, label: '−', onTap: () => _emit('zoom-out')),
                _RibbonSmallButton(tokens: t, label: '${s.zoomPercent}%', onTap: () => _emit('zoom-reset')),
                _RibbonSmallButton(tokens: t, label: '+', onTap: () => _emit('zoom-in')),
              ],
            ),
          ),
        ];
    }
  }
}

class _RibbonTabButton extends StatelessWidget {
  const _RibbonTabButton({
    required this.tokens,
    required this.label,
    required this.active,
    required this.contextual,
    required this.onTap,
  });

  final TeXSyncThemeTokens tokens;
  final String label;
  final bool active;
  final bool contextual;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final fg = active
        ? tokens.textPrimary
        : contextual
            ? tokens.accentPrimary
            : tokens.textSecondary;

    return MouseRegion(
      cursor: SystemMouseCursors.click,
      child: GestureDetector(
        onTap: onTap,
        child: Container(
          height: 28,
          padding: const EdgeInsets.symmetric(horizontal: 11),
          alignment: Alignment.center,
          decoration: BoxDecoration(
            border: Border(
              bottom: BorderSide(
                color: active ? tokens.accentPrimary : Colors.transparent,
                width: 2.5,
              ),
            ),
          ),
          child: Text(
            label,
            style: TextStyle(
              fontFamily: tokens.uiFontFamily,
              fontSize: 12.5,
              fontWeight: active ? FontWeight.w600 : FontWeight.w500,
              color: fg,
            ),
          ),
        ),
      ),
    );
  }
}

class _RibbonGroup extends StatelessWidget {
  const _RibbonGroup({
    required this.tokens,
    required this.label,
    required this.child,
    this.isFirst = false,
    this.isLast = false,
  });

  final TeXSyncThemeTokens tokens;
  final String label;
  final Widget child;
  final bool isFirst;
  final bool isLast;

  @override
  Widget build(BuildContext context) {
    return Container(
      padding: EdgeInsets.only(
        left: isFirst ? 2 : 10,
        right: isLast ? 2 : 10,
      ),
      decoration: BoxDecoration(
        border: isLast
            ? null
            : Border(
                right: BorderSide(color: tokens.borderHairline, width: 1),
              ),
      ),
      child: Column(
        mainAxisAlignment: MainAxisAlignment.spaceBetween,
        children: [
          Expanded(child: Center(child: child)),
          const SizedBox(height: 2),
          Text(
            label,
            style: TextStyle(
              fontFamily: tokens.uiFontFamily,
              fontSize: 10,
              color: tokens.textMuted,
            ),
          ),
        ],
      ),
    );
  }
}

class _RibbonLargeButton extends StatefulWidget {
  const _RibbonLargeButton({
    required this.tokens,
    required this.icon,
    required this.label,
    required this.onTap,
    this.active = false,
  });

  final TeXSyncThemeTokens tokens;
  final IconData icon;
  final String label;
  final VoidCallback onTap;
  final bool active;

  @override
  State<_RibbonLargeButton> createState() => _RibbonLargeButtonState();
}

class _RibbonLargeButtonState extends State<_RibbonLargeButton> {
  bool _hovered = false;

  @override
  Widget build(BuildContext context) {
    final t = widget.tokens;
    final bg = widget.active
        ? t.accentSoft
        : _hovered
            ? t.bgSubtle
            : Colors.transparent;
    final fg = widget.active ? t.accentPrimary : t.textPrimary;

    return MouseRegion(
      cursor: SystemMouseCursors.click,
      onEnter: (_) => setState(() => _hovered = true),
      onExit: (_) => setState(() => _hovered = false),
      child: GestureDetector(
        onTap: widget.onTap,
        child: Container(
          constraints: const BoxConstraints(minWidth: 52),
          height: 64,
          padding: const EdgeInsets.symmetric(horizontal: 7, vertical: 4),
          decoration: BoxDecoration(
            color: bg,
            borderRadius: BorderRadius.circular(5),
            border: Border.all(
              color: widget.active ? t.accentPrimary : Colors.transparent,
              width: 1,
            ),
          ),
          child: Column(
            mainAxisAlignment: MainAxisAlignment.center,
            children: [
              Icon(widget.icon, size: 18, color: fg),
              const SizedBox(height: 4),
              Text(
                widget.label,
                style: TextStyle(
                  fontFamily: t.uiFontFamily,
                  fontSize: 11,
                  color: fg,
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _RibbonSmallButton extends StatefulWidget {
  const _RibbonSmallButton({
    required this.tokens,
    required this.onTap,
    this.icon,
    this.label,
    this.active = false,
  });

  final TeXSyncThemeTokens tokens;
  final VoidCallback onTap;
  final IconData? icon;
  final String? label;
  final bool active;

  @override
  State<_RibbonSmallButton> createState() => _RibbonSmallButtonState();
}

class _RibbonSmallButtonState extends State<_RibbonSmallButton> {
  bool _hovered = false;

  @override
  Widget build(BuildContext context) {
    final t = widget.tokens;
    final bg = widget.active
        ? t.accentSoft
        : _hovered
            ? t.bgSubtle
            : Colors.transparent;
    final fg = widget.active ? t.accentPrimary : t.textPrimary;

    return MouseRegion(
      cursor: SystemMouseCursors.click,
      onEnter: (_) => setState(() => _hovered = true),
      onExit: (_) => setState(() => _hovered = false),
      child: GestureDetector(
        onTap: widget.onTap,
        child: Container(
          height: 22,
          constraints: const BoxConstraints(minWidth: 24),
          padding: const EdgeInsets.symmetric(horizontal: 6),
          decoration: BoxDecoration(
            color: bg,
            borderRadius: BorderRadius.circular(4),
            border: Border.all(
              color: widget.active ? t.accentPrimary : Colors.transparent,
              width: 1,
            ),
          ),
          child: Row(
            mainAxisSize: MainAxisSize.min,
            children: [
              if (widget.icon != null) Icon(widget.icon, size: 13, color: fg),
              if (widget.icon != null && widget.label != null)
                const SizedBox(width: 4),
              if (widget.label != null)
                Text(
                  widget.label!,
                  style: TextStyle(
                    fontFamily: t.uiFontFamily,
                    fontSize: 11.5,
                    fontWeight: widget.active ? FontWeight.w600 : FontWeight.w400,
                    color: fg,
                  ),
                ),
            ],
          ),
        ),
      ),
    );
  }
}

@immutable
class _RibbonMenuChoice<T> {
  const _RibbonMenuChoice(
    this.value,
    this.label, {
    this.subtitle,
    this.active = false,
  });
  final T value;
  final String label;
  final String? subtitle;
  final bool active;
}

class _RibbonLargeMenuButton<T> extends StatelessWidget {
  const _RibbonLargeMenuButton({
    required this.tokens,
    required this.icon,
    required this.label,
    required this.choices,
    required this.onSelected,
    this.active = false,
  });

  final TeXSyncThemeTokens tokens;
  final IconData icon;
  final String label;
  final List<_RibbonMenuChoice<T>> choices;
  final ValueChanged<T> onSelected;
  final bool active;

  @override
  Widget build(BuildContext context) {
    return PopupMenuButton<T>(
      tooltip: label,
      offset: const Offset(0, 66),
      color: tokens.bgSurface,
      surfaceTintColor: Colors.transparent,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(8),
        side: BorderSide(color: tokens.borderHairline),
      ),
      onSelected: onSelected,
      itemBuilder: (context) => choices.map((c) {
        return PopupMenuItem<T>(
          value: c.value,
          height: 34,
          child: Row(
            mainAxisAlignment: MainAxisAlignment.spaceBetween,
            children: [
              Text(
                c.label,
                style: TextStyle(
                  fontFamily: tokens.uiFontFamily,
                  fontSize: 12,
                  fontWeight: c.active ? FontWeight.w600 : FontWeight.w400,
                  color: c.active ? tokens.accentPrimary : tokens.textPrimary,
                ),
              ),
              if (c.subtitle != null) ...[
                const SizedBox(width: 14),
                Text(
                  c.subtitle!,
                  style: TextStyle(
                    fontFamily: tokens.codeFontFamily,
                    fontSize: 10.5,
                    color: tokens.textMuted,
                  ),
                ),
              ],
            ],
          ),
        );
      }).toList(),
      child: Container(
        constraints: const BoxConstraints(minWidth: 54),
        height: 64,
        padding: const EdgeInsets.symmetric(horizontal: 7, vertical: 4),
        decoration: BoxDecoration(
          color: active ? tokens.accentSoft : Colors.transparent,
          borderRadius: BorderRadius.circular(5),
          border: Border.all(
            color: active ? tokens.accentPrimary : Colors.transparent,
            width: 1,
          ),
        ),
        child: Column(
          mainAxisAlignment: MainAxisAlignment.center,
          children: [
            Icon(icon, size: 18, color: active ? tokens.accentPrimary : tokens.textPrimary),
            const SizedBox(height: 4),
            Text(
              label,
              style: TextStyle(
                fontFamily: tokens.uiFontFamily,
                fontSize: 11,
                color: active ? tokens.accentPrimary : tokens.textPrimary,
              ),
            ),
          ],
        ),
      ),
    );
  }
}

class _RibbonSmallMenuButton<T> extends StatelessWidget {
  const _RibbonSmallMenuButton({
    required this.tokens,
    required this.icon,
    required this.label,
    required this.choices,
    required this.onSelected,
  });

  final TeXSyncThemeTokens tokens;
  final IconData icon;
  final String label;
  final List<_RibbonMenuChoice<T>> choices;
  final ValueChanged<T> onSelected;

  @override
  Widget build(BuildContext context) {
    return PopupMenuButton<T>(
      offset: const Offset(0, 26),
      color: tokens.bgSurface,
      surfaceTintColor: Colors.transparent,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(8),
        side: BorderSide(color: tokens.borderHairline),
      ),
      onSelected: onSelected,
      itemBuilder: (context) => choices.map((c) {
        return PopupMenuItem<T>(
          value: c.value,
          height: 32,
          child: Row(
            mainAxisAlignment: MainAxisAlignment.spaceBetween,
            children: [
              Text(
                c.label,
                style: TextStyle(
                  fontFamily: tokens.uiFontFamily,
                  fontSize: 12,
                  color: tokens.textPrimary,
                ),
              ),
              if (c.subtitle != null) ...[
                const SizedBox(width: 12),
                Text(
                  c.subtitle!,
                  style: TextStyle(
                    fontFamily: tokens.codeFontFamily,
                    fontSize: 10.5,
                    color: tokens.textMuted,
                  ),
                ),
              ],
            ],
          ),
        );
      }).toList(),
      child: Container(
        height: 22,
        padding: const EdgeInsets.symmetric(horizontal: 6),
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            Icon(icon, size: 13, color: tokens.textPrimary),
            const SizedBox(width: 4),
            Text(
              label,
              style: TextStyle(
                fontFamily: tokens.uiFontFamily,
                fontSize: 11.5,
                color: tokens.textPrimary,
              ),
            ),
          ],
        ),
      ),
    );
  }
}

class _RibbonDropdownChip<T> extends StatelessWidget {
  const _RibbonDropdownChip({
    required this.tokens,
    required this.valueLabel,
    required this.items,
    required this.onSelected,
  });

  final TeXSyncThemeTokens tokens;
  final String valueLabel;
  final List<_RibbonMenuChoice<T>> items;
  final ValueChanged<T> onSelected;

  @override
  Widget build(BuildContext context) {
    return PopupMenuButton<T>(
      offset: const Offset(0, 26),
      color: tokens.bgSurface,
      surfaceTintColor: Colors.transparent,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(8),
        side: BorderSide(color: tokens.borderHairline),
      ),
      onSelected: onSelected,
      itemBuilder: (context) => items.map((c) {
        return PopupMenuItem<T>(
          value: c.value,
          height: 30,
          child: Text(
            c.label,
            style: TextStyle(
              fontFamily: tokens.uiFontFamily,
              fontSize: 12,
              fontWeight: c.active ? FontWeight.w600 : FontWeight.w400,
              color: c.active ? tokens.accentPrimary : tokens.textPrimary,
            ),
          ),
        );
      }).toList(),
      child: Container(
        height: 22,
        padding: const EdgeInsets.symmetric(horizontal: 7),
        decoration: BoxDecoration(
          color: tokens.bgSurface,
          borderRadius: BorderRadius.circular(4),
          border: Border.all(color: tokens.borderHairline, width: 1),
        ),
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(
              valueLabel,
              style: TextStyle(
                fontFamily: tokens.uiFontFamily,
                fontSize: 11.5,
                color: tokens.textPrimary,
              ),
            ),
            const SizedBox(width: 3),
            Icon(Icons.arrow_drop_down_rounded, size: 15, color: tokens.textSecondary),
          ],
        ),
      ),
    );
  }
}

class _StyleChip extends StatelessWidget {
  const _StyleChip({
    required this.tokens,
    required this.preview,
    required this.label,
    required this.onTap,
    this.bold = false,
    this.italic = false,
    this.accent = false,
    this.active = false,
  });

  final TeXSyncThemeTokens tokens;
  final String preview;
  final String label;
  final VoidCallback onTap;
  final bool bold;
  final bool italic;
  final bool accent;
  final bool active;

  @override
  Widget build(BuildContext context) {
    return MouseRegion(
      cursor: SystemMouseCursors.click,
      child: GestureDetector(
        onTap: onTap,
        child: Container(
          padding: const EdgeInsets.symmetric(horizontal: 9, vertical: 6),
          decoration: BoxDecoration(
            color: active ? tokens.accentSoft : tokens.bgChrome,
            borderRadius: BorderRadius.circular(5),
            border: Border.all(
              color: active ? tokens.accentPrimary : tokens.borderHairline,
              width: 1,
            ),
          ),
          child: Column(
            mainAxisAlignment: MainAxisAlignment.center,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                preview,
                style: TextStyle(
                  fontFamily: tokens.docFontFamily,
                  fontSize: 12.5,
                  fontWeight: bold ? FontWeight.w700 : FontWeight.w400,
                  fontStyle: italic ? FontStyle.italic : FontStyle.normal,
                  color: accent ? tokens.accentPrimary : tokens.textPrimary,
                ),
              ),
              Text(
                label,
                style: TextStyle(
                  fontFamily: tokens.uiFontFamily,
                  fontSize: 9.5,
                  color: tokens.textMuted,
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _PresetCard extends StatelessWidget {
  const _PresetCard({
    required this.tokens,
    required this.title,
    required this.sub,
    required this.active,
    required this.onTap,
  });

  final TeXSyncThemeTokens tokens;
  final String title;
  final String sub;
  final bool active;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    return MouseRegion(
      cursor: SystemMouseCursors.click,
      child: GestureDetector(
        onTap: onTap,
        child: Container(
          width: 82,
          height: 50,
          padding: const EdgeInsets.symmetric(horizontal: 7, vertical: 5),
          decoration: BoxDecoration(
            color: active ? tokens.accentSoft : tokens.bgChrome,
            borderRadius: BorderRadius.circular(5),
            border: Border.all(
              color: active ? tokens.accentPrimary : tokens.borderHairline,
              width: 1,
            ),
          ),
          child: Column(
            mainAxisAlignment: MainAxisAlignment.center,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                title,
                overflow: TextOverflow.ellipsis,
                style: TextStyle(
                  fontFamily: tokens.uiFontFamily,
                  fontSize: 11,
                  fontWeight: FontWeight.w700,
                  color: tokens.textPrimary,
                ),
              ),
              Text(
                sub,
                overflow: TextOverflow.ellipsis,
                style: TextStyle(
                  fontFamily: tokens.uiFontFamily,
                  fontSize: 9.5,
                  color: tokens.textMuted,
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _NumericStepper extends StatelessWidget {
  const _NumericStepper({
    required this.tokens,
    required this.label,
    required this.valueText,
    required this.onDec,
    required this.onInc,
  });

  final TeXSyncThemeTokens tokens;
  final String label;
  final String valueText;
  final VoidCallback onDec;
  final VoidCallback onInc;

  @override
  Widget build(BuildContext context) {
    return Row(
      mainAxisSize: MainAxisSize.min,
      children: [
        SizedBox(
          width: 34,
          child: Text(
            label,
            style: TextStyle(
              fontFamily: tokens.uiFontFamily,
              fontSize: 10.5,
              color: tokens.textSecondary,
            ),
          ),
        ),
        Container(
          height: 22,
          decoration: BoxDecoration(
            color: tokens.bgChrome,
            borderRadius: BorderRadius.circular(4),
            border: Border.all(color: tokens.borderHairline, width: 1),
          ),
          child: Row(
            mainAxisSize: MainAxisSize.min,
            children: [
              _stepBtn('−', onDec),
              SizedBox(
                width: 44,
                child: Text(
                  valueText,
                  textAlign: TextAlign.center,
                  style: TextStyle(
                    fontFamily: tokens.codeFontFamily,
                    fontSize: 10.5,
                    color: tokens.textPrimary,
                  ),
                ),
              ),
              _stepBtn('+', onInc),
            ],
          ),
        ),
      ],
    );
  }

  Widget _stepBtn(String glyph, VoidCallback onTap) {
    return MouseRegion(
      cursor: SystemMouseCursors.click,
      child: GestureDetector(
        onTap: onTap,
        child: Container(
          width: 18,
          height: 20,
          alignment: Alignment.center,
          child: Text(
            glyph,
            style: TextStyle(
              fontSize: 12,
              fontWeight: FontWeight.w600,
              color: tokens.textSecondary,
            ),
          ),
        ),
      ),
    );
  }
}