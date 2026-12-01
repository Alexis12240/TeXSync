import 'package:flutter/material.dart';
import 'package:material_symbols_icons/symbols.dart';

import '../../canvas/display_list_painter.dart';
import '../../models/display_list.dart';
import '../../theme/m3_theme.dart';

/// Motores de renderizado y exportación PDF disponibles en TeXSync v4.
enum PdfRenderEngine {
  officeFiel('Office Fiel (DisplayList)'),
  officeCom('Office COM'),
  tinyTexPdfLatex('TinyTeX (pdfLaTeX)');

  const PdfRenderEngine(this.label);
  final String label;
}

/// Visor PDF con selector de motor (`Office Fiel (DisplayList)`, `Office COM`,
/// `TinyTeX (pdfLaTeX)`), controles de zoom y SyncTeX bidireccional.
class PdfViewer extends StatefulWidget {
  const PdfViewer({
    super.key,
    required this.displayList,
    required this.onEngineChanged,
    required this.onSyncTexJumpToLine,
    this.onActionNotice,
  });

  final DisplayListDto displayList;
  final ValueChanged<PdfRenderEngine> onEngineChanged;
  final ValueChanged<int> onSyncTexJumpToLine;
  final ValueChanged<String>? onActionNotice;

  @override
  State<PdfViewer> createState() => _PdfViewerState();
}

class _PdfViewerState extends State<PdfViewer> {
  PdfRenderEngine _engine = PdfRenderEngine.officeFiel;
  double _zoom = 1.0;
  int _currentPage = 0;
  bool _syncTexEnabled = true;
  DisplayListHitResult? _lastSyncHit;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final totalPages = widget.displayList.pages.length;
    final safePage = _currentPage.clamp(0, (totalPages - 1).clamp(0, 9999));

