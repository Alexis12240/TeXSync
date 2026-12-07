import 'package:flutter/material.dart';

/// Las 5 paletas oficiales de TeXSync (fieles a los prototipos v5/v6 y MainWindow.Appearance).
enum TeXSyncThemePreset {
  light('Claro', false),
  sepia('Sepia', false),
  charcoal('Carbón Cálido', true),
  slate('Pizarra Mate', true),
  espresso('Noche Cálida', true);

  const TeXSyncThemePreset(this.label, this.isDark);
  final String label;
  final bool isDark;
}

/// Los 5 colores de acento configurables desde Ajustes (v5).
enum TeXSyncAccent {
  cobalt('Azul Editorial', Color(0xFF1E40AF), Color(0xFF2563EB), Color(0xFFB9C7FB)),
  teal('Verde Petróleo', Color(0xFF0F766E), Color(0xFF0D9488), Color(0xFF5EEAD4)),
  amber('Ámbar Cálido', Color(0xFFB45309), Color(0xFFD97706), Color(0xFFFCD34D)),
  violet('Lavanda', Color(0xFF6D28D9), Color(0xFF7C3AED), Color(0xFFC4B5FD)),
  rose('Carmín Suave', Color(0xFFBE123C), Color(0xFFE11D48), Color(0xFFFDA4AF));

  const TeXSyncAccent(
    this.label,
    this.lightPrimary,
    this.lightHover,
    this.darkPrimary,
  );

  final String label;
  final Color lightPrimary;
  final Color lightHover;
  final Color darkPrimary;
}

/// Tokens semánticos de TeXSync v4 (superficies, papel, bordes, tipografía y métricas desktop).
@immutable
class TeXSyncThemeTokens extends ThemeExtension<TeXSyncThemeTokens> {
  const TeXSyncThemeTokens({
    required this.preset,
    required this.keepWhitePaper,
    required this.bgChrome,
    required this.bgSurface,
    required this.bgSubtle,
    required this.bgBar,
    required this.borderHairline,
    required this.textPrimary,
    required this.textSecondary,
    required this.textMuted,
    required this.accentPrimary,
    required this.accentSoft,
    required this.accentInk,
    required this.paperBg,
    required this.paperInk,
    required this.paperSub,
    required this.paperBorder,
    required this.ribbonShadow,
    required this.uiFontFamily,
    required this.docFontFamily,
    required this.codeFontFamily,
    required this.docFontSize,
    required this.codeFontSize,
    required this.topBarHeight,
    required this.paneHeaderHeight,
    required this.statusBarHeight,
    required this.leftSidebarWidth,
    required this.rightSidebarWidth,
  });

  final TeXSyncThemePreset preset;
  final bool keepWhitePaper;

  // Superficies del shell
  final Color bgChrome;
  final Color bgSurface;
  final Color bgSubtle;
  final Color bgBar;
  final Color borderHairline;

  // Texto
  final Color textPrimary;
  final Color textSecondary;
  final Color textMuted;

  // Acento
  final Color accentPrimary;
  final Color accentSoft;
  final Color accentInk;

  // Hoja de documento (Word / PDF / Diapositiva)
  final Color paperBg;
  final Color paperInk;
  final Color paperSub;
  final Color paperBorder;

  // Sombra de tarjeta Fluent Ribbon
  final List<BoxShadow> ribbonShadow;

  // Tipografía
  final String uiFontFamily;
  final String docFontFamily;
  final String codeFontFamily;
  final double docFontSize;
  final double codeFontSize;

  // Métricas exactas de v5/v6
  final double topBarHeight;
  final double paneHeaderHeight;
  final double statusBarHeight;
  final double leftSidebarWidth;
  final double rightSidebarWidth;

  bool get isDark => preset.isDark;

