import 'package:flutter/material.dart';
import 'package:material_symbols_icons/symbols.dart';

import '../../canvas/display_list_painter.dart';
import '../../models/display_list.dart';
import '../../theme/m3_theme.dart';

/// Pestañas de la cinta contextual de Word en Material Design 3.
enum WordRibbonTab {
  inicio('Inicio'),
  insertar('Insertar'),
  disposicion('Disposición'),
  referencias('Referencias');

  const WordRibbonTab(this.label);
  final String label;
}

/// Visor Word con cinta contextual Material 3 (*Inicio, Insertar, Disposición, Referencias*)
/// y lienzo paginado `DisplayListPainter`.
class WordViewer extends StatefulWidget {
  const WordViewer({
    super.key,
    required this.displayList,
    required this.onOpenCitationDialog,
    this.onJumpToLatexLine,
    this.onActionNotice,
  });

  final DisplayListDto displayList;
  final VoidCallback onOpenCitationDialog;
  final ValueChanged<int>? onJumpToLatexLine;
  final ValueChanged<String>? onActionNotice;

  @override
  State<WordViewer> createState() => _WordViewerState();
}

class _WordViewerState extends State<WordViewer> {
  WordRibbonTab _activeTab = WordRibbonTab.inicio;
  double _zoom = 1.05;
  bool _showMargins = true;
  bool _isBold = false;
  bool _isItalic = false;
  bool _isUnderline = false;
  String _alignment = 'left';
  DisplayListHitResult? _selectedHit;

  void _notify(String message) {
    widget.onActionNotice?.call(message);
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;

    return Column(
      children: [
        // Cinta contextual Material 3 (pestañas + herramientas).
        Container(
          decoration: BoxDecoration(
            color: scheme.surfaceContainerLow,
            border: Border(bottom: BorderSide(color: scheme.outlineVariant)),
          ),
          child: Column(
            children: [
              // Fila de pestañas contextuales.
              SizedBox(
                height: TeXSyncSpacing.ribbonTabHeight,
                child: Row(
                  children: [
                    const SizedBox(width: TeXSyncSpacing.md),
                    for (final tab in WordRibbonTab.values)
                      Padding(
                        padding: const EdgeInsets.only(right: 4),
                        child: ChoiceChip(
                          selected: _activeTab == tab,
                          showCheckmark: false,
                          label: Text(tab.label),
                          onSelected: (_) => setState(() => _activeTab = tab),
                        ),
                      ),
                    const Spacer(),
                    IconButton(
                      tooltip: 'Alejar',
                      onPressed: () => setState(
                        () => _zoom = (_zoom - 0.1).clamp(0.5, 2.0),
                      ),
                      icon: const Icon(Symbols.zoom_out, size: 18),
                    ),
                    Text(
                      '${(_zoom * 100).round()}%',
                      style: TeXSyncTheme.monospaceStyle(context, fontSize: 11.5),
                    ),
                    IconButton(
                      tooltip: 'Acercar',
                      onPressed: () => setState(
                        () => _zoom = (_zoom + 0.1).clamp(0.5, 2.0),
                      ),
                      icon: const Icon(Symbols.zoom_in, size: 18),
                    ),
                    const SizedBox(width: TeXSyncSpacing.sm),
                  ],
                ),
              ),
              const Divider(height: 1),
              // Fila de controles contextuales de la pestaña activa.
              SizedBox(
                height: TeXSyncSpacing.ribbonToolbarHeight,
                child: SingleChildScrollView(
                  scrollDirection: Axis.horizontal,
                  padding: const EdgeInsets.symmetric(
                    horizontal: TeXSyncSpacing.md,
                  ),
                  child: Row(
                    children: _buildRibbonActions(context),
                  ),
                ),
              ),
            ],
          ),
        ),
        // Lienzo paginado con sombra de papel + barra de nodo seleccionado.
        Expanded(
          child: Container(
            color: scheme.surfaceContainerHighest.withValues(alpha: 0.45),
            child: Stack(
              children: [
                SingleChildScrollView(
                  padding: const EdgeInsets.symmetric(
                    vertical: TeXSyncSpacing.xl,
                    horizontal: TeXSyncSpacing.xl,
                  ),
                  child: Column(
                    children: [
                      for (final page in widget.displayList.pages)
                        Padding(
                          padding: const EdgeInsets.only(
                            bottom: TeXSyncSpacing.xl,
                          ),
                          child: Center(
                            child: DisplayPageCanvas(
                              page: page,
                              mode: DocumentModeDto.word,
                              zoom: _zoom,
                              selectedNodeId: _selectedHit?.command.nodeId,
                              showMargins: _showMargins,
                              onNodeSelected: (hit) {
                                setState(() => _selectedHit = hit);
                              },
                            ),
                          ),
                        ),
                    ],
                  ),
                ),
                if (_selectedHit != null)
                  Positioned(
                    right: TeXSyncSpacing.lg,
                    bottom: TeXSyncSpacing.lg,
                    child: _SelectedNodeCard(
                      hit: _selectedHit!,
                      onJumpToLatex: _selectedHit!.command.sourceLine == null
                          ? null
                          : () => widget.onJumpToLatexLine?.call(
                                _selectedHit!.command.sourceLine!,
                              ),
                      onClose: () => setState(() => _selectedHit = null),
                    ),
                  ),
              ],
            ),
          ),
        ),
      ],
    );
  }

