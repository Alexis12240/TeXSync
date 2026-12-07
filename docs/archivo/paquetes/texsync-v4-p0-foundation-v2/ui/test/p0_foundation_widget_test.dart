// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

/// Pruebas de widgets, conflictos de revisión y gestión de recursos Flutter
/// para **P0 Foundation v2** (Etapa F).
///
/// # Ejecución
/// ```bash
/// cd ui && flutter test --no-pub test/p0_foundation_widget_test.dart
/// ```
///
/// # Cobertura
/// 1. Firma alineada 100 % con `TeXSyncShellV2(controller: TeXSyncController(...), ...)`.
/// 2. Arranque con `UnattachedTeXSyncBridge`: banner explícito de indisponibilidad,
///    0 datos demo falsos y 0 telemetría simulada (`Sin telemetría Rust`).
/// 3. Navegación de visores mediante `SegmentedButton` y atajos (`Ctrl+1`..`Ctrl+4`,
///    `Ctrl+Z`, `Ctrl+Y`).
/// 4. Apertura por ruta absoluta Windows/Unicode vía `openUserFile(absolutePath: ...)`
///    y manejo explícito de `RevisionConflictException` en `saveCurrentDocument()`.
/// 5. Disposición limpia de `DisplayPageCanvasV2` / `StaticPagePainter` y liberación
///    del caché LRU `BoundedTextPainterCache` (`dispose()`).

import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';

import 'package:texsync_ui/bridge/texsync_bridge_contract.dart';
import 'package:texsync_ui/canvas/display_list_painter_v2.dart';
import 'package:texsync_ui/models/display_list.dart';
import 'package:texsync_ui/shell/texsync_shell_v2.dart';
import 'package:texsync_ui/state/texsync_controller.dart';
import 'package:texsync_ui/theme/m3_theme.dart';

/// Envoltura mínima con `MaterialApp` para montar `TeXSyncShellV2` en un viewport de escritorio.
Widget _buildDesktopHarness({
  required TeXSyncController controller,
  ThemeMode themeMode = ThemeMode.light,
}) {
  return MaterialApp(
    themeMode: themeMode,
    theme: TeXSyncTheme.light(),
    darkTheme: TeXSyncTheme.dark(),
    home: SizedBox(
      width: 1440,
      height: 900,
      child: TeXSyncShellV2(
        controller: controller,
        themeMode: themeMode,
        onCycleThemeMode: () {},
      ),
    ),
  );
}

/// Doble de pruebas en memoria que simula un puente Rust conectado con
/// soporte para `openUserFile` y disparo controlado de `RevisionConflictException`.
class _FakeConnectedBridge implements TeXSyncCoreBridge {
  _FakeConnectedBridge({this.triggerRevisionConflictOnSave = false});

  bool triggerRevisionConflictOnSave;
  String? lastOpenedAbsolutePath;
  String? lastSavedAbsolutePath;
  int? lastSavedExpectedRevision;
  String? lastSavedExpectedHash;

  @override
  BridgeCapabilityState get capabilityState => BridgeCapabilityState.connected;

  @override
  BridgeStatus get status => const BridgeStatus.connected();

  @override
  Future<SessionSummaryDto> openUserFile({required String absolutePath}) async {
    lastOpenedAbsolutePath = absolutePath;
    return const SessionSummaryDto(
      sessionId: 'sess-win-1',
      title: 'capítulo_1.tex',
      nodeCount: 2,
      revision: 3,
      pageCount: 1,
      canUndo: false,
      canRedo: false,
      contentHash: 'sha256:abc123',
    );
  }

  @override
  Future<SaveAtomicResultDto> saveDocumentAtomic({
    required String sessionId,
    required String absolutePath,
    required int expectedRevision,
    String? expectedHash,
  }) async {
    lastSavedAbsolutePath = absolutePath;
    lastSavedExpectedRevision = expectedRevision;
    lastSavedExpectedHash = expectedHash;

    if (triggerRevisionConflictOnSave) {
      throw RevisionConflictException(
        sessionId: sessionId,
        absolutePath: absolutePath,
        expectedRevision: expectedRevision,
        actualRevision: expectedRevision + 2,
        expectedHash: expectedHash,
        actualHash: 'sha256:external999',
        detail: 'El archivo fue modificado externamente en disco.',
      );
    }

    return SaveAtomicResultDto(
      absolutePath: absolutePath,
      savedRevision: expectedRevision + 1,
      bytesWritten: 128,
      contentHash: 'sha256:saved456',
      backupPath: '$absolutePath.texsync.bak',
    );
  }

  @override
  Future<CompileLatexResultDto> compileLatex({
    required String sessionId,
    required String engine,
  }) async =>
      CompileLatexResultDto(
        success: true,
        engine: engine,
        elapsedMs: 12.0,
        synctexAvailable: true,
      );

