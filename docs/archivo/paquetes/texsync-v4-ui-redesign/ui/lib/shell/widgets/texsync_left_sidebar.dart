import 'package:flutter/material.dart';
import '../../theme/texsync_theme.dart';

/// Pestañas del panel lateral izquierdo (Etapa 3).
enum TeXSyncSidebarTab {
  files('Archivos'),
  outline('Esquema'),
  citations('Citas'),
  flows('Flujos');

  const TeXSyncSidebarTab(this.label);
  final String label;
}

/// Flujos rápidos de superficies combinadas.
enum TeXSyncWorkflowPreset {
  wordLatex('Word ↔ LaTeX', 'Edición visual + código fuente'),
  latexPdf('LaTeX ↔ PDF', 'Compilación técnica con SyncTeX'),
  pptxBeamer('PowerPoint ↔ Beamer', 'Presentación 16:9 sincronizada');

  const TeXSyncWorkflowPreset(this.title, this.subtitle);
  final String title;
  final String subtitle;
}

/// Entrada real del árbol de archivos del proyecto.
@immutable
class TeXSyncFileEntry {
  const TeXSyncFileEntry({
    required this.path,
    required this.name,
    this.badge,
    this.isDirectory = false,
    this.isActive = false,
  });

  final String path;
  final String name;
  final String? badge;
  final bool isDirectory;
  final bool isActive;
}

/// Nodo real del esquema documental (generado desde texsync-ir).
@immutable
class TeXSyncOutlineNode {
  const TeXSyncOutlineNode({
    required this.id,
    required this.label,
    this.level = 1,
    this.isActive = false,
  });

  final String id;
  final String label;
  final int level;
  final bool isActive;
}

/// Referencia bibliográfica real (generada desde texsync-bib).
@immutable
class TeXSyncCitationEntry {
  const TeXSyncCitationEntry({
    required this.key,
    required this.label,
  });

  final String key;
  final String label;
}

/// Panel izquierdo de 224px con 4 pestañas (Archivos | Esquema | Citas | Flujos)
/// y acordeón inferior colapsable de "Esquema rápido".
class TeXSyncLeftSidebar extends StatefulWidget {
  const TeXSyncLeftSidebar({
    super.key,
    required this.files,
    required this.outline,
    required this.citations,
    required this.onFileSelected,
    required this.onOutlineSelected,
    required this.onCitationInsert,
    required this.onWorkflowSelected,
    this.initialTab = TeXSyncSidebarTab.files,
    this.width,
  });

  final List<TeXSyncFileEntry> files;
  final List<TeXSyncOutlineNode> outline;
  final List<TeXSyncCitationEntry> citations;

  final ValueChanged<TeXSyncFileEntry> onFileSelected;
  final ValueChanged<TeXSyncOutlineNode> onOutlineSelected;
  final ValueChanged<TeXSyncCitationEntry> onCitationInsert;
  final ValueChanged<TeXSyncWorkflowPreset> onWorkflowSelected;

  final TeXSyncSidebarTab initialTab;
  final double? width;

  @override
  State<TeXSyncLeftSidebar> createState() => _TeXSyncLeftSidebarState();
}

class _TeXSyncLeftSidebarState extends State<TeXSyncLeftSidebar> {
  late TeXSyncSidebarTab _activeTab;
  bool _quickOutlineOpen = true;

  @override
  void initState() {
    super.initState();
    _activeTab = widget.initialTab;
  }

  @override
  Widget build(BuildContext context) {
    final tokens = context.tsTokens;
    final sidebarWidth = widget.width ?? tokens.leftSidebarWidth;

    return Container(
      width: sidebarWidth,
      decoration: BoxDecoration(
        color: tokens.bgSurface,
        border: Border(
          right: BorderSide(color: tokens.borderHairline, width: 1),
        ),
      ),
      child: Column(
        children: [
          // --- PESTAÑAS SUPERIORES (4 COLUMNAS) ---
          Container(
            padding: const EdgeInsets.all(4),
            decoration: BoxDecoration(
              border: Border(
                bottom: BorderSide(color: tokens.borderHairline, width: 1),
              ),
            ),
            child: Row(
              children: TeXSyncSidebarTab.values.map((tab) {
                final active = tab == _activeTab;
                return Expanded(
                  child: MouseRegion(
                    cursor: SystemMouseCursors.click,
                    child: GestureDetector(
                      onTap: () => setState(() => _activeTab = tab),
                      child: Container(
                        height: 26,
                        alignment: Alignment.center,
                        decoration: BoxDecoration(
                          color: active ? tokens.bgSubtle : Colors.transparent,
                          borderRadius: BorderRadius.circular(5),
                        ),
                        child: Text(
                          tab.label,
                          overflow: TextOverflow.ellipsis,
                          style: TextStyle(
                            fontFamily: tokens.uiFontFamily,
                            fontSize: 11,
                            fontWeight: active ? FontWeight.w600 : FontWeight.w500,
                            color: active ? tokens.textPrimary : tokens.textSecondary,
                          ),
                        ),
                      ),
                    ),
                  ),
                );
              }).toList(),
            ),
          ),

          // --- CONTENIDO DE LA PESTAÑA ACTIVA ---
          Expanded(
            child: _buildTabBody(tokens),
          ),

          // --- ACORDEÓN INFERIOR: ESQUEMA RÁPIDO (oculto si ya está en la pestaña Esquema) ---
          if (_activeTab != TeXSyncSidebarTab.outline)
            _buildQuickOutlineAccordion(tokens),
        ],
      ),
    );
  }

