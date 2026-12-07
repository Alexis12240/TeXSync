import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import '../theme/texsync_theme.dart';
import 'widgets/texsync_dual_workspace.dart';
import 'widgets/texsync_fluent_ribbon.dart';
import 'widgets/texsync_left_sidebar.dart';
import 'widgets/texsync_settings_and_launcher.dart';
import 'widgets/texsync_status_bar.dart';
import 'widgets/texsync_top_bar.dart';

/// Contrato de callbacks para conectar TeXSyncShellV2 con TeXSyncController (P0.5)
/// sin acoplar lógica del núcleo Rust dentro de los widgets visuales.
class TeXSyncShellCallbacks {
  const TeXSyncShellCallbacks({
    this.onSaveProject,
    this.onNewDocument,
    this.onSyncRequested,
    this.onExportRequested,
    this.onLatexChanged,
    this.onApplyLatex,
    this.onRibbonCommand,
    this.onFileSelected,
    this.onOutlineSelected,
    this.onCitationInsert,
    this.onOpenProject,
    this.onAddComment,
    this.onImportLocalFont,
    this.onCoreStatusTap,
  });

  final VoidCallback? onSaveProject;
  final VoidCallback? onNewDocument;
  final VoidCallback? onSyncRequested;
  final ValueChanged<TeXSyncExportFormat>? onExportRequested;
  final ValueChanged<String>? onLatexChanged;
  final ValueChanged<String>? onApplyLatex;
  final ValueChanged<TeXSyncRibbonCommand>? onRibbonCommand;
  final ValueChanged<TeXSyncFileEntry>? onFileSelected;
  final ValueChanged<TeXSyncOutlineNode>? onOutlineSelected;
  final ValueChanged<TeXSyncCitationEntry>? onCitationInsert;
  final ValueChanged<TeXSyncRecentProject>? onOpenProject;
  final ValueChanged<String>? onAddComment;
  final VoidCallback? onImportLocalFont;
  final VoidCallback? onCoreStatusTap;
}

/// Shell principal de TeXSync v4 (Etapas 1–5):
/// Barra superior (52px) + Cinta Fluent Ribbon contextual (98px fijos) +
/// Panel izquierdo (224px) + Área dual redimensionable + Barra de estado (28px) +
/// Modal de Configuración de 5 secciones + Launcher editorial.
class TeXSyncShellV2 extends StatefulWidget {
  const TeXSyncShellV2({
    super.key,
    required this.themeController,
    this.documentTitle = 'Sin_titulo.tsync',
    this.initialLatexSource = '',
    this.saveState = TeXSyncSaveState.saved,
    this.syncState = TeXSyncSyncState.unavailable,
    this.coreStatus = TeXSyncCoreStatus.uninitialized,
    this.files = const [],
    this.outline = const [],
    this.citations = const [],
    this.comments = const [],
    this.recentProjects = const [],
    this.showLauncherOnStart = false,
    this.visualSurfaceBuilder,
    this.callbacks = const TeXSyncShellCallbacks(),
  });

  final TeXSyncThemeController themeController;
  final String documentTitle;
  final String initialLatexSource;
  final TeXSyncSaveState saveState;
  final TeXSyncSyncState syncState;
  final TeXSyncCoreStatus coreStatus;
  final List<TeXSyncFileEntry> files;
  final List<TeXSyncOutlineNode> outline;
  final List<TeXSyncCitationEntry> citations;
  final List<TeXSyncCommentEntry> comments;
  final List<TeXSyncRecentProject> recentProjects;
  final bool showLauncherOnStart;
  final Widget Function(BuildContext context, TeXSyncSurfaceKind surface)?
      visualSurfaceBuilder;
  final TeXSyncShellCallbacks callbacks;

  @override
  State<TeXSyncShellV2> createState() => _TeXSyncShellV2State();
}

class _TeXSyncShellV2State extends State<TeXSyncShellV2> {
  late String _title;
  late String _latexSource;
  late bool _showLauncher;

