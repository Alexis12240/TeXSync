import 'package:flutter/material.dart';
import 'package:material_symbols_icons/symbols.dart';

import '../../canvas/display_list_painter.dart';
import '../../models/display_list.dart';
import '../../theme/m3_theme.dart';

/// Editor LaTeX con barra Material 3 (`Symbols.code`, `Symbols.function`, `Symbols.play_arrow`),
/// numeración de líneas sincronizada y modo dividido con vista previa `DisplayList`.
class LaTeXViewer extends StatefulWidget {
  const LaTeXViewer({
    super.key,
    required this.source,
    required this.previewList,
    this.activeLine = 1,
    required this.onSourceChanged,
    required this.onCompileRequested,
    required this.onInsertCitationRequested,
  });

  final String source;
  final DisplayListDto previewList;
  final int activeLine;
  final ValueChanged<String> onSourceChanged;
  final VoidCallback onCompileRequested;
  final VoidCallback onInsertCitationRequested;

  @override
  State<LaTeXViewer> createState() => _LaTeXViewerState();
}

class _LaTeXViewerState extends State<LaTeXViewer> {
  late final TextEditingController _controller;
  late final ScrollController _editorScroll;
  late final ScrollController _gutterScroll;

  bool _splitMode = true;
  bool _wordWrap = false;
  int _cursorLine = 1;
  String? _selectedNodeId;

  @override
  void initState() {
    super.initState();
    _controller = TextEditingController(text: widget.source);
    _editorScroll = ScrollController();
    _gutterScroll = ScrollController();
    _cursorLine = widget.activeLine;

    _editorScroll.addListener(() {
      if (_gutterScroll.hasClients &&
          _gutterScroll.offset != _editorScroll.offset) {
        _gutterScroll.jumpTo(
          _editorScroll.offset.clamp(
            0.0,
            _gutterScroll.position.maxScrollExtent,
          ),
        );
      }
    });
  }

  @override
  void didUpdateWidget(covariant LaTeXViewer oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (widget.source != _controller.text) {
      final selection = _controller.selection;
      _controller.text = widget.source;
      if (selection.isValid && selection.end <= widget.source.length) {
        _controller.selection = selection;
      }
    }
    if (widget.activeLine != oldWidget.activeLine) {
      _cursorLine = widget.activeLine;
    }
  }

  @override
  void dispose() {
    _controller.dispose();
    _editorScroll.dispose();
    _gutterScroll.dispose();
    super.dispose();
  }

  void _insertSnippet(String snippet) {
    final text = _controller.text;
    final sel = _controller.selection;
    final start = sel.isValid ? sel.start : text.length;
    final end = sel.isValid ? sel.end : text.length;
    final updated = text.replaceRange(start, end, snippet);
    _controller.value = TextEditingValue(
      text: updated,
      selection: TextSelection.collapsed(offset: start + snippet.length),
    );
    widget.onSourceChanged(updated);
    _updateCursorLine();
  }

