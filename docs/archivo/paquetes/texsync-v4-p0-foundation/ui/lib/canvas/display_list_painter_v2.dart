import 'dart:collection';

import 'package:flutter/material.dart';

import '../models/display_list.dart';

/// Resultado de una prueba de colisión (`hitTest`) sobre una página del `DisplayList`.
class DisplayListHitResult {
  const DisplayListHitResult({
    required this.pageIndex,
    required this.command,
    required this.logicalPoint,
  });

  final int pageIndex;
  final DrawCommandDto command;
  final Offset logicalPoint;
}

/// Evalúa qué comando de [page] intersecta con [canvasOffset] (coordenadas escaladas por [zoom]).
DrawCommandDto? hitTestDisplayPage(
  DisplayPageDto page,
  Offset canvasOffset,
  double zoom,
) {
  if (zoom <= 0) return null;
  final logicalPoint = Offset(canvasOffset.dx / zoom, canvasOffset.dy / zoom);
  for (var i = page.commands.length - 1; i >= 0; i--) {
    final cmd = page.commands[i];
    if (cmd.hitTest(logicalPoint)) {
      return cmd;
    }
  }
  return null;
}

/// Clave inmutable para indexar instancias de [TextPainter] en [BoundedTextPainterCache].
@immutable
class _TextPainterCacheKey {
  const _TextPainterCacheKey({
    required this.text,
    required this.fontFamily,
    required this.fontSize,
    required this.fontWeight,
    required this.italic,
    required this.colorValue,
    required this.textAlign,
    required this.widthHalfPt,
  });

  final String text;
  final String fontFamily;
  final double fontSize;
  final int fontWeight;
  final bool italic;
  final int colorValue;
  final String textAlign;
  final int widthHalfPt;

  @override
  bool operator ==(Object other) {
    return identical(this, other) ||
        (other is _TextPainterCacheKey &&
            other.text == text &&
            other.fontFamily == fontFamily &&
            other.fontSize == fontSize &&
            other.fontWeight == fontWeight &&
            other.italic == italic &&
            other.colorValue == colorValue &&
            other.textAlign == textAlign &&
            other.widthHalfPt == widthHalfPt);
  }

  @override
  int get hashCode => Object.hash(
        text,
        fontFamily,
        fontSize,
        fontWeight,
        italic,
        colorValue,
        textAlign,
        widthHalfPt,
      );
}

/// Caché LRU acotado de [TextPainter] con `.dispose()` explícito al evictar y al liberar.
///
/// Evita fugas de memoria Skia (`ui.Paragraph`) en sesiones largas de edición y
/// elimina el re-maquetado repetitivo en cada repintado.
class BoundedTextPainterCache {
  BoundedTextPainterCache({
    this.maxEntries = defaultMaxEntries,
  }) : assert(maxEntries > 0, 'maxEntries debe ser mayor que 0');

  static const int defaultMaxEntries = 256;

  final int maxEntries;
  final LinkedHashMap<_TextPainterCacheKey, TextPainter> _entries =
      LinkedHashMap<_TextPainterCacheKey, TextPainter>();

  bool _disposed = false;
  int _hits = 0;
  int _misses = 0;

  int get length => _entries.length;
  int get hits => _hits;
  int get misses => _misses;
  bool get isDisposed => _disposed;

