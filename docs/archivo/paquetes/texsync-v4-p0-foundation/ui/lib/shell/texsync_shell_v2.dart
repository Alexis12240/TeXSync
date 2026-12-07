import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:material_symbols_icons/symbols.dart';

import '../canvas/display_list_painter_v2.dart';
import '../models/display_list.dart';
import '../state/texsync_controller.dart';
import '../theme/m3_theme.dart';

/// Los 4 visores principales de TeXSync v4 en el `SegmentedButton` superior.
enum TeXSyncViewerMode {
  latex('LaTeX'),
  word('Word'),
  powerpoint('PowerPoint'),
  pdf('PDF');

  const TeXSyncViewerMode(this.label);
  final String label;
}

/// Las 4 pestañas del `NavigationRail` izquierdo.
enum TeXSyncRailTab {
  archivos('Archivos'),
  esquema('Esquema'),
  citas('Citas'),
  flujos('Flujos');

  const TeXSyncRailTab(this.label);
  final String label;
}

/// Carcasa Material Design 3 v2 (P0.5) conectada a [TeXSyncController].
///
/// - Atajos reales de teclado (`Ctrl+S`, `Ctrl+Z`, `Ctrl+Y`, `Ctrl+B/I/U`, `Ctrl+1..4`).
/// - Estado explícito y honesto si `controller.status == BridgeStatus.unavailable`,
///   deshabilitando controles dependientes del motor Rust.
/// - `SnackBar` para errores reales y `LayoutBuilder` responsive para `< 1024 px`.
class TeXSyncShellV2 extends StatefulWidget {
  const TeXSyncShellV2({
    super.key,
    required this.controller,
    required this.themeMode,
    required this.onCycleThemeMode,
    this.onOpenSettings,
  });

  final TeXSyncController controller;
  final ThemeMode themeMode;
  final VoidCallback onCycleThemeMode;
  final VoidCallback? onOpenSettings;

  @override
  State<TeXSyncShellV2> createState() => _TeXSyncShellV2State();
}

class _TeXSyncShellV2State extends State<TeXSyncShellV2> {
  static const double _compactBreakpoint = 1024.0;
  static const double _narrowTopBarBreakpoint = 760.0;

  final GlobalKey<ScaffoldState> _scaffoldKey = GlobalKey<ScaffoldState>();
  final FocusNode _shortcutFocusNode = FocusNode(debugLabel: 'TeXSyncShellShortcuts');

  TeXSyncViewerMode _viewerMode = TeXSyncViewerMode.word;
  TeXSyncRailTab _railTab = TeXSyncRailTab.archivos;
  bool _sidePanelVisible = true;
  bool _showMargins = true;
  bool _showGrid = false;
  int _lastDisplayedErrorSeq = 0;

  @override
  void initState() {
    super.initState();
    _lastDisplayedErrorSeq = widget.controller.errorSequence;
    widget.controller.addListener(_onControllerChanged);
  }

  @override
  void didUpdateWidget(covariant TeXSyncShellV2 oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (!identical(oldWidget.controller, widget.controller)) {
      oldWidget.controller.removeListener(_onControllerChanged);
      _lastDisplayedErrorSeq = widget.controller.errorSequence;
      widget.controller.addListener(_onControllerChanged);
    }
  }

  @override
  void dispose() {
    widget.controller.removeListener(_onControllerChanged);
    _shortcutFocusNode.dispose();
    super.dispose();
  }