  static TeXSyncThemeTokens fromConfig({
    required TeXSyncThemePreset preset,
    TeXSyncAccent accent = TeXSyncAccent.cobalt,
    bool keepWhitePaper = true,
    String uiFontFamily = 'Inter',
    String docFontFamily = 'Newsreader',
    String codeFontFamily = 'JetBrains Mono',
    double docFontSize = 14.0,
    double codeFontSize = 12.5,
  }) {
    final bool isDark = preset.isDark;

    // Acento resuelto respetando la calidez de Sepia/Noche cuando se usa el acento por defecto.
    final Color accentPrimary;
    final Color accentInk;
    if (accent == TeXSyncAccent.cobalt && preset == TeXSyncThemePreset.sepia) {
      accentPrimary = const Color(0xFF524228);
      accentInk = const Color(0xFFFBF8F1);
    } else if (accent == TeXSyncAccent.cobalt && preset == TeXSyncThemePreset.espresso) {
      accentPrimary = const Color(0xFFF2CB9B);
      accentInk = const Color(0xFF1C1612);
    } else if (accent == TeXSyncAccent.cobalt && preset == TeXSyncThemePreset.slate) {
      accentPrimary = const Color(0xFFB9CDFF);
      accentInk = const Color(0xFF121721);
    } else if (isDark) {
      accentPrimary = accent.darkPrimary;
      accentInk = const Color(0xFF11131C);
    } else {
      accentPrimary = accent.lightPrimary;
      accentInk = const Color(0xFFFFFFFF);
    }

    final Color accentSoft = accentPrimary.withAlpha(isDark ? 36 : 26);

    late final Color bgChrome;
    late final Color bgSurface;
    late final Color bgSubtle;
    late final Color bgBar;
    late final Color borderHairline;
    late final Color textPrimary;
    late final Color textSecondary;
    late final Color textMuted;
    late final Color rawPaperBg;
    late final Color rawPaperInk;
    late final Color rawPaperSub;
    late final Color rawPaperBorder;

    switch (preset) {
      case TeXSyncThemePreset.light:
        bgChrome = const Color(0xFFF6F7F9);
        bgSurface = const Color(0xFFFFFFFF);
        bgSubtle = const Color(0xFFEEF0F4);
        bgBar = const Color(0xFFF0F2F6);
        borderHairline = const Color(0xFFE2E5EC);
        textPrimary = const Color(0xFF18181B);
        textSecondary = const Color(0xFF52525B);
        textMuted = const Color(0xFF71717A);
        rawPaperBg = const Color(0xFFFFFFFF);
        rawPaperInk = const Color(0xFF18181B);
        rawPaperSub = const Color(0xFF3F3F46);
        rawPaperBorder = const Color(0xFFD9DDE6);
        break;

      case TeXSyncThemePreset.sepia:
        bgChrome = const Color(0xFFF3EFE6);
        bgSurface = const Color(0xFFFBF8F1);
        bgSubtle = const Color(0xFFEAE3D5);
        bgBar = const Color(0xFFEFE9DD);
        borderHairline = const Color(0xFFDFD7C8);
        textPrimary = const Color(0xFF2B2620);
        textSecondary = const Color(0xFF5F574D);
        textMuted = const Color(0xFF7A7064);
        rawPaperBg = const Color(0xFFFCF9F2);
        rawPaperInk = const Color(0xFF2B2620);
        rawPaperSub = const Color(0xFF4E463D);
        rawPaperBorder = const Color(0xFFDFD7C8);
        break;

      case TeXSyncThemePreset.charcoal:
        bgChrome = const Color(0xFF19191B);
        bgSurface = const Color(0xFF202023);
        bgSubtle = const Color(0xFF2A2A2E);
        bgBar = const Color(0xFF1C1C1F);
        borderHairline = const Color(0xFF313136);
        textPrimary = const Color(0xFFE4E4E7);
        textSecondary = const Color(0xFFA1A1AA);
        textMuted = const Color(0xFF71717A);
        rawPaperBg = const Color(0xFF232327);
        rawPaperInk = const Color(0xFFE4E4E7);
        rawPaperSub = const Color(0xFFC4C4CC);
        rawPaperBorder = const Color(0xFF34343A);
        break;

      case TeXSyncThemePreset.slate:
        bgChrome = const Color(0xFF1F2329);
        bgSurface = const Color(0xFF262B33);
        bgSubtle = const Color(0xFF313742);
        bgBar = const Color(0xFF22272E);
        borderHairline = const Color(0xFF383F4B);
        textPrimary = const Color(0xFFD8DEE9);
        textSecondary = const Color(0xFF9AA5B8);
        textMuted = const Color(0xFF6E788A);
        rawPaperBg = const Color(0xFF2A303A);
        rawPaperInk = const Color(0xFFDCE2EC);
        rawPaperSub = const Color(0xFFB8C2D1);
        rawPaperBorder = const Color(0xFF3B4352);
        break;

      case TeXSyncThemePreset.espresso:
        bgChrome = const Color(0xFF1B1918);
        bgSurface = const Color(0xFF23201E);
        bgSubtle = const Color(0xFF2E2A27);
        bgBar = const Color(0xFF1F1C1A);
        borderHairline = const Color(0xFF3A3531);
        textPrimary = const Color(0xFFE7E2DC);
        textSecondary = const Color(0xFFA89F96);
        textMuted = const Color(0xFF7A726A);
        rawPaperBg = const Color(0xFF262320);
        rawPaperInk = const Color(0xFFEAE4DD);
        rawPaperSub = const Color(0xFFC7BEB5);
        rawPaperBorder = const Color(0xFF3D3733);
        break;
    }

    final bool forceWhitePaper = isDark && keepWhitePaper;
    final Color paperBg = forceWhitePaper ? const Color(0xFFFFFFFF) : rawPaperBg;
    final Color paperInk = forceWhitePaper ? const Color(0xFF18181B) : rawPaperInk;
    final Color paperSub = forceWhitePaper ? const Color(0xFF3F3F46) : rawPaperSub;
    final Color paperBorder = forceWhitePaper ? const Color(0xFFD9DDE6) : rawPaperBorder;

    final List<BoxShadow> ribbonShadow = isDark
        ? const [
            BoxShadow(
              color: Color(0x47000000),
              blurRadius: 10,
              offset: Offset(0, 2),
            ),
          ]
        : const [
            BoxShadow(
              color: Color(0x0F0F172A),
              blurRadius: 8,
              offset: Offset(0, 2),
            ),
            BoxShadow(
              color: Color(0x0A0F172A),
              blurRadius: 2,
              offset: Offset(0, 1),
            ),
          ];

    return TeXSyncThemeTokens(
      preset: preset,
      keepWhitePaper: keepWhitePaper,
      bgChrome: bgChrome,
      bgSurface: bgSurface,
      bgSubtle: bgSubtle,
      bgBar: bgBar,
      borderHairline: borderHairline,
      textPrimary: textPrimary,
      textSecondary: textSecondary,
      textMuted: textMuted,
      accentPrimary: accentPrimary,
      accentSoft: accentSoft,
      accentInk: accentInk,
      paperBg: paperBg,
      paperInk: paperInk,
      paperSub: paperSub,
      paperBorder: paperBorder,
      ribbonShadow: ribbonShadow,
      uiFontFamily: uiFontFamily,
      docFontFamily: docFontFamily,
      codeFontFamily: codeFontFamily,
      docFontSize: docFontSize,
      codeFontSize: codeFontSize,
      topBarHeight: 52.0,
      paneHeaderHeight: 36.0,
      statusBarHeight: 28.0,
      leftSidebarWidth: 224.0,
      rightSidebarWidth: 260.0,
    );
  }