    return Column(
      children: [
        // Barra superior del visor PDF con selector de motor, zoom y SyncTeX.
        Container(
          height: 48,
          padding: const EdgeInsets.symmetric(horizontal: TeXSyncSpacing.md),
          decoration: BoxDecoration(
            color: scheme.surfaceContainerLow,
            border: Border(bottom: BorderSide(color: scheme.outlineVariant)),
          ),
          child: Row(
            children: [
              const Icon(Symbols.picture_as_pdf, size: 18),
              const SizedBox(width: TeXSyncSpacing.sm),
              SizedBox(
                width: 230,
                child: DropdownButtonFormField<PdfRenderEngine>(
                  initialValue: _engine,
                  isDense: true,
                  decoration: const InputDecoration(
                    labelText: 'Motor PDF',
                    contentPadding: EdgeInsets.symmetric(
                      horizontal: 10,
                      vertical: 6,
                    ),
                  ),
                  items: [
                    for (final engine in PdfRenderEngine.values)
                      DropdownMenuItem(
                        value: engine,
                        child: Text(
                          engine.label,
                          overflow: TextOverflow.ellipsis,
                          style: Theme.of(context).textTheme.bodySmall?.copyWith(
                                color: scheme.onSurface,
                              ),
                        ),
                      ),
                  ],
                  onChanged: (value) {
                    if (value == null) return;
                    setState(() => _engine = value);
                    widget.onEngineChanged(value);
                  },
                ),
              ),
              const SizedBox(width: TeXSyncSpacing.md),
              const VerticalDivider(indent: 8, endIndent: 8),
              const SizedBox(width: TeXSyncSpacing.xs),
              IconButton(
                tooltip: 'Página anterior',
                onPressed: safePage > 0
                    ? () => setState(() => _currentPage = safePage - 1)
                    : null,
                icon: const Icon(Symbols.chevron_left, size: 18),
              ),
              Text(
                '${safePage + 1} / $totalPages',
                style: TeXSyncTheme.monospaceStyle(context, fontSize: 12),
              ),
              IconButton(
                tooltip: 'Página siguiente',
                onPressed: safePage < totalPages - 1
                    ? () => setState(() => _currentPage = safePage + 1)
                    : null,
                icon: const Icon(Symbols.chevron_right, size: 18),
              ),
              const SizedBox(width: TeXSyncSpacing.sm),
              const VerticalDivider(indent: 8, endIndent: 8),
              const SizedBox(width: TeXSyncSpacing.xs),
              IconButton(
                tooltip: 'Alejar',
                onPressed: () =>
                    setState(() => _zoom = (_zoom - 0.1).clamp(0.5, 2.2)),
                icon: const Icon(Symbols.zoom_out, size: 18),
              ),
              Text(
                '${(_zoom * 100).round()}%',
                style: TeXSyncTheme.monospaceStyle(context, fontSize: 12),
              ),
              IconButton(
                tooltip: 'Acercar',
                onPressed: () =>
                    setState(() => _zoom = (_zoom + 0.1).clamp(0.5, 2.2)),
                icon: const Icon(Symbols.zoom_in, size: 18),
              ),
              IconButton(
                tooltip: 'Ajustar al 100%',
                onPressed: () => setState(() => _zoom = 1.0),
                icon: const Icon(Symbols.fit_screen, size: 18),
              ),
              const Spacer(),
              FilterChip(
                selected: _syncTexEnabled,
                onSelected: (v) => setState(() => _syncTexEnabled = v),
                avatar: const Icon(Symbols.sync, size: 16),
                label: const Text('SyncTeX'),
              ),
              const SizedBox(width: TeXSyncSpacing.sm),
              FilledButton.tonalIcon(
                onPressed: () {
                  final line = _lastSyncHit?.command.sourceLine ?? 28;
                  widget.onSyncTexJumpToLine(line);
                },
                icon: const Icon(Symbols.code, size: 18),
                label: const Text('Ir a fuente'),
              ),
            ],
          ),
        ),
        // Banda informativa del motor seleccionado.
        Container(
          height: 28,
          padding: const EdgeInsets.symmetric(horizontal: TeXSyncSpacing.md),
          color: scheme.surfaceContainerLowest,
          child: Row(
            children: [
              Icon(Symbols.check_circle, size: 14, color: scheme.primary),
              const SizedBox(width: 6),
              Text(
                'Motor activo: ${_engine.label}'
                '${_syncTexEnabled ? ' · Haz clic en cualquier bloque para saltar por SyncTeX' : ''}',
                style: Theme.of(context).textTheme.bodySmall,
              ),
              const Spacer(),
              if (_lastSyncHit?.command.sourceLine != null)
                Text(
                  'Último salto SyncTeX: main.tex:${_lastSyncHit!.command.sourceLine}',
                  style: TeXSyncTheme.monospaceStyle(
                    context,
                    fontSize: 11,
                    color: scheme.primary,
                  ),
                ),
            ],
          ),
        ),
        const Divider(height: 1),
        // Lienzo PDF paginado.
        Expanded(
          child: Container(
            color: scheme.surfaceContainerHighest.withValues(alpha: 0.5),
            child: SingleChildScrollView(
              padding: const EdgeInsets.all(TeXSyncSpacing.xl),
              child: Center(
                child: Column(
                  children: [
                    if (totalPages > 0)
                      DisplayPageCanvas(
                        page: widget.displayList.pages[safePage],
                        mode: DocumentModeDto.pdf,
                        zoom: _zoom,
                        selectedNodeId: _lastSyncHit?.command.nodeId,
                        showMargins: false,
                        onNodeSelected: (hit) {
                          setState(() => _lastSyncHit = hit);
                          if (_syncTexEnabled &&
                              hit?.command.sourceLine != null) {
                            widget.onActionNotice?.call(
                              'SyncTeX -> main.tex línea ${hit!.command.sourceLine}',
                            );
                          }
                        },
                      ),
                  ],
                ),
              ),
            ),
          ),
        ),
      ],
    );
  }
}