  void _onControllerChanged() {
    final controller = widget.controller;
    if (controller.errorSequence != _lastDisplayedErrorSeq &&
        controller.lastError != null &&
        mounted) {
      _lastDisplayedErrorSeq = controller.errorSequence;
      final message = controller.lastError!;
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (!mounted) return;
        ScaffoldMessenger.of(context)
          ..hideCurrentSnackBar()
          ..showSnackBar(
            SnackBar(
              content: Text(message),
              behavior: SnackBarBehavior.floating,
              action: SnackBarAction(
                label: 'Cerrar',
                onPressed: controller.clearError,
              ),
            ),
          );
      });
    }
  }

  void _switchViewerMode(TeXSyncViewerMode mode) {
    if (_viewerMode == mode) return;
    setState(() => _viewerMode = mode);
    switch (mode) {
      case TeXSyncViewerMode.word:
        widget.controller.setDocumentMode(DocumentModeDto.word);
      case TeXSyncViewerMode.powerpoint:
        widget.controller.setDocumentMode(DocumentModeDto.powerpoint);
      case TeXSyncViewerMode.pdf:
        widget.controller.setDocumentMode(DocumentModeDto.pdf);
      case TeXSyncViewerMode.latex:
        break;
    }
  }

  Map<ShortcutActivator, VoidCallback> _buildShortcuts(
    TeXSyncController controller,
  ) {
    return <ShortcutActivator, VoidCallback>{
      const SingleActivator(LogicalKeyboardKey.keyS, control: true): () {
        if (controller.hasActiveSession) {
          controller.saveFile();
        }
      },
      const SingleActivator(LogicalKeyboardKey.keyZ, control: true): () {
        if (controller.canUndo) {
          controller.undo();
        }
      },
      const SingleActivator(LogicalKeyboardKey.keyY, control: true): () {
        if (controller.canRedo) {
          controller.redo();
        }
      },
      const SingleActivator(LogicalKeyboardKey.keyB, control: true): () {
        if (controller.hasActiveSession) {
          controller.applyInlineFormat(InlineFormatKind.bold);
        }
      },
      const SingleActivator(LogicalKeyboardKey.keyI, control: true): () {
        if (controller.hasActiveSession) {
          controller.applyInlineFormat(InlineFormatKind.italic);
        }
      },
      const SingleActivator(LogicalKeyboardKey.keyU, control: true): () {
        if (controller.hasActiveSession) {
          controller.applyInlineFormat(InlineFormatKind.underline);
        }
      },
      const SingleActivator(LogicalKeyboardKey.digit1, control: true): () =>
          _switchViewerMode(TeXSyncViewerMode.latex),
      const SingleActivator(LogicalKeyboardKey.digit2, control: true): () =>
          _switchViewerMode(TeXSyncViewerMode.word),
      const SingleActivator(LogicalKeyboardKey.digit3, control: true): () =>
          _switchViewerMode(TeXSyncViewerMode.powerpoint),
      const SingleActivator(LogicalKeyboardKey.digit4, control: true): () =>
          _switchViewerMode(TeXSyncViewerMode.pdf),
    };
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;

    return ListenableBuilder(
      listenable: widget.controller,
      builder: (context, _) {
        final controller = widget.controller;

        return CallbackShortcuts(
          bindings: _buildShortcuts(controller),
          child: Focus(
            focusNode: _shortcutFocusNode,
            autofocus: true,
            child: LayoutBuilder(
              builder: (context, constraints) {
                final isCompact = constraints.maxWidth < _compactBreakpoint;
                final isNarrow = constraints.maxWidth < _narrowTopBarBreakpoint;

                return Scaffold(
                  key: _scaffoldKey,
                  drawer: isCompact
                      ? Drawer(
                          child: SafeArea(
                            child: _buildSidePanel(context, scheme, controller),
                          ),
                        )
                      : null,
                  body: Column(
                    children: [
                      _buildTopBar(
                        context,
                        scheme,
                        controller,
                        isCompact: isCompact,
                        isNarrow: isNarrow,
                      ),
                      const Divider(height: 1),
                      if (controller.status == BridgeStatus.unavailable)
                        _buildUnavailableBanner(context, scheme, controller),
                      _buildActionToolbar(context, scheme, controller),
                      const Divider(height: 1),
                      Expanded(
                        child: Row(
                          children: [
                            _buildNavigationRail(scheme, isCompact: isCompact),
                            const VerticalDivider(width: 1),
                            if (!isCompact && _sidePanelVisible) ...[
                              _buildSidePanel(context, scheme, controller),
                              const VerticalDivider(width: 1),
                            ],
                            Expanded(
                              child: _buildWorkspaceBody(
                                context,
                                scheme,
                                controller,
                              ),
                            ),
                          ],
                        ),
                      ),
                      const Divider(height: 1),
                      _buildStatusBar(
                        context,
                        scheme,
                        controller,
                        isCompact: isCompact,
                      ),
                    ],
                  ),
                );
              },
            ),
          ),
        );
      },
    );
  }

  Widget _buildTopBar(
    BuildContext context,
    ColorScheme scheme,
    TeXSyncController controller, {
    required bool isCompact,
    required bool isNarrow,
  }) {
    final themeIcon = switch (widget.themeMode) {
      ThemeMode.light => Symbols.light_mode,
      ThemeMode.dark => Symbols.dark_mode,
      ThemeMode.system => Symbols.brightness_auto,
    };

    return Container(
      height: TeXSyncSpacing.topBarHeight,
      padding: const EdgeInsets.symmetric(horizontal: TeXSyncSpacing.sm),
      color: scheme.surfaceContainerLow,
      child: Row(
        children: [
          IconButton(
            tooltip: isCompact
                ? 'Abrir panel lateral'
                : (_sidePanelVisible
                    ? 'Ocultar panel lateral'
                    : 'Mostrar panel lateral'),
            onPressed: () {
              if (isCompact) {
                _scaffoldKey.currentState?.openDrawer();
              } else {
                setState(() => _sidePanelVisible = !_sidePanelVisible);
              }
            },
            icon: const Icon(Symbols.view_sidebar, size: 20),
          ),
          const SizedBox(width: TeXSyncSpacing.xs),
          Icon(Symbols.sync, size: 20, color: scheme.primary),
          const SizedBox(width: TeXSyncSpacing.xs),
          Text(
            'TeXSync v4',
            style: Theme.of(context).textTheme.titleMedium,
          ),
          if (!isCompact) ...[
            const SizedBox(width: TeXSyncSpacing.sm),
            Flexible(
              child: Container(
                padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2),
                decoration: BoxDecoration(
                  color: scheme.secondaryContainer,
                  borderRadius: BorderRadius.circular(12),
                ),
                child: Text(
                  controller.isDirty
                      ? '${controller.documentTitle} *'
                      : controller.documentTitle,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: Theme.of(context).textTheme.labelSmall?.copyWith(
                        color: scheme.onSecondaryContainer,
                      ),
                ),
              ),
            ),
          ],
          const SizedBox(width: TeXSyncSpacing.sm),
          Expanded(
            flex: 2,
            child: Align(
              alignment: Alignment.center,
              child: SingleChildScrollView(
                scrollDirection: Axis.horizontal,
                child: SegmentedButton<TeXSyncViewerMode>(
                  showSelectedIcon: false,
                  segments: [
                    ButtonSegment(
                      value: TeXSyncViewerMode.latex,
                      label: isNarrow ? null : const Text('LaTeX'),
                      tooltip: 'LaTeX (Ctrl+1)',
                      icon: const Icon(Symbols.code, size: 16),
                    ),
                    ButtonSegment(
                      value: TeXSyncViewerMode.word,
                      label: isNarrow ? null : const Text('Word'),
                      tooltip: 'Word (Ctrl+2)',
                      icon: const Icon(Symbols.description, size: 16),
                    ),
                    ButtonSegment(
                      value: TeXSyncViewerMode.powerpoint,
                      label: isNarrow ? null : const Text('PowerPoint'),
                      tooltip: 'PowerPoint (Ctrl+3)',
                      icon: const Icon(Symbols.slideshow, size: 16),
                    ),
                    ButtonSegment(
                      value: TeXSyncViewerMode.pdf,
                      label: isNarrow ? null : const Text('PDF'),
                      tooltip: 'PDF (Ctrl+4)',
                      icon: const Icon(Symbols.picture_as_pdf, size: 16),
                    ),
                  ],
                  selected: {_viewerMode},
                  onSelectionChanged: (selection) =>
                      _switchViewerMode(selection.first),
                ),
              ),
            ),
          ),
          const SizedBox(width: TeXSyncSpacing.xs),
          IconButton(
            tooltip: 'Cambiar tema (Sistema / Claro / Oscuro)',
            onPressed: widget.onCycleThemeMode,
            icon: Icon(themeIcon, size: 20),
          ),
          IconButton(
            tooltip: 'Configuración',
            onPressed: widget.onOpenSettings,
            icon: const Icon(Symbols.settings, size: 20),
          ),
        ],
      ),
    );
  }

  Widget _buildUnavailableBanner(
    BuildContext context,
    ColorScheme scheme,
    TeXSyncController controller,
  ) {
    return Semantics(
      liveRegion: true,
      child: Material(
        color: scheme.errorContainer,
        child: Padding(
          padding: const EdgeInsets.symmetric(
            horizontal: TeXSyncSpacing.md,
            vertical: TeXSyncSpacing.sm,
          ),
          child: Row(
            children: [
              Icon(
                Symbols.warning,
                size: 18,
                color: scheme.onErrorContainer,
              ),
              const SizedBox(width: TeXSyncSpacing.sm),
              Expanded(
                child: Text(
                  TeXSyncController.unavailableBannerMessage,
                  style: Theme.of(context).textTheme.bodySmall?.copyWith(
                        color: scheme.onErrorContainer,
                        fontWeight: FontWeight.w600,
                      ),
                ),
              ),
              const SizedBox(width: TeXSyncSpacing.sm),
              FilledButton.tonalIcon(
                onPressed: controller.isBusy ? null : controller.initialize,
                icon: const Icon(Symbols.refresh, size: 16),
                label: const Text('Reintentar'),
              ),
            ],
          ),
        ),
      ),
    );
  }

  Widget _buildActionToolbar(
    BuildContext context,
    ColorScheme scheme,
    TeXSyncController controller,
  ) {
    final backendEnabled =
        controller.status != BridgeStatus.unavailable && !controller.isBusy;
    final sessionEnabled = controller.hasActiveSession && !controller.isBusy;

    return Container(
      height: 40,
      padding: const EdgeInsets.symmetric(horizontal: TeXSyncSpacing.sm),
      color: scheme.surfaceContainerLowest,
      child: SingleChildScrollView(
        scrollDirection: Axis.horizontal,
        child: Row(
          children: [
            IconButton(
              tooltip: 'Abrir archivo',
              onPressed: backendEnabled ? controller.openFile : null,
              icon: const Icon(Symbols.folder_open, size: 18),
            ),
            IconButton(
              tooltip: 'Guardar (Ctrl+S)',
              onPressed: sessionEnabled ? controller.saveFile : null,
              icon: const Icon(Symbols.save, size: 18),
            ),
            const VerticalDivider(indent: 8, endIndent: 8),
            IconButton(
              tooltip: 'Deshacer (Ctrl+Z)',
              onPressed:
                  sessionEnabled && controller.canUndo ? controller.undo : null,
              icon: const Icon(Symbols.undo, size: 18),
            ),
            IconButton(
              tooltip: 'Rehacer (Ctrl+Y)',
              onPressed:
                  sessionEnabled && controller.canRedo ? controller.redo : null,
              icon: const Icon(Symbols.redo, size: 18),
            ),
            const VerticalDivider(indent: 8, endIndent: 8),
            IconButton(
              tooltip: 'Negrita (Ctrl+B)',
              onPressed: sessionEnabled
                  ? () => controller.applyInlineFormat(InlineFormatKind.bold)
                  : null,
              icon: const Icon(Symbols.format_bold, size: 18),
            ),
            IconButton(
              tooltip: 'Cursiva (Ctrl+I)',
              onPressed: sessionEnabled
                  ? () => controller.applyInlineFormat(InlineFormatKind.italic)
                  : null,
              icon: const Icon(Symbols.format_italic, size: 18),
            ),
            IconButton(
              tooltip: 'Subrayado (Ctrl+U)',
              onPressed: sessionEnabled
                  ? () =>
                      controller.applyInlineFormat(InlineFormatKind.underline)
                  : null,
              icon: const Icon(Symbols.format_underlined, size: 18),
            ),
            const VerticalDivider(indent: 8, endIndent: 8),
            IconButton(
              tooltip: 'Sincronizar desde Rust',
              onPressed: sessionEnabled ? controller.refreshFromRust : null,
              icon: const Icon(Symbols.sync, size: 18),
            ),
            const VerticalDivider(indent: 8, endIndent: 8),
            IconButton(
              tooltip: 'Reducir zoom',
              onPressed: controller.displayList != null
                  ? () => controller.setZoom(controller.zoom - 0.15)
                  : null,
              icon: const Icon(Symbols.zoom_out, size: 18),
            ),
            Text(
              '${(controller.zoom * 100).round()}%',
              style: TeXSyncTheme.monospaceStyle(context, fontSize: 11.5),
            ),
            IconButton(
              tooltip: 'Aumentar zoom',
              onPressed: controller.displayList != null
                  ? () => controller.setZoom(controller.zoom + 0.15)
                  : null,
              icon: const Icon(Symbols.zoom_in, size: 18),
            ),
            IconButton(
              tooltip: 'Restablecer zoom 100%',
              onPressed: controller.displayList != null
                  ? () => controller.setZoom(1.0)
                  : null,
              icon: const Icon(Symbols.fit_screen, size: 18),
            ),
          ],
        ),
      ),
    );
  }

  Widget _buildNavigationRail(ColorScheme scheme, {required bool isCompact}) {
    return NavigationRail(
      minWidth: TeXSyncSpacing.railWidth,
      selectedIndex: _railTab.index,
      labelType: isCompact
          ? NavigationRailLabelType.selected
          : NavigationRailLabelType.all,
      onDestinationSelected: (index) {
        final next = TeXSyncRailTab.values[index];
        setState(() {
          if (isCompact) {
            _railTab = next;
            _scaffoldKey.currentState?.openDrawer();
          } else if (_railTab == next) {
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

  Widget _buildSidePanel(
    BuildContext context,
    ColorScheme scheme,
    TeXSyncController controller,
  ) {
    final pages = controller.displayList?.pages ?? const <DisplayPageDto>[];
    final backendEnabled = controller.status != BridgeStatus.unavailable;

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
            child: switch (_railTab) {
              TeXSyncRailTab.archivos => ListView(
                  padding: const EdgeInsets.all(TeXSyncSpacing.sm),
                  children: [
                    FilledButton.tonalIcon(
                      onPressed: backendEnabled ? controller.openFile : null,
                      icon: const Icon(Symbols.folder_open, size: 16),
                      label: const Text('Abrir documento'),
                    ),
                    const SizedBox(height: TeXSyncSpacing.sm),
                    if (controller.activeFilePath != null)
                      ListTile(
                        dense: true,
                        leading: Icon(
                          Symbols.description,
                          size: 18,
                          color: scheme.primary,
                        ),
                        title: Text(
                          controller.documentTitle,
                          maxLines: 1,
                          overflow: TextOverflow.ellipsis,
                        ),
                        subtitle: Text(
                          controller.activeFilePath!,
                          maxLines: 2,
                          overflow: TextOverflow.ellipsis,
                        ),
                      )
                    else
                      Padding(
                        padding: const EdgeInsets.all(TeXSyncSpacing.sm),
                        child: Text(
                          backendEnabled
                              ? 'Ningún archivo abierto en la sesión actual.'
                              : 'Conecta el motor nativo Rust para abrir archivos.',
                          style: Theme.of(context).textTheme.bodySmall,
                        ),
                      ),
                  ],
                ),
              TeXSyncRailTab.esquema => pages.isEmpty
                  ? Center(
                      child: Padding(
                        padding: const EdgeInsets.all(TeXSyncSpacing.md),
                        child: Text(
                          'Sin páginas cargadas en el DisplayList.',
                          textAlign: TextAlign.center,
                          style: Theme.of(context).textTheme.bodySmall,
                        ),
                      ),
                    )
                  : ListView.builder(
                      padding: const EdgeInsets.all(TeXSyncSpacing.sm),
                      itemCount: pages.length,
                      itemBuilder: (context, index) {
                        final page = pages[index];
                        final selected = index == controller.activePageIndex;
                        return ListTile(
                          dense: true,
                          selected: selected,
                          leading: Text(
                            '${index + 1}',
                            style: TeXSyncTheme.monospaceStyle(
                              context,
                              fontSize: 11,
                            ),
                          ),
                          title: Text(
                            page.title,
                            maxLines: 1,
                            overflow: TextOverflow.ellipsis,
                          ),
                          subtitle: Text('${page.commands.length} nodos'),
                          onTap: () => controller.setActivePageIndex(index),
                        );
                      },
                    ),
              TeXSyncRailTab.citas => Padding(
                  padding: const EdgeInsets.all(TeXSyncSpacing.md),
                  child: Text(
                    backendEnabled
                        ? 'Las citas se sincronizan directamente desde texsync-bib en Rust.'
                        : 'Gestor de citas deshabilitado hasta conectar el motor nativo Rust.',
                    style: Theme.of(context).textTheme.bodySmall,
                  ),
                ),
              TeXSyncRailTab.flujos => ListView(
                  padding: const EdgeInsets.all(TeXSyncSpacing.sm),
                  children: [
                    SwitchListTile(
                      dense: true,
                      title: const Text('Guías de márgenes'),
                      value: _showMargins,
                      onChanged: (v) => setState(() => _showMargins = v),
                    ),
                    SwitchListTile(
                      dense: true,
                      title: const Text('Cuadrícula de diapositiva'),
                      value: _showGrid,
                      onChanged: (v) => setState(() => _showGrid = v),
                    ),
                  ],
                ),
            },
          ),
        ],
      ),
    );
  }

  Widget _buildWorkspaceBody(
    BuildContext context,
    ColorScheme scheme,
    TeXSyncController controller,
  ) {
    if (controller.status == BridgeStatus.unavailable) {
      return _buildEmptyState(
        context,
        scheme,
        icon: Symbols.link_off,
        title: 'Motor nativo Rust no conectado',
        subtitle:
            'Ejecuta `flutter_rust_bridge_codegen` y compila la biblioteca nativa `texsync_ffi` para habilitar el renderizado real del DisplayList y la edición bidireccional.',
        actionLabel: 'Verificar conexión',
        onAction: controller.isBusy ? null : controller.initialize,
      );
    }

    if (_viewerMode == TeXSyncViewerMode.latex) {
      if (!controller.hasActiveSession) {
        return _buildEmptyState(
          context,
          scheme,
          icon: Symbols.code,
          title: 'Sin documento LaTeX activo',
          subtitle: 'Abre un archivo .tex, .docx o .pptx para iniciar una sesión real en Rust.',
          actionLabel: 'Abrir archivo',
          onAction: controller.isBusy ? null : controller.openFile,
        );
      }
      return Container(
        color: scheme.surface,
        padding: const EdgeInsets.all(TeXSyncSpacing.md),
        child: SingleChildScrollView(
          child: SelectableText(
            controller.latexSource,
            style: TeXSyncTheme.monospaceStyle(context, fontSize: 13.0),
          ),
        ),
      );
    }

    final page = controller.activePage;
    if (page == null) {
      return _buildEmptyState(
        context,
        scheme,
        icon: Symbols.description,
        title: 'Sin DisplayList activo',
        subtitle:
            'Abre un documento para recibir primitivas reales de maquetación desde el núcleo Rust.',
        actionLabel: 'Abrir archivo',
        onAction: controller.isBusy ? null : controller.openFile,
      );
    }

    return Container(
      color: scheme.surfaceContainerHighest.withValues(alpha: 0.35),
      child: DisplayPageCanvasV2(
        page: page,
        mode: controller.displayList!.mode,
        zoom: controller.zoom,
        selectedNodeId: controller.selectedNodeId,
        showMargins: _showMargins,
        showGrid: _showGrid,
        onNodeSelected: (hit) {
          controller.selectNode(
            hit?.command.nodeId,
            sourceLine: hit?.command.sourceLine,
          );
        },
      ),
    );
  }

  Widget _buildEmptyState(
    BuildContext context,
    ColorScheme scheme, {
    required IconData icon,
    required String title,
    required String subtitle,
    required String actionLabel,
    required VoidCallback? onAction,
  }) {
    return Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 460),
        child: Padding(
          padding: const EdgeInsets.all(TeXSyncSpacing.xl),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              Icon(icon, size: 42, color: scheme.onSurfaceVariant),
              const SizedBox(height: TeXSyncSpacing.md),
              Text(
                title,
                textAlign: TextAlign.center,
                style: Theme.of(context).textTheme.titleMedium,
              ),
              const SizedBox(height: TeXSyncSpacing.sm),
              Text(
                subtitle,
                textAlign: TextAlign.center,
                style: Theme.of(context).textTheme.bodySmall,
              ),
              const SizedBox(height: TeXSyncSpacing.lg),
              FilledButton.tonal(
                onPressed: onAction,
                child: Text(actionLabel),
              ),
            ],
          ),
        ),
      ),
    );
  }

  Widget _buildStatusBar(
    BuildContext context,
    ColorScheme scheme,
    TeXSyncController controller, {
    required bool isCompact,
  }) {
    final mono = TeXSyncTheme.monospaceStyle(
      context,
      fontSize: 11.0,
      color: scheme.onSurfaceVariant,
    );
    final metrics = controller.latencyMetrics;

    final (statusIcon, statusColor) = switch (controller.status) {
      BridgeStatus.connected => (Symbols.check_circle, scheme.primary),
      BridgeStatus.loading => (Symbols.hourglass_top, scheme.tertiary),
      BridgeStatus.unavailable => (Symbols.link_off, scheme.error),
      BridgeStatus.error => (Symbols.error, scheme.error),
    };

    return Container(
      height: TeXSyncSpacing.statusBarHeight,
      padding: const EdgeInsets.symmetric(horizontal: TeXSyncSpacing.md),
      color: scheme.surfaceContainerLow,
      child: Row(
        children: [
          Icon(statusIcon, size: 14, color: statusColor),
          const SizedBox(width: 6),
          Expanded(
            child: Text(
              controller.statusMessage,
              maxLines: 1,
              overflow: TextOverflow.ellipsis,
              style: Theme.of(context).textTheme.bodySmall,
            ),
          ),
          if (metrics != null) ...[
            const SizedBox(width: TeXSyncSpacing.md),
            Text('CST ${metrics.cstMs.toStringAsFixed(1)} ms', style: mono),
            if (!isCompact) ...[
              const SizedBox(width: TeXSyncSpacing.md),
              Text('IR ${metrics.irMs.toStringAsFixed(1)} ms', style: mono),
              const SizedBox(width: TeXSyncSpacing.md),
              Text(
                'Layout ${metrics.layoutMs.toStringAsFixed(1)} ms',
                style: mono,
              ),
            ],
            const SizedBox(width: TeXSyncSpacing.md),
            Text('${metrics.fps.toStringAsFixed(0)} FPS', style: mono),
          ] else if (!isCompact) ...[
            const SizedBox(width: TeXSyncSpacing.md),
            Text('Sin telemetría Rust', style: mono),
          ],
        ],
      ),
    );
  }
}
