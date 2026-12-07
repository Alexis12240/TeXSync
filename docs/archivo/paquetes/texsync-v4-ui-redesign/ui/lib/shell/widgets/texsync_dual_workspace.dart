import 'package:flutter/material.dart';
import '../../theme/texsync_theme.dart';
import 'texsync_fluent_ribbon.dart';
import 'texsync_top_bar.dart';

/// Comentario real anclado al documento (sin datos falsos integrados).
@immutable
class TeXSyncCommentEntry {
  const TeXSyncCommentEntry({
    required this.id,
    required this.author,
    required this.text,
    this.anchor,
    this.resolved = false,
  });

  final String id;
  final String author;
  final String text;
  final String? anchor;
  final bool resolved;
}

/// Área dual de trabajo redimensionable (Word / LaTeX / PDF / PowerPoint)
/// con divisor arrastrable, selector independiente de superficie, regla opcional
/// y panel lateral derecho de comentarios.
class TeXSyncDualWorkspace extends StatefulWidget {
  const TeXSyncDualWorkspace({
    super.key,
    required this.layout,
    required this.leftSurface,
    required this.rightSurface,
    required this.focusedPaneIsLeft,
    required this.ribbonState,
    required this.latexSource,
    required this.commentsOpen,
    required this.comments,
    required this.onFocusPaneChanged,
    required this.onLeftSurfaceChanged,
    required this.onRightSurfaceChanged,
    required this.onSwapPanes,
    required this.onLatexChanged,
    required this.onApplyLatex,
    required this.onCloseComments,
    required this.onAddComment,
    this.visualSurfaceBuilder,
    this.irSyncLabel = 'IR sincronizado en vivo',
  });

  final TeXSyncPaneLayout layout;
  final TeXSyncSurfaceKind leftSurface;
  final TeXSyncSurfaceKind rightSurface;
  final bool focusedPaneIsLeft;
  final TeXSyncRibbonState ribbonState;
  final String latexSource;
  final bool commentsOpen;
  final List<TeXSyncCommentEntry> comments;
  final String irSyncLabel;

  final ValueChanged<bool> onFocusPaneChanged;
  final ValueChanged<TeXSyncSurfaceKind> onLeftSurfaceChanged;
  final ValueChanged<TeXSyncSurfaceKind> onRightSurfaceChanged;
  final VoidCallback onSwapPanes;
  final ValueChanged<String> onLatexChanged;
  final ValueChanged<String> onApplyLatex;
  final VoidCallback onCloseComments;
  final ValueChanged<String> onAddComment;

  /// Constructor opcional para inyectar DisplayListPainterV2 o visores nativos de P0.5.
  final Widget Function(BuildContext context, TeXSyncSurfaceKind surface)?
      visualSurfaceBuilder;

  @override
  State<TeXSyncDualWorkspace> createState() => _TeXSyncDualWorkspaceState();
}

class _TeXSyncDualWorkspaceState extends State<TeXSyncDualWorkspace> {
  double _splitRatio = 0.50;
  bool _draggingDivider = false;
  late final TextEditingController _latexController;
  final TextEditingController _commentController = TextEditingController();

  @override
  void initState() {
    super.initState();
    _latexController = TextEditingController(text: widget.latexSource);
  }

