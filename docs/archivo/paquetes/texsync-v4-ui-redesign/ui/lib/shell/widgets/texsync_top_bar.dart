import 'package:flutter/material.dart';
import '../../theme/texsync_theme.dart';

/// Distribución de paneles del área de trabajo (Etapa 2).
enum TeXSyncPaneLayout {
  singleLeft('1 Panel'),
  split('Dividida'),
  singleRight('Vista final');

  const TeXSyncPaneLayout(this.label);
  final String label;
}

/// Estado real de guardado local (sin simulaciones).
enum TeXSyncSaveState {
  saved('Guardado local'),
  saving('Guardando…'),
  unsaved('Sin guardar'),
  error('Error al guardar');

  const TeXSyncSaveState(this.label);
  final String label;
}

/// Estado real de sincronización bidireccional IR / SyncTeX.
enum TeXSyncSyncState {
  synced('SyncTeX · Al día'),
  syncing('Sincronizando…'),
  outOfSync('Desincronizado'),
  unavailable('SyncTeX no disponible');

  const TeXSyncSyncState(this.label);
  final String label;
}

/// Acciones del menú principal TS (Archivo).
enum TeXSyncFileAction {
  openLauncher,
  newDocument,
  saveProject,
  templateArticle,
  templateBeamer,
  openSettings,
}

/// Formatos de exportación soportados por el motor Rust.
enum TeXSyncExportFormat {
  docx('Word (.docx)', 'OOXML'),
  pptx('PowerPoint (.pptx)', '16:9'),
  pdf('PDF (.pdf)', 'TinyTeX'),
  latexZip('Proyecto LaTeX (.zip)', '.tex');

  const TeXSyncExportFormat(this.label, this.badge);
  final String label;
  final String badge;
}

/// Barra superior compacta de 52px fiel al prototipo v4 (Fluent + Editorial).
/// Se conecta mediante props y callbacks a TeXSyncController sin acoplar lógica de negocio.
class TeXSyncTopBar extends StatefulWidget implements PreferredSizeWidget {
  const TeXSyncTopBar({
    super.key,
    required this.documentTitle,
    required this.saveState,
    required this.syncState,
    required this.layout,
    required this.leftSidebarOpen,
    required this.commentsOpen,
    required this.commentCount,
    required this.onTitleSubmitted,
    required this.onLayoutChanged,
    required this.onToggleLeftSidebar,
    required this.onToggleComments,
    required this.onSyncPressed,
    required this.onOpenLauncher,
    required this.onOpenSettings,
    required this.onFileAction,
    required this.onExportSelected,
  });

  final String documentTitle;
  final TeXSyncSaveState saveState;
  final TeXSyncSyncState syncState;
  final TeXSyncPaneLayout layout;
  final bool leftSidebarOpen;
  final bool commentsOpen;
  final int commentCount;

  final ValueChanged<String> onTitleSubmitted;
  final ValueChanged<TeXSyncPaneLayout> onLayoutChanged;
  final VoidCallback onToggleLeftSidebar;
  final VoidCallback onToggleComments;
  final VoidCallback onSyncPressed;
  final VoidCallback onOpenLauncher;
  final VoidCallback onOpenSettings;
  final ValueChanged<TeXSyncFileAction> onFileAction;
  final ValueChanged<TeXSyncExportFormat> onExportSelected;

  @override
  Size get preferredSize => const Size.fromHeight(52.0);

  @override
  State<TeXSyncTopBar> createState() => _TeXSyncTopBarState();
}

class _TeXSyncTopBarState extends State<TeXSyncTopBar> {
  late final TextEditingController _titleController;
  bool _titleHovered = false;
  bool _titleFocused = false;

  @override
  void initState() {
    super.initState();
    _titleController = TextEditingController(text: widget.documentTitle);
  }