  @override
  Future<SyncTexPdfTargetDto?> synctexForward({
    required String sessionId,
    required String file,
    required int line,
  }) async =>
      const SyncTexPdfTargetDto(page: 1, xPt: 72.0, yPt: 120.0);

  @override
  Future<SyncTexSourceTargetDto?> synctexReverse({
    required String sessionId,
    required int page,
    required double xPt,
    required double yPt,
  }) async =>
      const SyncTexSourceTargetDto(file: 'capítulo_1.tex', line: 12);

  @override
  Future<SessionSummaryDto> openLatex({
    required String latexSource,
    required TargetFormatDto format,
  }) async =>
      const SessionSummaryDto(
        sessionId: 'sess-tex-1',
        title: 'Documento.tex',
        nodeCount: 1,
        revision: 1,
        pageCount: 1,
        canUndo: false,
        canRedo: false,
      );

  @override
  Future<SessionSummaryDto> applyTextEdit({
    required String sessionId,
    required TextEditRequestDto edit,
  }) async =>
      const SessionSummaryDto(
        sessionId: 'sess-win-1',
        title: 'capítulo_1.tex',
        nodeCount: 2,
        revision: 4,
        pageCount: 1,
        canUndo: true,
        canRedo: false,
      );

  @override
  Future<String> emitLatex({required String sessionId}) async =>
      r'\section{Control PID}';

  @override
  Future<SessionSummaryDto> undo({required String sessionId}) async =>
      const SessionSummaryDto(
        sessionId: 'sess-win-1',
        title: 'capítulo_1.tex',
        nodeCount: 2,
        revision: 3,
        pageCount: 1,
        canUndo: false,
        canRedo: true,
      );

  @override
  Future<SessionSummaryDto> redo({required String sessionId}) async =>
      const SessionSummaryDto(
        sessionId: 'sess-win-1',
        title: 'capítulo_1.tex',
        nodeCount: 2,
        revision: 4,
        pageCount: 1,
        canUndo: true,
        canRedo: false,
      );

  @override
  Future<NativeDisplayListPayload> renderDisplayList({
    required String sessionId,
  }) async =>
      const NativeDisplayListPayload(
        documentTitle: 'capítulo_1.tex',
        revision: 3,
        pageCount: 1,
        totalCommands: 1,
        rawPages: <Map<String, Object?>>[
          <String, Object?>{
            'pageIndex': 0,
            'title': 'Página 1',
            'widthPt': 612.0,
            'heightPt': 792.0,
            'commands': <Map<String, Object?>>[
              <String, Object?>{
                'id': 'c0',
                'nodeId': '1',
                'kind': 'text',
                'x': 72.0,
                'y': 72.0,
                'width': 468.0,
                'height': 24.0,
                'text': 'Control PID en tiempo real',
                'fontSize': 12.0,
              },
            ],
          },
        ],
      );

  @override
  Future<HitTestResultDto?> hitTest({
    required String sessionId,
    required int page,
    required double xPt,
    required double yPt,
  }) async =>
      null;

  @override
  Future<ExportArtifactDto> exportPdf({
    required String sessionId,
    PdfBackendRequestDto backend = const OfficeDisplayListVectorPdfBackend(),
  }) async =>
      ExportArtifactDto(
        mimeType: 'application/pdf',
        suggestedFilename: 'doc.pdf',
        bytes: Uint8List.fromList('%PDF-1.7\n%%EOF\n'.codeUnits),
      );

  @override
  Future<ExportArtifactDto> exportDocx({required String sessionId}) async =>
      ExportArtifactDto(
        mimeType:
            'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
        suggestedFilename: 'doc.docx',
        bytes: Uint8List(0),
      );

  @override
  Future<SessionSummaryDto> importDocx({
    required Uint8List docxBytes,
    String? sourceRelPath,
  }) async =>
      throw UnimplementedError();

  @override
  Future<ExportArtifactDto> exportPptx({required String sessionId}) async =>
      ExportArtifactDto(
        mimeType:
            'application/vnd.openxmlformats-officedocument.presentationml.presentation',
        suggestedFilename: 'deck.pptx',
        bytes: Uint8List(0),
      );

  @override
  Future<SessionSummaryDto> importPptx({
    required Uint8List pptxBytes,
    String? sourceRelPath,
  }) async =>
      throw UnimplementedError();

  @override
  Future<List<BibEntryDto>> parseBibtexEntries({
    required String bibtexSource,
    CitationStyleDto style = CitationStyleDto.apa7,
  }) async =>
      const <BibEntryDto>[];

  @override
  Future<void> closeSession({required String sessionId}) async {}

