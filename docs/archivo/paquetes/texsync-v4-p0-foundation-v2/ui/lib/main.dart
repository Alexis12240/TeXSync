// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';

import 'bridge/texsync_bridge_contract.dart';
import 'shell/texsync_shell_v2.dart';
import 'state/texsync_controller.dart';
import 'theme/m3_theme.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  runApp(const TeXSyncApp());
}

/// Punto de entrada de TeXSync v4 (P0 Foundation v2) para escritorio con Material Design 3.
///
/// Activa [TeXSyncController] + [TeXSyncShellV2] usando [UnattachedTeXSyncBridge]
/// por defecto hasta que `frb_generated.dart` provea la instancia real de [FrbTeXSyncBridge],
/// preservando [ThemeMode] y la densidad M3 ([TeXSyncDensity]).
class TeXSyncApp extends StatefulWidget {
  const TeXSyncApp({
    super.key,
    this.bridge = const UnattachedTeXSyncBridge(),
    this.initialThemeMode = ThemeMode.system,
    this.initialDensity = TeXSyncDensity.compact,
  });

  /// Puente nativo inyectable (`UnattachedTeXSyncBridge` por defecto; `FrbTeXSyncBridge`
  /// una vez compilado `texsync_ffi` con `flutter_rust_bridge_codegen` ^2.13.0).
  final TeXSyncCoreBridge bridge;
  final ThemeMode initialThemeMode;
  final TeXSyncDensity initialDensity;

  @override
  State<TeXSyncApp> createState() => _TeXSyncAppState();
}

class _TeXSyncAppState extends State<TeXSyncApp> {
  late final TeXSyncController _controller;
  late ThemeMode _themeMode;
  late TeXSyncDensity _density;

  @override
  void initState() {
    super.initState();
    _themeMode = widget.initialThemeMode;
    _density = widget.initialDensity;
    _controller = TeXSyncController(bridge: widget.bridge);
    _controller.initialize();
  }

  @override
  void dispose() {
    _controller.dispose();
    super.dispose();
  }

  void _cycleThemeMode() {
    setState(() {
      _themeMode = switch (_themeMode) {
        ThemeMode.system => ThemeMode.light,
        ThemeMode.light => ThemeMode.dark,
        ThemeMode.dark => ThemeMode.system,
      };
    });
  }

  void _toggleDensity() {
    setState(() {
      _density = _density == TeXSyncDensity.compact
          ? TeXSyncDensity.regular
          : TeXSyncDensity.compact;
    });
  }

  Future<void> _openDensityDialog(BuildContext context) async {
    await showDialog<void>(
      context: context,
      builder: (dialogContext) {
        return AlertDialog(
          title: const Text('Apariencia y densidad M3'),
          content: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                'Tema actual: ${_themeMode.name} · Densidad: ${_density.name}',
              ),
              const SizedBox(height: TeXSyncSpacing.md),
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
                selected: {_density},
                onSelectionChanged: (selection) {
                  final next = selection.first;
                  if (next != _density) {
                    _toggleDensity();
                    Navigator.of(dialogContext).pop();
                  }
                },
              ),
            ],
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.of(dialogContext).pop(),
              child: const Text('Cerrar'),
            ),
          ],
        );
      },
    );
  }

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'TeXSync v4',
      debugShowCheckedModeBanner: false,
      themeMode: _themeMode,
      theme: TeXSyncTheme.light(density: _density),
      darkTheme: TeXSyncTheme.dark(density: _density),
      localizationsDelegates: const [
        GlobalMaterialLocalizations.delegate,
        GlobalWidgetsLocalizations.delegate,
        GlobalCupertinoLocalizations.delegate,
      ],
      supportedLocales: const [
        Locale('es'),
        Locale('en'),
      ],
      home: Builder(
        builder: (shellContext) => TeXSyncShellV2(
          controller: _controller,
          themeMode: _themeMode,
          onCycleThemeMode: _cycleThemeMode,
          onOpenSettings: () => _openDensityDialog(shellContext),
        ),
      ),
    );
  }
}
