import 'package:flutter/material.dart';
import '../../theme/texsync_theme.dart';

/// Estado real del núcleo Rust / puente FRB mostrado en la barra inferior.
enum TeXSyncCoreStatus {
  ready('Rust Core · SyncTeX activo'),
  busy('Rust Core · Compilando…'),
  uninitialized('Rust Core · Sin sesión'),
  error('Rust Core · Error FFI');

  const TeXSyncCoreStatus(this.label);
  final String label;
}

/// Barra de estado compacta de 28px fiel al prototipo v4.
/// Muestra información real del documento, estado del núcleo Rust y controles de zoom.
class TeXSyncStatusBar extends StatelessWidget {
  const TeXSyncStatusBar({
    super.key,
    required this.surfacePairLabel,
    required this.documentClassLabel,
    required this.paperSummaryLabel,
    required this.wordCount,
    required this.coreStatus,
    required this.zoomPercent,
    required this.onZoomOut,
    required this.onZoomReset,
    required this.onZoomIn,
    this.onCoreStatusTap,
  });

  final String surfacePairLabel;
  final String documentClassLabel;
  final String paperSummaryLabel;
  final int wordCount;
  final TeXSyncCoreStatus coreStatus;
  final int zoomPercent;

  final VoidCallback onZoomOut;
  final VoidCallback onZoomReset;
  final VoidCallback onZoomIn;
  final VoidCallback? onCoreStatusTap;

  Color _coreStatusColor(TeXSyncThemeTokens tokens) {
    switch (coreStatus) {
      case TeXSyncCoreStatus.ready:
        return const Color(0xFF10B981);
      case TeXSyncCoreStatus.busy:
        return tokens.accentPrimary;
      case TeXSyncCoreStatus.uninitialized:
        return tokens.textMuted;
      case TeXSyncCoreStatus.error:
        return const Color(0xFFEF4444);
    }
  }

  @override
  Widget build(BuildContext context) {
    final tokens = context.tsTokens;
    final statusColor = _coreStatusColor(tokens);

    return Container(
      height: tokens.statusBarHeight,
      decoration: BoxDecoration(
        color: tokens.bgChrome,
        border: Border(
          top: BorderSide(color: tokens.borderHairline, width: 1),
        ),
      ),
      padding: const EdgeInsets.symmetric(horizontal: 12),
      child: LayoutBuilder(
        builder: (context, constraints) {
          final bool compact = constraints.maxWidth < 760;

          return Row(
            children: [
              // --- BLOQUE IZQUIERDO ---
              Flexible(
                child: Row(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    Flexible(
                      child: Text(
                        surfacePairLabel,
                        overflow: TextOverflow.ellipsis,
                        style: TextStyle(
                          fontFamily: tokens.uiFontFamily,
                          fontSize: 11.5,
                          color: tokens.textSecondary,
                        ),
                      ),
                    ),
                    if (!compact) ...[
                      const SizedBox(width: 14),
                      Text(
                        documentClassLabel,
                        style: TextStyle(
                          fontFamily: tokens.codeFontFamily,
                          fontSize: 11,
                          color: tokens.textSecondary,
                        ),
                      ),
                      const SizedBox(width: 14),
                      Text(
                        paperSummaryLabel,
                        style: TextStyle(
                          fontFamily: tokens.uiFontFamily,
                          fontSize: 11.5,
                          color: tokens.textSecondary,
                        ),
                      ),
                    ],
                    const SizedBox(width: 14),
                    Text(
                      '$wordCount palabras',
                      style: TextStyle(
                        fontFamily: tokens.uiFontFamily,
                        fontSize: 11.5,
                        color: tokens.textSecondary,
                      ),
                    ),
                  ],
                ),
              ),

              const Spacer(),

              // --- BLOQUE DERECHO ---
              MouseRegion(
                cursor: onCoreStatusTap != null
                    ? SystemMouseCursors.click
                    : SystemMouseCursors.basic,
                child: GestureDetector(
                  onTap: onCoreStatusTap,
                  child: Row(
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      Container(
                        width: 6.5,
                        height: 6.5,
                        decoration: BoxDecoration(
                          color: statusColor,
                          shape: BoxShape.circle,
                        ),
                      ),
                      const SizedBox(width: 6),
                      Text(
                        coreStatus.label,
                        style: TextStyle(
                          fontFamily: tokens.uiFontFamily,
                          fontSize: 11.5,
                          fontWeight: FontWeight.w500,
                          color: statusColor,
                        ),
                      ),
                    ],
                  ),
                ),
              ),
              const SizedBox(width: 12),
              _ZoomIconButton(
                tokens: tokens,
                icon: Icons.remove_rounded,
                tooltip: 'Alejar',
                onTap: onZoomOut,
              ),
              Tooltip(
                message: 'Restablecer zoom al 100%',
                child: MouseRegion(
                  cursor: SystemMouseCursors.click,
                  child: GestureDetector(
                    onTap: onZoomReset,
                    child: Container(
                      width: 42,
                      height: 22,
                      alignment: Alignment.center,
                      child: Text(
                        '$zoomPercent%',
                        style: TextStyle(
                          fontFamily: tokens.codeFontFamily,
                          fontSize: 11,
                          fontWeight: FontWeight.w500,
                          color: tokens.textPrimary,
                        ),
                      ),
                    ),
                  ),
                ),
              ),
              _ZoomIconButton(
                tokens: tokens,
                icon: Icons.add_rounded,
                tooltip: 'Acercar',
                onTap: onZoomIn,
              ),
            ],
          );
        },
      ),
    );
  }
}

class _ZoomIconButton extends StatefulWidget {
  const _ZoomIconButton({
    required this.tokens,
    required this.icon,
    required this.tooltip,
    required this.onTap,
  });

  final TeXSyncThemeTokens tokens;
  final IconData icon;
  final String tooltip;
  final VoidCallback onTap;

  @override
  State<_ZoomIconButton> createState() => _ZoomIconButtonState();
}

class _ZoomIconButtonState extends State<_ZoomIconButton> {
  bool _hovered = false;

  @override
  Widget build(BuildContext context) {
    final t = widget.tokens;
    return Tooltip(
      message: widget.tooltip,
      child: MouseRegion(
        cursor: SystemMouseCursors.click,
        onEnter: (_) => setState(() => _hovered = true),
        onExit: (_) => setState(() => _hovered = false),
        child: GestureDetector(
          onTap: widget.onTap,
          child: Container(
            width: 22,
            height: 22,
            alignment: Alignment.center,
            decoration: BoxDecoration(
              color: _hovered ? t.bgSubtle : Colors.transparent,
              borderRadius: BorderRadius.circular(4),
            ),
            child: Icon(widget.icon, size: 13, color: t.textSecondary),
          ),
        ),
      ),
    );
  }
}
