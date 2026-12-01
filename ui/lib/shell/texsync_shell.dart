import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:material_symbols_icons/symbols.dart';

import '../dialogs/citation_dialog.dart';
import '../dialogs/settings_dialog.dart';
import '../models/display_list.dart';
import '../theme/m3_theme.dart';
import '../viewers/latex/latex_viewer.dart';
import '../viewers/pdf/pdf_viewer.dart';
import '../viewers/powerpoint/powerpoint_viewer.dart';
import '../viewers/word/word_viewer.dart';

/// Los 4 visores principales de TeXSync v4 en el `SegmentedButton` superior.
enum TeXSyncViewerMode {
  latex('LaTeX'),
  word('Word'),
  powerpoint('PowerPoint'),
  pdf('PDF');

  const TeXSyncViewerMode(this.label);
  final String label;
}

/// Las 4 pestañas exactas del `NavigationRail` izquierdo.
enum TeXSyncRailTab {
  archivos('Archivos'),
  esquema('Esquema'),
  citas('Citas'),
  flujos('Flujos');

  const TeXSyncRailTab(this.label);
  final String label;
}

/// Carcasa principal de TeXSync v4 con barra superior compacta, `SegmentedButton`,
/// `NavigationRail`, barra de estado con telemetría en vivo y botón de Configuración.
class TeXSyncShell extends StatefulWidget {
  const TeXSyncShell({
    super.key,
    required this.themeMode,
    required this.settings,
    required this.onCycleThemeMode,
    required this.onSettingsChanged,
  });

  final ThemeMode themeMode;
  final TeXSyncSettings settings;
  final VoidCallback onCycleThemeMode;
  final ValueChanged<TeXSyncSettings> onSettingsChanged;

  @override
  State<TeXSyncShell> createState() => _TeXSyncShellState();
}

class _TeXSyncShellState extends State<TeXSyncShell> {
  TeXSyncViewerMode _viewerMode = TeXSyncViewerMode.word;
  TeXSyncRailTab _railTab = TeXSyncRailTab.archivos;
  bool _sidePanelVisible = true;
  int _activeLatexLine = 28;
  String _statusMessage = 'Núcleo Rust listo (modo demo sin FFI compilado)';

  late DisplayListDto _wordList;
  late DisplayListDto _pptList;
  late DisplayListDto _pdfList;
  late LatencyMetricsDto _metrics;
  late String _latexSource;
  Timer? _telemetryTimer;
  final _rng = math.Random(42);

  static const _projectFiles = [
    ('main.tex', 'LaTeX principal', Symbols.code),
    ('Control_PID.docx', 'Documento OOXML', Symbols.description),
    ('Arquitectura_v4.pptx', 'Presentación 16:9', Symbols.slideshow),
    ('references.bib', 'Bibliografía BibTeX', Symbols.format_quote),
    ('Control_PID.pdf', 'Salida compilada', Symbols.picture_as_pdf),
  ];

  static const _outlineItems = [
    ('Título y Autores', 5, 0),
    ('Resumen', 12, 0),
    ('1. Formulación Dinámica del Actuador', 18, 0),
    ('Ecuación (1): Ley de Control PID', 28, 1),
    ('Figura 1: Respuesta al escalón', 41, 1),
    ('2. Validación Experimental', 52, 0),
    ('3. Referencias', 64, 0),
  ];

  static const _quickCitations = [
    ('ogata2010', 'Ogata (2010) — Modern Control Engineering'),
    ('astrom2006', 'Åström & Hägglund (2006) — Advanced PID Control'),
    ('franklin2019', 'Franklin et al. (2019) — Feedback Control'),
  ];

  static const _workflows = [
    ('LaTeX -> Word (OMML)', 'Sincroniza ecuaciones y secciones en vivo'),
    (
      'Beamer <-> PowerPoint 16:9',
      'Mapea frames y \\note{} bidireccionalmente'
    ),
    ('Compilar PDF (TinyTeX)', 'Ejecuta pdfLaTeX + SyncTeX + chktex'),
  ];