  void _updateCursorLine() {
    final offset = _controller.selection.baseOffset;
    if (offset < 0 || offset > _controller.text.length) return;
    final line = '\n'.allMatches(_controller.text.substring(0, offset)).length + 1;
    if (line != _cursorLine) {
      setState(() => _cursorLine = line);
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final lines = _controller.text.split('\n');
    final lineCount = lines.length.clamp(1, 99999);

    return Column(
      children: [
        // Barra superior Material 3 del editor LaTeX.
        Container(
          height: 44,
          padding: const EdgeInsets.symmetric(horizontal: TeXSyncSpacing.md),
          decoration: BoxDecoration(
            color: scheme.surfaceContainerLow,
            border: Border(bottom: BorderSide(color: scheme.outlineVariant)),
          ),
          child: Row(
            children: [
              Tooltip(
                message: 'Insertar entorno LaTeX (\\begin{...})',
                child: FilledButton.tonalIcon(
                  onPressed: () => _insertSnippet(
                    '\n\\begin{section}{Nueva Sección}\n  % Contenido\n\\end{section}\n',
                  ),
                  icon: const Icon(Symbols.code, size: 18),
                  label: const Text('Entorno'),
                ),
              ),
              const SizedBox(width: TeXSyncSpacing.sm),
              Tooltip(
                message: 'Insertar ecuación numerada (sincronizada con OMML)',
                child: FilledButton.tonalIcon(
                  onPressed: () => _insertSnippet(
                    '\n\\begin{equation}\n  u(t) = K_p e(t) + K_i \\int_0^t e(\\tau)\\,d\\tau + K_d \\frac{de(t)}{dt}\n\\end{equation}\n',
                  ),
                  icon: const Icon(Symbols.function, size: 18),
                  label: const Text('Ecuación'),
                ),
              ),
              const SizedBox(width: TeXSyncSpacing.sm),
              OutlinedButton.icon(
                onPressed: widget.onInsertCitationRequested,
                icon: const Icon(Symbols.format_quote, size: 18),
                label: const Text('Cita'),
              ),
              const SizedBox(width: TeXSyncSpacing.md),
              const VerticalDivider(indent: 8, endIndent: 8),
              const SizedBox(width: TeXSyncSpacing.sm),
              FilterChip(
                selected: _splitMode,
                onSelected: (v) => setState(() => _splitMode = v),
                avatar: const Icon(Symbols.splitscreen, size: 16),
                label: const Text('Modo dividido'),
              ),
              const SizedBox(width: TeXSyncSpacing.xs),
              FilterChip(
                selected: _wordWrap,
                onSelected: (v) => setState(() => _wordWrap = v),
                label: const Text('Ajuste de línea'),
              ),
              const Spacer(),
              Text(
                'Línea $_cursorLine · $lineCount líneas',
                style: TeXSyncTheme.monospaceStyle(
                  context,
                  fontSize: 11.5,
                  color: scheme.onSurfaceVariant,
                ),
              ),
              const SizedBox(width: TeXSyncSpacing.md),
              FilledButton.icon(
                onPressed: widget.onCompileRequested,
                icon: const Icon(Symbols.play_arrow, size: 18),
                label: const Text('Sincronizar'),
              ),
            ],
          ),
        ),
        // Cuerpo: editor con numeración de líneas + vista previa opcional.
        Expanded(
          child: Row(
            children: [
              Expanded(
                flex: _splitMode ? 5 : 10,
                child: Container(
                  color: scheme.surface,
                  child: Row(
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    children: [
                      // Columna de numeración de líneas.
                      Container(
                        width: 52,
                        color: scheme.surfaceContainerLowest,
                        child: ListView.builder(
                          controller: _gutterScroll,
                          physics: const NeverScrollableScrollPhysics(),
                          padding: const EdgeInsets.symmetric(
                            vertical: TeXSyncSpacing.md,
                            horizontal: TeXSyncSpacing.sm,
                          ),
                          itemCount: lineCount,
                          itemBuilder: (context, index) {
                            final lineNum = index + 1;
                            final isCurrent = lineNum == _cursorLine;
                            return Container(
                              height: 13.0 * 1.5,
                              alignment: Alignment.centerRight,
                              padding: const EdgeInsets.only(right: 4),
                              decoration: isCurrent
                                  ? BoxDecoration(
                                      color: scheme.primaryContainer
                                          .withValues(alpha: 0.45),
                                      borderRadius: BorderRadius.circular(4),
                                    )
                                  : null,
                              child: Text(
                                '$lineNum',
                                style: TeXSyncTheme.monospaceStyle(
                                  context,
                                  fontSize: 12.0,
                                  height: 1.5,
                                  color: isCurrent
                                      ? scheme.primary
                                      : scheme.onSurfaceVariant
                                          .withValues(alpha: 0.7),
                                  fontWeight: isCurrent
                                      ? FontWeight.w600
                                      : FontWeight.w400,
                                ),
                              ),
                            );
                          },
                        ),
                      ),
                      const VerticalDivider(width: 1),
                      // Área de edición de código LaTeX.
                      Expanded(
                        child: TextField(
                          controller: _controller,
                          scrollController: _editorScroll,
                          maxLines: null,
                          expands: true,
                          textAlignVertical: TextAlignVertical.top,
                          keyboardType: TextInputType.multiline,
                          style: TeXSyncTheme.monospaceStyle(
                            context,
                            fontSize: 13.0,
                            height: 1.5,
                          ),
                          decoration: const InputDecoration(
                            border: InputBorder.none,
                            enabledBorder: InputBorder.none,
                            focusedBorder: InputBorder.none,
                            filled: false,
                            contentPadding: EdgeInsets.all(TeXSyncSpacing.md),
                          ),
                          onChanged: (value) {
                            widget.onSourceChanged(value);
                            _updateCursorLine();
                          },
                          onTap: _updateCursorLine,
                        ),
                      ),
                    ],
                  ),
                ),
              ),
              if (_splitMode) ...[
                const VerticalDivider(width: 1),
                Expanded(
                  flex: 5,
                  child: Container(
                    color: scheme.surfaceContainerHighest.withValues(alpha: 0.4),
                    child: Column(
                      children: [
                        Container(
                          height: 32,
                          padding: const EdgeInsets.symmetric(
                            horizontal: TeXSyncSpacing.md,
                          ),
                          color: scheme.surfaceContainerLow,
                          child: Row(
                            children: [
                              Icon(
                                Symbols.sync,
                                size: 15,
                                color: scheme.primary,
                              ),
                              const SizedBox(width: 6),
                              Text(
                                'Vista previa DisplayList en vivo',
                                style: Theme.of(context).textTheme.labelMedium,
                              ),
                              const Spacer(),
                              if (_selectedNodeId != null)
                                Text(
                                  'Nodo: $_selectedNodeId',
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
                        Expanded(
                          child: SingleChildScrollView(
                            padding: const EdgeInsets.all(TeXSyncSpacing.lg),
                            child: Column(
                              children: [
                                for (final page in widget.previewList.pages)
                                  Padding(
                                    padding: const EdgeInsets.only(
                                      bottom: TeXSyncSpacing.lg,
                                    ),
                                    child: Center(
                                      child: DisplayPageCanvas(
                                        page: page,
                                        mode: widget.previewList.mode,
                                        zoom: 0.78,
                                        selectedNodeId: _selectedNodeId,
                                        showMargins: true,
                                        onNodeSelected: (hit) {
                                          setState(() {
                                            _selectedNodeId =
                                                hit?.command.nodeId;
                                            if (hit?.command.sourceLine !=
                                                null) {
                                              _cursorLine =
                                                  hit!.command.sourceLine!;
                                            }
                                          });
                                        },
                                      ),
                                    ),
                                  ),
                              ],
                            ),
                          ),
                        ),
                      ],
                    ),
                  ),
                ),
              ],
            ],
          ),
        ),
      ],
    );
  }
}