  TeXSyncPaneLayout _layout = TeXSyncPaneLayout.split;
  TeXSyncSurfaceKind _leftSurface = TeXSyncSurfaceKind.word;
  TeXSyncSurfaceKind _rightSurface = TeXSyncSurfaceKind.latex;
  bool _focusedPaneIsLeft = true;
  bool _leftSidebarOpen = true;
  bool _commentsOpen = false;
  bool _autoSync = true;
  String _authorName = 'Alexis';

  TeXSyncRibbonState _ribbon = const TeXSyncRibbonState();

  @override
  void initState() {
    super.initState();
    _title = widget.documentTitle;
    _latexSource = widget.initialLatexSource;
    _showLauncher = widget.showLauncherOnStart;
  }

  @override
  void didUpdateWidget(covariant TeXSyncShellV2 oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.documentTitle != widget.documentTitle) {
      _title = widget.documentTitle;
    }
    if (oldWidget.initialLatexSource != widget.initialLatexSource) {
      _latexSource = widget.initialLatexSource;
    }
  }

  TeXSyncSurfaceKind get _activeSurface =>
      _focusedPaneIsLeft ? _leftSurface : _rightSurface;

  void _syncActiveSurfaceToRibbon() {
    _ribbon = _copyRibbon(activeSurface: _activeSurface);
  }

  int get _wordCount {
    final trimmed = _latexSource.trim();
    if (trimmed.isEmpty) return 0;
    return trimmed.split(RegExp(r'\s+')).length;
  }

  String get _surfacePairLabel {
    switch (_layout) {
      case TeXSyncPaneLayout.singleLeft:
        return _leftSurface.label;
      case TeXSyncPaneLayout.singleRight:
        return _rightSurface.label;
      case TeXSyncPaneLayout.split:
        return '${_leftSurface.label} ↔ ${_rightSurface.label}';
    }
  }

  void _openSettings() {
    TeXSyncSettingsDialog.show(
      context,
      themeController: widget.themeController,
      autoSync: _autoSync,
      citeStyle: _ribbon.citeStyle,
      authorName: _authorName,
      onAutoSyncChanged: (v) => setState(() => _autoSync = v),
      onCiteStyleChanged: (style) =>
          setState(() => _ribbon = _copyRibbon(citeStyle: style)),
      onAuthorNameChanged: (name) => _authorName = name,
      onImportLocalFont: widget.callbacks.onImportLocalFont,
    );
  }

  void _handleFileAction(TeXSyncFileAction action) {
    switch (action) {
      case TeXSyncFileAction.openLauncher:
        setState(() => _showLauncher = true);
        break;
      case TeXSyncFileAction.newDocument:
        widget.callbacks.onNewDocument?.call();
        break;
      case TeXSyncFileAction.saveProject:
        widget.callbacks.onSaveProject?.call();
        break;
      case TeXSyncFileAction.templateArticle:
        setState(() {
          _leftSurface = TeXSyncSurfaceKind.word;
          _rightSurface = TeXSyncSurfaceKind.latex;
          _ribbon = _copyRibbon(
            activeSurface: _activeSurface,
            docClass: 'article',
          );
        });
        break;
      case TeXSyncFileAction.templateBeamer:
        setState(() {
          _leftSurface = TeXSyncSurfaceKind.pptx;
          _rightSurface = TeXSyncSurfaceKind.latex;
          _focusedPaneIsLeft = true;
          _ribbon = _copyRibbon(
            activeSurface: TeXSyncSurfaceKind.pptx,
            docClass: 'beamer',
          );
        });
        break;
      case TeXSyncFileAction.openSettings:
        _openSettings();
        break;
    }
  }

  void _handleRibbonCommand(TeXSyncRibbonCommand cmd) {
    setState(() {
      switch (cmd.id) {
        case 'bold':
          _ribbon = _copyRibbon(bold: !_ribbon.bold);
          break;
        case 'italic':
          _ribbon = _copyRibbon(italic: !_ribbon.italic);
          break;
        case 'underline':
          _ribbon = _copyRibbon(underline: !_ribbon.underline);
          break;
        case 'strike':
          _ribbon = _copyRibbon(strike: !_ribbon.strike);
          break;
        case 'font-family':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(fontFamily: cmd.payload as String);
            widget.themeController.setDocFont(cmd.payload as String);
          }
          break;
        case 'font-size':
          if (cmd.payload is int) {
            _ribbon = _copyRibbon(fontSize: cmd.payload as int);
          }
          break;
        case 'font-up':
          _ribbon = _copyRibbon(fontSize: (_ribbon.fontSize + 1).clamp(11, 24));
          break;
        case 'font-down':
          _ribbon = _copyRibbon(fontSize: (_ribbon.fontSize - 1).clamp(11, 24));
          break;
        case 'align':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(align: cmd.payload as String);
          }
          break;
        case 'margin':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(margin: cmd.payload as String);
          }
          break;
        case 'orientation':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(orientation: cmd.payload as String);
          }
          break;
        case 'page-size':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(pageSize: cmd.payload as String);
          }
          break;
        case 'columns':
          if (cmd.payload is int) {
            _ribbon = _copyRibbon(columns: cmd.payload as int);
          }
          break;
        case 'indent-left':
          if (cmd.payload is double) {
            _ribbon = _copyRibbon(indentLeftCm: cmd.payload as double);
          }
          break;
        case 'indent-right':
          if (cmd.payload is double) {
            _ribbon = _copyRibbon(indentRightCm: cmd.payload as double);
          }
          break;
        case 'space-before':
          if (cmd.payload is int) {
            _ribbon = _copyRibbon(spaceBeforePt: cmd.payload as int);
          }
          break;
        case 'space-after':
          if (cmd.payload is int) {
            _ribbon = _copyRibbon(spaceAfterPt: cmd.payload as int);
          }
          break;
        case 'watermark':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(watermark: cmd.payload as String);
          }
          break;
        case 'page-color':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(pageColor: cmd.payload as String);
          }
          break;
        case 'page-border':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(pageBorder: cmd.payload as String);
          }
          break;
        case 'doc-style':
          if (cmd.payload is String) {
            final id = cmd.payload as String;
            _ribbon = _copyRibbon(docStyle: id, columns: id == 'ieee' ? 2 : 1);
          }
          break;
        case 'doc-class':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(docClass: cmd.payload as String);
          }
          break;
        case 'slide-theme':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(slideTheme: cmd.payload as String);
          }
          break;
        case 'slide-ratio':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(slideRatio: cmd.payload as String);
          }
          break;
        case 'slide-transition':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(slideTransition: cmd.payload as String);
          }
          break;
        case 'cite-style':
          if (cmd.payload is String) {
            _ribbon = _copyRibbon(citeStyle: cmd.payload as String);
          }
          break;
        case 'toggle-header':
          _ribbon = _copyRibbon(showHeader: !_ribbon.showHeader);
          break;
        case 'toggle-footer':
          _ribbon = _copyRibbon(showFooter: !_ribbon.showFooter);
          break;
        case 'toggle-ruler':
          _ribbon = _copyRibbon(showRuler: !_ribbon.showRuler);
          break;
        case 'toggle-grid':
          _ribbon = _copyRibbon(showGrid: !_ribbon.showGrid);
          break;
        case 'toggle-nav':
          _leftSidebarOpen = !_leftSidebarOpen;
          _ribbon = _copyRibbon(showNav: _leftSidebarOpen);
          break;
        case 'toggle-comments':
          _commentsOpen = !_commentsOpen;
          _ribbon = _copyRibbon(showComments: _commentsOpen);
          break;
        case 'toggle-track':
          _ribbon = _copyRibbon(trackChanges: !_ribbon.trackChanges);
          break;
        case 'toggle-caption':
          _ribbon = _copyRibbon(showCaption: !_ribbon.showCaption);
          break;
        case 'set-surface':
          if (cmd.payload is TeXSyncSurfaceKind) {
            final kind = cmd.payload as TeXSyncSurfaceKind;
            if (_focusedPaneIsLeft) {
              _leftSurface = kind;
            } else {
              _rightSurface = kind;
            }
            _ribbon = _copyRibbon(
              activeSurface: kind,
              docClass: kind.isPresentation ? 'beamer' : 'article',
            );
          }
          break;
        case 'zoom-out':
          _ribbon = _copyRibbon(zoomPercent: (_ribbon.zoomPercent - 10).clamp(50, 200));
          break;
        case 'zoom-in':
          _ribbon = _copyRibbon(zoomPercent: (_ribbon.zoomPercent + 10).clamp(50, 200));
          break;
        case 'zoom-reset':
          _ribbon = _copyRibbon(zoomPercent: 100);
          break;
      }
    });
    widget.callbacks.onRibbonCommand?.call(cmd);
  }

  void _handleWorkflow(TeXSyncWorkflowPreset preset) {
    setState(() {
      _layout = TeXSyncPaneLayout.split;
      switch (preset) {
        case TeXSyncWorkflowPreset.wordLatex:
          _leftSurface = TeXSyncSurfaceKind.word;
          _rightSurface = TeXSyncSurfaceKind.latex;
          _focusedPaneIsLeft = true;
          _ribbon = _copyRibbon(
            activeSurface: TeXSyncSurfaceKind.word,
            docClass: 'article',
          );
          break;
        case TeXSyncWorkflowPreset.latexPdf:
          _leftSurface = TeXSyncSurfaceKind.latex;
          _rightSurface = TeXSyncSurfaceKind.pdf;
          _focusedPaneIsLeft = false;
          _ribbon = _copyRibbon(
            activeSurface: TeXSyncSurfaceKind.pdf,
            docClass: 'article',
          );
          break;
        case TeXSyncWorkflowPreset.pptxBeamer:
          _leftSurface = TeXSyncSurfaceKind.pptx;
          _rightSurface = TeXSyncSurfaceKind.latex;
          _focusedPaneIsLeft = true;
          _ribbon = _copyRibbon(
            activeSurface: TeXSyncSurfaceKind.pptx,
            docClass: 'beamer',
          );
          break;
      }
    });
  }

  @override
  Widget build(BuildContext context) {
    final shortcuts = <ShortcutActivator, VoidCallback>{
      const SingleActivator(LogicalKeyboardKey.keyS, control: true): () =>
          widget.callbacks.onSaveProject?.call(),
      const SingleActivator(LogicalKeyboardKey.comma, control: true):
          _openSettings,
      const SingleActivator(LogicalKeyboardKey.escape): () {
        if (_showLauncher) {
          setState(() => _showLauncher = false);
        }
      },
    };

    return CallbackShortcuts(
      bindings: shortcuts,
      child: Focus(
        autofocus: true,
        child: Scaffold(
          body: Stack(
            children: [
              Column(
                children: [
                  TeXSyncTopBar(
                    documentTitle: _title,
                    saveState: widget.saveState,
                    syncState: widget.syncState,
                    layout: _layout,
                    leftSidebarOpen: _leftSidebarOpen,
                    commentsOpen: _commentsOpen,
                    commentCount: widget.comments.length,
                    onTitleSubmitted: (value) => setState(() => _title = value),
                    onLayoutChanged: (mode) => setState(() {
                      _layout = mode;
                      if (mode == TeXSyncPaneLayout.singleLeft) {
                        _focusedPaneIsLeft = true;
                      } else if (mode == TeXSyncPaneLayout.singleRight) {
                        _focusedPaneIsLeft = false;
                      }
                      _syncActiveSurfaceToRibbon();
                    }),
                    onToggleLeftSidebar: () => setState(() {
                      _leftSidebarOpen = !_leftSidebarOpen;
                      _ribbon = _copyRibbon(showNav: _leftSidebarOpen);
                    }),
                    onToggleComments: () => setState(() {
                      _commentsOpen = !_commentsOpen;
                      _ribbon = _copyRibbon(showComments: _commentsOpen);
                    }),
                    onSyncPressed: () => widget.callbacks.onSyncRequested?.call(),
                    onOpenLauncher: () => setState(() => _showLauncher = true),
                    onOpenSettings: _openSettings,
                    onFileAction: _handleFileAction,
                    onExportSelected: (fmt) =>
                        widget.callbacks.onExportRequested?.call(fmt),
                  ),
                  TeXSyncFluentRibbon(
                    ribbonState: _ribbon,
                    onCommand: _handleRibbonCommand,
                  ),
                  Expanded(
                    child: Row(
                      children: [
                        if (_leftSidebarOpen)
                          TeXSyncLeftSidebar(
                            files: widget.files,
                            outline: widget.outline,
                            citations: widget.citations,
                            onFileSelected: (f) =>
                                widget.callbacks.onFileSelected?.call(f),
                            onOutlineSelected: (n) =>
                                widget.callbacks.onOutlineSelected?.call(n),
                            onCitationInsert: (c) =>
                                widget.callbacks.onCitationInsert?.call(c),
                            onWorkflowSelected: _handleWorkflow,
                          ),
                        Expanded(
                          child: TeXSyncDualWorkspace(
                            layout: _layout,
                            leftSurface: _leftSurface,
                            rightSurface: _rightSurface,
                            focusedPaneIsLeft: _focusedPaneIsLeft,
                            ribbonState: _ribbon,
                            latexSource: _latexSource,
                            commentsOpen: _commentsOpen,
                            comments: widget.comments,
                            visualSurfaceBuilder: widget.visualSurfaceBuilder,
                            onFocusPaneChanged: (isLeft) => setState(() {
                              _focusedPaneIsLeft = isLeft;
                              _syncActiveSurfaceToRibbon();
                            }),
                            onLeftSurfaceChanged: (kind) => setState(() {
                              _leftSurface = kind;
                              _focusedPaneIsLeft = true;
                              _ribbon = _copyRibbon(
                                activeSurface: kind,
                                docClass:
                                    kind.isPresentation ? 'beamer' : 'article',
                              );
                            }),
                            onRightSurfaceChanged: (kind) => setState(() {
                              _rightSurface = kind;
                              _focusedPaneIsLeft = false;
                              _ribbon = _copyRibbon(
                                activeSurface: kind,
                                docClass:
                                    kind.isPresentation ? 'beamer' : 'article',
                              );
                            }),
                            onSwapPanes: () => setState(() {
                              final tmp = _leftSurface;
                              _leftSurface = _rightSurface;
                              _rightSurface = tmp;
                              _syncActiveSurfaceToRibbon();
                            }),
                            onLatexChanged: (text) {
                              setState(() => _latexSource = text);
                              widget.callbacks.onLatexChanged?.call(text);
                            },
                            onApplyLatex: (text) =>
                                widget.callbacks.onApplyLatex?.call(text),
                            onCloseComments: () => setState(() {
                              _commentsOpen = false;
                              _ribbon = _copyRibbon(showComments: false);
                            }),
                            onAddComment: (text) =>
                                widget.callbacks.onAddComment?.call(text),
                          ),
                        ),
                      ],
                    ),
                  ),
                  TeXSyncStatusBar(
                    surfacePairLabel: _surfacePairLabel,
                    documentClassLabel: '\\documentclass{${_ribbon.docClass}}',
                    paperSummaryLabel: _activeSurface.isPresentation
                        ? _ribbon.slideRatio
                        : '${_ribbon.pageSize} · ${_ribbon.orientation == 'landscape' ? 'Horizontal' : 'Vertical'}',
                    wordCount: _wordCount,
                    coreStatus: widget.coreStatus,
                    zoomPercent: _ribbon.zoomPercent,
                    onZoomOut: () => _handleRibbonCommand(
                        const TeXSyncRibbonCommand('zoom-out')),
                    onZoomReset: () => _handleRibbonCommand(
                        const TeXSyncRibbonCommand('zoom-reset')),
                    onZoomIn: () => _handleRibbonCommand(
                        const TeXSyncRibbonCommand('zoom-in')),
                    onCoreStatusTap: widget.callbacks.onCoreStatusTap,
                  ),
                ],
              ),
              if (_showLauncher)
                Positioned.fill(
                  child: TeXSyncEditorialLauncher(
                    projects: widget.recentProjects,
                    onOpenProject: (proj) {
                      setState(() {
                        _title = proj.fileName;
                        _showLauncher = false;
                      });
                      widget.callbacks.onOpenProject?.call(proj);
                    },
                    onCreateProject: () {
                      setState(() => _showLauncher = false);
                      widget.callbacks.onNewDocument?.call();
                    },
                    onOpenSettings: _openSettings,
                    onReturnToEditor: () =>
                        setState(() => _showLauncher = false),
                  ),
                ),
            ],
          ),
        ),
      ),
    );
  }

  TeXSyncRibbonState _copyRibbon({
    TeXSyncSurfaceKind? activeSurface,
    String? fontFamily,
    int? fontSize,
    bool? bold,
    bool? italic,
    bool? underline,
    bool? strike,
    String? align,
    String? docStyle,
    String? docClass,
    String? margin,
    String? orientation,
    String? pageSize,
    int? columns,
    double? indentLeftCm,
    double? indentRightCm,
    int? spaceBeforePt,
    int? spaceAfterPt,
    String? watermark,
    String? pageColor,
    String? pageBorder,
    String? citeStyle,
    bool? showHeader,
    bool? showFooter,
    bool? showRuler,
    bool? showGrid,
    bool? showNav,
    bool? showComments,
    bool? trackChanges,
    bool? showCaption,
    String? slideTheme,
    String? slideRatio,
    String? slideTransition,
    int? zoomPercent,
  }) {
    return TeXSyncRibbonState(
      activeSurface: activeSurface ?? _ribbon.activeSurface,
      fontFamily: fontFamily ?? _ribbon.fontFamily,
      fontSize: fontSize ?? _ribbon.fontSize,
      bold: bold ?? _ribbon.bold,
      italic: italic ?? _ribbon.italic,
      underline: underline ?? _ribbon.underline,
      strike: strike ?? _ribbon.strike,
      align: align ?? _ribbon.align,
      docStyle: docStyle ?? _ribbon.docStyle,
      docClass: docClass ?? _ribbon.docClass,
      margin: margin ?? _ribbon.margin,
      orientation: orientation ?? _ribbon.orientation,
      pageSize: pageSize ?? _ribbon.pageSize,
      columns: columns ?? _ribbon.columns,
      indentLeftCm: indentLeftCm ?? _ribbon.indentLeftCm,
      indentRightCm: indentRightCm ?? _ribbon.indentRightCm,
      spaceBeforePt: spaceBeforePt ?? _ribbon.spaceBeforePt,
      spaceAfterPt: spaceAfterPt ?? _ribbon.spaceAfterPt,
      watermark: watermark ?? _ribbon.watermark,
      pageColor: pageColor ?? _ribbon.pageColor,
      pageBorder: pageBorder ?? _ribbon.pageBorder,
      citeStyle: citeStyle ?? _ribbon.citeStyle,
      showHeader: showHeader ?? _ribbon.showHeader,
      showFooter: showFooter ?? _ribbon.showFooter,
      showRuler: showRuler ?? _ribbon.showRuler,
      showGrid: showGrid ?? _ribbon.showGrid,
      showNav: showNav ?? _ribbon.showNav,
      showComments: showComments ?? _ribbon.showComments,
      trackChanges: trackChanges ?? _ribbon.trackChanges,
      showCaption: showCaption ?? _ribbon.showCaption,
      slideTheme: slideTheme ?? _ribbon.slideTheme,
      slideRatio: slideRatio ?? _ribbon.slideRatio,
      slideTransition: slideTransition ?? _ribbon.slideTransition,
      zoomPercent: zoomPercent ?? _ribbon.zoomPercent,
    );
  }
}
