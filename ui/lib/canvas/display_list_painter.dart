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

/// `CustomPainter` de alto rendimiento que dibuja páginas Word y diapositivas
/// PowerPoint 16:9 directamente desde un `DisplayPageDto`.
class DisplayListPainter extends CustomPainter {
  const DisplayListPainter({
    required this.page,
    required this.mode,
    this.zoom = 1.0,
    this.selectedNodeId,
    this.hoveredNodeId,
    this.showMargins = true,
    this.showGrid = false,
    this.accentColor = const Color(0xFF1A56DB),
  });

  final DisplayPageDto page;
  final DocumentModeDto mode;
  final double zoom;
  final String? selectedNodeId;
  final String? hoveredNodeId;
  final bool showMargins;
  final bool showGrid;
  final Color accentColor;

  /// Evalúa qué nodo del `DisplayList` se encuentra bajo `canvasOffset` (ya escalado por `zoom`).
  DrawCommandDto? hitTestNode(Offset canvasOffset) {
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

  @override
  void paint(Canvas canvas, Size size) {
    canvas.save();
    canvas.scale(zoom, zoom);

    final pageRect = Rect.fromLTWH(0, 0, page.widthPt, page.heightPt);
    final cornerRadius = mode == DocumentModeDto.powerpoint ? 4.0 : 2.0;
    final pageRRect = RRect.fromRectAndRadius(
      pageRect,
      Radius.circular(cornerRadius),
    );

    // Sombra realista de papel o lienzo de diapositiva.
    canvas.drawShadow(
      Path()..addRRect(pageRRect),
      const Color(0x55000000),
      mode == DocumentModeDto.powerpoint ? 10.0 : 7.0,
      true,
    );

    // Fondo de página / diapositiva.
    final bgPaint = Paint()..color = Color(page.backgroundColor);
    canvas.drawRRect(pageRRect, bgPaint);

    // Borde sutil del papel.
    final borderPaint = Paint()
      ..color = const Color(0x26000000)
      ..style = PaintingStyle.stroke
      ..strokeWidth = 0.75;
    canvas.drawRRect(pageRRect, borderPaint);

    canvas.clipRRect(pageRRect);

    // Guías de márgenes en modo Word o cuadrícula sutil en PowerPoint.
    if (showMargins && mode == DocumentModeDto.word) {
      _drawMarginGuides(canvas);
    }
    if (showGrid && mode == DocumentModeDto.powerpoint) {
      _drawSlideGrid(canvas);
    }

    // Renderizado de cada comando del DisplayList.
    for (final cmd in page.commands) {
      _drawCommand(canvas, cmd);
    }

    // Superposiciones de hover y selección de nodos.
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

  void _drawMarginGuides(Canvas canvas) {
    final rect = page.contentRect;
    final paint = Paint()
      ..color = const Color(0x2264748B)
      ..style = PaintingStyle.stroke
      ..strokeWidth = 0.75;

    // Marcas de esquina tipo procesador de texto profesional.
    const mark = 10.0;
    // Superior izquierda
    canvas.drawLine(rect.topLeft, rect.topLeft + const Offset(-mark, 0), paint);
    canvas.drawLine(rect.topLeft, rect.topLeft + const Offset(0, -mark), paint);
    // Superior derecha
    canvas.drawLine(rect.topRight, rect.topRight + const Offset(mark, 0), paint);
    canvas.drawLine(rect.topRight, rect.topRight + const Offset(0, -mark), paint);
    // Inferior izquierda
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
    // Inferior derecha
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
        break;

      case DrawCommandKind.line:
        final paint = Paint()
          ..color = Color(cmd.strokeColor ?? 0xFFCBD5E1)
          ..strokeWidth = cmd.strokeWidth;
        canvas.drawLine(
          Offset(rect.left, rect.top + rect.height / 2),
          Offset(rect.right, rect.top + rect.height / 2),
          paint,
        );
        break;

      case DrawCommandKind.text:
        _paintText(
          canvas,
          text: cmd.text ?? '',
          rect: rect,
          cmd: cmd,
          color: Color(cmd.fillColor ?? 0xFF111827),
        );
        break;

      case DrawCommandKind.bullet:
        final bulletPaint = Paint()..color = Color(cmd.fillColor ?? 0xFF1F2937);
        canvas.drawCircle(
          Offset(rect.left + 4, rect.top + cmd.fontSize * 0.72),
          2.4,
          bulletPaint,
        );
        _paintText(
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
        break;

      case DrawCommandKind.callout:
        final rrect = RRect.fromRectAndRadius(
          rect,
          Radius.circular(cmd.cornerRadius > 0 ? cmd.cornerRadius : 6),
        );
        canvas.drawRRect(
          rrect,
          Paint()..color = Color(cmd.fillColor ?? 0xFFF1F5F9),
        );
        final accentBar = RRect.fromRectAndCorners(
          Rect.fromLTWH(rect.left, rect.top, 4.0, rect.height),
          topLeft: Radius.circular(cmd.cornerRadius > 0 ? cmd.cornerRadius : 6),
          bottomLeft:
              Radius.circular(cmd.cornerRadius > 0 ? cmd.cornerRadius : 6),
        );
        canvas.drawRRect(
          accentBar,
          Paint()..color = Color(cmd.strokeColor ?? accentColor.toARGB32()),
        );
        _paintText(
          canvas,
          text: cmd.text ?? '',
          rect: rect.deflate(12).translate(4, 0),
          cmd: cmd,
          color: const Color(0xFF1E293B),
        );
        break;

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
        _paintText(
          canvas,
          text: cmd.text ?? '',
          rect: rect.deflate(8),
          cmd: cmd,
          color: const Color(0xFF0F172A),
          centerVertically: true,
        );
        break;

      case DrawCommandKind.image:
        final rrect = RRect.fromRectAndRadius(
          rect,
          Radius.circular(cmd.cornerRadius > 0 ? cmd.cornerRadius : 6),
        );
        canvas.drawRRect(
          rrect,
          Paint()..color = Color(cmd.fillColor ?? 0xFFF8FAFC),
        );
        final stroke = Paint()
          ..color = Color(cmd.strokeColor ?? 0xFF94A3B8)
          ..style = PaintingStyle.stroke
          ..strokeWidth = 1.0;
        canvas.drawRRect(rrect, stroke);
        // Curva estilizada simulando gráfico técnico vectorial.
        final wave = Path()
          ..moveTo(rect.left + 20, rect.bottom - 38)
          ..cubicTo(
            rect.left + rect.width * 0.25,
            rect.top + 18,
            rect.left + rect.width * 0.45,
            rect.top + rect.height * 0.48,
            rect.right - 20,
            rect.top + rect.height * 0.38,
          );
        canvas.drawPath(
          wave,
          Paint()
            ..color = accentColor.withValues(alpha: 0.75)
            ..style = PaintingStyle.stroke
            ..strokeWidth = 2.0,
        );
        _paintText(
          canvas,
          text: cmd.text ?? 'Figura',
          rect: Rect.fromLTWH(rect.left + 12, rect.bottom - 26, rect.width - 24, 20),
          cmd: cmd.copyWith(textAlign: 'center'),
          color: const Color(0xFF475569),
        );
        break;
    }
  }

  void _paintText(
    Canvas canvas, {
    required String text,
    required Rect rect,
    required DrawCommandDto cmd,
    required Color color,
    bool centerVertically = false,
  }) {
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
    )..layout(minWidth: rect.width, maxWidth: rect.width);

    final dy = centerVertically
        ? rect.top + ((rect.height - painter.height) / 2).clamp(0.0, rect.height)
        : rect.top;
    painter.paint(canvas, Offset(rect.left, dy));
  }

  void _drawHoverOverlay(Canvas canvas, Rect bounds) {
    final paint = Paint()
      ..color = accentColor.withValues(alpha: 0.45)
      ..style = PaintingStyle.stroke
      ..strokeWidth = 1.0;
    canvas.drawRect(bounds.inflate(2), paint);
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
      final r = Rect.fromCircle(center: corner, radius: handleRadius);
      canvas.drawRect(r, handleFill);
      canvas.drawRect(r, handleStroke);
    }
  }