  @override
  void didUpdateWidget(covariant TeXSyncTopBar oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.documentTitle != widget.documentTitle && !_titleFocused) {
      _titleController.text = widget.documentTitle;
    }
  }

  @override
  void dispose() {
    _titleController.dispose();
    super.dispose();
  }

  Color _saveDotColor(TeXSyncThemeTokens tokens) {
    switch (widget.saveState) {
      case TeXSyncSaveState.saved:
        return const Color(0xFF10B981);
      case TeXSyncSaveState.saving:
        return tokens.accentPrimary;
      case TeXSyncSaveState.unsaved:
        return const Color(0xFFF59E0B);
      case TeXSyncSaveState.error:
        return const Color(0xFFEF4444);
    }
  }

  Color _syncAccentColor(TeXSyncThemeTokens tokens) {
    switch (widget.syncState) {
      case TeXSyncSyncState.synced:
        return const Color(0xFF10B981);
      case TeXSyncSyncState.syncing:
        return tokens.accentPrimary;
      case TeXSyncSyncState.outOfSync:
        return const Color(0xFFF59E0B);
      case TeXSyncSyncState.unavailable:
        return tokens.textMuted;
    }
  }

  @override
  Widget build(BuildContext context) {
    final tokens = context.tsTokens;

    return Container(
      height: tokens.topBarHeight,
      decoration: BoxDecoration(
        color: tokens.bgChrome,
        border: Border(
          bottom: BorderSide(color: tokens.borderHairline, width: 1),
        ),
      ),
      padding: const EdgeInsets.symmetric(horizontal: 12),
      child: LayoutBuilder(
        builder: (context, constraints) {
          final bool compact = constraints.maxWidth < 1040;
          final bool veryCompact = constraints.maxWidth < 820;

          return Row(
            children: [
              // --- BLOQUE IZQUIERDO ---
              _BrandMenuButton(
                tokens: tokens,
                onSelected: widget.onFileAction,
              ),
              const SizedBox(width: 6),
              _ChromeActionButton(
                tokens: tokens,
                icon: Icons.home_outlined,
                label: compact ? null : 'Inicio',
                tooltip: 'Pantalla de inicio editorial',
                onTap: widget.onOpenLauncher,
              ),
              const SizedBox(width: 4),
              _ChromeActionButton(
                tokens: tokens,
                icon: Icons.view_sidebar_outlined,
                tooltip: 'Mostrar u ocultar panel izquierdo',
                active: widget.leftSidebarOpen,
                onTap: widget.onToggleLeftSidebar,
              ),
              const SizedBox(width: 6),
              _buildTitleField(tokens, width: veryCompact ? 120 : 185),
              if (!compact) ...[
                const SizedBox(width: 6),
                _SaveStatusPill(
                  tokens: tokens,
                  label: widget.saveState.label,
                  dotColor: _saveDotColor(tokens),
                ),
              ],

              const Spacer(),

              // --- BLOQUE CENTRAL: SELECTOR DE PANELES ---
              _PaneModeSegmentedPill(
                tokens: tokens,
                current: widget.layout,
                onChanged: widget.onLayoutChanged,
              ),

              const Spacer(),

              // --- BLOQUE DERECHO ---
              _SyncStatusButton(
                tokens: tokens,
                label: compact ? 'SyncTeX' : widget.syncState.label,
                color: _syncAccentColor(tokens),
                isSyncing: widget.syncState == TeXSyncSyncState.syncing,
                onTap: widget.onSyncPressed,
              ),
              const SizedBox(width: 6),
              _ChromeActionButton(
                tokens: tokens,
                icon: Icons.chat_bubble_outline_rounded,
                label: '${widget.commentCount}',
                tooltip: 'Comentarios',
                bordered: true,
                active: widget.commentsOpen,
                onTap: widget.onToggleComments,
              ),
              const SizedBox(width: 6),
              _ChromeActionButton(
                tokens: tokens,
                icon: Icons.settings_outlined,
                label: compact ? null : 'Configuración',
                tooltip: 'Configuración (Ctrl+,)',
                bordered: true,
                onTap: widget.onOpenSettings,
              ),
              const SizedBox(width: 6),
              _ExportMenuButton(
                tokens: tokens,
                compact: veryCompact,
                onSelected: widget.onExportSelected,
              ),
            ],
          );
        },
      ),
    );
  }

  Widget _buildTitleField(TeXSyncThemeTokens tokens, {required double width}) {
    final borderColor = _titleFocused
        ? tokens.accentPrimary
        : _titleHovered
            ? tokens.borderHairline
            : Colors.transparent;

    return MouseRegion(
      onEnter: (_) => setState(() => _titleHovered = true),
      onExit: (_) => setState(() => _titleHovered = false),
      child: Focus(
        onFocusChange: (focused) {
          setState(() => _titleFocused = focused);
          if (!focused && _titleController.text.trim().isNotEmpty) {
            widget.onTitleSubmitted(_titleController.text.trim());
          }
        },
        child: Container(
          width: width,
          height: 30,
          alignment: Alignment.centerLeft,
          decoration: BoxDecoration(
            color: (_titleHovered || _titleFocused)
                ? tokens.bgSurface
                : Colors.transparent,
            borderRadius: BorderRadius.circular(6),
            border: Border.all(color: borderColor, width: 1),
          ),
          padding: const EdgeInsets.symmetric(horizontal: 8),
          child: TextField(
            controller: _titleController,
            style: TextStyle(
              fontFamily: tokens.uiFontFamily,
              fontSize: 13,
              fontWeight: FontWeight.w600,
              color: tokens.textPrimary,
            ),
            decoration: const InputDecoration(
              isDense: true,
              border: InputBorder.none,
              contentPadding: EdgeInsets.zero,
            ),
            maxLines: 1,
            onSubmitted: (value) {
              if (value.trim().isNotEmpty) {
                widget.onTitleSubmitted(value.trim());
              }
            },
          ),
        ),
      ),
    );
  }
}