  Widget _buildTabBody(TeXSyncThemeTokens tokens) {
    switch (_activeTab) {
      case TeXSyncSidebarTab.files:
        if (widget.files.isEmpty) {
          return _EmptySidebarHint(
            tokens: tokens,
            message: 'Sin archivos abiertos.\nAbre un proyecto .tsync o carpeta.',
          );
        }
        return ListView.builder(
          padding: const EdgeInsets.all(8),
          itemCount: widget.files.length,
          itemBuilder: (context, index) {
            final entry = widget.files[index];
            return _SidebarRow(
              tokens: tokens,
              leadingIcon: entry.isDirectory
                  ? Icons.folder_outlined
                  : Icons.description_outlined,
              label: entry.name,
              trailing: entry.badge,
              active: entry.isActive,
              onTap: () => widget.onFileSelected(entry),
            );
          },
        );

      case TeXSyncSidebarTab.outline:
        if (widget.outline.isEmpty) {
          return _EmptySidebarHint(
            tokens: tokens,
            message: 'El esquema aparecerá al detectar secciones en el IR.',
          );
        }
        return ListView.builder(
          padding: const EdgeInsets.all(8),
          itemCount: widget.outline.length,
          itemBuilder: (context, index) {
            final node = widget.outline[index];
            final indent = ((node.level - 1).clamp(0, 3)) * 10.0;
            return Padding(
              padding: EdgeInsets.only(left: indent),
              child: _SidebarRow(
                tokens: tokens,
                label: node.label,
                active: node.isActive,
                onTap: () => widget.onOutlineSelected(node),
              ),
            );
          },
        );

      case TeXSyncSidebarTab.citations:
        if (widget.citations.isEmpty) {
          return _EmptySidebarHint(
            tokens: tokens,
            message: 'Sin entradas bibliográficas.\nAgrega o vincula un archivo .bib.',
          );
        }
        return ListView.builder(
          padding: const EdgeInsets.all(8),
          itemCount: widget.citations.length,
          itemBuilder: (context, index) {
            final cite = widget.citations[index];
            return _SidebarRow(
              tokens: tokens,
              leadingIcon: Icons.format_quote_rounded,
              label: '[${cite.key}] ${cite.label}',
              onTap: () => widget.onCitationInsert(cite),
            );
          },
        );

      case TeXSyncSidebarTab.flows:
        return ListView(
          padding: const EdgeInsets.all(8),
          children: TeXSyncWorkflowPreset.values.map((preset) {
            return _WorkflowCard(
              tokens: tokens,
              title: preset.title,
              subtitle: preset.subtitle,
              onTap: () => widget.onWorkflowSelected(preset),
            );
          }).toList(),
        );
    }
  }

  Widget _buildQuickOutlineAccordion(TeXSyncThemeTokens tokens) {
    final visibleNodes = widget.outline.take(6).toList();

    return Container(
      decoration: BoxDecoration(
        color: tokens.bgBar,
        border: Border(
          top: BorderSide(color: tokens.borderHairline, width: 1),
        ),
      ),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          MouseRegion(
            cursor: SystemMouseCursors.click,
            child: GestureDetector(
              onTap: () => setState(() => _quickOutlineOpen = !_quickOutlineOpen),
              child: Padding(
                padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 7),
                child: Row(
                  mainAxisAlignment: MainAxisAlignment.spaceBetween,
                  children: [
                    Text(
                      'ESQUEMA RÁPIDO',
                      style: TextStyle(
                        fontFamily: tokens.uiFontFamily,
                        fontSize: 10.5,
                        fontWeight: FontWeight.w600,
                        letterSpacing: 0.4,
                        color: tokens.textSecondary,
                      ),
                    ),
                    Icon(
                      _quickOutlineOpen
                          ? Icons.keyboard_arrow_down_rounded
                          : Icons.keyboard_arrow_right_rounded,
                      size: 16,
                      color: tokens.textSecondary,
                    ),
                  ],
                ),
              ),
            ),
          ),
          if (_quickOutlineOpen)
            ConstrainedBox(
              constraints: const BoxConstraints(maxHeight: 150),
              child: visibleNodes.isEmpty
                  ? Padding(
                      padding: const EdgeInsets.fromLTRB(10, 0, 10, 10),
                      child: Align(
                        alignment: Alignment.centerLeft,
                        child: Text(
                          'Sin secciones detectadas',
                          style: TextStyle(
                            fontFamily: tokens.uiFontFamily,
                            fontSize: 11.5,
                            color: tokens.textMuted,
                          ),
                        ),
                      ),
                    )
                  : ListView.builder(
                      shrinkWrap: true,
                      padding: const EdgeInsets.fromLTRB(8, 0, 8, 8),
                      itemCount: visibleNodes.length,
                      itemBuilder: (context, index) {
                        final node = visibleNodes[index];
                        return _SidebarRow(
                          tokens: tokens,
                          label: node.label,
                          active: node.isActive,
                          compact: true,
                          onTap: () => widget.onOutlineSelected(node),
                        );
                      },
                    ),
            ),
        ],
      ),
    );
  }
}