  /// Obtiene un [TextPainter] ya maquetado para [text] y [cmd], o lo crea y almacena.
  TextPainter obtain({
    required String text,
    required DrawCommandDto cmd,
    required Color color,
    required double maxWidth,
  }) {
    assert(!_disposed, 'BoundedTextPainterCache ya fue liberado con dispose().');

    final safeWidth = maxWidth.clamp(1.0, double.infinity);
    final key = _TextPainterCacheKey(
      text: text,
      fontFamily: cmd.fontFamily,
      fontSize: cmd.fontSize,
      fontWeight: cmd.fontWeight,
      italic: cmd.italic,
      colorValue: color.toARGB32(),
      textAlign: cmd.textAlign,
      widthHalfPt: (safeWidth * 2).round(),
    );

    final existing = _entries.remove(key);
    if (existing != null) {
      _entries[key] = existing;
      _hits += 1;
      return existing;
    }

    _misses += 1;
    final textAlign = switch (cmd.textAlign) {
      'center' => TextAlign.center,
      'right' => TextAlign.right,
      'justify' => TextAlign.justify,
      _ => TextAlign.left,
    };

    final fontWeight = switch (cmd.fontWeight) {
      >= 700 => FontWeight.w700,
      >= 600 => FontWeight.w600,
      >= 500 => FontWeight.w500,
      _ => FontWeight.w400,
    };

    final painter = TextPainter(
      text: TextSpan(
        text: text,
        style: TextStyle(
          fontFamily: cmd.fontFamily,
          fontSize: cmd.fontSize,
          fontWeight: fontWeight,
          fontStyle: cmd.italic ? FontStyle.italic : FontStyle.normal,
          color: color,
          height: 1.35,
        ),
      ),
      textAlign: textAlign,
      textDirection: TextDirection.ltr,
    )..layout(minWidth: safeWidth, maxWidth: safeWidth);

    _entries[key] = painter;
    _evictIfNeeded();
    return painter;
  }

  void _evictIfNeeded() {
    while (_entries.length > maxEntries) {
      final oldestKey = _entries.keys.first;
      final evicted = _entries.remove(oldestKey);
      evicted?.dispose();
    }
  }

  /// Libera todas las entradas actuales llamando `.dispose()` en cada [TextPainter].
  void clear() {
    for (final painter in _entries.values) {
      painter.dispose();
    }
    _entries.clear();
  }

  /// Libera definitivamente el caché y sus recursos nativos Skia.
  void dispose() {
    if (_disposed) return;
    clear();
    _disposed = true;
  }
}

/// Painter estático de página aislado en `RepaintBoundary`.
///
/// No recibe `hoveredNodeId` ni `selectedNodeId`, por lo que mover el ratón
/// jamás dispara re-maquetado de texto ni repintado de la página base.
class StaticPagePainter extends CustomPainter {
  const StaticPagePainter({
    required this.page,
    required this.mode,
    required this.textCache,
    this.zoom = 1.0,
    this.showMargins = true,
    this.showGrid = false,
    this.accentColor = const Color(0xFF1A56DB),
  });

  final DisplayPageDto page;
  final DocumentModeDto mode;
  final BoundedTextPainterCache textCache;
  final double zoom;
  final bool showMargins;
  final bool showGrid;
  final Color accentColor;

  @override
  void paint(Canvas canvas, Size size) {
    if (textCache.isDisposed) return;

    canvas.save();
    canvas.scale(zoom, zoom);

    final pageRect = Rect.fromLTWH(0, 0, page.widthPt, page.heightPt);
    final cornerRadius = mode == DocumentModeDto.powerpoint ? 4.0 : 2.0;
    final pageRRect = RRect.fromRectAndRadius(
      pageRect,
      Radius.circular(cornerRadius),
    );

    canvas.drawShadow(
      Path()..addRRect(pageRRect),
      const Color(0x55000000),
      mode == DocumentModeDto.powerpoint ? 10.0 : 7.0,
      true,
    );

    canvas.drawRRect(pageRRect, Paint()..color = Color(page.backgroundColor));
    canvas.drawRRect(
      pageRRect,
      Paint()
        ..color = const Color(0x26000000)
        ..style = PaintingStyle.stroke
        ..strokeWidth = 0.75,
    );

    canvas.clipRRect(pageRRect);

    if (showMargins && mode == DocumentModeDto.word) {
      _drawMarginGuides(canvas);
    }
    if (showGrid && mode == DocumentModeDto.powerpoint) {
      _drawSlideGrid(canvas);
    }

    for (final cmd in page.commands) {
      _drawCommand(canvas, cmd);
    }

    canvas.restore();
  }

