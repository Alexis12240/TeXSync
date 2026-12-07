// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

import 'dart:convert';

import 'package:file_selector/file_selector.dart' as file_selector;
import 'package:flutter/foundation.dart';

import '../bridge/texsync_bridge_contract.dart' as contract;
import '../models/display_list.dart';

/// Estado explícito del puente nativo Rust (`flutter_rust_bridge` ^2.13.0).
///
/// Nunca simula conectividad ni emite métricas sintéticas cuando el motor
/// nativo no se encuentra compilado o enlazado.
enum BridgeStatus {
  /// Biblioteca nativa cargada y respondiendo a llamadas FFI reales.
  connected,

  /// Biblioteca nativa ausente o sin generar mediante `flutter_rust_bridge_codegen`.
  unavailable,

  /// Operación asíncrona en curso contra el núcleo Rust.
  loading,

  /// El núcleo Rust respondió con un error recuperable, de validación o conflicto de revisión.
  error,
}

/// Comandos de formato en línea soportados por atajos de teclado (`Ctrl+B/I/U`).
enum InlineFormatKind {
  bold,
  italic,
  underline,
}

/// Controlador reactivo (`ChangeNotifier`) para TeXSync v4 (P0 Foundation v2 — Etapa E).
///
/// Reglas de arquitectura aplicadas:
/// - **Cero escritura directa desde Dart:** elimina `dart:io` `File.writeAsBytes()`.
///   Todo guardado en disco delega a [contract.TeXSyncCoreBridge.saveDocumentAtomic]
///   en Rust (staging NTFS atómico + detección de conflictos de revisión).
/// - **Rutas absolutas de usuario separadas:** [openDocumentFromDisk] invoca
///   [contract.TeXSyncCoreBridge.openUserFile] con la ruta absoluta Windows/Unicode
///   seleccionada por el usuario, sin pasarla jamás a `sourceRelPath`.
/// - **Cero simulación:** nunca usa `DisplayListDto.demo*()` ni `math.Random`.
class TeXSyncController extends ChangeNotifier {
  TeXSyncController({
    contract.TeXSyncCoreBridge bridge = const contract.UnattachedTeXSyncBridge(),
  }) : _bridge = bridge {
    _syncStatusFromBridge();
  }

  static const String unavailableBannerMessage =
      'Motor nativo Rust no conectado — ejecuta `flutter_rust_bridge_codegen` (^2.13.0)';

  final contract.TeXSyncCoreBridge _bridge;

  BridgeStatus _status = BridgeStatus.unavailable;
  String? _sessionId;
  String? _activeFilePath;
  String? _lastSavedHash;
  String _documentTitle = 'Sin documento';
  DocumentModeDto _documentMode = DocumentModeDto.word;
  DisplayListDto? _displayList;
  LatencyMetricsDto? _latencyMetrics;
  contract.LatencyStatsDto? _rawLatencyStats;
  contract.CompileLatexResultDto? _lastCompileResult;
  contract.RevisionConflictException? _lastRevisionConflict;
  String _latexSource = '';
  String? _selectedNodeId;
  int? _activeSourceLine;
  int _revision = 0;
  int _nodeCount = 0;
  bool _canUndo = false;
  bool _canRedo = false;
  bool _isDirty = false;
  bool _isBusy = false;
  String? _lastError;
  int _errorSequence = 0;
  String _statusMessage = unavailableBannerMessage;
  double _zoom = 1.0;
  int _activePageIndex = 0;
  bool _disposed = false;

  BridgeStatus get status => _status;
  bool get isConnected => _status == BridgeStatus.connected;
  bool get isUnavailable => _status == BridgeStatus.unavailable;
  bool get hasActiveSession =>
      _status != BridgeStatus.unavailable && _sessionId != null;

