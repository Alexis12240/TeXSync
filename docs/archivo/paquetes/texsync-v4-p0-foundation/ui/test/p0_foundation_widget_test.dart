// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

/// Pruebas de widgets y gestión de recursos Flutter para **P0 Foundation** (`P0.6`).
///
/// # Ejecución
/// ```bash
/// cd ui && flutter test test/p0_foundation_widget_test.dart
/// ```
///
/// # Cobertura
/// 1. Arranque de `TeXSyncShellV2` con puente Rust desconectado: muestra estado explícito de
///    indisponibilidad, 0 datos demo falsos y 0 telemetría simulada con `Random`.
/// 2. Cambio de visor mediante `SegmentedButton` y atajos de teclado (`Ctrl+1`..`Ctrl+4`,
///    `Ctrl+Z`, `Ctrl+Y`).
/// 3. `DisplayListPainterV2` libera su caché de `TextPainter` al invocar `dispose()` y
///    desacopla el repintado de texto del estado de hover.

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';

import 'package:texsync_ui/bridge/texsync_bridge_client.dart';
import 'package:texsync_ui/canvas/display_list_painter_v2.dart';
import 'package:texsync_ui/models/display_list.dart';
import 'package:texsync_ui/shell/texsync_shell_v2.dart';

/// Envoltura mínima con `MaterialApp` para montar `TeXSyncShellV2` en un viewport de escritorio.
Widget _buildDesktopHarness({
  required TeXSyncBridgeClient bridgeClient,
  ThemeMode themeMode = ThemeMode.light,
}) {
  return MaterialApp(
    themeMode: themeMode,
    theme: ThemeData(useMaterial3: true),
    home: SizedBox(
      width: 1440,
      height: 900,
      child: TeXSyncShellV2(
        bridgeClient: bridgeClient,
        themeMode: themeMode,
        onCycleThemeMode: () {},
      ),
    ),
  );
}

