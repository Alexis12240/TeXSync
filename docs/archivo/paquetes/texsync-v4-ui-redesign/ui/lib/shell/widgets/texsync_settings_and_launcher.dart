import 'package:flutter/material.dart';
import '../../theme/texsync_theme.dart';

/// Proyecto reciente mostrado en el Launcher editorial (datos reales del sistema de archivos).
@immutable
class TeXSyncRecentProject {
  const TeXSyncRecentProject({
    required this.id,
    required this.title,
    required this.fileName,
    required this.path,
    required this.formatBadge,
    required this.updatedLabel,
    this.summary = '',
    this.isPresentation = false,
  });

  final String id;
  final String title;
  final String fileName;
  final String path;
  final String formatBadge;
  final String updatedLabel;
  final String summary;
  final bool isPresentation;
}

enum _SettingsSection {
  appearance('Apariencia y temas', Icons.palette_outlined),
  fonts('Tipografía y fuentes', Icons.text_fields_rounded),
  editor('Editor y sincronía', Icons.tune_rounded),
  export('Exportación y citas', Icons.file_upload_outlined),
  collab('Colaboración y offline', Icons.people_outline_rounded);

  const _SettingsSection(this.label, this.icon);
  final String label;
  final IconData icon;
}

/// Modal espacioso de Configuración (900x620) con las 5 secciones de v5
/// conectado directamente a TeXSyncThemeController.
class TeXSyncSettingsDialog extends StatefulWidget {
  const TeXSyncSettingsDialog({
    super.key,
    required this.themeController,
    required this.autoSync,
    required this.citeStyle,
    required this.authorName,
    required this.onAutoSyncChanged,
    required this.onCiteStyleChanged,
    required this.onAuthorNameChanged,
    this.onImportLocalFont,
  });

  final TeXSyncThemeController themeController;
  final bool autoSync;
  final String citeStyle;
  final String authorName;
  final ValueChanged<bool> onAutoSyncChanged;
  final ValueChanged<String> onCiteStyleChanged;
  final ValueChanged<String> onAuthorNameChanged;
  final VoidCallback? onImportLocalFont;

  static Future<void> show(
    BuildContext context, {
    required TeXSyncThemeController themeController,
    required bool autoSync,
    required String citeStyle,
    required String authorName,
    required ValueChanged<bool> onAutoSyncChanged,
    required ValueChanged<String> onCiteStyleChanged,
    required ValueChanged<String> onAuthorNameChanged,
    VoidCallback? onImportLocalFont,
  }) {
    return showDialog<void>(
      context: context,
      barrierColor: const Color(0x840F172A),
      builder: (ctx) => TeXSyncSettingsDialog(
        themeController: themeController,
        autoSync: autoSync,
        citeStyle: citeStyle,
        authorName: authorName,
        onAutoSyncChanged: onAutoSyncChanged,
        onCiteStyleChanged: onCiteStyleChanged,
        onAuthorNameChanged: onAuthorNameChanged,
        onImportLocalFont: onImportLocalFont,
      ),
    );
  }

  @override
  State<TeXSyncSettingsDialog> createState() => _TeXSyncSettingsDialogState();
}

class _TeXSyncSettingsDialogState extends State<TeXSyncSettingsDialog> {
  _SettingsSection _section = _SettingsSection.appearance;
  late bool _autoSync;
  late String _citeStyle;
  late final TextEditingController _authorController;
  bool _ligatures = true;
  bool _atomicSave = true;
  bool _embedFonts = true;
  bool _offlineFirst = true;

  @override
  void initState() {
    super.initState();
    _autoSync = widget.autoSync;
    _citeStyle = widget.citeStyle;
    _authorController = TextEditingController(text: widget.authorName);
  }