  String? get sessionId => _sessionId;
  String? get activeFilePath => _activeFilePath;
  String? get lastSavedHash => _lastSavedHash;
  String get documentTitle => _documentTitle;
  DocumentModeDto get documentMode => _documentMode;
  DisplayListDto? get displayList => _displayList;
  LatencyMetricsDto? get latencyMetrics => _latencyMetrics;
  contract.LatencyStatsDto? get rawLatencyStats => _rawLatencyStats;
  contract.CompileLatexResultDto? get lastCompileResult => _lastCompileResult;
  contract.RevisionConflictException? get lastRevisionConflict =>
      _lastRevisionConflict;
  bool get hasRevisionConflict => _lastRevisionConflict != null;
  String get latexSource => _latexSource;
  String? get selectedNodeId => _selectedNodeId;
  int? get activeSourceLine => _activeSourceLine;
  int get revision => _revision;
  int get nodeCount => _nodeCount;
  bool get canUndo => hasActiveSession && _canUndo;
  bool get canRedo => hasActiveSession && _canRedo;
  bool get isDirty => _isDirty;
  bool get isBusy => _isBusy;
  String? get lastError => _lastError;
  int get errorSequence => _errorSequence;
  String get statusMessage => _statusMessage;
  double get zoom => _zoom;
  int get activePageIndex => _activePageIndex;

  DisplayPageDto? get activePage {
    final list = _displayList;
    if (list == null || list.pages.isEmpty) {
      return null;
    }
    final clampedIndex = _activePageIndex.clamp(0, list.pages.length - 1);
    return list.pages[clampedIndex];
  }