  @override
  TeXSyncThemeTokens copyWith({
    TeXSyncThemePreset? preset,
    bool? keepWhitePaper,
    Color? bgChrome,
    Color? bgSurface,
    Color? bgSubtle,
    Color? bgBar,
    Color? borderHairline,
    Color? textPrimary,
    Color? textSecondary,
    Color? textMuted,
    Color? accentPrimary,
    Color? accentSoft,
    Color? accentInk,
    Color? paperBg,
    Color? paperInk,
    Color? paperSub,
    Color? paperBorder,
    List<BoxShadow>? ribbonShadow,
    String? uiFontFamily,
    String? docFontFamily,
    String? codeFontFamily,
    double? docFontSize,
    double? codeFontSize,
    double? topBarHeight,
    double? paneHeaderHeight,
    double? statusBarHeight,
    double? leftSidebarWidth,
    double? rightSidebarWidth,
  }) {
    return TeXSyncThemeTokens(
      preset: preset ?? this.preset,
      keepWhitePaper: keepWhitePaper ?? this.keepWhitePaper,
      bgChrome: bgChrome ?? this.bgChrome,
      bgSurface: bgSurface ?? this.bgSurface,
      bgSubtle: bgSubtle ?? this.bgSubtle,
      bgBar: bgBar ?? this.bgBar,
      borderHairline: borderHairline ?? this.borderHairline,
      textPrimary: textPrimary ?? this.textPrimary,
      textSecondary: textSecondary ?? this.textSecondary,
      textMuted: textMuted ?? this.textMuted,
      accentPrimary: accentPrimary ?? this.accentPrimary,
      accentSoft: accentSoft ?? this.accentSoft,
      accentInk: accentInk ?? this.accentInk,
      paperBg: paperBg ?? this.paperBg,
      paperInk: paperInk ?? this.paperInk,
      paperSub: paperSub ?? this.paperSub,
      paperBorder: paperBorder ?? this.paperBorder,
      ribbonShadow: ribbonShadow ?? this.ribbonShadow,
      uiFontFamily: uiFontFamily ?? this.uiFontFamily,
      docFontFamily: docFontFamily ?? this.docFontFamily,
      codeFontFamily: codeFontFamily ?? this.codeFontFamily,
      docFontSize: docFontSize ?? this.docFontSize,
      codeFontSize: codeFontSize ?? this.codeFontSize,
      topBarHeight: topBarHeight ?? this.topBarHeight,
      paneHeaderHeight: paneHeaderHeight ?? this.paneHeaderHeight,
      statusBarHeight: statusBarHeight ?? this.statusBarHeight,
      leftSidebarWidth: leftSidebarWidth ?? this.leftSidebarWidth,
      rightSidebarWidth: rightSidebarWidth ?? this.rightSidebarWidth,
    );
  }