  @override
  void initState() {
    super.initState();
    _wordList = DisplayListDto.demoWord();
    _pptList = DisplayListDto.demoPowerPoint();
    _pdfList = DisplayListDto.demoPdf();
    _metrics = _wordList.metrics;
    _latexSource = _defaultLatexSource;

    // Simulación ligera de telemetría en vivo (CST ms, IR ms, FPS).
    _telemetryTimer = Timer.periodic(const Duration(seconds: 2), (_) {
      if (!mounted) return;
      setState(() {
        _metrics = _metrics.copyWith(
          cstMs:
              double.parse((1.0 + _rng.nextDouble() * 0.7).toStringAsFixed(1)),
          irMs:
              double.parse((0.6 + _rng.nextDouble() * 0.5).toStringAsFixed(1)),
          fps:
              double.parse((59.4 + _rng.nextDouble() * 0.6).toStringAsFixed(1)),
        );
      });
    });
  }

  @override
  void dispose() {
    _telemetryTimer?.cancel();
    super.dispose();
  }

  void _setNotice(String message) {
    setState(() => _statusMessage = message);
  }

  void _jumpToLatexLine(int line) {
    setState(() {
      _activeLatexLine = line;
      _viewerMode = TeXSyncViewerMode.latex;
      _statusMessage = 'SyncTeX saltó a main.tex:$line';
    });
  }

  Future<void> _openCitationDialog() async {
    final insertedKey = await showDialog<String>(
      context: context,
      builder: (_) => const CitationDialog(),
    );
    if (insertedKey != null && mounted) {
      setState(() {
        _latexSource =
            '$_latexSource\n% Cita insertada\n\\cite{$insertedKey}\n';
        _statusMessage = 'Cita \\cite{$insertedKey} insertada y sincronizada.';
      });
    }
  }

  Future<void> _openSettingsDialog() async {
    final updated = await showDialog<TeXSyncSettings>(
      context: context,
      builder: (_) => SettingsDialog(initialSettings: widget.settings),
    );
    if (updated != null && mounted) {
      widget.onSettingsChanged(updated);
      _setNotice(
        'Configuración guardada (${updated.latexEngine}, chktex: ${updated.enableChktex ? "activo" : "inactivo"}).',
      );
    }
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;

    return Scaffold(
      body: Column(
        children: [
          _buildTopBar(context, scheme),
          const Divider(height: 1),
          Expanded(
            child: Row(
              children: [
                _buildNavigationRail(scheme),
                const VerticalDivider(width: 1),
                if (_sidePanelVisible) ...[
                  _buildSidePanel(context, scheme),
                  const VerticalDivider(width: 1),
                ],
                Expanded(child: _buildActiveViewer()),
              ],
            ),
          ),
          const Divider(height: 1),
          _buildStatusBar(context, scheme),
        ],
      ),
    );
  }