class _BrandMenuButton extends StatelessWidget {
  const _BrandMenuButton({
    required this.tokens,
    required this.onSelected,
  });

  final TeXSyncThemeTokens tokens;
  final ValueChanged<TeXSyncFileAction> onSelected;

  @override
  Widget build(BuildContext context) {
    return PopupMenuButton<TeXSyncFileAction>(
      tooltip: 'Menú TeXSync',
      offset: const Offset(0, 36),
      color: tokens.bgSurface,
      surfaceTintColor: Colors.transparent,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(8),
        side: BorderSide(color: tokens.borderHairline),
      ),
      onSelected: onSelected,
      itemBuilder: (context) => [
        _menuItem(TeXSyncFileAction.openLauncher, 'Inicio / Launcher editorial', 'Esc'),
        _menuItem(TeXSyncFileAction.newDocument, 'Nuevo documento', 'Ctrl+N'),
        _menuItem(TeXSyncFileAction.saveProject, 'Guardar proyecto (.tsync)', 'Ctrl+S'),
        const PopupMenuDivider(height: 8),
        _menuItem(TeXSyncFileAction.templateArticle, 'Plantilla: Artículo (Word/LaTeX)', 'article'),
        _menuItem(TeXSyncFileAction.templateBeamer, 'Plantilla: Presentación (16:9)', 'beamer'),
        const PopupMenuDivider(height: 8),
        _menuItem(TeXSyncFileAction.openSettings, 'Configuración', 'Ctrl+,'),
      ],
      child: Container(
        width: 28,
        height: 28,
        decoration: BoxDecoration(
          color: tokens.accentPrimary,
          borderRadius: BorderRadius.circular(7),
        ),
        alignment: Alignment.center,
        child: Text(
          'TS',
          style: TextStyle(
            fontFamily: tokens.uiFontFamily,
            fontSize: 11,
            fontWeight: FontWeight.w700,
            letterSpacing: -0.4,
            color: tokens.accentInk,
          ),
        ),
      ),
    );
  }

  PopupMenuItem<TeXSyncFileAction> _menuItem(
    TeXSyncFileAction value,
    String title,
    String shortcut,
  ) {
    return PopupMenuItem<TeXSyncFileAction>(
      value: value,
      height: 34,
      child: Row(
        mainAxisAlignment: MainAxisAlignment.spaceBetween,
        children: [
          Text(
            title,
            style: TextStyle(
              fontFamily: tokens.uiFontFamily,
              fontSize: 12.5,
              color: tokens.textPrimary,
            ),
          ),
          const SizedBox(width: 16),
          Text(
            shortcut,
            style: TextStyle(
              fontFamily: tokens.codeFontFamily,
              fontSize: 11,
              color: tokens.textMuted,
            ),
          ),
        ],
      ),
    );
  }
}

class _ChromeActionButton extends StatefulWidget {
  const _ChromeActionButton({
    required this.tokens,
    required this.icon,
    required this.tooltip,
    required this.onTap,
    this.label,
    this.bordered = false,
    this.active = false,
  });

  final TeXSyncThemeTokens tokens;
  final IconData icon;
  final String tooltip;
  final VoidCallback onTap;
  final String? label;
  final bool bordered;
  final bool active;

