import 'package:flutter/material.dart';

/// Densidad de interfaz para escritorio en TeXSync v4.
enum TeXSyncDensity {
  compact,
  regular,
}

/// Constantes de espaciado, radios y dimensiones de la carcasa de escritorio.
abstract final class TeXSyncSpacing {
  static const double xs = 4.0;
  static const double sm = 8.0;
  static const double md = 12.0;
  static const double lg = 16.0;
  static const double xl = 24.0;
  static const double xxl = 32.0;

  static const double topBarHeight = 48.0;
  static const double ribbonTabHeight = 32.0;
  static const double ribbonToolbarHeight = 52.0;
  static const double statusBarHeight = 28.0;
  static const double railWidth = 68.0;
  static const double sidePanelWidth = 264.0;
  static const double slideStripWidth = 196.0;

  static const double radiusSm = 6.0;
  static const double radiusMd = 10.0;
  static const double radiusLg = 16.0;
}

/// Fábrica de temas Material Design 3 (`useMaterial3: true`) para TeXSync v4.
abstract final class TeXSyncTheme {
  /// Semilla cromática principal (azul técnico sobrio para entornos académicos).
  static const Color defaultSeedColor = Color(0xFF1A56DB);

  /// Estilo monoespaciado reutilizable para código LaTeX, BibTeX y telemetría.
  static TextStyle monospaceStyle(
    BuildContext context, {
    double fontSize = 13.0,
    FontWeight fontWeight = FontWeight.w400,
    Color? color,
    double height = 1.45,
  }) {
    final scheme = Theme.of(context).colorScheme;
    return TextStyle(
      fontFamily: 'JetBrains Mono',
      fontFamilyFallback: const ['Consolas', 'Fira Code', 'Menlo', 'monospace'],
      fontSize: fontSize,
      fontWeight: fontWeight,
      color: color ?? scheme.onSurface,
      height: height,
      fontFeatures: const [FontFeature.tabularFigures()],
    );
  }

  static ThemeData light({
    TeXSyncDensity density = TeXSyncDensity.compact,
    Color seedColor = defaultSeedColor,
  }) {
    final colorScheme = ColorScheme.fromSeed(
      seedColor: seedColor,
      brightness: Brightness.light,
    );
    return _buildTheme(colorScheme, density);
  }

  static ThemeData dark({
    TeXSyncDensity density = TeXSyncDensity.compact,
    Color seedColor = defaultSeedColor,
  }) {
    final colorScheme = ColorScheme.fromSeed(
      seedColor: seedColor,
      brightness: Brightness.dark,
    );
    return _buildTheme(colorScheme, density);
  }

  static VisualDensity _visualDensityFor(TeXSyncDensity density) {
    return switch (density) {
      TeXSyncDensity.compact =>
        const VisualDensity(horizontal: -2.0, vertical: -2.0),
      TeXSyncDensity.regular => VisualDensity.standard,
    };
  }