  void _drawMarginGuides(Canvas canvas) {
    final rect = page.contentRect;
    final paint = Paint()
      ..color = const Color(0x2264748B)
      ..style = PaintingStyle.stroke
      ..strokeWidth = 0.75;

    const mark = 10.0;
    canvas.drawLine(rect.topLeft, rect.topLeft + const Offset(-mark, 0), paint);
    canvas.drawLine(rect.topLeft, rect.topLeft + const Offset(0, -mark), paint);
    canvas.drawLine(rect.topRight, rect.topRight + const Offset(mark, 0), paint);
    canvas.drawLine(rect.topRight, rect.topRight + const Offset(0, -mark), paint);
    canvas.drawLine(
      rect.bottomLeft,
      rect.bottomLeft + const Offset(-mark, 0),
      paint,
    );
    canvas.drawLine(
      rect.bottomLeft,
      rect.bottomLeft + const Offset(0, mark),
      paint,
    );
    canvas.drawLine(
      rect.bottomRight,
      rect.bottomRight + const Offset(mark, 0),
      paint,
    );
    canvas.drawLine(
      rect.bottomRight,
      rect.bottomRight + const Offset(0, mark),
      paint,
    );
  }

  void _drawSlideGrid(Canvas canvas) {
    final paint = Paint()
      ..color = const Color(0x1494A3B8)
      ..strokeWidth = 0.6;
    const step = 40.0;
    for (double x = step; x < page.widthPt; x += step) {
      canvas.drawLine(Offset(x, 0), Offset(x, page.heightPt), paint);
    }
    for (double y = step; y < page.heightPt; y += step) {
      canvas.drawLine(Offset(0, y), Offset(page.widthPt, y), paint);
    }
  }

  void _drawCommand(Canvas canvas, DrawCommandDto cmd) {
    final rect = cmd.bounds;
    switch (cmd.kind) {
      case DrawCommandKind.rect:
        final rrect = RRect.fromRectAndRadius(
          rect,
          Radius.circular(cmd.cornerRadius),
        );
        if (cmd.fillColor != null) {
          canvas.drawRRect(rrect, Paint()..color = Color(cmd.fillColor!));
        }
        if (cmd.strokeColor != null) {
          canvas.drawRRect(
            rrect,
            Paint()
              ..color = Color(cmd.strokeColor!)
              ..style = PaintingStyle.stroke
              ..strokeWidth = cmd.strokeWidth,
          );
        }

      case DrawCommandKind.line:
        final paint = Paint()
          ..color = Color(cmd.strokeColor ?? 0xFFCBD5E1)
          ..strokeWidth = cmd.strokeWidth;
        canvas.drawLine(
          Offset(rect.left, rect.top + rect.height / 2),
          Offset(rect.right, rect.top + rect.height / 2),
          paint,
        );

      case DrawCommandKind.text:
        _paintCachedText(
          canvas,
          text: cmd.text ?? '',
          rect: rect,
          cmd: cmd,
          color: Color(cmd.fillColor ?? 0xFF111827),
        );

      case DrawCommandKind.bullet:
        canvas.drawCircle(
          Offset(rect.left + 4, rect.top + cmd.fontSize * 0.72),
          2.4,
          Paint()..color = Color(cmd.fillColor ?? 0xFF1F2937),
        );
        _paintCachedText(
          canvas,
          text: cmd.text ?? '',
          rect: Rect.fromLTWH(
            rect.left + 14,
            rect.top,
            (rect.width - 14).clamp(10, double.infinity),
            rect.height,
          ),
          cmd: cmd,
          color: Color(cmd.fillColor ?? 0xFF1F2937),
        );

      case DrawCommandKind.callout:
        final radius = Radius.circular(cmd.cornerRadius > 0 ? cmd.cornerRadius : 6);
        final rrect = RRect.fromRectAndRadius(rect, radius);
        canvas.drawRRect(
          rrect,
          Paint()..color = Color(cmd.fillColor ?? 0xFFF1F5F9),
        );
        final accentBar = RRect.fromRectAndCorners(
          Rect.fromLTWH(rect.left, rect.top, 4.0, rect.height),
          topLeft: radius,
          bottomLeft: radius,
        );
        canvas.drawRRect(
          accentBar,
          Paint()..color = Color(cmd.strokeColor ?? accentColor.toARGB32()),
        );
        _paintCachedText(
          canvas,
          text: cmd.text ?? '',
          rect: rect.deflate(12).translate(4, 0),
          cmd: cmd,
          color: const Color(0xFF1E293B),
        );

      case DrawCommandKind.math:
        final rrect = RRect.fromRectAndRadius(
          rect,
          Radius.circular(cmd.cornerRadius > 0 ? cmd.cornerRadius : 6),
        );
        canvas.drawRRect(
          rrect,
          Paint()..color = Color(cmd.fillColor ?? 0xFFF8FAFC),
        );
        canvas.drawRRect(
          rrect,
          Paint()
            ..color = Color(cmd.strokeColor ?? 0xFFCBD5E1)
            ..style = PaintingStyle.stroke
            ..strokeWidth = 0.9,
        );
        _paintCachedText(
          canvas,
          text: cmd.text ?? '',
          rect: rect.deflate(8),
          cmd: cmd,
          color: const Color(0xFF0F172A),
          centerVertically: true,
        );

      case DrawCommandKind.image:
        final rrect = RRect.fromRectAndRadius(
          rect,
          Radius.circular(cmd.cornerRadius > 0 ? cmd.cornerRadius : 6),
        );
        canvas.drawRRect(
          rrect,
          Paint()..color = Color(cmd.fillColor ?? 0xFFF8FAFC),
        );
        canvas.drawRRect(
          rrect,
          Paint()
            ..color = Color(cmd.strokeColor ?? 0xFF94A3B8)
            ..style = PaintingStyle.stroke
            ..strokeWidth = 1.0,
        );
        _paintCachedText(
          canvas,
          text: cmd.text ?? 'Figura',
          rect: Rect.fromLTWH(
            rect.left + 12,
            rect.bottom - 26,
            (rect.width - 24).clamp(10, double.infinity),
            20,
          ),
          cmd: cmd.copyWith(textAlign: 'center'),
          color: const Color(0xFF475569),
        );
    }
  }