  @override
  State<_ChromeActionButton> createState() => _ChromeActionButtonState();
}

class _ChromeActionButtonState extends State<_ChromeActionButton> {
  bool _hovered = false;

  @override
  Widget build(BuildContext context) {
    final t = widget.tokens;
    final bg = widget.active
        ? t.accentSoft
        : _hovered
            ? t.bgSubtle
            : widget.bordered
                ? t.bgSurface
                : Colors.transparent;
    final borderColor = widget.active
        ? t.accentPrimary
        : widget.bordered
            ? t.borderHairline
            : Colors.transparent;
    final fg = widget.active ? t.accentPrimary : t.textPrimary;

    return Tooltip(
      message: widget.tooltip,
      child: MouseRegion(
        cursor: SystemMouseCursors.click,
        onEnter: (_) => setState(() => _hovered = true),
        onExit: (_) => setState(() => _hovered = false),
        child: GestureDetector(
          onTap: widget.onTap,
          child: Container(
            height: 30,
            padding: EdgeInsets.symmetric(horizontal: widget.label == null ? 7 : 9),
            decoration: BoxDecoration(
              color: bg,
              borderRadius: BorderRadius.circular(6),
              border: Border.all(color: borderColor, width: 1),
            ),
            child: Row(
              mainAxisSize: MainAxisSize.min,
              children: [
                Icon(widget.icon, size: 15, color: fg),
                if (widget.label != null) ...[
                  const SizedBox(width: 6),
                  Text(
                    widget.label!,
                    style: TextStyle(
                      fontFamily: t.uiFontFamily,
                      fontSize: 12.5,
                      fontWeight: FontWeight.w500,
                      color: fg,
                    ),
                  ),
                ],
              ],
            ),
          ),
        ),
      ),
    );
  }
}

class _SaveStatusPill extends StatelessWidget {
  const _SaveStatusPill({
    required this.tokens,
    required this.label,
    required this.dotColor,
  });

  final TeXSyncThemeTokens tokens;
  final String label;
  final Color dotColor;

  @override
  Widget build(BuildContext context) {
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
      decoration: BoxDecoration(
        color: tokens.bgSubtle,
        borderRadius: BorderRadius.circular(999),
      ),
      child: Row(
        mainAxisSize: MainAxisSize.min,
        children: [
          Container(
            width: 7,
            height: 7,
            decoration: BoxDecoration(
              color: dotColor,
              shape: BoxShape.circle,
            ),
          ),
          const SizedBox(width: 5),
          Text(
            label,
            style: TextStyle(
              fontFamily: tokens.uiFontFamily,
              fontSize: 11.5,
              color: tokens.textSecondary,
            ),
          ),
        ],
      ),
    );
  }
}

class _PaneModeSegmentedPill extends StatelessWidget {
  const _PaneModeSegmentedPill({
    required this.tokens,
    required this.current,
    required this.onChanged,
  });

  final TeXSyncThemeTokens tokens;
  final TeXSyncPaneLayout current;
  final ValueChanged<TeXSyncPaneLayout> onChanged;

  @override
  Widget build(BuildContext context) {
    return Container(
      padding: const EdgeInsets.all(2),
      decoration: BoxDecoration(
        color: tokens.bgSubtle,
        borderRadius: BorderRadius.circular(8),
        border: Border.all(color: tokens.borderHairline, width: 1),
      ),
      child: Row(
        mainAxisSize: MainAxisSize.min,
        children: TeXSyncPaneLayout.values.map((mode) {
          final active = mode == current;
          return MouseRegion(
            cursor: SystemMouseCursors.click,
            child: GestureDetector(
              onTap: () => onChanged(mode),
              child: Container(
                height: 26,
                padding: const EdgeInsets.symmetric(horizontal: 11),
                alignment: Alignment.center,
                decoration: BoxDecoration(
                  color: active ? tokens.bgSurface : Colors.transparent,
                  borderRadius: BorderRadius.circular(6),
                  boxShadow: active
                      ? const [
                          BoxShadow(
                            color: Color(0x14000000),
                            blurRadius: 2,
                            offset: Offset(0, 1),
                          ),
                        ]
                      : null,
                ),
                child: Text(
                  mode.label,
                  style: TextStyle(
                    fontFamily: tokens.uiFontFamily,
                    fontSize: 12,
                    fontWeight: active ? FontWeight.w600 : FontWeight.w500,
                    color: active ? tokens.textPrimary : tokens.textSecondary,
                  ),
                ),
              ),
            ),
          );
        }).toList(),
      ),
    );
  }
}

