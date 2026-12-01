import 'package:flutter/material.dart';
import 'package:material_symbols_icons/symbols.dart';

import '../../canvas/display_list_painter.dart';
import '../../models/display_list.dart';
import '../../theme/m3_theme.dart';

/// Pestañas de la cinta Material 3 para diapositivas PowerPoint / Beamer 16:9.
enum PowerPointRibbonTab {
  diapositiva('Diapositiva'),
  formas('Formas'),
  ecuacion('Ecuación'),
  notas('Notas');

  const PowerPointRibbonTab(this.label);
  final String label;
}

/// Visor PowerPoint / Beamer 16:9 con tira de miniaturas lateral, cinta M3
/// (*Diapositiva, Formas, Ecuación, Notas*), lienzo 16:9 y panel inferior `\note{}`.
class PowerPointViewer extends StatefulWidget {
  const PowerPointViewer({
    super.key,
    required this.displayList,
    required this.onDisplayListChanged,
    this.onJumpToLatexLine,
    this.onActionNotice,
  });

  final DisplayListDto displayList;
  final ValueChanged<DisplayListDto> onDisplayListChanged;
  final ValueChanged<int>? onJumpToLatexLine;
  final ValueChanged<String>? onActionNotice;

  @override
  State<PowerPointViewer> createState() => _PowerPointViewerState();
}

class _PowerPointViewerState extends State<PowerPointViewer> {
  PowerPointRibbonTab _activeTab = PowerPointRibbonTab.diapositiva;
  int _selectedSlideIndex = 0;
  double _zoom = 0.82;
  bool _showGrid = false;
  bool _showNotesPanel = true;
  String? _selectedNodeId;
  late final TextEditingController _notesController;

  DisplayPageDto get _currentSlide {
    final pages = widget.displayList.pages;
    final idx = _selectedSlideIndex.clamp(0, pages.length - 1);
    return pages[idx];
  }

  @override
  void initState() {
    super.initState();
    _notesController = TextEditingController(text: _currentSlide.speakerNotes);
  }

  @override
  void didUpdateWidget(covariant PowerPointViewer oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (_selectedSlideIndex >= widget.displayList.pages.length) {
      _selectedSlideIndex = (widget.displayList.pages.length - 1).clamp(0, 999);
    }
    if (_notesController.text != _currentSlide.speakerNotes) {
      _notesController.text = _currentSlide.speakerNotes;
    }
  }

  @override
  void dispose() {
    _notesController.dispose();
    super.dispose();
  }

  void _selectSlide(int index) {
    setState(() {
      _selectedSlideIndex = index;
      _selectedNodeId = null;
      _notesController.text = widget.displayList.pages[index].speakerNotes;
    });
  }

  void _updateNotes(String value) {
    final pages = List<DisplayPageDto>.from(widget.displayList.pages);
    pages[_selectedSlideIndex] =
        pages[_selectedSlideIndex].copyWith(speakerNotes: value);
    widget.onDisplayListChanged(widget.displayList.copyWith(pages: pages));
  }

  void _addNewSlide() {
    final nextIdx = widget.displayList.pages.length;
    final newSlide = DisplayPageDto(
      pageIndex: nextIdx,
      title: 'Diapositiva ${nextIdx + 1}',
      widthPt: 960,
      heightPt: 540,
      marginTopPt: 36,
      marginBottomPt: 36,
      marginLeftPt: 48,
      marginRightPt: 48,
      backgroundColor: 0xFFFFFFFF,
      speakerNotes: r'\note{Notas del orador para la nueva diapositiva.}',
      commands: [
        DrawCommandDto(
          id: 's${nextIdx + 1}_hdr',
          nodeId: 'slide${nextIdx + 1}_header',
          kind: DrawCommandKind.rect,
          x: 0,
          y: 0,
          width: 960,
          height: 76,
          fillColor: 0xFF1E3A8A,
        ),
        DrawCommandDto(
          id: 's${nextIdx + 1}_title',
          nodeId: 'slide${nextIdx + 1}_title',
          kind: DrawCommandKind.text,
          x: 48,
          y: 22,
          width: 864,
          height: 36,
          text: 'Nueva Diapositiva Beamer ${nextIdx + 1}',
          fontFamily: 'Segoe UI',
          fontSize: 24,
          fontWeight: 700,
          fillColor: 0xFFFFFFFF,
        ),
      ],
    );
    final updatedPages = [...widget.displayList.pages, newSlide];
    widget.onDisplayListChanged(
      widget.displayList.copyWith(
        pages: updatedPages,
        revision: widget.displayList.revision + 1,
      ),
    );
    _selectSlide(nextIdx);
    widget.onActionNotice?.call('Diapositiva ${nextIdx + 1} añadida (16:9).');
  }