  void _paintCachedText(
    Canvas canvas, {
    required String text,
    required Rect rect,
    required DrawCommandDto cmd,
    required Color color,
    bool centerVertically = false,
  }) {
    final painter = textCache.obtain(
      text: text,
      cmd: cmd,
      color: color,
      maxWidth: rect.width,
    );
    final dy = centerVertically
        ? rect.top + ((rect.height - painter.height) / 2).clamp(0.0, rect.height)
        : rect.top;
    painter.paint(canvas, Offset(rect.left, dy));
  }

  @override
  bool shouldRepaint(covariant StaticPagePainter oldDelegate) {
    return oldDelegate.page != page ||
        oldDelegate.mode != mode ||
        oldDelegate.zoom != zoom ||
        oldDelegate.showMargins != showMargins ||
        oldDelegate.showGrid != showGrid ||
        oldDelegate.accentColor != accentColor ||
        !identical(oldDelegate.textCache, textCache);
  }
}

/// Painter ligero exclusivo para overlays de hover y selección de nodos.
///
/// Al estar desacoplado de [StaticPagePainter], los eventos de puntero sólo
/// redibujan rectángulos vectoriales mínimos sin tocar el caché de texto.
class SelectionOverlayPainter extends CustomPainter {
  const SelectionOverlayPainter({
    required this.page,
    this.zoom = 1.0,
    this.selectedNodeId,
    this.hoveredNodeId,
    this.accentColor = const Color(0xFF1A56DB),
  });

  final DisplayPageDto page;
  final double zoom;
  final String? selectedNodeId;
  final String? hoveredNodeId;
  final Color accentColor;

  @override
  void paint(Canvas canvas, Size size) {
    if (selectedNodeId == null && hoveredNodeId == null) return;

    canvas.save();
    canvas.scale(zoom, zoom);

    for (final cmd in page.commands) {
      if (cmd.nodeId == hoveredNodeId && cmd.nodeId != selectedNodeId) {
        _drawHoverOverlay(canvas, cmd.bounds);
      }
      if (cmd.nodeId == selectedNodeId) {
        _drawSelectionOverlay(canvas, cmd.bounds);
      }
    }

    canvas.restore();
  }

