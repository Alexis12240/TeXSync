import 'package:flutter/material.dart';

import 'dialogs/settings_dialog.dart';
import 'shell/texsync_shell.dart';
import 'theme/m3_theme.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  runApp(const TeXSyncApp());
}

/// Punto de entrada de TeXSync v4 para escritorio con Material Design 3 adaptativo.
class TeXSyncApp extends StatefulWidget {
  const TeXSyncApp({super.key});

  @override
  State<TeXSyncApp> createState() => _TeXSyncAppState();
}

class _TeXSyncAppState extends State<TeXSyncApp> {
  ThemeMode _themeMode = ThemeMode.system;
  TeXSyncDensity _density = TeXSyncDensity.compact;
  TeXSyncSettings _settings = const TeXSyncSettings();

  void _cycleThemeMode() {
    setState(() {
      _themeMode = switch (_themeMode) {
        ThemeMode.system => ThemeMode.light,
        ThemeMode.light => ThemeMode.dark,
        ThemeMode.dark => ThemeMode.system,
      };
    });
  }

  void _updateSettings(TeXSyncSettings updated) {
    setState(() {
      _settings = updated;
      _themeMode = updated.themeMode;
      _density = updated.density;
    });
  }

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'TeXSync v4',
      debugShowCheckedModeBanner: false,
      themeMode: _themeMode,
      theme: TeXSyncTheme.light(density: _density),
      darkTheme: TeXSyncTheme.dark(density: _density),
      home: TeXSyncShell(
        themeMode: _themeMode,
        settings: _settings,
        onCycleThemeMode: _cycleThemeMode,
        onSettingsChanged: _updateSettings,
      ),
    );
  }
}