  /// Sincroniza el estado inicial/actual con la capacidad real reportada por el puente.
  Future<void> initialize() async {
    if (_disposed) return;
    _setLoading('Verificando conexión con el núcleo nativo Rust...');

    try {
      _syncStatusFromBridge();
      if (_status == BridgeStatus.unavailable) {
        _markUnavailable(unavailableBannerMessage);
        return;
      }
      if (_status == BridgeStatus.error) {
        _reportRuntimeError(_bridge.status.bannerMessage);
        return;
      }

      final stats = await _bridge.getLatencyStats();
      _rawLatencyStats = stats;
      _latencyMetrics = _mapLatencyStats(stats, nodeCount: _nodeCount);
      _status = BridgeStatus.connected;
      _isBusy = false;
      _lastError = null;
      _lastRevisionConflict = null;
      _statusMessage = _bridge.status.reason;
      _safeNotify();
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'inicializar el motor Rust');
    }
  }

  /// Alias compatible con `TeXSyncShellV2` que delega a [openDocumentFromDisk].
  Future<bool> openFile() => openDocumentFromDisk();

  /// Abre un documento desde disco mediante `file_selector` (o [overridePath] en pruebas)
  /// delegando la lectura y validación de ruta absoluta Windows/Unicode a
  /// [contract.TeXSyncCoreBridge.openUserFile] en Rust (nunca `sourceRelPath`).
  Future<bool> openDocumentFromDisk({String? overridePath}) async {
    if (!_ensureBridgeReady('abrir archivos')) {
      return false;
    }

    const typeGroups = <file_selector.XTypeGroup>[
      file_selector.XTypeGroup(
        label: 'Documentos TeXSync',
        extensions: <String>['tex', 'docx', 'pptx'],
      ),
      file_selector.XTypeGroup(label: 'LaTeX', extensions: <String>['tex']),
      file_selector.XTypeGroup(label: 'Word OOXML', extensions: <String>['docx']),
      file_selector.XTypeGroup(
        label: 'PowerPoint OOXML',
        extensions: <String>['pptx'],
      ),
    ];

    try {
      String? absolutePath = overridePath;
      String? displayName;

      if (absolutePath == null || absolutePath.isEmpty) {
        final selectedFile = await file_selector.openFile(
          acceptedTypeGroups: typeGroups,
        );
        if (selectedFile == null) {
          return false;
        }
        absolutePath = selectedFile.path;
        displayName = selectedFile.name;
      }

      final fallbackTitle = (displayName != null && displayName.isNotEmpty)
          ? displayName
          : _extractFileName(absolutePath);
      final targetMode = _inferModeFromPath(absolutePath);

      _setLoading('Abriendo $fallbackTitle en el núcleo Rust...');

      // Ruta absoluta Windows/Unicode delegada directamente a `openUserFile` en Rust.
      final summary = await _bridge.openUserFile(absolutePath: absolutePath);

      await _applyOpenedSession(
        summary: summary,
        mode: targetMode,
        filePath: absolutePath,
        fallbackTitle: fallbackTitle,
      );
      _statusMessage = 'Documento abierto: $_documentTitle';
      _safeNotify();
      return true;
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'abrir el archivo');
      return false;
    }
  }

  /// Abre código fuente LaTeX directamente en una sesión real del núcleo Rust.
  Future<bool> openLatexSource(
    String source, {
    DocumentModeDto mode = DocumentModeDto.word,
    String? filePath,
    String? title,
  }) async {
    if (!_ensureBridgeReady('abrir código LaTeX')) {
      return false;
    }
    _setLoading('Analizando LaTeX en el núcleo Rust...');
    try {
      final summary = await _bridge.openLatex(
        latexSource: source,
        format: _targetFormatForMode(mode),
      );
      _latexSource = source;
      await _applyOpenedSession(
        summary: summary,
        mode: mode,
        filePath: filePath,
        fallbackTitle: title ?? 'Documento.tex',
      );
      _statusMessage = 'Sesión $_sessionId activa (rev. $_revision)';
      _safeNotify();
      return true;
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'abrir fuente LaTeX');
      return false;
    }
  }

  Future<void> _applyOpenedSession({
    required contract.SessionSummaryDto summary,
    required DocumentModeDto mode,
    required String? filePath,
    required String fallbackTitle,
  }) async {
    final previousId = _sessionId;
    if (previousId != null && previousId != summary.sessionId) {
      await _bridge.closeSession(sessionId: previousId).catchError((_) {});
    }

    _sessionId = summary.sessionId;
    _activeFilePath = filePath;
    _lastSavedHash = summary.contentHash;
    _lastRevisionConflict = null;
    _documentTitle = summary.title.isNotEmpty ? summary.title : fallbackTitle;
    _documentMode = mode;
    _revision = summary.revision;
    _nodeCount = summary.nodeCount;
    _canUndo = summary.canUndo;
    _canRedo = summary.canRedo;
    _activePageIndex = 0;
    _selectedNodeId = null;
    _isDirty = false;

    await _syncSessionOutputsFromRust();
  }

  /// Alias compatible con `TeXSyncShellV2` que delega a [saveCurrentDocument].
  Future<bool> saveFile({bool saveAs = false}) =>
      saveCurrentDocument(saveAs: saveAs);

  /// Guarda el documento activo delegando escritura atómica NTFS y verificación
  /// de conflictos de revisión al núcleo Rust mediante [contract.TeXSyncCoreBridge.saveDocumentAtomic].
  ///
  /// Nunca utiliza `File(targetPath).writeAsBytes()` directo desde Dart.
  Future<bool> saveCurrentDocument({
    bool saveAs = false,
    String? overridePath,
  }) async {
    if (!_ensureSessionReady('guardar el documento')) {
      return false;
    }

    try {
      String? targetPath =
          overridePath ?? (saveAs ? null : _activeFilePath);
      if (targetPath == null || targetPath.isEmpty) {
        final suggestedExt = switch (_documentMode) {
          DocumentModeDto.word => 'docx',
          DocumentModeDto.powerpoint => 'pptx',
          DocumentModeDto.pdf => 'pdf',
        };
        final saveLocation = await file_selector.getSaveLocation(
          suggestedName: '$_documentTitle.$suggestedExt',
          acceptedTypeGroups: const <file_selector.XTypeGroup>[
            file_selector.XTypeGroup(label: 'LaTeX', extensions: <String>['tex']),
            file_selector.XTypeGroup(
              label: 'Word OOXML',
              extensions: <String>['docx'],
            ),
            file_selector.XTypeGroup(
              label: 'PowerPoint OOXML',
              extensions: <String>['pptx'],
            ),
            file_selector.XTypeGroup(label: 'PDF', extensions: <String>['pdf']),
          ],
        );
        if (saveLocation == null) {
          return false;
        }
        targetPath = saveLocation.path;
      }

      _setLoading('Guardando atómicamente en $targetPath...');

      final result = await _bridge.saveDocumentAtomic(
        sessionId: _sessionId!,
        absolutePath: targetPath,
        expectedRevision: _revision,
        expectedHash: _lastSavedHash,
      );

      _activeFilePath = result.absolutePath;
      _revision = result.savedRevision;
      _lastSavedHash = result.contentHash;
      _lastRevisionConflict = null;
      _isDirty = false;

      final stats = await _bridge.getLatencyStats(sessionId: _sessionId);
      _rawLatencyStats = stats;
      _latencyMetrics = _mapLatencyStats(stats, nodeCount: _nodeCount);
      _status = BridgeStatus.connected;
      _isBusy = false;
      _lastError = null;
      _statusMessage =
          'Guardado atómico en ${result.absolutePath} (rev. ${result.savedRevision})';
      _safeNotify();
      return true;
    } on contract.RevisionConflictException catch (conflict) {
      _lastRevisionConflict = conflict;
      _reportRuntimeError(
        'Conflicto de revisión al guardar "${conflict.absolutePath}": '
        'se esperaba rev.${conflict.expectedRevision}, pero existe '
        'rev.${conflict.actualRevision} en disco/sesión. Recarga o usa "Guardar como" '
        'para evitar sobrescribir cambios concurrentes.',
      );
      return false;
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'guardar el archivo');
      return false;
    }
  }

  /// Compila el documento activo con un motor LaTeX local endurecido vía Rust.
  Future<contract.CompileLatexResultDto?> compileLatex({
    String engine = 'pdflatex',
  }) async {
    if (!_ensureSessionReady('compilar LaTeX')) {
      return null;
    }
    _setLoading('Compilando con $engine...');
    try {
      final result = await _bridge.compileLatex(
        sessionId: _sessionId!,
        engine: engine,
      );
      _lastCompileResult = result;
      _isBusy = false;
      _status = result.success ? BridgeStatus.connected : BridgeStatus.error;
      _statusMessage = result.success
          ? 'Compilación $engine completada en ${result.elapsedMs.toStringAsFixed(0)} ms'
          : 'Compilación $engine finalizada con ${result.diagnostics.length} diagnósticos';
      _safeNotify();
      return result;
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'compilar LaTeX');
      return null;
    }
  }

  /// Búsqueda directa SyncTeX (`fuente -> PDF`).
  Future<contract.SyncTexPdfTargetDto?> synctexForward({
    required String file,
    required int line,
  }) async {
    if (!_ensureSessionReady('ejecutar SyncTeX directo')) {
      return null;
    }
    try {
      return await _bridge.synctexForward(
        sessionId: _sessionId!,
        file: file,
        line: line,
      );
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'ejecutar SyncTeX directo');
      return null;
    }
  }

  /// Búsqueda inversa SyncTeX (`PDF -> fuente`).
  Future<contract.SyncTexSourceTargetDto?> synctexReverse({
    required int page,
    required double xPt,
    required double yPt,
  }) async {
    if (!_ensureSessionReady('ejecutar SyncTeX inverso')) {
      return null;
    }
    try {
      final target = await _bridge.synctexReverse(
        sessionId: _sessionId!,
        page: page,
        xPt: xPt,
        yPt: yPt,
      );
      if (target != null) {
        _activeSourceLine = target.line;
        _safeNotify();
      }
      return target;
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'ejecutar SyncTeX inverso');
      return null;
    }
  }

  /// Aplica una edición atómica de texto sobre un nodo IR en el núcleo Rust.
  Future<bool> applyTextEdit({
    required int nodeId,
    required int byteStart,
    required int byteEnd,
    required String replacement,
  }) async {
    if (!_ensureSessionReady('aplicar edición')) {
      return false;
    }

    _setLoading('Sincronizando edición con Rust...');
    try {
      final summary = await _bridge.applyTextEdit(
        sessionId: _sessionId!,
        edit: contract.TextEditRequestDto(
          nodeId: nodeId,
          byteStart: byteStart,
          byteEnd: byteEnd,
          replacement: replacement,
        ),
      );
      _applyMutationSummary(summary);
      await _syncSessionOutputsFromRust();
      _statusMessage = 'Edición sincronizada (rev. $_revision)';
      _safeNotify();
      return true;
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'aplicar edición de texto');
      return false;
    }
  }

  /// Aplica formato en línea (`Ctrl+B`, `Ctrl+I`, `Ctrl+U`) al nodo seleccionado mediante Rust.
  Future<bool> applyInlineFormat(InlineFormatKind format) async {
    if (!_ensureSessionReady('aplicar formato')) {
      return false;
    }
    final selectedId = _selectedNodeId;
    if (selectedId == null) {
      _reportRuntimeError(
        'Selecciona un bloque de texto en el lienzo antes de aplicar formato.',
      );
      return false;
    }

    final parsedNodeId = int.tryParse(selectedId);
    final selectedCmd = _findCommandByNodeId(selectedId);
    final currentText = selectedCmd?.text;
    if (parsedNodeId == null || currentText == null || currentText.isEmpty) {
      _reportRuntimeError(
        'El nodo seleccionado ($selectedId) no admite formato de texto en línea.',
      );
      return false;
    }

    final wrapped = switch (format) {
      InlineFormatKind.bold => '\\textbf{$currentText}',
      InlineFormatKind.italic => '\\textit{$currentText}',
      InlineFormatKind.underline => '\\underline{$currentText}',
    };

    return applyTextEdit(
      nodeId: parsedNodeId,
      byteStart: 0,
      byteEnd: utf8.encode(currentText).length,
      replacement: wrapped,
    );
  }

  /// Deshace la última transacción en el historial CRDT/IR del núcleo Rust (`Ctrl+Z`).
  Future<bool> undo() async {
    if (!_ensureSessionReady('deshacer')) {
      return false;
    }
    if (!_canUndo) {
      return false;
    }

    _setLoading('Deshaciendo cambio...');
    try {
      final summary = await _bridge.undo(sessionId: _sessionId!);
      _applyMutationSummary(summary);
      await _syncSessionOutputsFromRust();
      _statusMessage = 'Cambio deshecho (rev. $_revision)';
      _safeNotify();
      return true;
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'deshacer');
      return false;
    }
  }

  /// Rehace la última transacción deshecha en el núcleo Rust (`Ctrl+Y`).
  Future<bool> redo() async {
    if (!_ensureSessionReady('rehacer')) {
      return false;
    }
    if (!_canRedo) {
      return false;
    }

    _setLoading('Rehaciendo cambio...');
    try {
      final summary = await _bridge.redo(sessionId: _sessionId!);
      _applyMutationSummary(summary);
      await _syncSessionOutputsFromRust();
      _statusMessage = 'Cambio rehecho (rev. $_revision)';
      _safeNotify();
      return true;
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'rehacer');
      return false;
    }
  }

  /// Actualiza el `DisplayListDto`, código LaTeX y telemetría directamente desde Rust.
  Future<void> refreshFromRust() async {
    if (!_ensureSessionReady('refrescar vista')) {
      return;
    }

    _setLoading('Actualizando DisplayList desde Rust...');
    try {
      await _syncSessionOutputsFromRust();
      _statusMessage = 'DisplayList actualizado (rev. $_revision)';
      _safeNotify();
    } catch (error, stackTrace) {
      _handleBridgeFailure(error, stackTrace, 'refrescar DisplayList');
    }
  }

  void selectNode(String? nodeId, {int? sourceLine}) {
    if (_selectedNodeId == nodeId && _activeSourceLine == sourceLine) {
      return;
    }
    _selectedNodeId = nodeId;
    if (sourceLine != null) {
      _activeSourceLine = sourceLine;
    }
    _safeNotify();
  }

  void setActivePageIndex(int index) {
    final pageCount = _displayList?.pages.length ?? 0;
    if (pageCount == 0) return;
    final clamped = index.clamp(0, pageCount - 1);
    if (_activePageIndex == clamped) return;
    _activePageIndex = clamped;
    _safeNotify();
  }

  void setZoom(double nextZoom) {
    final clamped = nextZoom.clamp(0.25, 4.0);
    if ((_zoom - clamped).abs() < 0.001) return;
    _zoom = clamped;
    _safeNotify();
  }

  void setDocumentMode(DocumentModeDto mode) {
    if (_documentMode == mode) return;
    _documentMode = mode;
    _safeNotify();
  }

  void clearError() {
    if (_lastError == null && _lastRevisionConflict == null) return;
    _lastError = null;
    _lastRevisionConflict = null;
    if (_status == BridgeStatus.error) {
      _syncStatusFromBridge();
    }
    _safeNotify();
  }

  void _applyMutationSummary(contract.SessionSummaryDto summary) {
    _revision = summary.revision;
    _nodeCount = summary.nodeCount;
    _canUndo = summary.canUndo;
    _canRedo = summary.canRedo;
    _isDirty = true;
    _lastRevisionConflict = null;
  }

  Future<void> _syncSessionOutputsFromRust() async {
    final id = _sessionId!;
    final payload = await _bridge.renderDisplayList(sessionId: id);
    final stats = await _bridge.getLatencyStats(sessionId: id);
    final emittedLatex = await _bridge.emitLatex(sessionId: id);

    _rawLatencyStats = stats;
    final metrics = _mapLatencyStats(stats, nodeCount: _nodeCount);
    _latencyMetrics = metrics;
    _displayList = _mapDisplayListPayload(
      payload,
      sessionId: id,
      mode: _documentMode,
      metrics: metrics,
    );
    _latexSource = emittedLatex;
    _revision = payload.revision;
    if (_displayList!.pages.isNotEmpty) {
      _activePageIndex =
          _activePageIndex.clamp(0, _displayList!.pages.length - 1);
    } else {
      _activePageIndex = 0;
    }
    _status = BridgeStatus.connected;
    _isBusy = false;
    _lastError = null;
  }

  void _syncStatusFromBridge() {
    _status = switch (_bridge.capabilityState) {
      contract.BridgeCapabilityState.connected => BridgeStatus.connected,
      contract.BridgeCapabilityState.unavailable => BridgeStatus.unavailable,
      contract.BridgeCapabilityState.error => BridgeStatus.error,
    };
    if (_status == BridgeStatus.unavailable) {
      _statusMessage = unavailableBannerMessage;
    } else {
      _statusMessage = _bridge.status.reason;
    }
  }

  DrawCommandDto? _findCommandByNodeId(String nodeId) {
    final pages = _displayList?.pages;
    if (pages == null) return null;
    for (final page in pages) {
      for (final cmd in page.commands) {
        if (cmd.nodeId == nodeId) {
          return cmd;
        }
      }
    }
    return null;
  }

  static DocumentModeDto _inferModeFromPath(String path) {
    final lower = path.toLowerCase();
    if (lower.endsWith('.pptx')) {
      return DocumentModeDto.powerpoint;
    }
    if (lower.endsWith('.pdf')) {
      return DocumentModeDto.pdf;
    }
    return DocumentModeDto.word;
  }

  static String _extractFileName(String absolutePath) {
    final normalized = absolutePath.replaceAll('\\', '/');
    final idx = normalized.lastIndexOf('/');
    if (idx >= 0 && idx < normalized.length - 1) {
      return normalized.substring(idx + 1);
    }
    return absolutePath;
  }

  static contract.TargetFormatDto _targetFormatForMode(DocumentModeDto mode) {
    return switch (mode) {
      DocumentModeDto.word => contract.TargetFormatDto.wordLetter,
      DocumentModeDto.powerpoint => contract.TargetFormatDto.powerPoint16x9Wide,
      DocumentModeDto.pdf => contract.TargetFormatDto.wordA4,
    };
  }

  static LatencyMetricsDto _mapLatencyStats(
    contract.LatencyStatsDto stats, {
    required int nodeCount,
  }) {
    final renderMs = stats.lastRenderMs > 0
        ? stats.lastRenderMs
        : stats.renderDisplayListAvgMs;
    final measuredFps =
        renderMs > 0 ? (1000.0 / renderMs).clamp(0.0, 120.0) : 0.0;

    return LatencyMetricsDto(
      cstMs: stats.openLatexAvgMs,
      irMs: stats.applyTextEditAvgMs,
      layoutMs: renderMs,
      fps: measuredFps,
      nodeCount: nodeCount,
      syncEngine: 'Rust FFI (texsync-ffi)',
    );
  }

  static DisplayListDto _mapDisplayListPayload(
    contract.NativeDisplayListPayload payload, {
    required String sessionId,
    required DocumentModeDto mode,
    required LatencyMetricsDto metrics,
  }) {
    final pages = <DisplayPageDto>[];
    for (var i = 0; i < payload.rawPages.length; i++) {
      final rawPage = payload.rawPages[i];
      final rawCommands = rawPage['commands'];
      final commands = <DrawCommandDto>[];
      if (rawCommands is List) {
        for (var j = 0; j < rawCommands.length; j++) {
          final item = rawCommands[j];
          if (item is Map<String, Object?>) {
            commands.add(_mapDrawCommand(item, fallbackId: 'p${i}_c$j'));
          }
        }
      }

      pages.add(
        DisplayPageDto(
          pageIndex: _asInt(rawPage['pageIndex'], i),
          title: _asString(rawPage['title'], 'Página ${i + 1}'),
          widthPt: _asDouble(
            rawPage['widthPt'],
            mode == DocumentModeDto.powerpoint ? 960.0 : 612.0,
          ),
          heightPt: _asDouble(
            rawPage['heightPt'],
            mode == DocumentModeDto.powerpoint ? 540.0 : 792.0,
          ),
          marginTopPt: _asDouble(rawPage['marginTopPt'], 72.0),
          marginBottomPt: _asDouble(rawPage['marginBottomPt'], 72.0),
          marginLeftPt: _asDouble(rawPage['marginLeftPt'], 72.0),
          marginRightPt: _asDouble(rawPage['marginRightPt'], 72.0),
          backgroundColor: _asInt(rawPage['backgroundColor'], 0xFFFFFFFF),
          commands: commands,
          speakerNotes: _asString(rawPage['speakerNotes'], ''),
        ),
      );
    }

    return DisplayListDto(
      documentId: sessionId,
      title: payload.documentTitle,
      mode: mode,
      revision: payload.revision,
      pages: pages,
      metrics: metrics,
    );
  }

  static DrawCommandDto _mapDrawCommand(
    Map<String, Object?> raw, {
    required String fallbackId,
  }) {
    final kindName = _asString(raw['kind'], 'text');
    final kind = DrawCommandKind.values.firstWhere(
      (value) => value.name == kindName,
      orElse: () => DrawCommandKind.text,
    );

    return DrawCommandDto(
      id: _asString(raw['id'], fallbackId),
      nodeId: _asString(raw['nodeId'], fallbackId),
      kind: kind,
      x: _asDouble(raw['x'], 0.0),
      y: _asDouble(raw['y'], 0.0),
      width: _asDouble(raw['width'], 0.0),
      height: _asDouble(raw['height'], 0.0),
      text: raw['text'] as String?,
      fontFamily: _asString(raw['fontFamily'], 'Georgia'),
      fontSize: _asDouble(raw['fontSize'], 11.0),
      fontWeight: _asInt(raw['fontWeight'], 400),
      italic: raw['italic'] == true,
      fillColor:
          raw['fillColor'] is num ? (raw['fillColor']! as num).toInt() : null,
      strokeColor: raw['strokeColor'] is num
          ? (raw['strokeColor']! as num).toInt()
          : null,
      strokeWidth: _asDouble(raw['strokeWidth'], 1.0),
      cornerRadius: _asDouble(raw['cornerRadius'], 0.0),
      textAlign: _asString(raw['textAlign'], 'left'),
      sourceLine:
          raw['sourceLine'] is num ? (raw['sourceLine']! as num).toInt() : null,
    );
  }

  static double _asDouble(Object? value, double fallback) =>
      value is num ? value.toDouble() : fallback;

  static int _asInt(Object? value, int fallback) =>
      value is num ? value.toInt() : fallback;

  static String _asString(Object? value, String fallback) =>
      value is String ? value : fallback;

  bool _ensureBridgeReady(String actionLabel) {
    if (_status == BridgeStatus.unavailable) {
      _reportRuntimeError(
        'No es posible $actionLabel: $unavailableBannerMessage',
        keepUnavailable: true,
      );
      return false;
    }
    return true;
  }

  bool _ensureSessionReady(String actionLabel) {
    if (!_ensureBridgeReady(actionLabel)) {
      return false;
    }
    if (_sessionId == null) {
      _reportRuntimeError(
        'No es posible $actionLabel: no hay ninguna sesión de documento activa.',
      );
      return false;
    }
    return true;
  }

  void _setLoading(String message) {
    _isBusy = true;
    if (_status != BridgeStatus.unavailable) {
      _status = BridgeStatus.loading;
    }
    _statusMessage = message;
    _safeNotify();
  }

  void _markUnavailable(String reason) {
    _status = BridgeStatus.unavailable;
    _isBusy = false;
    _sessionId = null;
    _displayList = null;
    _latencyMetrics = null;
    _rawLatencyStats = null;
    _lastRevisionConflict = null;
    _canUndo = false;
    _canRedo = false;
    _statusMessage = reason;
    _safeNotify();
  }

  void _reportRuntimeError(String message, {bool keepUnavailable = false}) {
    _isBusy = false;
    _lastError = message;
    _errorSequence += 1;
    _status = keepUnavailable ? BridgeStatus.unavailable : BridgeStatus.error;
    _statusMessage = message;
    _safeNotify();
  }

  void _handleBridgeFailure(
    Object error,
    StackTrace stackTrace,
    String operation,
  ) {
    if (kDebugMode) {
      debugPrint('TeXSyncController error en "$operation": $error\n$stackTrace');
    }

    final isMissingNativeBridge = error is UnimplementedError ||
        error is UnsupportedError ||
        error is contract.BridgeUnavailableException;

    if (isMissingNativeBridge) {
      _markUnavailable(unavailableBannerMessage);
      _lastError = unavailableBannerMessage;
      _errorSequence += 1;
      _safeNotify();
      return;
    }

    _reportRuntimeError('Error al $operation: $error');
  }

  void _safeNotify() {
    if (!_disposed) {
      notifyListeners();
    }
  }

  @override
  void dispose() {
    _disposed = true;
    final id = _sessionId;
    if (id != null && _status != BridgeStatus.unavailable) {
      _bridge.closeSession(sessionId: id).ignore();
    }
    super.dispose();
  }
}