  @override
  void dispose() {
    _authorController.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return AnimatedBuilder(
      animation: widget.themeController,
      builder: (context, _) {
        final tokens = context.tsTokens;
        return Dialog(
          backgroundColor: Colors.transparent,
          insetPadding: const EdgeInsets.all(24),
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 900, maxHeight: 620),
            child: Container(
              decoration: BoxDecoration(
                color: tokens.bgSurface,
                borderRadius: BorderRadius.circular(14),
                border: Border.all(color: tokens.borderHairline, width: 1),
                boxShadow: const [
                  BoxShadow(
                    color: Color(0x4D000000),
                    blurRadius: 54,
                    offset: Offset(0, 22),
                  ),
                ],
              ),
              clipBehavior: Clip.antiAlias,
              child: Row(
                children: [
                  // --- NAVEGACIÓN IZQUIERDA (228px) ---
                  Container(
                    width: 228,
                    padding: const EdgeInsets.fromLTRB(14, 18, 14, 16),
                    decoration: BoxDecoration(
                      color: tokens.bgChrome,
                      border: Border(
                        right: BorderSide(color: tokens.borderHairline, width: 1),
                      ),
                    ),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Padding(
                          padding: const EdgeInsets.fromLTRB(12, 4, 12, 12),
                          child: Text(
                            'CONFIGURACIÓN',
                            style: TextStyle(
                              fontFamily: tokens.uiFontFamily,
                              fontSize: 11,
                              fontWeight: FontWeight.w700,
                              letterSpacing: 0.8,
                              color: tokens.textMuted,
                            ),
                          ),
                        ),
                        ..._SettingsSection.values.map((sec) {
                          final active = sec == _section;
                          return MouseRegion(
                            cursor: SystemMouseCursors.click,
                            child: GestureDetector(
                              onTap: () => setState(() => _section = sec),
                              child: Container(
                                margin: const EdgeInsets.only(bottom: 4),
                                padding: const EdgeInsets.symmetric(
                                    horizontal: 12, vertical: 10),
                                decoration: BoxDecoration(
                                  color: active
                                      ? tokens.accentSoft
                                      : Colors.transparent,
                                  borderRadius: BorderRadius.circular(8),
                                ),
                                child: Row(
                                  children: [
                                    Icon(
                                      sec.icon,
                                      size: 16,
                                      color: active
                                          ? tokens.accentPrimary
                                          : tokens.textSecondary,
                                    ),
                                    const SizedBox(width: 10),
                                    Expanded(
                                      child: Text(
                                        sec.label,
                                        overflow: TextOverflow.ellipsis,
                                        style: TextStyle(
                                          fontFamily: tokens.uiFontFamily,
                                          fontSize: 13,
                                          fontWeight: active
                                              ? FontWeight.w600
                                              : FontWeight.w500,
                                          color: active
                                              ? tokens.accentPrimary
                                              : tokens.textSecondary,
                                        ),
                                      ),
                                    ),
                                  ],
                                ),
                              ),
                            ),
                          );
                        }),
                        const Spacer(),
                        Container(
                          width: double.infinity,
                          padding: const EdgeInsets.only(top: 12, left: 10),
                          decoration: BoxDecoration(
                            border: Border(
                              top: BorderSide(color: tokens.borderHairline, width: 1),
                            ),
                          ),
                          child: Text(
                            'TeXSync v4\nWindows · Motor Rust local',
                            style: TextStyle(
                              fontFamily: tokens.uiFontFamily,
                              fontSize: 11.5,
                              height: 1.5,
                              color: tokens.textMuted,
                            ),
                          ),
                        ),
                      ],
                    ),
                  ),

                  // --- PANEL DE CONTENIDO ---
                  Expanded(
                    child: Column(
                      children: [
                        Container(
                          height: 58,
                          padding: const EdgeInsets.symmetric(horizontal: 26),
                          decoration: BoxDecoration(
                            border: Border(
                              bottom: BorderSide(
                                  color: tokens.borderHairline, width: 1),
                            ),
                          ),
                          child: Row(
                            mainAxisAlignment: MainAxisAlignment.spaceBetween,
                            children: [
                              Text(
                                _section.label,
                                style: TextStyle(
                                  fontFamily: tokens.uiFontFamily,
                                  fontSize: 15.5,
                                  fontWeight: FontWeight.w600,
                                  color: tokens.textPrimary,
                                ),
                              ),
                              IconButton(
                                onPressed: () => Navigator.of(context).pop(),
                                icon: Icon(Icons.close_rounded,
                                    size: 18, color: tokens.textSecondary),
                              ),
                            ],
                          ),
                        ),
                        Expanded(
                          child: SingleChildScrollView(
                            padding: const EdgeInsets.symmetric(
                                horizontal: 28, vertical: 24),
                            child: _buildSectionBody(tokens),
                          ),
                        ),
                      ],
                    ),
                  ),
                ],
              ),
            ),
          ),
        );
      },
    );
  }

  Widget _buildSectionBody(TeXSyncThemeTokens tokens) {
    final ctrl = widget.themeController;

    switch (_section) {
      case _SettingsSection.appearance:
        return Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            _sectionTitle(tokens, 'Temas claros y de lectura'),
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  child: _ThemePresetCard(
                    tokens: tokens,
                    preset: TeXSyncThemePreset.light,
                    desc: 'Limpio y neutro',
                    bg: const Color(0xFFF6F7F9),
                    side: const Color(0xFFFFFFFF),
                    active: ctrl.preset == TeXSyncThemePreset.light,
                    onTap: () => ctrl.setPreset(TeXSyncThemePreset.light),
                  ),
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: _ThemePresetCard(
                    tokens: tokens,
                    preset: TeXSyncThemePreset.sepia,
                    desc: 'Cálido para lectura',
                    bg: const Color(0xFFF3EFE6),
                    side: const Color(0xFFFBF8F1),
                    active: ctrl.preset == TeXSyncThemePreset.sepia,
                    onTap: () => ctrl.setPreset(TeXSyncThemePreset.sepia),
                  ),
                ),
              ],
            ),
            const SizedBox(height: 20),
            _sectionTitle(tokens, 'Temas oscuros descansados'),
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  child: _ThemePresetCard(
                    tokens: tokens,
                    preset: TeXSyncThemePreset.charcoal,
                    desc: 'Neutro · Notion',
                    bg: const Color(0xFF19191B),
                    side: const Color(0xFF202023),
                    active: ctrl.preset == TeXSyncThemePreset.charcoal,
                    onTap: () => ctrl.setPreset(TeXSyncThemePreset.charcoal),
                  ),
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: _ThemePresetCard(
                    tokens: tokens,
                    preset: TeXSyncThemePreset.slate,
                    desc: 'Bajo contraste',
                    bg: const Color(0xFF1F2329),
                    side: const Color(0xFF262B33),
                    active: ctrl.preset == TeXSyncThemePreset.slate,
                    onTap: () => ctrl.setPreset(TeXSyncThemePreset.slate),
                  ),
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: _ThemePresetCard(
                    tokens: tokens,
                    preset: TeXSyncThemePreset.espresso,
                    desc: 'Tono piedra',
                    bg: const Color(0xFF1B1918),
                    side: const Color(0xFF23201E),
                    active: ctrl.preset == TeXSyncThemePreset.espresso,
                    onTap: () => ctrl.setPreset(TeXSyncThemePreset.espresso),
                  ),
                ),
              ],
            ),
            const SizedBox(height: 22),
            Divider(color: tokens.borderHairline, height: 1),
            const SizedBox(height: 18),
            _sectionTitle(tokens, 'Color de acento'),
            const SizedBox(height: 10),
            Wrap(
              spacing: 10,
              runSpacing: 10,
              children: TeXSyncAccent.values.map((ac) {
                final active = ctrl.accent == ac;
                return MouseRegion(
                  cursor: SystemMouseCursors.click,
                  child: GestureDetector(
                    onTap: () => ctrl.setAccent(ac),
                    child: Container(
                      padding: const EdgeInsets.symmetric(
                          horizontal: 13, vertical: 8),
                      decoration: BoxDecoration(
                        color: tokens.bgBar,
                        borderRadius: BorderRadius.circular(8),
                        border: Border.all(
                          color: active
                              ? tokens.accentPrimary
                              : tokens.borderHairline,
                          width: active ? 2 : 1,
                        ),
                      ),
                      child: Row(
                        mainAxisSize: MainAxisSize.min,
                        children: [
                          Container(
                            width: 13,
                            height: 13,
                            decoration: BoxDecoration(
                              color: ac.lightPrimary,
                              shape: BoxShape.circle,
                            ),
                          ),
                          const SizedBox(width: 8),
                          Text(
                            ac.label,
                            style: TextStyle(
                              fontFamily: tokens.uiFontFamily,
                              fontSize: 12.5,
                              fontWeight: FontWeight.w500,
                              color: tokens.textPrimary,
                            ),
                          ),
                        ],
                      ),
                    ),
                  ),
                );
              }).toList(),
            ),
            const SizedBox(height: 20),
            _SwitchSettingRow(
              tokens: tokens,
              title: 'Hoja blanca en modo oscuro',
              subtitle:
                  'Muestra el documento como papel real o adáptalo al tono oscuro del tema.',
              value: ctrl.keepWhitePaper,
              onChanged: ctrl.setKeepWhitePaper,
            ),
          ],
        );

      case _SettingsSection.fonts:
        return Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Expanded(
                  child: _FontBox(
                    tokens: tokens,
                    title: 'Fuente para Código LaTeX',
                    current: ctrl.codeFontFamily,
                    options: const ['JetBrains Mono', 'Fira Code', 'Cascadia Code', 'IBM Plex Mono'],
                    onChanged: (f) => ctrl.setCodeFont(f),
                  ),
                ),
                const SizedBox(width: 14),
                Expanded(
                  child: _FontBox(
                    tokens: tokens,
                    title: 'Fuente de Documento / Lectura',
                    current: ctrl.docFontFamily,
                    options: const ['Newsreader', 'Source Serif 4', 'Inter', 'Georgia'],
                    onChanged: (f) => ctrl.setDocFont(f),
                  ),
                ),
              ],
            ),
            const SizedBox(height: 18),
            _SwitchSettingRow(
              tokens: tokens,
              title: 'Ligaduras tipográficas en código',
              subtitle: 'Activa ligaduras modernas en fuentes compatibles como JetBrains Mono.',
              value: _ligatures,
              onChanged: (v) => setState(() => _ligatures = v),
            ),
            const SizedBox(height: 18),
            Container(
              padding: const EdgeInsets.all(16),
              decoration: BoxDecoration(
                color: tokens.bgBar,
                borderRadius: BorderRadius.circular(10),
                border: Border.all(color: tokens.borderHairline, width: 1),
              ),
              child: Row(
                mainAxisAlignment: MainAxisAlignment.spaceBetween,
                children: [
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(
                          'Importar fuente local (.ttf, .otf)',
                          style: TextStyle(
                            fontFamily: tokens.uiFontFamily,
                            fontSize: 13,
                            fontWeight: FontWeight.w600,
                            color: tokens.textPrimary,
                          ),
                        ),
                        const SizedBox(height: 3),
                        Text(
                          'Carga cualquier tipografía desde tu PC para uso offline inmediato.',
                          style: TextStyle(
                            fontFamily: tokens.uiFontFamily,
                            fontSize: 12,
                            color: tokens.textSecondary,
                          ),
                        ),
                      ],
                    ),
                  ),
                  const SizedBox(width: 12),
                  FilledButton(
                    onPressed: widget.onImportLocalFont,
                    style: FilledButton.styleFrom(
                      backgroundColor: tokens.accentPrimary,
                      foregroundColor: tokens.accentInk,
                    ),
                    child: const Text('Cargar archivo'),
                  ),
                ],
              ),
            ),
          ],
        );

      case _SettingsSection.editor:
        return Column(
          children: [
            _SwitchSettingRow(
              tokens: tokens,
              title: 'Sincronización continua (SyncTeX + IR)',
              subtitle: 'Mantiene acoplados cursor, párrafos y figuras en tiempo real.',
              value: _autoSync,
              showTopBorder: false,
              onChanged: (v) {
                setState(() => _autoSync = v);
                widget.onAutoSyncChanged(v);
              },
            ),
            const SizedBox(height: 16),
            _SwitchSettingRow(
              tokens: tokens,
              title: 'Guardado automático atómico (.tsync)',
              subtitle: 'Escritura segura con respaldo .bak ante cierres inesperados.',
              value: _atomicSave,
              onChanged: (v) => setState(() => _atomicSave = v),
            ),
          ],
        );

      case _SettingsSection.export:
        return Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              mainAxisAlignment: MainAxisAlignment.spaceBetween,
              children: [
                Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    _sectionTitle(tokens, 'Estilo bibliográfico predeterminado'),
                    Text(
                      'Se aplica en texsync-bib y al exportar a Word, PDF o LaTeX.',
                      style: TextStyle(
                        fontFamily: tokens.uiFontFamily,
                        fontSize: 12,
                        color: tokens.textSecondary,
                      ),
                    ),
                  ],
                ),
                DropdownButton<String>(
                  value: _citeStyle,
                  dropdownColor: tokens.bgSurface,
                  items: const ['APA 7', 'IEEE', 'Vancouver', 'Chicago', 'BibTeX']
                      .map((s) => DropdownMenuItem(value: s, child: Text(s)))
                      .toList(),
                  onChanged: (v) {
                    if (v == null) return;
                    setState(() => _citeStyle = v);
                    widget.onCiteStyleChanged(v);
                  },
                ),
              ],
            ),
            const SizedBox(height: 18),
            _SwitchSettingRow(
              tokens: tokens,
              title: 'Incrustar fuentes al exportar',
              subtitle: 'Garantiza fidelidad tipográfica al abrir el .docx o .pdf en otro equipo.',
              value: _embedFonts,
              onChanged: (v) => setState(() => _embedFonts = v),
            ),
          ],
        );

      case _SettingsSection.collab:
        return Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            _sectionTitle(tokens, 'Nombre de autor en comentarios y CRDT'),
            const SizedBox(height: 8),
            TextField(
              controller: _authorController,
              decoration: InputDecoration(
                filled: true,
                fillColor: tokens.bgChrome,
                border: OutlineInputBorder(
                  borderRadius: BorderRadius.circular(8),
                  borderSide: BorderSide(color: tokens.borderHairline),
                ),
                isDense: true,
              ),
              onChanged: widget.onAuthorNameChanged,
            ),
            const SizedBox(height: 18),
            _SwitchSettingRow(
              tokens: tokens,
              title: 'Trabajo local prioritario (Offline-first)',
              subtitle: 'Compila con TinyTeX local y sincroniza historial Automerge al reconectar.',
              value: _offlineFirst,
              onChanged: (v) => setState(() => _offlineFirst = v),
            ),
          ],
        );
    }
  }

  Widget _sectionTitle(TeXSyncThemeTokens tokens, String text) {
    return Text(
      text,
      style: TextStyle(
        fontFamily: tokens.uiFontFamily,
        fontSize: 13,
        fontWeight: FontWeight.w600,
        color: tokens.textPrimary,
      ),
    );
  }
}