class _SyncStatusButton extends StatefulWidget {
  const _SyncStatusButton({
    required this.tokens,
    required this.label,
    required this.color,
    required this.isSyncing,
    required this.onTap,
  });

  final TeXSyncThemeTokens tokens;
  final String label;
  final Color color;
  final bool isSyncing;
  final VoidCallback onTap;

  @override
  State<_SyncStatusButton> createState() => _SyncStatusButtonState();
}

class _SyncStatusButtonState extends State<_SyncStatusButton> {
  bool _hovered = false;

  @override
  Widget build(BuildContext context) {
    final t = widget.tokens;
    return Tooltip(
      message: 'Sincronización bidireccional IR / SyncTeX',
      child: MouseRegion(
        cursor: SystemMouseCursors.click,
        onEnter: (_) => setState(() => _hovered = true),
        onExit: (_) => setState(() => _hovered = false),
        child: GestureDetector(
          onTap: widget.onTap,
          child: Container(
            height: 30,
            padding: const EdgeInsets.symmetric(horizontal: 10),
            decoration: BoxDecoration(
              color: _hovered ? t.bgSubtle : t.bgSurface,
              borderRadius: BorderRadius.circular(6),
              border: Border.all(
                color: widget.color.withAlpha(115),
                width: 1,
              ),
            ),
            child: Row(
              mainAxisSize: MainAxisSize.min,
              children: [
                if (widget.isSyncing)
                  SizedBox(
                    width: 12,
                    height: 12,
                    child: CircularProgressIndicator(
                      strokeWidth: 1.8,
                      color: widget.color,
                    ),
                  )
                else
                  Icon(Icons.sync_rounded, size: 14, color: widget.color),
                const SizedBox(width: 6),
                Text(
                  widget.label,
                  style: TextStyle(
                    fontFamily: t.uiFontFamily,
                    fontSize: 12,
                    fontWeight: FontWeight.w500,
                    color: t.textPrimary,
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

class _ExportMenuButton extends StatelessWidget {
  const _ExportMenuButton({
    required this.tokens,
    required this.compact,
    required this.onSelected,
  });

  final TeXSyncThemeTokens tokens;
  final bool compact;
  final ValueChanged<TeXSyncExportFormat> onSelected;

  @override
  Widget build(BuildContext context) {
    return PopupMenuButton<TeXSyncExportFormat>(
      tooltip: 'Exportar documento',
      offset: const Offset(0, 36),
      color: tokens.bgSurface,
      surfaceTintColor: Colors.transparent,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(8),
        side: BorderSide(color: tokens.borderHairline),
      ),
      onSelected: onSelected,
      itemBuilder: (context) => TeXSyncExportFormat.values.map((fmt) {
        return PopupMenuItem<TeXSyncExportFormat>(
          value: fmt,
          height: 34,
          child: Row(
            mainAxisAlignment: MainAxisAlignment.spaceBetween,
            children: [
              Text(
                fmt.label,
                style: TextStyle(
                  fontFamily: tokens.uiFontFamily,
                  fontSize: 12.5,
                  color: tokens.textPrimary,
                ),
              ),
              const SizedBox(width: 18),
              Text(
                fmt.badge,
                style: TextStyle(
                  fontFamily: tokens.codeFontFamily,
                  fontSize: 11,
                  color: tokens.textMuted,
                ),
              ),
            ],
          ),
        );
      }).toList(),
      child: Container(
        height: 30,
        padding: EdgeInsets.symmetric(horizontal: compact ? 9 : 12),
        decoration: BoxDecoration(
          color: tokens.accentPrimary,
          borderRadius: BorderRadius.circular(6),
        ),
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(
              'Exportar',
              style: TextStyle(
                fontFamily: tokens.uiFontFamily,
                fontSize: 12.5,
                fontWeight: FontWeight.w600,
                color: tokens.accentInk,
              ),
            ),
            const SizedBox(width: 4),
            Icon(
              Icons.keyboard_arrow_down_rounded,
              size: 16,
              color: tokens.accentInk,
            ),
          ],
        ),
      ),
    );
  }
}