  static ThemeData _buildTheme(
    ColorScheme colorScheme,
    TeXSyncDensity density,
  ) {
    final isCompact = density == TeXSyncDensity.compact;
    final baseText = colorScheme.brightness == Brightness.dark
        ? Typography.material2021().white
        : Typography.material2021().black;

    final textTheme = baseText.copyWith(
      headlineSmall: baseText.headlineSmall?.copyWith(
        fontSize: isCompact ? 18 : 20,
        fontWeight: FontWeight.w600,
        letterSpacing: -0.2,
      ),
      titleMedium: baseText.titleMedium?.copyWith(
        fontSize: isCompact ? 14 : 15,
        fontWeight: FontWeight.w600,
      ),
      titleSmall: baseText.titleSmall?.copyWith(
        fontSize: isCompact ? 12.5 : 13.5,
        fontWeight: FontWeight.w600,
      ),
      bodyMedium: baseText.bodyMedium?.copyWith(
        fontSize: isCompact ? 13 : 14,
        height: 1.4,
      ),
      bodySmall: baseText.bodySmall?.copyWith(
        fontSize: isCompact ? 11.5 : 12.5,
        color: colorScheme.onSurfaceVariant,
      ),
      labelLarge: baseText.labelLarge?.copyWith(
        fontSize: isCompact ? 12.5 : 13.5,
        fontWeight: FontWeight.w500,
      ),
      labelMedium: baseText.labelMedium?.copyWith(
        fontSize: isCompact ? 11.5 : 12.0,
        fontWeight: FontWeight.w500,
      ),
      labelSmall: baseText.labelSmall?.copyWith(
        fontSize: 10.5,
        fontWeight: FontWeight.w500,
        letterSpacing: 0.2,
      ),
    );

    return ThemeData(
      useMaterial3: true,
      colorScheme: colorScheme,
      visualDensity: _visualDensityFor(density),
      textTheme: textTheme,
      scaffoldBackgroundColor: colorScheme.surface,
      dividerTheme: DividerThemeData(
        color: colorScheme.outlineVariant.withValues(alpha: 0.7),
        thickness: 1,
        space: 1,
      ),
      navigationRailTheme: NavigationRailThemeData(
        backgroundColor: colorScheme.surfaceContainerLow,
        indicatorColor: colorScheme.secondaryContainer,
        selectedIconTheme: IconThemeData(
          color: colorScheme.onSecondaryContainer,
          size: 20,
        ),
        unselectedIconTheme: IconThemeData(
          color: colorScheme.onSurfaceVariant,
          size: 20,
        ),
        selectedLabelTextStyle: textTheme.labelSmall?.copyWith(
          color: colorScheme.onSurface,
          fontWeight: FontWeight.w600,
        ),
        unselectedLabelTextStyle: textTheme.labelSmall?.copyWith(
          color: colorScheme.onSurfaceVariant,
        ),
      ),
      segmentedButtonTheme: SegmentedButtonThemeData(
        style: ButtonStyle(
          visualDensity: _visualDensityFor(density),
          padding: WidgetStatePropertyAll(
            EdgeInsets.symmetric(
              horizontal: isCompact ? 10 : 14,
              vertical: isCompact ? 6 : 8,
            ),
          ),
          textStyle: WidgetStatePropertyAll(textTheme.labelMedium),
          shape: WidgetStatePropertyAll(
            RoundedRectangleBorder(
              borderRadius: BorderRadius.circular(TeXSyncSpacing.radiusMd),
            ),
          ),
        ),
      ),
      inputDecorationTheme: InputDecorationTheme(
        filled: true,
        fillColor: colorScheme.surfaceContainerHighest.withValues(alpha: 0.45),
        isDense: isCompact,
        contentPadding: EdgeInsets.symmetric(
          horizontal: TeXSyncSpacing.md,
          vertical: isCompact ? 8 : 11,
        ),
        border: OutlineInputBorder(
          borderRadius: BorderRadius.circular(TeXSyncSpacing.radiusSm),
          borderSide: BorderSide(color: colorScheme.outlineVariant),
        ),
        enabledBorder: OutlineInputBorder(
          borderRadius: BorderRadius.circular(TeXSyncSpacing.radiusSm),
          borderSide: BorderSide(color: colorScheme.outlineVariant),
        ),
        focusedBorder: OutlineInputBorder(
          borderRadius: BorderRadius.circular(TeXSyncSpacing.radiusSm),
          borderSide: BorderSide(color: colorScheme.primary, width: 1.5),
        ),
      ),
      cardTheme: CardThemeData(
        elevation: 0,
        color: colorScheme.surfaceContainerLow,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(TeXSyncSpacing.radiusMd),
          side: BorderSide(
            color: colorScheme.outlineVariant.withValues(alpha: 0.6),
          ),
        ),
        margin: EdgeInsets.zero,
      ),
      dialogTheme: DialogThemeData(
        backgroundColor: colorScheme.surfaceContainerHigh,
        surfaceTintColor: Colors.transparent,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(TeXSyncSpacing.radiusLg),
        ),
      ),
      tooltipTheme: TooltipThemeData(
        waitDuration: const Duration(milliseconds: 450),
        textStyle: textTheme.labelSmall?.copyWith(
          color: colorScheme.onInverseSurface,
        ),
        decoration: BoxDecoration(
          color: colorScheme.inverseSurface,
          borderRadius: BorderRadius.circular(TeXSyncSpacing.radiusSm),
        ),
      ),
      chipTheme: ChipThemeData(
        side: BorderSide(color: colorScheme.outlineVariant),
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(TeXSyncSpacing.radiusSm),
        ),
      ),
    );
  }
}