/// Pantalla editorial de bienvenida (Launcher v5) para proyectos recientes y creación.
class TeXSyncEditorialLauncher extends StatefulWidget {
  const TeXSyncEditorialLauncher({
    super.key,
    required this.projects,
    required this.onOpenProject,
    required this.onCreateProject,
    required this.onOpenSettings,
    required this.onReturnToEditor,
  });

  final List<TeXSyncRecentProject> projects;
  final ValueChanged<TeXSyncRecentProject> onOpenProject;
  final VoidCallback onCreateProject;
  final VoidCallback onOpenSettings;
  final VoidCallback onReturnToEditor;

  @override
  State<TeXSyncEditorialLauncher> createState() =>
      _TeXSyncEditorialLauncherState();
}

class _TeXSyncEditorialLauncherState extends State<TeXSyncEditorialLauncher> {
  String _query = '';
  int _selectedIndex = 0;

  @override
  Widget build(BuildContext context) {
    final tokens = context.tsTokens;
    final filtered = widget.projects.where((p) {
      if (_query.isEmpty) return true;
      final q = _query.toLowerCase();
      return p.title.toLowerCase().contains(q) ||
          p.fileName.toLowerCase().contains(q) ||
          p.path.toLowerCase().contains(q);
    }).toList();

    final selected = filtered.isNotEmpty
        ? filtered[_selectedIndex.clamp(0, filtered.length - 1)]
        : null;

    return Material(
      color: tokens.bgSurface,
      child: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 1020),
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 36, vertical: 28),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                // Cabecera discreta
                Row(
                  mainAxisAlignment: MainAxisAlignment.spaceBetween,
                  children: [
                    Row(
                      children: [
                        Container(
                          width: 30,
                          height: 30,
                          decoration: BoxDecoration(
                            color: tokens.accentPrimary,
                            borderRadius: BorderRadius.circular(7),
                          ),
                          alignment: Alignment.center,
                          child: Text(
                            'TS',
                            style: TextStyle(
                              fontFamily: tokens.uiFontFamily,
                              fontSize: 12,
                              fontWeight: FontWeight.w700,
                              color: tokens.accentInk,
                            ),
                          ),
                        ),
                        const SizedBox(width: 10),
                        Text(
                          'TeXSync v4',
                          style: TextStyle(
                            fontFamily: tokens.uiFontFamily,
                            fontSize: 15,
                            fontWeight: FontWeight.w600,
                            color: tokens.textPrimary,
                          ),
                        ),
                      ],
                    ),
                    Row(
                      children: [
                        TextButton(
                          onPressed: widget.onOpenSettings,
                          child: const Text('Configuración'),
                        ),
                        const SizedBox(width: 8),
                        FilledButton(
                          onPressed: widget.onReturnToEditor,
                          style: FilledButton.styleFrom(
                            backgroundColor: tokens.accentPrimary,
                            foregroundColor: tokens.accentInk,
                          ),
                          child: const Text('Volver al editor'),
                        ),
                      ],
                    ),
                  ],
                ),
                const SizedBox(height: 28),