  void _appendCommandToCurrentSlide(DrawCommandDto cmd, String notice) {
    final pages = List<DisplayPageDto>.from(widget.displayList.pages);
    final slide = pages[_selectedSlideIndex];
    pages[_selectedSlideIndex] = slide.copyWith(
      commands: [...slide.commands, cmd],
    );
    widget.onDisplayListChanged(
      widget.displayList.copyWith(
        pages: pages,
        revision: widget.displayList.revision + 1,
      ),
    );
    setState(() => _selectedNodeId = cmd.nodeId);
    widget.onActionNotice?.call(notice);
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final pages = widget.displayList.pages;

    return Column(
      children: [
        // Cinta contextual Material 3 de PowerPoint / Beamer.
        Container(
          decoration: BoxDecoration(
            color: scheme.surfaceContainerLow,
            border: Border(bottom: BorderSide(color: scheme.outlineVariant)),
          ),
          child: Column(
            children: [
              SizedBox(
                height: TeXSyncSpacing.ribbonTabHeight,
                child: Row(
                  children: [
                    const SizedBox(width: TeXSyncSpacing.md),
                    for (final tab in PowerPointRibbonTab.values)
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
                      tooltip: 'Alejar diapositiva',
                      onPressed: () => setState(
                        () => _zoom = (_zoom - 0.08).clamp(0.4, 1.5),
                      ),
                      icon: const Icon(Symbols.zoom_out, size: 18),
                    ),
                    Text(
                      '${(_zoom * 100).round()}%',
                      style: TeXSyncTheme.monospaceStyle(context, fontSize: 11.5),
                    ),
                    IconButton(
                      tooltip: 'Acercar diapositiva',
                      onPressed: () => setState(
                        () => _zoom = (_zoom + 0.08).clamp(0.4, 1.5),
                      ),
                      icon: const Icon(Symbols.zoom_in, size: 18),
                    ),
                    const SizedBox(width: TeXSyncSpacing.sm),
                  ],
                ),
              ),
              const Divider(height: 1),
              SizedBox(
                height: TeXSyncSpacing.ribbonToolbarHeight,
                child: SingleChildScrollView(
                  scrollDirection: Axis.horizontal,
                  padding: const EdgeInsets.symmetric(
                    horizontal: TeXSyncSpacing.md,
                  ),
                  child: Row(children: _buildRibbonActions(context)),
                ),
              ),
            ],
          ),
        ),
        // Área principal: tira de miniaturas lateral + lienzo 16:9 + panel de notas \note{}.
        Expanded(
          child: Row(
            children: [
              // Tira lateral de miniaturas.
              Container(
                width: TeXSyncSpacing.slideStripWidth,
                decoration: BoxDecoration(
                  color: scheme.surfaceContainerLow,
                  border: Border(
                    right: BorderSide(color: scheme.outlineVariant),
                  ),
                ),
                child: Column(
                  children: [
                    Padding(
                      padding: const EdgeInsets.all(TeXSyncSpacing.sm),
                      child: Row(
                        children: [
                          Text(
                            'Diapositivas (${pages.length})',
                            style: Theme.of(context).textTheme.labelMedium,
                          ),
                          const Spacer(),
                          IconButton(
                            tooltip: 'Nueva diapositiva',
                            onPressed: _addNewSlide,
                            icon: const Icon(Symbols.add, size: 18),
                          ),
                        ],
                      ),
                    ),
                    const Divider(height: 1),
                    Expanded(
                      child: ListView.builder(
                        padding: const EdgeInsets.all(TeXSyncSpacing.sm),
                        itemCount: pages.length,
                        itemBuilder: (context, index) {
                          final slide = pages[index];
                          final isSelected = index == _selectedSlideIndex;
                          return Padding(
                            padding: const EdgeInsets.only(
                              bottom: TeXSyncSpacing.sm,
                            ),
                            child: InkWell(
                              borderRadius: BorderRadius.circular(
                                TeXSyncSpacing.radiusSm,
                              ),
                              onTap: () => _selectSlide(index),
                              child: Container(
                                padding: const EdgeInsets.all(6),
                                decoration: BoxDecoration(
                                  color: isSelected
                                      ? scheme.secondaryContainer
                                          .withValues(alpha: 0.55)
                                      : Colors.transparent,
                                  borderRadius: BorderRadius.circular(
                                    TeXSyncSpacing.radiusSm,
                                  ),
                                  border: Border.all(
                                    color: isSelected
                                        ? scheme.primary
                                        : scheme.outlineVariant,
                                    width: isSelected ? 1.8 : 1.0,
                                  ),
                                ),
                                child: Column(
                                  crossAxisAlignment: CrossAxisAlignment.start,
                                  children: [
                                    AspectRatio(
                                      aspectRatio: 16 / 9,
                                      child: FittedBox(
                                        fit: BoxFit.contain,
                                        child: CustomPaint(
                                          size: slide.size,
                                          painter: DisplayListPainter(
                                            page: slide,
                                            mode: DocumentModeDto.powerpoint,
                                            zoom: 1.0,
                                            showMargins: false,
                                          ),
                                        ),
                                      ),
                                    ),
                                    const SizedBox(height: 4),
                                    Text(
                                      '${index + 1}. ${slide.title}',
                                      maxLines: 1,
                                      overflow: TextOverflow.ellipsis,
                                      style: Theme.of(context)
                                          .textTheme
                                          .labelSmall,
                                    ),
                                  ],
                                ),
                              ),
                            ),
                          );
                        },
                      ),
                    ),
                  ],
                ),
              ),
              // Columna derecha: lienzo 16:9 + panel inferior de notas del orador.
              Expanded(
                child: Column(
                  children: [
                    Expanded(
                      child: Container(
                        color:
                            scheme.surfaceContainerHighest.withValues(alpha: 0.5),
                        child: Center(
                          child: SingleChildScrollView(
                            padding: const EdgeInsets.all(TeXSyncSpacing.xl),
                            child: SingleChildScrollView(
                              scrollDirection: Axis.horizontal,
                              child: DisplayPageCanvas(
                                page: _currentSlide,
                                mode: DocumentModeDto.powerpoint,
                                zoom: _zoom,
                                selectedNodeId: _selectedNodeId,
                                showMargins: false,
                                showGrid: _showGrid,
                                onNodeSelected: (hit) {
                                  setState(
                                    () => _selectedNodeId = hit?.command.nodeId,
                                  );
                                  if (hit?.command.sourceLine != null) {
                                    widget.onActionNotice?.call(
                                      'Nodo ${hit!.command.nodeId} vinculado a Beamer L${hit.command.sourceLine}.',
                                    );
                                  }
                                },
                              ),
                            ),
                          ),
                        ),
                      ),
                    ),
                    if (_showNotesPanel) ...[
                      const Divider(height: 1),
                      Container(
                        height: 112,
                        color: scheme.surfaceContainerLow,
                        padding: const EdgeInsets.fromLTRB(
                          TeXSyncSpacing.md,
                          TeXSyncSpacing.xs,
                          TeXSyncSpacing.md,
                          TeXSyncSpacing.sm,
                        ),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Row(
                              children: [
                                Icon(
                                  Symbols.notes,
                                  size: 15,
                                  color: scheme.primary,
                                ),
                                const SizedBox(width: 6),
                                Text(
                                  'Notas del orador (Beamer \\note{}) — Diapositiva ${_selectedSlideIndex + 1}',
                                  style:
                                      Theme.of(context).textTheme.labelMedium,
                                ),
                                const Spacer(),
                                TextButton(
                                  onPressed: () =>
                                      setState(() => _showNotesPanel = false),
                                  child: const Text('Ocultar'),
                                ),
                              ],
                            ),
                            Expanded(
                              child: TextField(
                                controller: _notesController,
                                maxLines: null,
                                expands: true,
                                style: TeXSyncTheme.monospaceStyle(
                                  context,
                                  fontSize: 12.0,
                                ),
                                decoration: const InputDecoration(
                                  hintText:
                                      r'Escribe aquí \note{...} sincronizado con el presentador...',
                                ),
                                onChanged: _updateNotes,
                              ),
                            ),
                          ],
                        ),
                      ),
                    ],
                  ],
                ),
              ),
            ],
          ),
        ),
      ],
    );
  }

  List<Widget> _buildRibbonActions(BuildContext context) {
    switch (_activeTab) {
      case PowerPointRibbonTab.diapositiva:
        return [
          FilledButton.tonalIcon(
            onPressed: _addNewSlide,
            icon: const Icon(Symbols.add, size: 18),
            label: const Text('Nueva diapositiva'),
          ),
          const SizedBox(width: TeXSyncSpacing.sm),
          FilterChip(
            selected: _showGrid,
            onSelected: (v) => setState(() => _showGrid = v),
            avatar: const Icon(Symbols.grid_on, size: 16),
            label: const Text('Cuadrícula 16:9'),
          ),
          const SizedBox(width: TeXSyncSpacing.sm),
          TextButton.icon(
            onPressed: () => setState(() => _zoom = 0.82),
            icon: const Icon(Symbols.fit_screen, size: 18),
            label: const Text('Ajustar 16:9'),
          ),
        ];

      case PowerPointRibbonTab.formas:
        return [
          FilledButton.tonalIcon(
            onPressed: () {
              final id = 'shape_${DateTime.now().millisecondsSinceEpoch}';
              _appendCommandToCurrentSlide(
                DrawCommandDto(
                  id: id,
                  nodeId: id,
                  kind: DrawCommandKind.callout,
                  x: 80,
                  y: 320,
                  width: 300,
                  height: 92,
                  text: 'Tarjeta técnica OOXML / TikZ',
                  fontFamily: 'Segoe UI',
                  fontSize: 14,
                  fillColor: 0xFFEFF6FF,
                  strokeColor: 0xFF1A56DB,
                  cornerRadius: 8,
                ),
                'Tarjeta vectorial añadida a la diapositiva.',
              );
            },
            icon: const Icon(Symbols.category, size: 18),
            label: const Text('Tarjeta / Callout'),
          ),
          const SizedBox(width: TeXSyncSpacing.sm),
          TextButton.icon(
            onPressed: () {
              final id = 'fig_${DateTime.now().millisecondsSinceEpoch}';
              _appendCommandToCurrentSlide(
                DrawCommandDto(
                  id: id,
                  nodeId: id,
                  kind: DrawCommandKind.image,
                  x: 420,
                  y: 290,
                  width: 360,
                  height: 140,
                  text: 'Diagrama vectorial insertado',
                  fontFamily: 'Segoe UI',
                  fontSize: 12,
                  fillColor: 0xFFF8FAFC,
                  strokeColor: 0xFF94A3B8,
                  cornerRadius: 8,
                ),
                'Contenedor de diagrama añadido.',
              );
            },
            icon: const Icon(Symbols.image, size: 18),
            label: const Text('Diagrama'),
          ),
        ];

      case PowerPointRibbonTab.ecuacion:
        return [
          FilledButton.tonalIcon(
            onPressed: () {
              final id = 'eq_${DateTime.now().millisecondsSinceEpoch}';
              _appendCommandToCurrentSlide(
                DrawCommandDto(
                  id: id,
                  nodeId: id,
                  kind: DrawCommandKind.math,
                  x: 160,
                  y: 360,
                  width: 640,
                  height: 68,
                  text: 'G(s) = K_p + K_i / s + K_d s',
                  fontFamily: 'Georgia',
                  fontSize: 18,
                  italic: true,
                  fillColor: 0xFFF8FAFC,
                  strokeColor: 0xFFCBD5E1,
                  cornerRadius: 8,
                  textAlign: 'center',
                ),
                'Ecuación OMML/Beamer insertada en diapositiva.',
              );
            },
            icon: const Icon(Symbols.function, size: 18),
            label: const Text('Insertar ecuación'),
          ),
        ];

      case PowerPointRibbonTab.notas:
        return [
          FilterChip(
            selected: _showNotesPanel,
            onSelected: (v) => setState(() => _showNotesPanel = v),
            avatar: const Icon(Symbols.notes, size: 16),
            label: const Text(r'Panel de notas (\note{})'),
          ),
          const SizedBox(width: TeXSyncSpacing.sm),
          TextButton.icon(
            onPressed: () {
              const template = r'\note{Punto clave a enfatizar durante la defensa.}';
              _notesController.text = template;
              _updateNotes(template);
              setState(() => _showNotesPanel = true);
            },
            icon: const Icon(Symbols.note_add, size: 18),
            label: const Text(r'Plantilla \note{}'),
          ),
        ];
    }
  }
}