  void _drawHoverOverlay(Canvas canvas, Rect bounds) {
    canvas.drawRect(
      bounds.inflate(2),
      Paint()
        ..color = accentColor.withValues(alpha: 0.45)
        ..style = PaintingStyle.stroke
        ..strokeWidth = 1.0,
    );
  }

  void _drawSelectionOverlay(Canvas canvas, Rect bounds) {
    final inflated = bounds.inflate(3);
    canvas.drawRect(
      inflated,
      Paint()..color = accentColor.withValues(alpha: 0.08),
    );
    canvas.drawRect(
      inflated,
      Paint()
        ..color = accentColor
        ..style = PaintingStyle.stroke
        ..strokeWidth = 1.5,
    );

    const handleRadius = 3.2;
    final handleFill = Paint()..color = Colors.white;
    final handleStroke = Paint()
      ..color = accentColor
      ..style = PaintingStyle.stroke
      ..strokeWidth = 1.4;

    for (final corner in [
      inflated.topLeft,
      inflated.topRight,
      inflated.bottomLeft,
      inflated.bottomRight,
    ]) {
      final handleRect = Rect.fromCircle(center: corner, radius: handleRadius);
      canvas.drawRect(handleRect, handleFill);
      canvas.drawRect(handleRect, handleStroke);
    }
  }

  @override
  bool shouldRepaint(covariant SelectionOverlayPainter oldDelegate) {
    return oldDelegate.page != page ||
        oldDelegate.zoom != zoom ||
        oldDelegate.selectedNodeId != selectedNodeId ||
        oldDelegate.hoveredNodeId != hoveredNodeId ||
        oldDelegate.accentColor != accentColor;
  }
}

/// Lienzo interactivo v2 (P0.5) con caché LRU acotado de [TextPainter],
/// separación de painters (`StaticPagePainter` + `SelectionOverlayPainter`),
/// accesibilidad `Semantics` y scroll bidireccional cuando `zoom > 1.0`.
class DisplayPageCanvasV2 extends StatefulWidget {
  const DisplayPageCanvasV2({
    super.key,
    required this.page,
    required this.mode,
    this.zoom = 1.0,
    this.selectedNodeId,
    this.showMargins = true,
    this.showGrid = false,
    this.maxCachedTextPainters = BoundedTextPainterCache.defaultMaxEntries,
    this.semanticLabel,
    this.onNodeSelected,
  });

  final DisplayPageDto page;
  final DocumentModeDto mode;
  final double zoom;
  final String? selectedNodeId;
  final bool showMargins;
  final bool showGrid;
  final int maxCachedTextPainters;
  final String? semanticLabel;
  final ValueChanged<DisplayListHitResult?>? onNodeSelected;

  @override
  State<DisplayPageCanvasV2> createState() => _DisplayPageCanvasV2State();
}

class _DisplayPageCanvasV2State extends State<DisplayPageCanvasV2> {
  late final BoundedTextPainterCache _textCache;
  late final ScrollController _verticalController;
  late final ScrollController _horizontalController;

  String? _hoveredNodeId;

  @override
  void initState() {
    super.initState();
    _textCache = BoundedTextPainterCache(maxEntries: widget.maxCachedTextPainters);
    _verticalController = ScrollController();
    _horizontalController = ScrollController();
  }

  @override
  void dispose() {
    _textCache.dispose();
    _verticalController.dispose();
    _horizontalController.dispose();
    super.dispose();
  }

  String _buildSemanticsLabel() {
    if (widget.semanticLabel != null && widget.semanticLabel!.isNotEmpty) {
      return widget.semanticLabel!;
    }
    final modeLabel = switch (widget.mode) {
      DocumentModeDto.word => 'Página de documento Word',
      DocumentModeDto.powerpoint => 'Diapositiva PowerPoint',
      DocumentModeDto.pdf => 'Página PDF',
    };
    final zoomPct = (widget.zoom * 100).round();
    return '$modeLabel ${widget.page.pageIndex + 1}: ${widget.page.title} ($zoomPct%)';
  }

  String _buildSemanticsValue() {
    if (widget.selectedNodeId == null) {
      return '${widget.page.commands.length} elementos renderizados';
    }
    return 'Nodo seleccionado: ${widget.selectedNodeId}';
  }