                // Hero editorial
                Row(
                  crossAxisAlignment: CrossAxisAlignment.end,
                  mainAxisAlignment: MainAxisAlignment.spaceBetween,
                  children: [
                    RichText(
                      text: TextSpan(
                        style: TextStyle(
                          fontFamily: tokens.docFontFamily,
                          fontSize: 34,
                          height: 1.12,
                          color: tokens.textPrimary,
                        ),
                        children: [
                          const TextSpan(text: 'Tus documentos,\n'),
                          TextSpan(
                            text: 'listos para entregar.',
                            style: TextStyle(color: tokens.textMuted),
                          ),
                        ],
                      ),
                    ),
                    FilledButton.icon(
                      onPressed: widget.onCreateProject,
                      icon: const Icon(Icons.add_rounded, size: 18),
                      label: const Text('Nuevo proyecto'),
                      style: FilledButton.styleFrom(
                        backgroundColor: tokens.accentPrimary,
                        foregroundColor: tokens.accentInk,
                        shape: const StadiumBorder(),
                        padding: const EdgeInsets.symmetric(
                            horizontal: 20, vertical: 14),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 22),
                Divider(color: tokens.borderHairline, height: 1),
                const SizedBox(height: 22),

                // Lista de recientes + Hoja de vista previa
                Expanded(
                  child: Row(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Expanded(
                        flex: 12,
                        child: Column(
                          children: [
                            Row(
                              mainAxisAlignment: MainAxisAlignment.spaceBetween,
                              children: [
                                Text(
                                  'RECIENTES',
                                  style: TextStyle(
                                    fontFamily: tokens.uiFontFamily,
                                    fontSize: 11,
                                    fontWeight: FontWeight.w600,
                                    letterSpacing: 0.9,
                                    color: tokens.textMuted,
                                  ),
                                ),
                                SizedBox(
                                  width: 210,
                                  child: TextField(
                                    decoration: InputDecoration(
                                      isDense: true,
                                      hintText: 'Buscar proyecto…',
                                      prefixIcon: Icon(Icons.search_rounded,
                                          size: 16, color: tokens.textMuted),
                                      border: UnderlineInputBorder(
                                        borderSide: BorderSide(
                                            color: tokens.borderHairline),
                                      ),
                                    ),
                                    onChanged: (v) => setState(() {
                                      _query = v;
                                      _selectedIndex = 0;
                                    }),
                                  ),
                                ),
                              ],
                            ),
                            const SizedBox(height: 12),
                            Expanded(
                              child: filtered.isEmpty
                                  ? Center(
                                      child: Text(
                                        'No hay proyectos recientes todavía.',
                                        style: TextStyle(
                                          fontFamily: tokens.uiFontFamily,
                                          color: tokens.textMuted,
                                        ),
                                      ),
                                    )
                                  : ListView.builder(
                                      itemCount: filtered.length,
                                      itemBuilder: (context, idx) {
                                        final proj = filtered[idx];
                                        final active = idx == _selectedIndex;
                                        return MouseRegion(
                                          cursor: SystemMouseCursors.click,
                                          child: GestureDetector(
                                            onTap: () => setState(
                                                () => _selectedIndex = idx),
                                            onDoubleTap: () =>
                                                widget.onOpenProject(proj),
                                            child: Container(
                                              padding:
                                                  const EdgeInsets.symmetric(
                                                      horizontal: 12,
                                                      vertical: 13),
                                              decoration: BoxDecoration(
                                                color: active
                                                    ? tokens.bgChrome
                                                    : Colors.transparent,
                                                border: Border(
                                                  left: BorderSide(
                                                    color: active
                                                        ? tokens.accentPrimary
                                                        : Colors.transparent,
                                                    width: 2.5,
                                                  ),
                                                  bottom: BorderSide(
                                                    color:
                                                        tokens.borderHairline,
                                                    width: 1,
                                                  ),
                                                ),
                                              ),
                                              child: Row(
                                                mainAxisAlignment:
                                                    MainAxisAlignment
                                                        .spaceBetween,
                                                children: [
                                                  Expanded(
                                                    child: Column(
                                                      crossAxisAlignment:
                                                          CrossAxisAlignment
                                                              .start,
                                                      children: [
                                                        Text(
                                                          proj.title,
                                                          overflow: TextOverflow
                                                              .ellipsis,
                                                          style: TextStyle(
                                                            fontFamily: tokens
                                                                .uiFontFamily,
                                                            fontSize: 13.5,
                                                            fontWeight:
                                                                FontWeight.w600,
                                                            color: tokens
                                                                .textPrimary,
                                                          ),
                                                        ),
                                                        const SizedBox(height: 3),
                                                        Text(
                                                          proj.path,
                                                          overflow: TextOverflow
                                                              .ellipsis,
                                                          style: TextStyle(
                                                            fontFamily: tokens
                                                                .codeFontFamily,
                                                            fontSize: 11,
                                                            color:
                                                                tokens.textMuted,
                                                          ),
                                                        ),
                                                      ],
                                                    ),
                                                  ),
                                                  const SizedBox(width: 12),
                                                  Column(
                                                    crossAxisAlignment:
                                                        CrossAxisAlignment.end,
                                                    children: [
                                                      Text(
                                                        proj.formatBadge,
                                                        style: TextStyle(
                                                          fontFamily: tokens
                                                              .uiFontFamily,
                                                          fontSize: 11,
                                                          fontWeight:
                                                              FontWeight.w500,
                                                          color: tokens
                                                              .textSecondary,
                                                        ),
                                                      ),
                                                      const SizedBox(height: 2),
                                                      Text(
                                                        proj.updatedLabel,
                                                        style: TextStyle(
                                                          fontFamily: tokens
                                                              .uiFontFamily,
                                                          fontSize: 10.5,
                                                          color:
                                                              tokens.textMuted,
                                                        ),
                                                      ),
                                                    ],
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
                      const SizedBox(width: 36),
                      // Vista previa flotante
                      Expanded(
                        flex: 9,
                        child: selected == null
                            ? const SizedBox.shrink()
                            : Column(
                                mainAxisAlignment: MainAxisAlignment.center,
                                children: [
                                  Container(
                                    width: 300,
                                    height: selected.isPresentation ? 185 : 360,
                                    padding: const EdgeInsets.all(24),
                                    decoration: BoxDecoration(
                                      color: tokens.paperBg,
                                      borderRadius: BorderRadius.circular(6),
                                      border: Border.all(
                                          color: tokens.paperBorder, width: 1),
                                      boxShadow: const [
                                        BoxShadow(
                                          color: Color(0x1A0F172A),
                                          blurRadius: 36,
                                          offset: Offset(0, 16),
                                        ),
                                      ],
                                    ),
                                    child: Column(
                                      crossAxisAlignment:
                                          CrossAxisAlignment.start,
                                      children: [
                                        Text(
                                          selected.formatBadge.toUpperCase(),
                                          style: TextStyle(
                                            fontFamily: tokens.uiFontFamily,
                                            fontSize: 10,
                                            fontWeight: FontWeight.w600,
                                            letterSpacing: 0.8,
                                            color: tokens.accentPrimary,
                                          ),
                                        ),
                                        const SizedBox(height: 8),
                                        Text(
                                          selected.title,
                                          style: TextStyle(
                                            fontFamily: tokens.docFontFamily,
                                            fontSize: 18,
                                            fontWeight: FontWeight.w600,
                                            color: tokens.paperInk,
                                          ),
                                        ),
                                        const SizedBox(height: 10),
                                        Divider(
                                            color: tokens.paperBorder, height: 1),
                                        const SizedBox(height: 10),
                                        Expanded(
                                          child: Text(
                                            selected.summary.isNotEmpty
                                                ? selected.summary
                                                : 'Proyecto local listo para editar en Word, PowerPoint, PDF y LaTeX sobre texsync-ir.',
                                            style: TextStyle(
                                              fontFamily: tokens.docFontFamily,
                                              fontSize: 12,
                                              height: 1.6,
                                              color: tokens.paperSub,
                                            ),
                                          ),
                                        ),
                                        Text(
                                          selected.updatedLabel,
                                          style: TextStyle(
                                            fontFamily: tokens.uiFontFamily,
                                            fontSize: 10.5,
                                            color: tokens.textMuted,
                                          ),
                                        ),
                                      ],
                                    ),
                                  ),
                                  const SizedBox(height: 18),
                                  FilledButton(
                                    onPressed: () =>
                                        widget.onOpenProject(selected),
                                    style: FilledButton.styleFrom(
                                      backgroundColor: tokens.accentPrimary,
                                      foregroundColor: tokens.accentInk,
                                      shape: const StadiumBorder(),
                                      padding: const EdgeInsets.symmetric(
                                          horizontal: 24, vertical: 12),
                                    ),
                                    child: const Text('Abrir proyecto →'),
                                  ),
                                ],
                              ),
                      ),
                    ],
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

class _ThemePresetCard extends StatelessWidget {
  const _ThemePresetCard({
    required this.tokens,
    required this.preset,
    required this.desc,
    required this.bg,
    required this.side,
    required this.active,
    required this.onTap,
  });

  final TeXSyncThemeTokens tokens;
  final TeXSyncThemePreset preset;
  final String desc;
  final Color bg;
  final Color side;
  final bool active;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    return MouseRegion(
      cursor: SystemMouseCursors.click,
      child: GestureDetector(
        onTap: onTap,
        child: Container(
          padding: const EdgeInsets.all(12),
          decoration: BoxDecoration(
            color: tokens.bgBar,
            borderRadius: BorderRadius.circular(10),
            border: Border.all(
              color: active ? tokens.accentPrimary : tokens.borderHairline,
              width: active ? 2 : 1,
            ),
          ),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Container(
                height: 38,
                decoration: BoxDecoration(
                  color: bg,
                  borderRadius: BorderRadius.circular(6),
                  border: Border.all(color: tokens.borderHairline, width: 1),
                ),
                clipBehavior: Clip.antiAlias,
                child: Row(
                  children: [
                    Container(width: 42, color: side),
                  ],
                ),
              ),
              const SizedBox(height: 8),
              Text(
                preset.label,
                style: TextStyle(
                  fontFamily: tokens.uiFontFamily,
                  fontSize: 12.5,
                  fontWeight: FontWeight.w600,
                  color: tokens.textPrimary,
                ),
              ),
              const SizedBox(height: 2),
              Text(
                desc,
                style: TextStyle(
                  fontFamily: tokens.uiFontFamily,
                  fontSize: 11,
                  color: tokens.textMuted,
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _FontBox extends StatelessWidget {
  const _FontBox({
    required this.tokens,
    required this.title,
    required this.current,
    required this.options,
    required this.onChanged,
  });

  final TeXSyncThemeTokens tokens;
  final String title;
  final String current;
  final List<String> options;
  final ValueChanged<String> onChanged;

  @override
  Widget build(BuildContext context) {
    final safeValue = options.contains(current) ? current : options.first;
    return Container(
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(
        color: tokens.bgBar,
        borderRadius: BorderRadius.circular(10),
        border: Border.all(color: tokens.borderHairline, width: 1),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            title,
            style: TextStyle(
              fontFamily: tokens.uiFontFamily,
              fontSize: 12.5,
              fontWeight: FontWeight.w600,
              color: tokens.textPrimary,
            ),
          ),
          const SizedBox(height: 10),
          DropdownButtonFormField<String>(
            value: safeValue,
            dropdownColor: tokens.bgSurface,
            decoration: InputDecoration(
              isDense: true,
              filled: true,
              fillColor: tokens.bgSurface,
              border: OutlineInputBorder(
                borderRadius: BorderRadius.circular(6),
                borderSide: BorderSide(color: tokens.borderHairline),
              ),
            ),
            items: options
                .map((f) => DropdownMenuItem(value: f, child: Text(f)))
                .toList(),
            onChanged: (v) {
              if (v != null) onChanged(v);
            },
          ),
        ],
      ),
    );
  }
}

class _SwitchSettingRow extends StatelessWidget {
  const _SwitchSettingRow({
    required this.tokens,
    required this.title,
    required this.subtitle,
    required this.value,
    required this.onChanged,
    this.showTopBorder = true,
  });

  final TeXSyncThemeTokens tokens;
  final String title;
  final String subtitle;
  final bool value;
  final ValueChanged<bool> onChanged;
  final bool showTopBorder;

  @override
  Widget build(BuildContext context) {
    return Container(
      padding: EdgeInsets.only(top: showTopBorder ? 16 : 0),
      decoration: showTopBorder
          ? BoxDecoration(
              border: Border(
                top: BorderSide(color: tokens.borderHairline, width: 1),
              ),
            )
          : null,
      child: Row(
        mainAxisAlignment: MainAxisAlignment.spaceBetween,
        children: [
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  title,
                  style: TextStyle(
                    fontFamily: tokens.uiFontFamily,
                    fontSize: 13,
                    fontWeight: FontWeight.w600,
                    color: tokens.textPrimary,
                  ),
                ),
                const SizedBox(height: 2),
                Text(
                  subtitle,
                  style: TextStyle(
                    fontFamily: tokens.uiFontFamily,
                    fontSize: 12,
                    color: tokens.textSecondary,
                  ),
                ),
              ],
            ),
          ),
          const SizedBox(width: 16),
          Switch(
            value: value,
            activeColor: tokens.accentPrimary,
            onChanged: onChanged,
          ),
        ],
      ),
    );
  }
}