  @override
  bool shouldRepaint(covariant DisplayListPainter oldDelegate) {
    return oldDelegate.page != page ||
        oldDelegate.mode != mode ||
        oldDelegate.zoom != zoom ||
        oldDelegate.selectedNodeId != selectedNodeId ||
        oldDelegate.hoveredNodeId != hoveredNodeId ||
        oldDelegate.showMargins != showMargins ||
        oldDelegate.showGrid != showGrid ||
        oldDelegate.accentColor != accentColor;
  }
}

/// Widget interactivo que encapsula `DisplayListPainter` con soporte de zoom,
/// hover y selección por `hitTest`.
class DisplayPageCanvas extends StatefulWidget {
  const DisplayPageCanvas({
    super.key,
    required this.page,
    required this.mode,
    this.zoom = 1.0,
    this.selectedNodeId,
    this.showMargins = true,
    this.showGrid = false,
    this.onNodeSelected,
  });

  final DisplayPageDto page;
  final DocumentModeDto mode;
  final double zoom;
  final String? selectedNodeId;
  final bool showMargins;
  final bool showGrid;
  final ValueChanged<DisplayListHitResult?>? onNodeSelected;

  @override
  State<DisplayPageCanvas> createState() => _DisplayPageCanvasState();
}

class _DisplayPageCanvasState extends State<DisplayPageCanvas> {
  String? _hoveredNodeId;

  DisplayListPainter _buildPainter(Color accentColor) {
    return DisplayListPainter(
      page: widget.page,
      mode: widget.mode,
      zoom: widget.zoom,
      selectedNodeId: widget.selectedNodeId,
      hoveredNodeId: _hoveredNodeId,
      showMargins: widget.showMargins,
      showGrid: widget.showGrid,
      accentColor: accentColor,
    );
  }

  @override
  Widget build(BuildContext context) {
    final accent = Theme.of(context).colorScheme.primary;
    final painter = _buildPainter(accent);
    final scaledSize = Size(
      widget.page.widthPt * widget.zoom,
      widget.page.heightPt * widget.zoom,
    );

    return MouseRegion(
      cursor: _hoveredNodeId != null
          ? SystemMouseCursors.click
          : SystemMouseCursors.basic,
      onHover: (event) {
        final hit = painter.hitTestNode(event.localPosition);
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
          final hit = painter.hitTestNode(details.localPosition);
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
        child: RepaintBoundary(
          child: CustomPaint(
            size: scaledSize,
            painter: painter,
          ),
        ),
      ),
    );
  }
}