  Widget _buildLayeredCanvas(Color accentColor, Size scaledSize) {
    return Semantics(
      container: true,
      label: _buildSemanticsLabel(),
      value: _buildSemanticsValue(),
      hint: 'Haz clic sobre un elemento del lienzo para seleccionarlo.',
      child: MouseRegion(
        cursor: _hoveredNodeId != null
            ? SystemMouseCursors.click
            : SystemMouseCursors.basic,
        onHover: (event) {
          final hit = hitTestDisplayPage(
            widget.page,
            event.localPosition,
            widget.zoom,
          );
          final nextId = hit?.nodeId;
          if (nextId != _hoveredNodeId) {
            setState(() => _hoveredNodeId = nextId);
          }
        },
        onExit: (_) {
          if (_hoveredNodeId != null) {
            setState(() => _hoveredNodeId = null);
          }
        },
        child: GestureDetector(
          onTapDown: (details) {
            final hit = hitTestDisplayPage(
              widget.page,
              details.localPosition,
              widget.zoom,
            );
            if (hit == null) {
              widget.onNodeSelected?.call(null);
            } else {
              widget.onNodeSelected?.call(
                DisplayListHitResult(
                  pageIndex: widget.page.pageIndex,
                  command: hit,
                  logicalPoint: Offset(
                    details.localPosition.dx / widget.zoom,
                    details.localPosition.dy / widget.zoom,
                  ),
                ),
              );
            }
          },
          child: SizedBox(
            width: scaledSize.width,
            height: scaledSize.height,
            child: Stack(
              fit: StackFit.passthrough,
              children: [
                RepaintBoundary(
                  child: CustomPaint(
                    size: scaledSize,
                    painter: StaticPagePainter(
                      page: widget.page,
                      mode: widget.mode,
                      textCache: _textCache,
                      zoom: widget.zoom,
                      showMargins: widget.showMargins,
                      showGrid: widget.showGrid,
                      accentColor: accentColor,
                    ),
                  ),
                ),
                CustomPaint(
                  size: scaledSize,
                  painter: SelectionOverlayPainter(
                    page: widget.page,
                    zoom: widget.zoom,
                    selectedNodeId: widget.selectedNodeId,
                    hoveredNodeId: _hoveredNodeId,
                    accentColor: accentColor,
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final accent = Theme.of(context).colorScheme.primary;
    final scaledSize = Size(
      widget.page.widthPt * widget.zoom,
      widget.page.heightPt * widget.zoom,
    );

    return LayoutBuilder(
      builder: (context, constraints) {
        final canvasWidget = Padding(
          padding: const EdgeInsets.all(24.0),
          child: _buildLayeredCanvas(accent, scaledSize),
        );

        final needsHorizontalScroll =
            widget.zoom > 1.0 || (scaledSize.width + 48.0) > constraints.maxWidth;

        if (!needsHorizontalScroll) {
          return Scrollbar(
            controller: _verticalController,
            thumbVisibility: true,
            child: SingleChildScrollView(
              controller: _verticalController,
              scrollDirection: Axis.vertical,
              child: ConstrainedBox(
                constraints: BoxConstraints(
                  minWidth: constraints.maxWidth,
                  minHeight: constraints.maxHeight,
                ),
                child: Center(child: canvasWidget),
              ),
            ),
          );
        }

        return Scrollbar(
          controller: _verticalController,
          thumbVisibility: true,
          notificationPredicate: (notification) => notification.depth == 0,
          child: SingleChildScrollView(
            controller: _verticalController,
            scrollDirection: Axis.vertical,
            child: Scrollbar(
              controller: _horizontalController,
              thumbVisibility: true,
              notificationPredicate: (notification) => notification.depth == 0,
              child: SingleChildScrollView(
                controller: _horizontalController,
                scrollDirection: Axis.horizontal,
                child: ConstrainedBox(
                  constraints: BoxConstraints(
                    minWidth: constraints.maxWidth,
                    minHeight: constraints.maxHeight,
                  ),
                  child: Center(child: canvasWidget),
                ),
              ),
            ),
          ),
        );
      },
    );
  }
}