  @override
  Future<LatencyStatsDto> getLatencyStats({String? sessionId}) async =>
      const LatencyStatsDto(
        openLatexAvgMs: 1.2,
        applyTextEditAvgMs: 0.6,
        emitLatexAvgMs: 0.4,
        renderDisplayListAvgMs: 1.8,
        exportPdfAvgMs: 2.1,
        exportDocxAvgMs: 3.0,
        importDocxAvgMs: 2.5,
        exportPptxAvgMs: 2.8,
        importPptxAvgMs: 2.4,
        lastRenderMs: 1.8,
        totalOperations: 2,
      );
}

void main() {
  group('P0 Foundation v2 — TeXSyncShellV2 con UnattachedTeXSyncBridge', () {
    testWidgets(
      'muestra estado explicito de indisponibilidad sin datos demo falsos',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        final controller = TeXSyncController(
          bridge: const UnattachedTeXSyncBridge(),
        );
        addTearDown(controller.dispose);

        await tester.pumpWidget(_buildDesktopHarness(controller: controller));
        await tester.pumpAndSettle();

        expect(
          find.text(TeXSyncController.unavailableBannerMessage),
          findsWidgets,
          reason:
              'Debe mostrar el banner explícito cuando el puente nativo Rust no está conectado',
        );
        expect(
          find.text('Sin telemetría Rust'),
          findsOneWidget,
          reason: 'Debe indicar honestamente que no hay telemetría Rust activa',
        );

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
      'mantiene telemetria inactiva sin oscilacion simulada tras avanzar el reloj',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        final controller = TeXSyncController(
          bridge: const UnattachedTeXSyncBridge(),
        );
        addTearDown(controller.dispose);

        await tester.pumpWidget(_buildDesktopHarness(controller: controller));
        await tester.pump();

        expect(find.text('Sin telemetría Rust'), findsOneWidget);
        expect(controller.latencyMetrics, isNull);

        await tester.pump(const Duration(seconds: 6));

        expect(find.text('Sin telemetría Rust'), findsOneWidget);
        expect(controller.latencyMetrics, isNull);
        expect(find.textContaining('59.'), findsNothing);
      },
    );
  });

  group('P0 Foundation v2 — Navegación de visores y atajos de teclado', () {
    testWidgets(
      'cambia entre LaTeX, Word, PowerPoint y PDF mediante SegmentedButton',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        final controller = TeXSyncController(
          bridge: const UnattachedTeXSyncBridge(),
        );
        addTearDown(controller.dispose);

        await tester.pumpWidget(_buildDesktopHarness(controller: controller));
        await tester.pumpAndSettle();

        final segmentedFinder = find.byType(SegmentedButton<TeXSyncViewerMode>);
        expect(segmentedFinder, findsOneWidget);

        for (final mode in TeXSyncViewerMode.values) {
          await tester.tap(find.text(mode.label).first);
          await tester.pumpAndSettle();

          final SegmentedButton<TeXSyncViewerMode> btn =
              tester.widget<SegmentedButton<TeXSyncViewerMode>>(
            segmentedFinder,
          );
          expect(
            btn.selected,
            contains(mode),
            reason: 'El SegmentedButton debe reflejar el visor ${mode.label}',
          );
        }
      },
    );

    testWidgets(
      'procesa atajos Ctrl+1..4, Ctrl+Z y Ctrl+Y sin lanzar excepciones',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        final controller = TeXSyncController(
          bridge: const UnattachedTeXSyncBridge(),
        );
        addTearDown(controller.dispose);

        await tester.pumpWidget(_buildDesktopHarness(controller: controller));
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
              tester.widget<SegmentedButton<TeXSyncViewerMode>>(
            segmentedFinder,
          );
          expect(btn.selected, contains(expectedMode));
        }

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

  group('P0 Foundation v2 — Rutas absolutas Windows y conflicto de revisión', () {
    testWidgets(
      'openDocumentFromDisk usa openUserFile y saveCurrentDocument reporta RevisionConflict explícito',
      (WidgetTester tester) async {
        tester.view.physicalSize = const Size(1440, 900);
        tester.view.devicePixelRatio = 1.0;
        addTearDown(tester.view.resetPhysicalSize);
        addTearDown(tester.view.resetDevicePixelRatio);

        const winUnicodePath =
            r'C:\Users\Usuario\Documentos\Tesis Mecatrónica\capítulo_1.tex';
        final fakeBridge = _FakeConnectedBridge(
          triggerRevisionConflictOnSave: true,
        );
        final controller = TeXSyncController(bridge: fakeBridge);
        addTearDown(controller.dispose);

        await tester.pumpWidget(_buildDesktopHarness(controller: controller));
        await tester.pumpAndSettle();

        final opened = await controller.openDocumentFromDisk(
          overridePath: winUnicodePath,
        );
        await tester.pumpAndSettle();

        expect(opened, isTrue);
        expect(fakeBridge.lastOpenedAbsolutePath, equals(winUnicodePath));
        expect(controller.activeFilePath, equals(winUnicodePath));
        expect(controller.revision, equals(3));

        // Simular una edición para marcar sucio el documento antes de guardar.
        await controller.applyTextEdit(
          nodeId: 1,
          byteStart: 0,
          byteEnd: 7,
          replacement: 'Control',
        );
        expect(controller.isDirty, isTrue);

        // El guardado atómico en Rust devuelve RevisionConflictException.
        final saved = await controller.saveCurrentDocument();
        await tester.pumpAndSettle();

        expect(saved, isFalse);
        expect(fakeBridge.lastSavedAbsolutePath, equals(winUnicodePath));
        expect(fakeBridge.lastSavedExpectedRevision, equals(controller.revision));
        expect(controller.hasRevisionConflict, isTrue);
        expect(controller.isDirty, isTrue);
        expect(controller.lastError, contains('Conflicto de revisión'));
        expect(
          find.textContaining('Conflicto de revisión'),
          findsWidgets,
          reason:
              'TeXSyncShellV2 debe mostrar el error explícito de conflicto de revisión al usuario',
        );
      },
    );
  });

  group('P0 Foundation v2 — DisplayListPainterV2 / DisplayPageCanvasV2 y dispose()', () {
    DisplayPageDto samplePage() {
      return const DisplayPageDto(
        pageIndex: 0,
        title: 'Página de prueba UTF-8',
        widthPt: 595.0,
        heightPt: 842.0,
        backgroundColor: 0xFFFFFFFF,
        commands: <DrawCommandDto>[
          DrawCommandDto(
            id: 'cmd-title',
            nodeId: 'n-title',
            kind: DrawCommandKind.text,
            x: 72.0,
            y: 72.0,
            width: 451.0,
            height: 24.0,
            text: 'Control PID con acentos UTF-8: áéíóúñ',
            fontSize: 14.0,
          ),
          DrawCommandDto(
            id: 'cmd-body',
            nodeId: 'n-body',
            kind: DrawCommandKind.text,
            x: 72.0,
            y: 110.0,
            width: 451.0,
            height: 18.0,
            text: 'Validación de caché LRU BoundedTextPainterCache en Etapa F.',
            fontSize: 11.0,
          ),
        ],
      );
    }

    testWidgets(
      'StaticPagePainter puebla BoundedTextPainterCache y dispose() lo libera sin fugas',
      (WidgetTester tester) async {
        final cache = BoundedTextPainterCache(maxEntries: 64);
        final page = samplePage();

        final painter = StaticPagePainter(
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
          reason: 'Pintar dos comandos de texto debe poblar BoundedTextPainterCache',
        );
        expect(cache.isDisposed, isFalse);

        cache.dispose();

        expect(
          cache.length,
          equals(0),
          reason: 'dispose() debe liberar y vaciar todos los TextPainter en caché',
        );
        expect(cache.isDisposed, isTrue);
      },
    );

    testWidgets(
      'DisplayPageCanvasV2 monta, pinta y ejecuta dispose() limpiamente al desmontarse',
      (WidgetTester tester) async {
        final page = samplePage();

        await tester.pumpWidget(
          MaterialApp(
            home: Scaffold(
              body: DisplayPageCanvasV2(
                page: page,
                mode: DocumentModeDto.word,
                zoom: 1.0,
              ),
            ),
          ),
        );
        await tester.pump();
        expect(find.byType(DisplayPageCanvasV2), findsOneWidget);

        // Desmontar el widget para disparar `_DisplayPageCanvasV2State.dispose()`.
        await tester.pumpWidget(const MaterialApp(home: SizedBox.shrink()));
        await tester.pumpAndSettle();

        expect(tester.takeException(), isNull);
      },
    );

    test(
      'StaticPagePainter evita repintado de texto cuando página, modo y zoom no cambian',
      () {
        final cache = BoundedTextPainterCache(maxEntries: 64);
        final page = samplePage();

        final painterA = StaticPagePainter(
          page: page,
          mode: DocumentModeDto.word,
          zoom: 1.0,
          textCache: cache,
        );
        final painterB = StaticPagePainter(
          page: page,
          mode: DocumentModeDto.word,
          zoom: 1.0,
          textCache: cache,
        );

        expect(
          painterB.shouldRepaint(painterA),
          isFalse,
          reason:
              'El lienzo estático no debe repintarse si page, mode, zoom y textCache son idénticos',
        );

        cache.dispose();
      },
    );
  });
}