  List<Widget> _buildRibbonActions(BuildContext context) {
    switch (_activeTab) {
      case WordRibbonTab.inicio:
        return [
          _RibbonToggle(
            icon: Symbols.format_bold,
            tooltip: 'Negrita (Ctrl+B)',
            selected: _isBold,
            onPressed: () {
              setState(() => _isBold = !_isBold);
              _notify('Formato Negrita actualizado en IR OOXML.');
            },
          ),
          _RibbonToggle(
            icon: Symbols.format_italic,
            tooltip: 'Cursiva (Ctrl+I)',
            selected: _isItalic,
            onPressed: () {
              setState(() => _isItalic = !_isItalic);
              _notify('Formato Cursiva actualizado en IR OOXML.');
            },
          ),
          _RibbonToggle(
            icon: Symbols.format_underlined,
            tooltip: 'Subrayado (Ctrl+U)',
            selected: _isUnderline,
            onPressed: () {
              setState(() => _isUnderline = !_isUnderline);
              _notify('Formato Subrayado actualizado en IR OOXML.');
            },
          ),
          const VerticalDivider(indent: 10, endIndent: 10, width: 20),
          _RibbonToggle(
            icon: Symbols.format_align_left,
            tooltip: 'Alinear a la izquierda',
            selected: _alignment == 'left',
            onPressed: () => setState(() => _alignment = 'left'),
          ),
          _RibbonToggle(
            icon: Symbols.format_align_center,
            tooltip: 'Centrar',
            selected: _alignment == 'center',
            onPressed: () => setState(() => _alignment = 'center'),
          ),
          _RibbonToggle(
            icon: Symbols.format_align_right,
            tooltip: 'Alinear a la derecha',
            selected: _alignment == 'right',
            onPressed: () => setState(() => _alignment = 'right'),
          ),
          const VerticalDivider(indent: 10, endIndent: 10, width: 20),
          TextButton.icon(
            onPressed: () => _notify('Lista con viñetas insertada en nodo activo.'),
            icon: const Icon(Symbols.format_list_bulleted, size: 18),
            label: const Text('Viñetas'),
          ),
        ];

      case WordRibbonTab.insertar:
        return [
          FilledButton.tonalIcon(
            onPressed: () =>
                _notify('Bloque de ecuación OMML <-> LaTeX insertado.'),
            icon: const Icon(Symbols.function, size: 18),
            label: const Text('Ecuación OMML'),
          ),
          const SizedBox(width: TeXSyncSpacing.sm),
          TextButton.icon(
            onPressed: () => _notify('Tabla 3×3 añadida al DisplayList.'),
            icon: const Icon(Symbols.table, size: 18),
            label: const Text('Tabla'),
          ),
          const SizedBox(width: TeXSyncSpacing.xs),
          TextButton.icon(
            onPressed: () => _notify('Marcador de figura técnica insertado.'),
            icon: const Icon(Symbols.image, size: 18),
            label: const Text('Imagen'),
          ),
          const SizedBox(width: TeXSyncSpacing.xs),
          TextButton.icon(
            onPressed: () => _notify('Salto de página OOXML insertado.'),
            icon: const Icon(Symbols.note_add, size: 18),
            label: const Text('Salto de página'),
          ),
        ];

      case WordRibbonTab.disposicion:
        return [
          FilterChip(
            selected: _showMargins,
            onSelected: (v) => setState(() => _showMargins = v),
            avatar: const Icon(Symbols.margin, size: 16),
            label: const Text('Guías de márgenes (2.54 cm)'),
          ),
          const SizedBox(width: TeXSyncSpacing.sm),
          TextButton.icon(
            onPressed: () => _notify('Tamaño Carta (612×792 pt) aplicado.'),
            icon: const Icon(Symbols.description, size: 18),
            label: const Text('Carta (US Letter)'),
          ),
          const SizedBox(width: TeXSyncSpacing.xs),
          TextButton.icon(
            onPressed: () => setState(() => _zoom = 1.0),
            icon: const Icon(Symbols.fit_screen, size: 18),
            label: const Text('Restablecer 100%'),
          ),
        ];

      case WordRibbonTab.referencias:
        return [
          FilledButton.tonalIcon(
            onPressed: widget.onOpenCitationDialog,
            icon: const Icon(Symbols.format_quote, size: 18),
            label: const Text('Insertar cita'),
          ),
          const SizedBox(width: TeXSyncSpacing.sm),
          TextButton.icon(
            onPressed: () =>
                _notify('Bibliografía APA/IEEE regenerada desde references.bib.'),
            icon: const Icon(Symbols.menu_book, size: 18),
            label: const Text('Actualizar bibliografía'),
          ),
          const SizedBox(width: TeXSyncSpacing.xs),
          TextButton.icon(
            onPressed: () => _notify('Tabla de contenido sincronizada con \\section.'),
            icon: const Icon(Symbols.toc, size: 18),
            label: const Text('Tabla de contenido'),
          ),
        ];
    }
  }
}