  Widget _buildTopBar(BuildContext context, ColorScheme scheme) {
    final themeIcon = switch (widget.themeMode) {
      ThemeMode.light => Symbols.light_mode,
      ThemeMode.dark => Symbols.dark_mode,
      ThemeMode.system => Symbols.brightness_auto,
    };

    return Container(
      height: TeXSyncSpacing.topBarHeight,
      padding: const EdgeInsets.symmetric(horizontal: TeXSyncSpacing.md),
      color: scheme.surfaceContainerLow,
      child: Row(
        children: [
          IconButton(
            tooltip: _sidePanelVisible
                ? 'Ocultar panel lateral'
                : 'Mostrar panel lateral',
            onPressed: () =>
                setState(() => _sidePanelVisible = !_sidePanelVisible),
            icon: const Icon(Symbols.view_sidebar, size: 20),
          ),
          const SizedBox(width: TeXSyncSpacing.xs),
          Icon(Symbols.sync, size: 20, color: scheme.primary),
          const SizedBox(width: TeXSyncSpacing.sm),
          Text(
            'TeXSync v4',
            style: Theme.of(context).textTheme.titleMedium,
          ),
          const SizedBox(width: TeXSyncSpacing.sm),
          Container(
            padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2),
            decoration: BoxDecoration(
              color: scheme.secondaryContainer,
              borderRadius: BorderRadius.circular(12),
            ),
            child: Text(
              'Control_PID_Mecatronica',
              style: Theme.of(context).textTheme.labelSmall?.copyWith(
                    color: scheme.onSecondaryContainer,
                  ),
            ),
          ),
          const Spacer(),
          // SegmentedButton oficial Material 3 para los 4 visores.
          SegmentedButton<TeXSyncViewerMode>(
            showSelectedIcon: false,
            segments: const [
              ButtonSegment(
                value: TeXSyncViewerMode.latex,
                label: Text('LaTeX'),
                icon: Icon(Symbols.code, size: 16),
              ),
              ButtonSegment(
                value: TeXSyncViewerMode.word,
                label: Text('Word'),
                icon: Icon(Symbols.description, size: 16),
              ),
              ButtonSegment(
                value: TeXSyncViewerMode.powerpoint,
                label: Text('PowerPoint'),
                icon: Icon(Symbols.slideshow, size: 16),
              ),
              ButtonSegment(
                value: TeXSyncViewerMode.pdf,
                label: Text('PDF'),
                icon: Icon(Symbols.picture_as_pdf, size: 16),
              ),
            ],
            selected: {_viewerMode},
            onSelectionChanged: (selection) {
              setState(() {
                _viewerMode = selection.first;
                _metrics = switch (_viewerMode) {
                  TeXSyncViewerMode.word => _wordList.metrics,
                  TeXSyncViewerMode.powerpoint => _pptList.metrics,
                  TeXSyncViewerMode.pdf => _pdfList.metrics,
                  TeXSyncViewerMode.latex =>
                    _wordList.metrics.copyWith(syncEngine: 'tree-sitter-latex'),
                };
              });
            },
          ),
          const Spacer(),
          IconButton(
            tooltip: 'Gestor de citas (BibTeX / DOI)',
            onPressed: _openCitationDialog,
            icon: const Icon(Symbols.format_quote, size: 20),
          ),
          IconButton(
            tooltip: 'Cambiar tema (Sistema / Claro / Oscuro)',
            onPressed: widget.onCycleThemeMode,
            icon: Icon(themeIcon, size: 20),
          ),
          IconButton(
            tooltip: 'Configuración',
            onPressed: _openSettingsDialog,
            icon: const Icon(Symbols.settings, size: 20),
          ),
        ],
      ),
    );
  }

  Widget _buildNavigationRail(ColorScheme scheme) {
    return NavigationRail(
      minWidth: TeXSyncSpacing.railWidth,
      selectedIndex: _railTab.index,
      labelType: NavigationRailLabelType.all,
      onDestinationSelected: (index) {
        final next = TeXSyncRailTab.values[index];
        setState(() {
          if (_railTab == next) {
            _sidePanelVisible = !_sidePanelVisible;
          } else {
            _railTab = next;
            _sidePanelVisible = true;
          }
        });
      },
      destinations: const [
        NavigationRailDestination(
          icon: Icon(Symbols.folder),
          label: Text('Archivos'),
        ),
        NavigationRailDestination(
          icon: Icon(Symbols.toc),
          label: Text('Esquema'),
        ),
        NavigationRailDestination(
          icon: Icon(Symbols.format_quote),
          label: Text('Citas'),
        ),
        NavigationRailDestination(
          icon: Icon(Symbols.account_tree),
          label: Text('Flujos'),
        ),
      ],
    );
  }

  Widget _buildSidePanel(BuildContext context, ColorScheme scheme) {
    return Container(
      width: TeXSyncSpacing.sidePanelWidth,
      color: scheme.surfaceContainerLowest,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Container(
            height: 36,
            padding: const EdgeInsets.symmetric(horizontal: TeXSyncSpacing.md),
            alignment: Alignment.centerLeft,
            child: Text(
              _railTab.label.toUpperCase(),
              style: Theme.of(context).textTheme.labelSmall?.copyWith(
                    color: scheme.onSurfaceVariant,
                    letterSpacing: 0.8,
                  ),
            ),
          ),
          const Divider(height: 1),
          Expanded(
            child: Material(
              color: Colors.transparent,
              child: switch (_railTab) {
                TeXSyncRailTab.archivos => ListView(
                    padding: const EdgeInsets.all(TeXSyncSpacing.sm),
                    children: [
                      for (final (name, subtitle, icon) in _projectFiles)
                        ListTile(
                          dense: true,
                          leading: Icon(icon, size: 18, color: scheme.primary),
                          title: Text(name),
                          subtitle: Text(subtitle),
                          shape: RoundedRectangleBorder(
                            borderRadius:
                                BorderRadius.circular(TeXSyncSpacing.radiusSm),
                          ),
                          onTap: () {
                            if (name.endsWith('.tex')) {
                              setState(
                                  () => _viewerMode = TeXSyncViewerMode.latex);
                            } else if (name.endsWith('.docx')) {
                              setState(
                                  () => _viewerMode = TeXSyncViewerMode.word);
                            } else if (name.endsWith('.pptx')) {
                              setState(
                                () =>
                                    _viewerMode = TeXSyncViewerMode.powerpoint,
                              );
                            } else if (name.endsWith('.pdf')) {
                              setState(
                                  () => _viewerMode = TeXSyncViewerMode.pdf);
                            } else if (name.endsWith('.bib')) {
                              _openCitationDialog();
                            }
                          },
                        ),
                    ],
                  ),
                TeXSyncRailTab.esquema => ListView(
                    padding: const EdgeInsets.all(TeXSyncSpacing.sm),
                    children: [
                      for (final (title, line, depth) in _outlineItems)
                        ListTile(
                          dense: true,
                          contentPadding: EdgeInsets.only(
                            left: 8.0 + depth * 16.0,
                            right: 8.0,
                          ),
                          title: Text(
                            title,
                            maxLines: 1,
                            overflow: TextOverflow.ellipsis,
                          ),
                          trailing: Text(
                            'L$line',
                            style: TeXSyncTheme.monospaceStyle(
                              context,
                              fontSize: 11,
                              color: scheme.onSurfaceVariant,
                            ),
                          ),
                          onTap: () => _jumpToLatexLine(line),
                        ),
                    ],
                  ),
                TeXSyncRailTab.citas => ListView(
                    padding: const EdgeInsets.all(TeXSyncSpacing.sm),
                    children: [
                      FilledButton.tonalIcon(
                        onPressed: _openCitationDialog,
                        icon: const Icon(Symbols.add, size: 16),
                        label: const Text('Buscar / Importar DOI'),
                      ),
                      const SizedBox(height: TeXSyncSpacing.sm),
                      for (final (key, label) in _quickCitations)
                        ListTile(
                          dense: true,
                          leading: const Icon(Symbols.menu_book, size: 18),
                          title: Text(key),
                          subtitle: Text(
                            label,
                            maxLines: 2,
                            overflow: TextOverflow.ellipsis,
                          ),
                          onTap: () {
                            setState(() {
                              _latexSource = '$_latexSource\n\\cite{$key}';
                              _statusMessage = 'Insertado \\cite{$key}.';
                            });
                          },
                        ),
                    ],
                  ),
                TeXSyncRailTab.flujos => ListView(
                    padding: const EdgeInsets.all(TeXSyncSpacing.sm),
                    children: [
                      for (final (title, desc) in _workflows)
                        Card(
                          margin:
                              const EdgeInsets.only(bottom: TeXSyncSpacing.sm),
                          child: ListTile(
                            dense: true,
                            leading: Icon(
                              Symbols.play_arrow,
                              size: 18,
                              color: scheme.primary,
                            ),
                            title: Text(title),
                            subtitle: Text(desc),
                            onTap: () => _setNotice('Flujo ejecutado: $title'),
                          ),
                        ),
                    ],
                  ),
              },
            ),
          ),
        ],
      ),
    );
  }

  Widget _buildActiveViewer() {
    return switch (_viewerMode) {
      TeXSyncViewerMode.latex => LaTeXViewer(
          source: _latexSource,
          previewList: _wordList,
          activeLine: _activeLatexLine,
          onSourceChanged: (updated) {
            setState(() {
              _latexSource = updated;
              _metrics = _metrics.copyWith(cstMs: 1.2, irMs: 0.8);
            });
          },
          onCompileRequested: () => _setNotice(
            'DisplayList actualizado (${_metrics.totalPipelineMs.toStringAsFixed(1)} ms).',
          ),
          onInsertCitationRequested: _openCitationDialog,
        ),
      TeXSyncViewerMode.word => WordViewer(
          displayList: _wordList,
          onOpenCitationDialog: _openCitationDialog,
          onJumpToLatexLine: _jumpToLatexLine,
          onActionNotice: _setNotice,
        ),
      TeXSyncViewerMode.powerpoint => PowerPointViewer(
          displayList: _pptList,
          onDisplayListChanged: (updated) => setState(() => _pptList = updated),
          onJumpToLatexLine: _jumpToLatexLine,
          onActionNotice: _setNotice,
        ),
      TeXSyncViewerMode.pdf => PdfViewer(
          displayList: _pdfList,
          onEngineChanged: (engine) {
            setState(() {
              _pdfList = _pdfList.copyWith(
                metrics: _pdfList.metrics.copyWith(syncEngine: engine.label),
              );
              _metrics = _pdfList.metrics;
              _statusMessage = 'Motor PDF cambiado a ${engine.label}.';
            });
          },
          onSyncTexJumpToLine: _jumpToLatexLine,
          onActionNotice: _setNotice,
        ),
    };
  }

  Widget _buildStatusBar(BuildContext context, ColorScheme scheme) {
    final mono = TeXSyncTheme.monospaceStyle(
      context,
      fontSize: 11.0,
      color: scheme.onSurfaceVariant,
    );

    return Container(
      height: TeXSyncSpacing.statusBarHeight,
      padding: const EdgeInsets.symmetric(horizontal: TeXSyncSpacing.md),
      color: scheme.surfaceContainerLow,
      child: Row(
        children: [
          Icon(Symbols.check_circle, size: 14, color: scheme.primary),
          const SizedBox(width: 6),
          Expanded(
            child: Text(
              _statusMessage,
              maxLines: 1,
              overflow: TextOverflow.ellipsis,
              style: Theme.of(context).textTheme.bodySmall,
            ),
          ),
          const SizedBox(width: TeXSyncSpacing.md),
          Text('CST ${_metrics.cstMs.toStringAsFixed(1)} ms', style: mono),
          const SizedBox(width: TeXSyncSpacing.md),
          Text('IR ${_metrics.irMs.toStringAsFixed(1)} ms', style: mono),
          const SizedBox(width: TeXSyncSpacing.md),
          Text('${_metrics.fps.toStringAsFixed(0)} FPS', style: mono),
          const SizedBox(width: TeXSyncSpacing.md),
          const VerticalDivider(indent: 6, endIndent: 6),
          const SizedBox(width: TeXSyncSpacing.xs),
          InkWell(
            borderRadius: BorderRadius.circular(4),
            onTap: _openSettingsDialog,
            child: Padding(
              padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 2),
              child: Row(
                mainAxisSize: MainAxisSize.min,
                children: [
                  Icon(Symbols.settings,
                      size: 14, color: scheme.onSurfaceVariant),
                  const SizedBox(width: 4),
                  Text(
                    'Configuración',
                    style: Theme.of(context).textTheme.labelSmall,
                  ),
                ],
              ),
            ),
          ),
        ],
      ),
    );
  }
}