class _SidebarRow extends StatefulWidget {
  const _SidebarRow({
    required this.tokens,
    required this.label,
    required this.onTap,
    this.leadingIcon,
    this.trailing,
    this.active = false,
    this.compact = false,
  });

  final TeXSyncThemeTokens tokens;
  final String label;
  final VoidCallback onTap;
  final IconData? leadingIcon;
  final String? trailing;
  final bool active;
  final bool compact;

  @override
  State<_SidebarRow> createState() => _SidebarRowState();
}

class _SidebarRowState extends State<_SidebarRow> {
  bool _hovered = false;

  @override
  Widget build(BuildContext context) {
    final t = widget.tokens;
    final bg = widget.active
        ? t.accentSoft
        : _hovered
            ? t.bgSubtle
            : Colors.transparent;
    final fg = widget.active
        ? t.accentPrimary
        : _hovered
            ? t.textPrimary
            : t.textSecondary;

    return MouseRegion(
      cursor: SystemMouseCursors.click,
      onEnter: (_) => setState(() => _hovered = true),
      onExit: (_) => setState(() => _hovered = false),
      child: GestureDetector(
        onTap: widget.onTap,
        child: Container(
          height: widget.compact ? 25 : 28,
          padding: const EdgeInsets.symmetric(horizontal: 8),
          margin: const EdgeInsets.only(bottom: 1),
          decoration: BoxDecoration(
            color: bg,
            borderRadius: BorderRadius.circular(5),
          ),
          child: Row(
            children: [
              if (widget.leadingIcon != null) ...[
                Icon(widget.leadingIcon, size: 13.5, color: fg),
                const SizedBox(width: 6),
              ],
              Expanded(
                child: Text(
                  widget.label,
                  overflow: TextOverflow.ellipsis,
                  style: TextStyle(
                    fontFamily: t.uiFontFamily,
                    fontSize: widget.compact ? 11.5 : 12,
                    fontWeight: widget.active ? FontWeight.w600 : FontWeight.w400,
                    color: fg,
                  ),
                ),
              ),
              if (widget.trailing != null) ...[
                const SizedBox(width: 6),
                Text(
                  widget.trailing!,
                  style: TextStyle(
                    fontFamily: t.codeFontFamily,
                    fontSize: 10,
                    color: t.textMuted,
                  ),
                ),
              ],
            ],
          ),
        ),
      ),
    );
  }
}

class _WorkflowCard extends StatefulWidget {
  const _WorkflowCard({
    required this.tokens,
    required this.title,
    required this.subtitle,
    required this.onTap,
  });

  final TeXSyncThemeTokens tokens;
  final String title;
  final String subtitle;
  final VoidCallback onTap;

  @override
  State<_WorkflowCard> createState() => _WorkflowCardState();
}

class _WorkflowCardState extends State<_WorkflowCard> {
  bool _hovered = false;

  @override
  Widget build(BuildContext context) {
    final t = widget.tokens;
    return MouseRegion(
      cursor: SystemMouseCursors.click,
      onEnter: (_) => setState(() => _hovered = true),
      onExit: (_) => setState(() => _hovered = false),
      child: GestureDetector(
        onTap: widget.onTap,
        child: Container(
          margin: const EdgeInsets.only(bottom: 6),
          padding: const EdgeInsets.all(9),
          decoration: BoxDecoration(
            color: _hovered ? t.bgSubtle : t.bgBar,
            borderRadius: BorderRadius.circular(7),
            border: Border.all(color: t.borderHairline, width: 1),
          ),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                widget.title,
                style: TextStyle(
                  fontFamily: t.uiFontFamily,
                  fontSize: 12,
                  fontWeight: FontWeight.w600,
                  color: t.textPrimary,
                ),
              ),
              const SizedBox(height: 2),
              Text(
                widget.subtitle,
                style: TextStyle(
                  fontFamily: t.uiFontFamily,
                  fontSize: 11,
                  color: t.textSecondary,
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _EmptySidebarHint extends StatelessWidget {
  const _EmptySidebarHint({
    required this.tokens,
    required this.message,
  });

  final TeXSyncThemeTokens tokens;
  final String message;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.all(14),
      child: Text(
        message,
        style: TextStyle(
          fontFamily: tokens.uiFontFamily,
          fontSize: 11.5,
          height: 1.5,
          color: tokens.textMuted,
        ),
      ),
    );
  }
}