  @override
  TeXSyncThemeTokens lerp(ThemeExtension<TeXSyncThemeTokens>? other, double t) {
    if (other is! TeXSyncThemeTokens) return this;
    return TeXSyncThemeTokens(
      preset: t < 0.5 ? preset : other.preset,
      keepWhitePaper: t < 0.5 ? keepWhitePaper : other.keepWhitePaper,
      bgChrome: Color.lerp(bgChrome, other.bgChrome, t)!,
      bgSurface: Color.lerp(bgSurface, other.bgSurface, t)!,
      bgSubtle: Color.lerp(bgSubtle, other.bgSubtle, t)!,
      bgBar: Color.lerp(bgBar, other.bgBar, t)!,
      borderHairline: Color.lerp(borderHairline, other.borderHairline, t)!,
      textPrimary: Color.lerp(textPrimary, other.textPrimary, t)!,
      textSecondary: Color.lerp(textSecondary, other.textSecondary, t)!,
      textMuted: Color.lerp(textMuted, other.textMuted, t)!,
      accentPrimary: Color.lerp(accentPrimary, other.accentPrimary, t)!,
      accentSoft: Color.lerp(accentSoft, other.accentSoft, t)!,
      accentInk: Color.lerp(accentInk, other.accentInk, t)!,
      paperBg: Color.lerp(paperBg, other.paperBg, t)!,
      paperInk: Color.lerp(paperInk, other.paperInk, t)!,
      paperSub: Color.lerp(paperSub, other.paperSub, t)!,
      paperBorder: Color.lerp(paperBorder, other.paperBorder, t)!,
      ribbonShadow: t < 0.5 ? ribbonShadow : other.ribbonShadow,
      uiFontFamily: t < 0.5 ? uiFontFamily : other.uiFontFamily,
      docFontFamily: t < 0.5 ? docFontFamily : other.docFontFamily,
      codeFontFamily: t < 0.5 ? codeFontFamily : other.codeFontFamily,
      docFontSize: lerpDouble(docFontSize, other.docFontSize, t),
      codeFontSize: lerpDouble(codeFontSize, other.codeFontSize, t),
      topBarHeight: lerpDouble(topBarHeight, other.topBarHeight, t),
      paneHeaderHeight: lerpDouble(paneHeaderHeight, other.paneHeaderHeight, t),
      statusBarHeight: lerpDouble(statusBarHeight, other.statusBarHeight, t),
      leftSidebarWidth: lerpDouble(leftSidebarWidth, other.leftSidebarWidth, t),
      rightSidebarWidth: lerpDouble(rightSidebarWidth, other.rightSidebarWidth, t),
    );
  }

