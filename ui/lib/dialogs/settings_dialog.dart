import 'package:flutter/material.dart';
import 'package:material_symbols_icons/symbols.dart';

import '../theme/m3_theme.dart';

/// Configuración global persistente de TeXSync v4.
class TeXSyncSettings {
  const TeXSyncSettings({
    this.themeMode = ThemeMode.system,
    this.density = TeXSyncDensity.compact,
    this.latexEngine = 'TinyTeX (pdfLaTeX)',
    this.tinyTexPath = '~/.TinyTeX/bin',
    this.enableChktex = true,
    this.autoInstallPackages = true,
    this.syncTexEnabled = true,
    this.installedPackages = const [
      'amsmath',
      'amssymb',
      'beamer',
      'biblatex',
      'siunitx',
      'tikz',
    ],
  });

  final ThemeMode themeMode;
  final TeXSyncDensity density;
  final String latexEngine;
  final String tinyTexPath;
  final bool enableChktex;
  final bool autoInstallPackages;
  final bool syncTexEnabled;
  final List<String> installedPackages;

  TeXSyncSettings copyWith({
    ThemeMode? themeMode,
    TeXSyncDensity? density,
    String? latexEngine,
    String? tinyTexPath,
    bool? enableChktex,
    bool? autoInstallPackages,
    bool? syncTexEnabled,
    List<String>? installedPackages,
  }) {
    return TeXSyncSettings(
      themeMode: themeMode ?? this.themeMode,
      density: density ?? this.density,
      latexEngine: latexEngine ?? this.latexEngine,
      tinyTexPath: tinyTexPath ?? this.tinyTexPath,
      enableChktex: enableChktex ?? this.enableChktex,
      autoInstallPackages: autoInstallPackages ?? this.autoInstallPackages,
      syncTexEnabled: syncTexEnabled ?? this.syncTexEnabled,
      installedPackages: installedPackages ?? this.installedPackages,
    );
  }
}

/// Diálogo de Configuración Material 3 con pestaña *Motor LaTeX y Paquetes*
/// (TinyTeX, LuaLaTeX, `chktex`), Apariencia y Sincronización.
class SettingsDialog extends StatefulWidget {
  const SettingsDialog({
    super.key,
    required this.initialSettings,
  });

  final TeXSyncSettings initialSettings;

  @override
  State<SettingsDialog> createState() => _SettingsDialogState();
}

class _SettingsDialogState extends State<SettingsDialog> {
  late TeXSyncSettings _draft;
  late final TextEditingController _pathController;
  final TextEditingController _packageController = TextEditingController();

  static const _engines = [
    'TinyTeX (pdfLaTeX)',
    'LuaLaTeX',
    'XeLaTeX',
  ];

  @override
  void initState() {
    super.initState();
    _draft = widget.initialSettings;
    _pathController = TextEditingController(text: _draft.tinyTexPath);
  }

  @override
  void dispose() {
    _pathController.dispose();
    _packageController.dispose();
    super.dispose();
  }

  void _addPackage() {
    final pkg = _packageController.text.trim();
    if (pkg.isEmpty || _draft.installedPackages.contains(pkg)) return;
    setState(() {
      _draft = _draft.copyWith(
        installedPackages: [..._draft.installedPackages, pkg],
      );
      _packageController.clear();
    });
  }