const String _defaultLatexSource = r'''\documentclass[11pt,letterpaper]{article}
\usepackage[utf8]{inputenc}
\usepackage{amsmath,amssymb,graphicx}

\title{Diseño e Implementación de Control PID Discreto en Actuadores de Corriente Continua}
\author{O. A. Díaz Pérez --- Instituto Tecnológico de Cancún}
\date{Diciembre 2026}

\begin{document}
\maketitle

\begin{abstract}
Se presenta una arquitectura bidireccional que sincroniza ecuaciones matemáticas OMML y LaTeX en tiempo real con latencia inferior a 5 ms mediante un núcleo modular en Rust y renderizado nativo por DisplayList.
\end{abstract}

\section{Formulación Dinámica del Actuador}

Considerando un motor de corriente continua con caja reductora acoplada y puente H de potencia, la ley de control PID en tiempo continuo se expresa como:

\begin{equation}
  u(t) = K_p e(t) + K_i \int_0^t e(\tau)\,d\tau + K_d \frac{de(t)}{dt}
\end{equation}

Al discretizar mediante aproximación trapezoidal (Tustin) con $T_s = 10\text{ ms}$, el controlador mantiene estabilidad robusta \cite{ogata2010,astrom2006}.

\section{Validación Experimental y Métricas}
\begin{itemize}
  \item Sobrepaso máximo reducido de 18.4\% a 3.1\% con derivada filtrada.
  \item Tiempo de asentamiento $t_s = 0.42\text{ s}$ bajo carga nominal.
  \item Conversión LaTeX $\rightarrow$ OMML sin pérdida de estructura en 1.4 ms.
\end{itemize}

\bibliographystyle{IEEEtran}
\bibliography{references}
\end{document}
''';