  static double lerpDouble(double a, double b, double t) => a + (b - a) * t;
}

/// Acceso rápido desde cualquier widget: `context.tsTokens`.
extension TeXSyncThemeContext on BuildContext {
  TeXSyncThemeTokens get tsTokens =>
      Theme.of(this).extension<TeXSyncThemeTokens>() ??
      TeXSyncThemeTokens.fromConfig(preset: TeXSyncThemePreset.light);
}

/// Constructor de ThemeData compatible con Flutter >=3.24.0 (Material 3 + estética Fluent Editorial).
class TeXSyncTheme {
  static ThemeData build({
    TeXSyncThemePreset preset = TeXSyncThemePreset.light,
    TeXSyncAccent accent = TeXSyncAccent.cobalt,
    bool keepWhitePaper = true,
    String uiFontFamily = 'Inter',
    String docFontFamily = 'Newsreader',
    String codeFontFamily = 'JetBrains Mono',
    double docFontSize = 14.0,
    double codeFontSize = 12.5,
  }) {
    final tokens = TeXSyncThemeTokens.fromConfig(
      preset: preset,
      accent: accent,
      keepWhitePaper: keepWhitePaper,
      uiFontFamily: uiFontFamily,
      docFontFamily: docFontFamily,
      codeFontFamily: codeFontFamily,
      docFontSize: docFontSize,
      codeFontSize: codeFontSize,
    );

    final brightness = preset.isDark ? Brightness.dark : Brightness.light;
    final colorScheme = ColorScheme(
      brightness: brightness,
      primary: tokens.accentPrimary,
      onPrimary: tokens.accentInk,
      primaryContainer: tokens.accentSoft,
      onPrimaryContainer: tokens.accentPrimary,
      secondary: tokens.textSecondary,
      onSecondary: tokens.bgSurface,
      error: preset.isDark ? const Color(0xFFF87171) : const Color(0xFFDC2626),
      onError: Colors.white,
      surface: tokens.bgSurface,
      onSurface: tokens.textPrimary,
      surfaceContainerLowest: tokens.bgSurface,
      surfaceContainerLow: tokens.bgChrome,
      surfaceContainer: tokens.bgBar,
      surfaceContainerHigh: tokens.bgSubtle,
      outline: tokens.borderHairline,
      outlineVariant: tokens.borderHairline,
    );

    final baseTextTheme = TextTheme(
      titleMedium: TextStyle(
        fontFamily: uiFontFamily,
        fontSize: 14,
        fontWeight: FontWeight.w600,
        color: tokens.textPrimary,
      ),
      titleSmall: TextStyle(
        fontFamily: uiFontFamily,
        fontSize: 13,
        fontWeight: FontWeight.w600,
        color: tokens.textPrimary,
      ),
      bodyMedium: TextStyle(
        fontFamily: uiFontFamily,
        fontSize: 13,
        fontWeight: FontWeight.w400,
        color: tokens.textPrimary,
      ),
      bodySmall: TextStyle(
        fontFamily: uiFontFamily,
        fontSize: 12,
        fontWeight: FontWeight.w400,
        color: tokens.textSecondary,
      ),
      labelMedium: TextStyle(
        fontFamily: uiFontFamily,
        fontSize: 11.5,
        fontWeight: FontWeight.w500,
        color: tokens.textSecondary,
      ),
      labelSmall: TextStyle(
        fontFamily: uiFontFamily,
        fontSize: 10.5,
        fontWeight: FontWeight.w500,
        color: tokens.textMuted,
      ),
    );

    return ThemeData(
      useMaterial3: true,
      brightness: brightness,
      fontFamily: uiFontFamily,
      colorScheme: colorScheme,
      scaffoldBackgroundColor: tokens.bgChrome,
      canvasColor: tokens.bgSurface,
      textTheme: baseTextTheme,
      visualDensity: VisualDensity.compact,
      dividerTheme: DividerThemeData(
        color: tokens.borderHairline,
        thickness: 1,
        space: 1,
      ),
      tooltipTheme: TooltipThemeData(
        waitDuration: const Duration(milliseconds: 450),
        textStyle: TextStyle(
          fontFamily: uiFontFamily,
          fontSize: 11.5,
          color: preset.isDark ? const Color(0xFF18181B) : Colors.white,
        ),
        decoration: BoxDecoration(
          color: preset.isDark ? const Color(0xFFE4E4E7) : const Color(0xFF18181B),
          borderRadius: BorderRadius.circular(6),
        ),
      ),
      scrollbarTheme: ScrollbarThemeData(
        thickness: WidgetStateProperty.all(6),
        radius: const Radius.circular(999),
        thumbColor: WidgetStateProperty.all(tokens.textMuted.withAlpha(108)),
      ),
      extensions: <ThemeExtension<dynamic>>[tokens],
    );
  }
}