  @override
  void didUpdateWidget(covariant TeXSyncDualWorkspace oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.latexSource != widget.latexSource &&
        _latexController.text != widget.latexSource) {
      _latexController.value = TextEditingValue(
        text: widget.latexSource,
        selection: TextSelection.collapsed(offset: widget.latexSource.length),
      );
    }
  }

  @override
  void dispose() {
    _latexController.dispose();
    _commentController.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final tokens = context.tsTokens;

    return Row(
      children: [
        Expanded(
          child: LayoutBuilder(
            builder: (context, constraints) {
              final totalWidth = constraints.maxWidth;
              if (widget.layout == TeXSyncPaneLayout.singleLeft) {
                return _buildPane(
                  tokens: tokens,
                  isLeft: true,
                  surface: widget.leftSurface,
                  focused: true,
                );
              }
              if (widget.layout == TeXSyncPaneLayout.singleRight) {
                return _buildPane(
                  tokens: tokens,
                  isLeft: false,
                  surface: widget.rightSurface,
                  focused: true,
                );
              }

              final dividerW = 6.0;
              final available = (totalWidth - dividerW).clamp(200.0, double.infinity);
              final leftW = (available * _splitRatio).clamp(240.0, available - 240.0);

              return Row(
                children: [
                  SizedBox(
                    width: leftW,
                    child: _buildPane(
                      tokens: tokens,
                      isLeft: true,
                      surface: widget.leftSurface,
                      focused: widget.focusedPaneIsLeft,
                    ),
                  ),
                  MouseRegion(
                    cursor: SystemMouseCursors.resizeColumn,
                    child: GestureDetector(
                      behavior: HitTestBehavior.opaque,
                      onHorizontalDragStart: (_) =>
                          setState(() => _draggingDivider = true),
                      onHorizontalDragUpdate: (details) {
                        setState(() {
                          _splitRatio = ((leftW + details.delta.dx) / available)
                              .clamp(0.28, 0.72);
                        });
                      },
                      onHorizontalDragEnd: (_) =>
                          setState(() => _draggingDivider = false),
                      child: SizedBox(
                        width: dividerW,
                        child: Center(
                          child: Container(
                            width: _draggingDivider ? 2 : 1,
                            color: _draggingDivider
                                ? tokens.accentPrimary
                                : tokens.borderHairline,
                          ),
                        ),
                      ),
                    ),
                  ),
                  Expanded(
                    child: _buildPane(
                      tokens: tokens,
                      isLeft: false,
                      surface: widget.rightSurface,
                      focused: !widget.focusedPaneIsLeft,
                    ),
                  ),
                ],
              );
            },
          ),
        ),
        if (widget.commentsOpen) _buildCommentsSidebar(tokens),
      ],
    );
  }

  Widget _buildPane({
    required TeXSyncThemeTokens tokens,
    required bool isLeft,
    required TeXSyncSurfaceKind surface,
    required bool focused,
  }) {
    return GestureDetector(
      behavior: HitTestBehavior.translucent,
      onTapDown: (_) {
        if (widget.focusedPaneIsLeft != isLeft) {
          widget.onFocusPaneChanged(isLeft);
        }
      },
      child: Container(
        color: tokens.bgChrome,
        child: Column(
          children: [
            // --- CABECERA DEL PANEL (36px) ---
            Container(
              height: tokens.paneHeaderHeight,
              padding: const EdgeInsets.symmetric(horizontal: 10),
              decoration: BoxDecoration(
                color: tokens.bgBar,
                border: Border(
                  bottom: BorderSide(
                    color: focused ? tokens.accentPrimary : tokens.borderHairline,
                    width: 2,
                  ),
                ),
              ),
              child: Row(
                mainAxisAlignment: MainAxisAlignment.spaceBetween,
                children: [
                  Row(
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      Container(
                        width: 7,
                        height: 7,
                        decoration: BoxDecoration(
                          color: focused ? tokens.accentPrimary : tokens.borderHairline,
                          shape: BoxShape.circle,
                        ),
                      ),
                      const SizedBox(width: 8),
                      _SurfaceSelector(
                        tokens: tokens,
                        value: surface,
                        onChanged: isLeft
                            ? widget.onLeftSurfaceChanged
                            : widget.onRightSurfaceChanged,
                      ),
                    ],
                  ),
                  if (isLeft)
                    MouseRegion(
                      cursor: SystemMouseCursors.click,
                      child: GestureDetector(
                        onTap: widget.onSwapPanes,
                        child: Row(
                          mainAxisSize: MainAxisSize.min,
                          children: [
                            Icon(Icons.swap_horiz_rounded,
                                size: 15, color: tokens.textSecondary),
                            const SizedBox(width: 4),
                            Text(
                              'Intercambiar',
                              style: TextStyle(
                                fontFamily: tokens.uiFontFamily,
                                fontSize: 11.5,
                                color: tokens.textSecondary,
                              ),
                            ),
                          ],
                        ),
                      ),
                    )
                  else
                    Row(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        Container(
                          width: 6,
                          height: 6,
                          decoration: const BoxDecoration(
                            color: Color(0xFF10B981),
                            shape: BoxShape.circle,
                          ),
                        ),
                        const SizedBox(width: 5),
                        Text(
                          widget.irSyncLabel,
                          style: TextStyle(
                            fontFamily: tokens.uiFontFamily,
                            fontSize: 11,
                            fontWeight: FontWeight.w500,
                            color: const Color(0xFF10B981),
                          ),
                        ),
                      ],
                    ),
                ],
              ),
            ),

            // --- CONTENIDO DE LA SUPERFICIE ---
            Expanded(
              child: surface == TeXSyncSurfaceKind.latex
                  ? _buildLatexEditorSurface(tokens)
                  : _buildVisualDocumentSurface(tokens, surface),
            ),
          ],
        ),
      ),
    );
  }

  Widget _buildLatexEditorSurface(TeXSyncThemeTokens tokens) {
    final lineCount = '\n'.allMatches(_latexController.text).length + 1;

    return Padding(
      padding: const EdgeInsets.all(14),
      child: Container(
        decoration: BoxDecoration(
          color: tokens.bgSurface,
          borderRadius: BorderRadius.circular(6),
          border: Border.all(color: tokens.borderHairline, width: 1),
        ),
        child: Column(
          children: [
            Container(
              height: 32,
              padding: const EdgeInsets.symmetric(horizontal: 10),
              decoration: BoxDecoration(
                color: tokens.bgBar,
                border: Border(
                  bottom: BorderSide(color: tokens.borderHairline, width: 1),
                ),
              ),
              child: Row(
                mainAxisAlignment: MainAxisAlignment.spaceBetween,
                children: [
                  Text(
                    'main.tex · UTF-8',
                    style: TextStyle(
                      fontFamily: tokens.codeFontFamily,
                      fontSize: 11,
                      color: tokens.textSecondary,
                    ),
                  ),
                  MouseRegion(
                    cursor: SystemMouseCursors.click,
                    child: GestureDetector(
                      onTap: () => widget.onApplyLatex(_latexController.text),
                      child: Container(
                        padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
                        decoration: BoxDecoration(
                          color: tokens.accentSoft,
                          borderRadius: BorderRadius.circular(4),
                          border: Border.all(color: tokens.accentPrimary, width: 1),
                        ),
                        child: Text(
                          'Aplicar al IR',
                          style: TextStyle(
                            fontFamily: tokens.uiFontFamily,
                            fontSize: 11,
                            fontWeight: FontWeight.w600,
                            color: tokens.accentPrimary,
                          ),
                        ),
                      ),
                    ),
                  ),
                ],
              ),
            ),
            Expanded(
              child: SingleChildScrollView(
                padding: const EdgeInsets.all(14),
                child: Row(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    // Gutter de números de línea
                    SizedBox(
                      width: 34,
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.end,
                        children: List.generate(lineCount.clamp(1, 500), (i) {
                          return Text(
                            '${i + 1}',
                            style: TextStyle(
                              fontFamily: tokens.codeFontFamily,
                              fontSize: tokens.codeFontSize,
                              height: 1.6,
                              color: tokens.textMuted,
                            ),
                          );
                        }),
                      ),
                    ),
                    const SizedBox(width: 12),
                    Expanded(
                      child: TextField(
                        controller: _latexController,
                        maxLines: null,
                        keyboardType: TextInputType.multiline,
                        style: TextStyle(
                          fontFamily: tokens.codeFontFamily,
                          fontSize: tokens.codeFontSize,
                          height: 1.6,
                          color: tokens.textPrimary,
                        ),
                        decoration: const InputDecoration(
                          isDense: true,
                          border: InputBorder.none,
                          contentPadding: EdgeInsets.zero,
                        ),
                        onChanged: (val) {
                          setState(() {});
                          widget.onLatexChanged(val);
                        },
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ],
        ),
      ),
    );
  }

  Widget _buildVisualDocumentSurface(
    TeXSyncThemeTokens tokens,
    TeXSyncSurfaceKind surface,
  ) {
    final s = widget.ribbonState;
    final scale = (s.zoomPercent / 100.0).clamp(0.5, 2.0);
    final isLandscape = s.orientation == 'landscape' && !surface.isPresentation;
    final sheetWidth = surface.isPresentation
        ? (s.slideRatio == '4:3' ? 600.0 : 720.0)
        : (isLandscape ? 820.0 : 640.0);

    final sheetChild = widget.visualSurfaceBuilder != null
        ? widget.visualSurfaceBuilder!(context, surface)
        : Center(
            child: Text(
              surface.isPresentation
                  ? 'Lienzo de diapositiva (${s.slideRatio}) listo para DisplayListPainterV2'
                  : 'Hoja limpia lista para DisplayListPainterV2',
              style: TextStyle(
                fontFamily: tokens.docFontFamily,
                fontSize: tokens.docFontSize,
                color: tokens.paperSub,
              ),
            ),
          );

    return SingleChildScrollView(
      padding: const EdgeInsets.all(18),
      child: Column(
        children: [
          if (s.showRuler && !surface.isPresentation)
            Container(
              width: sheetWidth,
              height: 20,
              margin: const EdgeInsets.only(bottom: 10),
              padding: const EdgeInsets.symmetric(horizontal: 12),
              decoration: BoxDecoration(
                color: tokens.bgSurface,
                borderRadius: BorderRadius.circular(4),
                border: Border.all(color: tokens.borderHairline, width: 1),
              ),
              child: Row(
                mainAxisAlignment: MainAxisAlignment.spaceBetween,
                children: [
                  Text('0 cm', style: _rulerStyle(tokens)),
                  Text('3', style: _rulerStyle(tokens)),
                  Text('6', style: _rulerStyle(tokens)),
                  Text('9', style: _rulerStyle(tokens)),
                  Text('12', style: _rulerStyle(tokens)),
                  Text('15', style: _rulerStyle(tokens)),
                  Text(
                    '${s.pageSize} · ${isLandscape ? 'Horiz.' : 'Vert.'}',
                    style: _rulerStyle(tokens),
                  ),
                ],
              ),
            ),
          Transform.scale(
            scale: scale,
            alignment: Alignment.topCenter,
            child: Container(
              width: sheetWidth,
              constraints: BoxConstraints(
                minHeight: surface.isPresentation ? 405 : (isLandscape ? 480 : 620),
              ),
              decoration: BoxDecoration(
                color: _resolvePaperColor(tokens, s.pageColor),
                borderRadius: BorderRadius.circular(surface.isPresentation ? 6 : 3),
                border: Border.all(
                  color: s.pageBorder != 'none'
                      ? tokens.accentPrimary
                      : tokens.paperBorder,
                  width: s.pageBorder == 'double' ? 2.0 : 1.0,
                ),
                boxShadow: const [
                  BoxShadow(
                    color: Color(0x16000000),
                    blurRadius: 18,
                    offset: Offset(0, 4),
                  ),
                ],
              ),
              child: Stack(
                children: [
                  if (s.watermark.isNotEmpty && !surface.isPresentation)
                    Positioned.fill(
                      child: IgnorePointer(
                        child: Center(
                          child: Transform.rotate(
                            angle: -0.48,
                            child: Text(
                              s.watermark,
                              style: TextStyle(
                                fontFamily: tokens.uiFontFamily,
                                fontSize: 44,
                                fontWeight: FontWeight.w700,
                                letterSpacing: 8,
                                color: tokens.paperInk.withAlpha(28),
                              ),
                            ),
                          ),
                        ),
                      ),
                    ),
                  Padding(
                    padding: _resolvePaperPadding(s, surface.isPresentation),
                    child: sheetChild,
                  ),
                ],
              ),
            ),
          ),
        ],
      ),
    );
  }

  EdgeInsets _resolvePaperPadding(TeXSyncRibbonState s, bool isPresentation) {
    if (isPresentation) return const EdgeInsets.symmetric(horizontal: 42, vertical: 34);
    switch (s.margin) {
      case 'narrow':
        return const EdgeInsets.symmetric(horizontal: 26, vertical: 22);
      case 'moderate':
        return const EdgeInsets.symmetric(horizontal: 36, vertical: 38);
      case 'wide':
        return const EdgeInsets.symmetric(horizontal: 70, vertical: 52);
      default:
        return const EdgeInsets.symmetric(horizontal: 48, vertical: 42);
    }
  }

  Color _resolvePaperColor(TeXSyncThemeTokens tokens, String hex) {
    if (hex == '#FDFBF5') return const Color(0xFFFDFBF5);
    if (hex == '#F4F5F7') return const Color(0xFFF4F5F7);
    if (hex == '#F3F7FF') return const Color(0xFFF3F7FF);
    return tokens.paperBg;
  }

  TextStyle _rulerStyle(TeXSyncThemeTokens tokens) {
    return TextStyle(
      fontFamily: tokens.codeFontFamily,
      fontSize: 10,
      color: tokens.textMuted,
    );
  }

  Widget _buildCommentsSidebar(TeXSyncThemeTokens tokens) {
    return Container(
      width: tokens.rightSidebarWidth,
      decoration: BoxDecoration(
        color: tokens.bgSurface,
        border: Border(
          left: BorderSide(color: tokens.borderHairline, width: 1),
        ),
      ),
      child: Column(
        children: [
          Container(
            height: 40,
            padding: const EdgeInsets.symmetric(horizontal: 12),
            decoration: BoxDecoration(
              border: Border(
                bottom: BorderSide(color: tokens.borderHairline, width: 1),
              ),
            ),
            child: Row(
              mainAxisAlignment: MainAxisAlignment.spaceBetween,
              children: [
                Text(
                  'Comentarios',
                  style: TextStyle(
                    fontFamily: tokens.uiFontFamily,
                    fontSize: 13,
                    fontWeight: FontWeight.w600,
                    color: tokens.textPrimary,
                  ),
                ),
                IconButton(
                  onPressed: widget.onCloseComments,
                  icon: Icon(Icons.close_rounded, size: 16, color: tokens.textSecondary),
                  padding: EdgeInsets.zero,
                  constraints: const BoxConstraints(minWidth: 26, minHeight: 26),
                ),
              ],
            ),
          ),
          Expanded(
            child: widget.comments.isEmpty
                ? Padding(
                    padding: const EdgeInsets.all(14),
                    child: Text(
                      'Sin comentarios en este documento.',
                      style: TextStyle(
                        fontFamily: tokens.uiFontFamily,
                        fontSize: 12,
                        color: tokens.textMuted,
                      ),
                    ),
                  )
                : ListView.builder(
                    padding: const EdgeInsets.all(10),
                    itemCount: widget.comments.length,
                    itemBuilder: (context, index) {
                      final c = widget.comments[index];
                      return Container(
                        margin: const EdgeInsets.only(bottom: 8),
                        padding: const EdgeInsets.all(10),
                        decoration: BoxDecoration(
                          color: tokens.bgChrome,
                          borderRadius: BorderRadius.circular(7),
                          border: Border.all(color: tokens.borderHairline, width: 1),
                        ),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(
                              c.author,
                              style: TextStyle(
                                fontFamily: tokens.uiFontFamily,
                                fontSize: 12,
                                fontWeight: FontWeight.w600,
                                color: tokens.textPrimary,
                              ),
                            ),
                            const SizedBox(height: 3),
                            Text(
                              c.text,
                              style: TextStyle(
                                fontFamily: tokens.uiFontFamily,
                                fontSize: 12,
                                color: tokens.textSecondary,
                              ),
                            ),
                          ],
                        ),
                      );
                    },
                  ),
          ),
          Container(
            padding: const EdgeInsets.all(10),
            decoration: BoxDecoration(
              border: Border(
                top: BorderSide(color: tokens.borderHairline, width: 1),
              ),
            ),
            child: Row(
              children: [
                Expanded(
                  child: Container(
                    height: 30,
                    padding: const EdgeInsets.symmetric(horizontal: 8),
                    alignment: Alignment.centerLeft,
                    decoration: BoxDecoration(
                      color: tokens.bgChrome,
                      borderRadius: BorderRadius.circular(6),
                      border: Border.all(color: tokens.borderHairline, width: 1),
                    ),
                    child: TextField(
                      controller: _commentController,
                      style: TextStyle(
                        fontFamily: tokens.uiFontFamily,
                        fontSize: 12,
                        color: tokens.textPrimary,
                      ),
                      decoration: InputDecoration(
                        isDense: true,
                        border: InputBorder.none,
                        hintText: 'Escribe un comentario…',
                        hintStyle: TextStyle(color: tokens.textMuted, fontSize: 12),
                        contentPadding: EdgeInsets.zero,
                      ),
                      onSubmitted: (_) => _submitComment(),
                    ),
                  ),
                ),
                const SizedBox(width: 6),
                MouseRegion(
                  cursor: SystemMouseCursors.click,
                  child: GestureDetector(
                    onTap: _submitComment,
                    child: Container(
                      height: 30,
                      padding: const EdgeInsets.symmetric(horizontal: 10),
                      alignment: Alignment.center,
                      decoration: BoxDecoration(
                        color: tokens.accentPrimary,
                        borderRadius: BorderRadius.circular(6),
                      ),
                      child: Text(
                        'Enviar',
                        style: TextStyle(
                          fontFamily: tokens.uiFontFamily,
                          fontSize: 11.5,
                          fontWeight: FontWeight.w600,
                          color: tokens.accentInk,
                        ),
                      ),
                    ),
                  ),
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }

  void _submitComment() {
    final text = _commentController.text.trim();
    if (text.isEmpty) return;
    widget.onAddComment(text);
    _commentController.clear();
  }
}

class _SurfaceSelector extends StatelessWidget {
  const _SurfaceSelector({
    required this.tokens,
    required this.value,
    required this.onChanged,
  });

  final TeXSyncThemeTokens tokens;
  final TeXSyncSurfaceKind value;
  final ValueChanged<TeXSyncSurfaceKind> onChanged;

  @override
  Widget build(BuildContext context) {
    return PopupMenuButton<TeXSyncSurfaceKind>(
      offset: const Offset(0, 28),
      color: tokens.bgSurface,
      surfaceTintColor: Colors.transparent,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(8),
        side: BorderSide(color: tokens.borderHairline),
      ),
      onSelected: onChanged,
      itemBuilder: (context) => TeXSyncSurfaceKind.values.map((k) {
        return PopupMenuItem<TeXSyncSurfaceKind>(
          value: k,
          height: 32,
          child: Text(
            k.label,
            style: TextStyle(
              fontFamily: tokens.uiFontFamily,
              fontSize: 12,
              fontWeight: k == value ? FontWeight.w600 : FontWeight.w400,
              color: k == value ? tokens.accentPrimary : tokens.textPrimary,
            ),
          ),
        );
      }).toList(),
      child: Container(
        height: 24,
        padding: const EdgeInsets.symmetric(horizontal: 8),
        decoration: BoxDecoration(
          color: tokens.bgSurface,
          borderRadius: BorderRadius.circular(4),
          border: Border.all(color: tokens.borderHairline, width: 1),
        ),
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(
              value.label,
              style: TextStyle(
                fontFamily: tokens.uiFontFamily,
                fontSize: 11.5,
                fontWeight: FontWeight.w500,
                color: tokens.textPrimary,
              ),
            ),
            const SizedBox(width: 4),
            Icon(Icons.arrow_drop_down_rounded, size: 16, color: tokens.textSecondary),
          ],
        ),
      ),
    );
  }
}