  void _removePackage(String pkg) {
    setState(() {
      _draft = _draft.copyWith(
        installedPackages:
            _draft.installedPackages.where((p) => p != pkg).toList(),
      );
    });
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;

    return AlertDialog(
      title: const Row(
        children: [
          Icon(Symbols.settings, size: 22),
          SizedBox(width: TeXSyncSpacing.sm),
          Text('Configuración de TeXSync v4'),
        ],
      ),
      content: SizedBox(
        width: 660,
        height: 440,
        child: DefaultTabController(
          length: 2,
          child: Column(
            children: [
              const TabBar(
                tabs: [
                  Tab(
                    icon: Icon(Symbols.build, size: 18),
                    text: 'Motor LaTeX y Paquetes',
                  ),
                  Tab(
                    icon: Icon(Symbols.tune, size: 18),
                    text: 'Apariencia y Sincronización',
                  ),
                ],
              ),
              const SizedBox(height: TeXSyncSpacing.md),
              Expanded(
                child: TabBarView(
                  children: [
                    // Pestaña 1: Motor LaTeX y Paquetes (TinyTeX, LuaLaTeX, chktex).
                    ListView(
                      padding: const EdgeInsets.symmetric(
                        horizontal: TeXSyncSpacing.xs,
                      ),
                      children: [
                        DropdownButtonFormField<String>(
                          initialValue: _draft.latexEngine,
                          decoration: const InputDecoration(
                            labelText: 'Motor de compilación LaTeX',
                            prefixIcon: Icon(Symbols.terminal, size: 18),
                          ),
                          items: [
                            for (final engine in _engines)
                              DropdownMenuItem(
                                value: engine,
                                child: Text(engine),
                              ),
                          ],
                          onChanged: (v) {
                            if (v != null) {
                              setState(() => _draft = _draft.copyWith(latexEngine: v));
                            }
                          },
                        ),
                        const SizedBox(height: TeXSyncSpacing.md),
                        TextField(
                          controller: _pathController,
                          decoration: const InputDecoration(
                            labelText: 'Ruta de instalación de TinyTeX / TeX Live',
                            prefixIcon: Icon(Symbols.folder, size: 18),
                          ),
                          onChanged: (v) =>
                              _draft = _draft.copyWith(tinyTexPath: v),
                        ),
                        const SizedBox(height: TeXSyncSpacing.sm),
                        SwitchListTile(
                          contentPadding: EdgeInsets.zero,
                          title: const Text('Habilitar análisis sintáctico chktex'),
                          subtitle: const Text(
                            'Detecta advertencias tipográficas y llaves desbalanceadas al escribir.',
                          ),
                          value: _draft.enableChktex,
                          onChanged: (v) => setState(
                            () => _draft = _draft.copyWith(enableChktex: v),
                          ),
                        ),
                        SwitchListTile(
                          contentPadding: EdgeInsets.zero,
                          title: const Text(
                            'Instalación automática de paquetes (tlmgr / TinyTeX)',
                          ),
                          subtitle: const Text(
                            'Descarga paquetes faltantes al compilar con pdfLaTeX o LuaLaTeX.',
                          ),
                          value: _draft.autoInstallPackages,
                          onChanged: (v) => setState(
                            () => _draft =
                                _draft.copyWith(autoInstallPackages: v),
                          ),
                        ),
                        const Divider(height: TeXSyncSpacing.lg),
                        Text(
                          'Paquetes CTAN activos',
                          style: Theme.of(context).textTheme.titleSmall,
                        ),
                        const SizedBox(height: TeXSyncSpacing.sm),
                        Row(
                          children: [
                            Expanded(
                              child: TextField(
                                controller: _packageController,
                                decoration: const InputDecoration(
                                  hintText: 'Ej. booktabs, pgfplots, algorithm2e',
                                ),
                                onSubmitted: (_) => _addPackage(),
                              ),
                            ),
                            const SizedBox(width: TeXSyncSpacing.sm),
                            FilledButton.tonalIcon(
                              onPressed: _addPackage,
                              icon: const Icon(Symbols.add, size: 16),
                              label: const Text('Añadir'),
                            ),
                          ],
                        ),
                        const SizedBox(height: TeXSyncSpacing.sm),
                        Wrap(
                          spacing: TeXSyncSpacing.xs,
                          runSpacing: TeXSyncSpacing.xs,
                          children: [
                            for (final pkg in _draft.installedPackages)
                              InputChip(
                                label: Text(
                                  pkg,
                                  style: TeXSyncTheme.monospaceStyle(
                                    context,
                                    fontSize: 11.5,
                                    color: scheme.onSurface,
                                  ),
                                ),
                                onDeleted: () => _removePackage(pkg),
                              ),
                          ],
                        ),
                      ],
                    ),
                    // Pestaña 2: Apariencia y Sincronización.
                    ListView(
                      padding: const EdgeInsets.symmetric(
                        horizontal: TeXSyncSpacing.xs,
                      ),
                      children: [
                        Text(
                          'Tema Material Design 3',
                          style: Theme.of(context).textTheme.titleSmall,
                        ),
                        const SizedBox(height: TeXSyncSpacing.sm),
                        SegmentedButton<ThemeMode>(
                          segments: const [
                            ButtonSegment(
                              value: ThemeMode.system,
                              label: Text('Sistema'),
                              icon: Icon(Symbols.brightness_auto, size: 16),
                            ),
                            ButtonSegment(
                              value: ThemeMode.light,
                              label: Text('Claro'),
                              icon: Icon(Symbols.light_mode, size: 16),
                            ),
                            ButtonSegment(
                              value: ThemeMode.dark,
                              label: Text('Oscuro'),
                              icon: Icon(Symbols.dark_mode, size: 16),
                            ),
                          ],
                          selected: {_draft.themeMode},
                          onSelectionChanged: (s) => setState(
                            () => _draft = _draft.copyWith(themeMode: s.first),
                          ),
                        ),
                        const SizedBox(height: TeXSyncSpacing.lg),
                        Text(
                          'Densidad de escritorio',
                          style: Theme.of(context).textTheme.titleSmall,
                        ),
                        const SizedBox(height: TeXSyncSpacing.sm),
                        SegmentedButton<TeXSyncDensity>(
                          segments: const [
                            ButtonSegment(
                              value: TeXSyncDensity.compact,
                              label: Text('Compacta'),
                            ),
                            ButtonSegment(
                              value: TeXSyncDensity.regular,
                              label: Text('Regular'),
                            ),
                          ],
                          selected: {_draft.density},
                          onSelectionChanged: (s) => setState(
                            () => _draft = _draft.copyWith(density: s.first),
                          ),
                        ),
                        const SizedBox(height: TeXSyncSpacing.lg),
                        SwitchListTile(
                          contentPadding: EdgeInsets.zero,
                          title: const Text('Sincronización SyncTeX bidireccional'),
                          subtitle: const Text(
                            'Vincula clics en Word, PowerPoint y PDF con la línea exacta de main.tex.',
                          ),
                          value: _draft.syncTexEnabled,
                          onChanged: (v) => setState(
                            () => _draft = _draft.copyWith(syncTexEnabled: v),
                          ),
                        ),
                      ],
                    ),
                  ],
                ),
              ),
            ],
          ),
        ),
      ),
      actions: [
        TextButton(
          onPressed: () => Navigator.of(context).pop(),
          child: const Text('Cancelar'),
        ),
        FilledButton(
          onPressed: () => Navigator.of(context).pop(_draft),
          child: const Text('Guardar cambios'),
        ),
      ],
    );
  }
}