/// Controlador reactivo de apariencia (5 temas, 5 acentos, papel blanco y fuentes).
class TeXSyncThemeController extends ChangeNotifier {
  TeXSyncThemePreset _preset = TeXSyncThemePreset.light;
  TeXSyncAccent _accent = TeXSyncAccent.cobalt;
  bool _keepWhitePaper = true;
  String _docFontFamily = 'Newsreader';
  String _codeFontFamily = 'JetBrains Mono';
  double _docFontSize = 14.0;
  double _codeFontSize = 12.5;

  TeXSyncThemePreset get preset => _preset;
  TeXSyncAccent get accent => _accent;
  bool get keepWhitePaper => _keepWhitePaper;
  String get docFontFamily => _docFontFamily;
  String get codeFontFamily => _codeFontFamily;
  double get docFontSize => _docFontSize;
  double get codeFontSize => _codeFontSize;

  ThemeData get themeData => TeXSyncTheme.build(
        preset: _preset,
        accent: _accent,
        keepWhitePaper: _keepWhitePaper,
        docFontFamily: _docFontFamily,
        codeFontFamily: _codeFontFamily,
        docFontSize: _docFontSize,
        codeFontSize: _codeFontSize,
      );

  void setPreset(TeXSyncThemePreset value) {
    if (_preset == value) return;
    _preset = value;
    notifyListeners();
  }

  void setAccent(TeXSyncAccent value) {
    if (_accent == value) return;
    _accent = value;
    notifyListeners();
  }

  void setKeepWhitePaper(bool value) {
    if (_keepWhitePaper == value) return;
    _keepWhitePaper = value;
    notifyListeners();
  }

  void setDocFont(String family, {double? size}) {
    _docFontFamily = family;
    if (size != null) _docFontSize = size;
    notifyListeners();
  }

  void setCodeFont(String family, {double? size}) {
    _codeFontFamily = family;
    if (size != null) _codeFontSize = size;
    notifyListeners();
  }
}