class _RibbonToggle extends StatelessWidget {
  const _RibbonToggle({
    required this.icon,
    required this.tooltip,
    required this.selected,
    required this.onPressed,
  });

  final IconData icon;
  final String tooltip;
  final bool selected;
  final VoidCallback onPressed;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    return IconButton(
      tooltip: tooltip,
      isSelected: selected,
      style: IconButton.styleFrom(
        backgroundColor: selected ? scheme.secondaryContainer : null,
        foregroundColor:
            selected ? scheme.onSecondaryContainer : scheme.onSurface,
      ),
      onPressed: onPressed,
      icon: Icon(icon, size: 19),
    );
  }
}

class _SelectedNodeCard extends StatelessWidget {
  const _SelectedNodeCard({
    required this.hit,
    required this.onClose,
    this.onJumpToLatex,
  });

  final DisplayListHitResult hit;
  final VoidCallback onClose;
  final VoidCallback? onJumpToLatex;

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final cmd = hit.command;

    return Card(
      elevation: 3,
      color: scheme.surfaceContainerHigh,
      child: Padding(
        padding: const EdgeInsets.symmetric(
          horizontal: TeXSyncSpacing.md,
          vertical: TeXSyncSpacing.sm,
        ),
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            Icon(Symbols.code, size: 16, color: scheme.primary),
            const SizedBox(width: TeXSyncSpacing.sm),
            Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              mainAxisSize: MainAxisSize.min,
              children: [
                Text(
                  'Nodo: ${cmd.nodeId} (${cmd.kind.name})',
                  style: Theme.of(context).textTheme.labelMedium,
                ),
                Text(
                  'Pág. ${hit.pageIndex + 1} · x:${cmd.x.round()} y:${cmd.y.round()}'
                  '${cmd.sourceLine != null ? ' · LaTeX L${cmd.sourceLine}' : ''}',
                  style: TeXSyncTheme.monospaceStyle(
                    context,
                    fontSize: 11,
                    color: scheme.onSurfaceVariant,
                  ),
                ),
              ],
            ),
            if (onJumpToLatex != null) ...[
              const SizedBox(width: TeXSyncSpacing.md),
              TextButton(
                onPressed: onJumpToLatex,
                child: const Text('Ver en LaTeX'),
              ),
            ],
            IconButton(
              tooltip: 'Cerrar',
              onPressed: onClose,
              icon: const Icon(Symbols.close, size: 16),
            ),
          ],
        ),
      ),
    );
  }
}