void main() {
  group('P0.6 — TeXSyncShellV2 con puente Rust no conectado', () {
    testWidgets(
      'muestra estado explicito de indisponibilidad sin datos demo falsos',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        final disconnectedBridge = TeXSyncBridgeClient.disconnected();
        await tester.pumpWidget(
          _buildDesktopHarness(bridgeClient: disconnectedBridge),
        );
        await tester.pumpAndSettle();

        // Debe informar de forma transparente que el puente nativo Rust no está conectado.
        final unavailableFinder = find.byKey(
          const ValueKey<String>('bridge_unavailable_banner'),
        );
        expect(
          unavailableFinder,
          findsOneWidget,
          reason: 'Debe existir un indicador explícito de puente Rust no conectado',
        );

        // Regresión P0.5: 0 archivos/citas/avisos falsos del prototipo demo.
        const forbiddenDemoStrings = <String>[
          'Control_PID.docx',
          'Arquitectura_v4.pptx',
          'modo demo sin FFI compilado',
          'ogata2010',
          'astrom2006',
          'franklin2019',
        ];
        for (final demoText in forbiddenDemoStrings) {
          expect(
            find.textContaining(demoText),
            findsNothing,
            reason: 'No debe renderizarse el dato demo falso "$demoText"',
          );
        }
      },
    );

    testWidgets(
      'mantiene telemetria inactiva sin oscilacion simulada por Random tras avanzar el reloj',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        final disconnectedBridge = TeXSyncBridgeClient.disconnected();
        await tester.pumpWidget(
          _buildDesktopHarness(bridgeClient: disconnectedBridge),
        );
        await tester.pump();

        final telemetryKey = const ValueKey<String>('status_telemetry_readout');
        expect(find.byKey(telemetryKey), findsOneWidget);

        final Text beforeWidget = tester.widget<Text>(find.byKey(telemetryKey));
        final String beforeSnapshot = beforeWidget.data ?? '';

        // En el prototipo anterior, un Timer.periodic(2s) con Random(42) alteraba CST/IR/FPS.
        await tester.pump(const Duration(seconds: 6));

        final Text afterWidget = tester.widget<Text>(find.byKey(telemetryKey));
        final String afterSnapshot = afterWidget.data ?? '';

        expect(
          afterSnapshot,
          equals(beforeSnapshot),
          reason: 'La telemetría no debe variar artificialmente sin sesiones Rust activas',
        );
        expect(
          afterSnapshot.contains('59.'),
          isFalse,
          reason: 'No debe mostrar FPS simulados (59.x) con el puente desconectado',
        );
      },
    );

    testWidgets(
      'no emite notificaciones de exito falsas al intentar exportar sin puente conectado',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        final disconnectedBridge = TeXSyncBridgeClient.disconnected();
        await tester.pumpWidget(
          _buildDesktopHarness(bridgeClient: disconnectedBridge),
        );
        await tester.pumpAndSettle();

        final exportBtn = find.byKey(const ValueKey<String>('action_export_pdf'));
        if (exportBtn.evaluate().isNotEmpty) {
          await tester.tap(exportBtn);
          await tester.pumpAndSettle();
          expect(
            find.textContaining('exportado correctamente'),
            findsNothing,
            reason: 'Nunca debe simular éxito de exportación cuando el puente FFI no está activo',
          );
        }
      },
    );
  });

  group('P0.6 — Navegación de visores por SegmentedButton y atajos de teclado', () {
    testWidgets(
      'cambia entre LaTeX, Word, PowerPoint y PDF mediante SegmentedButton',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        await tester.pumpWidget(
          _buildDesktopHarness(bridgeClient: TeXSyncBridgeClient.disconnected()),
        );
        await tester.pumpAndSettle();

        final segmentedFinder = find.byType(SegmentedButton<TeXSyncViewerMode>);
        expect(segmentedFinder, findsOneWidget);

        for (final mode in TeXSyncViewerMode.values) {
          await tester.tap(find.text(mode.label).first);
          await tester.pumpAndSettle();

          final SegmentedButton<TeXSyncViewerMode> btn =
              tester.widget<SegmentedButton<TeXSyncViewerMode>>(segmentedFinder);
          expect(
            btn.selected,
            contains(mode),
            reason: 'El SegmentedButton debe reflejar el visor ${mode.label}',
          );
        }
      },
    );

    testWidgets(
      'cambia de visor con atajos de teclado Ctrl+1 a Ctrl+4',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        await tester.pumpWidget(
          _buildDesktopHarness(bridgeClient: TeXSyncBridgeClient.disconnected()),
        );
        await tester.pumpAndSettle();

        final segmentedFinder = find.byType(SegmentedButton<TeXSyncViewerMode>);
        final shortcuts = <(LogicalKeyboardKey, TeXSyncViewerMode)>[
          (LogicalKeyboardKey.digit1, TeXSyncViewerMode.latex),
          (LogicalKeyboardKey.digit2, TeXSyncViewerMode.word),
          (LogicalKeyboardKey.digit3, TeXSyncViewerMode.powerpoint),
          (LogicalKeyboardKey.digit4, TeXSyncViewerMode.pdf),
        ];

        for (final (digitKey, expectedMode) in shortcuts) {
          await tester.sendKeyDownEvent(LogicalKeyboardKey.controlLeft);
          await tester.sendKeyDownEvent(digitKey);
          await tester.sendKeyUpEvent(digitKey);
          await tester.sendKeyUpEvent(LogicalKeyboardKey.controlLeft);
          await tester.pumpAndSettle();

          final SegmentedButton<TeXSyncViewerMode> btn =
              tester.widget<SegmentedButton<TeXSyncViewerMode>>(segmentedFinder);
          expect(
            btn.selected,
            contains(expectedMode),
            reason: 'El atajo Ctrl+${digitKey.keyLabel} debe activar ${expectedMode.label}',
          );
        }
      },
    );

    testWidgets(
      'procesa atajos Ctrl+Z y Ctrl+Y sin lanzar excepciones con puente desconectado',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        await tester.pumpWidget(
          _buildDesktopHarness(bridgeClient: TeXSyncBridgeClient.disconnected()),
        );
        await tester.pumpAndSettle();

        await tester.sendKeyDownEvent(LogicalKeyboardKey.controlLeft);
        await tester.sendKeyDownEvent(LogicalKeyboardKey.keyZ);
        await tester.sendKeyUpEvent(LogicalKeyboardKey.keyZ);
        await tester.sendKeyDownEvent(LogicalKeyboardKey.keyY);
        await tester.sendKeyUpEvent(LogicalKeyboardKey.keyY);
        await tester.sendKeyUpEvent(LogicalKeyboardKey.controlLeft);
        await tester.pumpAndSettle();

        expect(tester.takeException(), isNull);
      },
    );
  });

  group('P0.6 — DisplayListPainterV2 y liberación de caché TextPainter', () {
    DisplayPageDto _samplePage() {
      return DisplayPageDto(
        pageIndex: 0,
        widthPt: 595.0,
        heightPt: 842.0,
        backgroundColor: 0xFFFFFFFF,
        commands: <DrawCommandDto>[
          DrawCommandDto.text(
            nodeId: 'n-title',
            x: 72.0,
            y: 72.0,
            width: 451.0,
            height: 24.0,
            text: 'Control PID con acentos UTF-8: áéíóúñ',
            fontSizePt: 14.0,
          ),
          DrawCommandDto.text(
            nodeId: 'n-body',
            x: 72.0,
            y: 110.0,
            width: 451.0,
            height: 18.0,
            text: 'Validación de caché LRU de TextPainter en P0.6.',
            fontSizePt: 11.0,
          ),
        ],
      );
    }

    testWidgets(
      'DisplayListPainterV2 puebla la cache de TextPainter al pintar y la libera en dispose()',
      (WidgetTester tester) async {
        final cache = DisplayListTextPainterCache(maxEntries: 64);
        final page = _samplePage();

        final painter = DisplayListPainterV2(
          page: page,
          mode: DocumentModeDto.word,
          textCache: cache,
        );

        await tester.pumpWidget(
          MaterialApp(
            home: Center(
              child: CustomPaint(
                size: const Size(595, 842),
                painter: painter,
              ),
            ),
          ),
        );
        await tester.pump();

        expect(
          cache.length,
          greaterThanOrEqualTo(2),
          reason: 'Pintar dos comandos de texto debe almacenar entradas en la caché LRU',
        );
        expect(cache.isDisposed, isFalse);

        // Liberar recursos y verificar que no quedan TextPainter retenidos en memoria Skia.
        painter.dispose();

        expect(
          cache.length,
          equals(0),
          reason: 'dispose() debe liberar y vaciar todos los TextPainter en caché',
        );
        expect(cache.isDisposed, isTrue);
      },
    );

    test(
      'DisplayListPainterV2 evita repintado de texto cuando pagina y zoom no cambian',
      () {
        final cache = DisplayListTextPainterCache(maxEntries: 64);
        final page = _samplePage();

        final painterA = DisplayListPainterV2(
          page: page,
          mode: DocumentModeDto.word,
          zoom: 1.0,
          textCache: cache,
        );
        final painterB = DisplayListPainterV2(
          page: page,
          mode: DocumentModeDto.word,
          zoom: 1.0,
          textCache: cache,
        );

        expect(
          painterB.shouldRepaint(painterA),
          isFalse,
          reason: 'El lienzo de texto no debe repintarse si page, mode y zoom son idénticos',
        );

        painterA.dispose();
        painterB.dispose();
      },
    );
  });
}
