// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

/// Anti-simulation Dart FFI bridge contract for TeXSync v4 (P0.3).
///
/// Version alignment note:
/// - `ui/pubspec.yaml` MUST pin `flutter_rust_bridge: ^2.9.0` to match
///   `flutter_rust_bridge = "2.9"` in `core/Cargo.toml` (replacing the drifted `^2.6.0`).
///
/// Anti-simulation policy:
/// - Production UI code MUST NOT fall back to `DisplayListDto.demo*()` or fabricate
///   telemetry via `math.Random(42)` when the native Rust FFI library is absent.
/// - Instead, inject [UnattachedTeXSyncBridge] so the shell renders an honest status
///   banner from [BridgeStatus] and throws [BridgeUnavailableException] on core calls.
library texsync_bridge_contract;

import 'dart:typed_data';

/// Expected `flutter_rust_bridge` Dart dependency constraint aligned with `core/Cargo.toml`.
const String kExpectedFlutterRustBridgeVersion = '^2.9.0';

/// Runtime availability state of the native Rust `texsync_ffi` library.
enum BridgeCapabilityState {
  /// Native `texsync_ffi` dynamic library is loaded and responding via `flutter_rust_bridge`.
  connected,

  /// Native `texsync_ffi` binary is not attached or not built for this target yet.
  unavailable,

  /// Loading or initializing the native `texsync_ffi` library failed with a concrete error.
  error,
}

/// Honest, user-facing capability snapshot exposed to the Flutter shell.
class BridgeStatus {
  const BridgeStatus({
    required this.state,
    required this.reason,
    this.expectedFrbVersion = kExpectedFlutterRustBridgeVersion,
    this.nativeLibraryHint = 'texsync_ffi.dll',
  });

  const BridgeStatus.connected({
    this.reason = 'Núcleo nativo Rust (texsync-ffi) conectado.',
    this.expectedFrbVersion = kExpectedFlutterRustBridgeVersion,
    this.nativeLibraryHint = 'texsync_ffi.dll',
  }) : state = BridgeCapabilityState.connected;

  const BridgeStatus.unavailable({
    this.reason =
        'El binario nativo texsync-ffi no está conectado. Compila core/crates/texsync-ffi '
        'y genera los bindings con flutter_rust_bridge ^2.9.0.',
    this.expectedFrbVersion = kExpectedFlutterRustBridgeVersion,
    this.nativeLibraryHint = 'texsync_ffi.dll',
  }) : state = BridgeCapabilityState.unavailable;

  const BridgeStatus.error({
    required this.reason,
    this.expectedFrbVersion = kExpectedFlutterRustBridgeVersion,
    this.nativeLibraryHint = 'texsync_ffi.dll',
  }) : state = BridgeCapabilityState.error;

  final BridgeCapabilityState state;
  final String reason;
  final String expectedFrbVersion;
  final String nativeLibraryHint;

  bool get isConnected => state == BridgeCapabilityState.connected;
  bool get isUnavailable => state == BridgeCapabilityState.unavailable;
  bool get hasError => state == BridgeCapabilityState.error;

  /// Concise title suitable for a persistent honest banner in `TeXSyncShell`.
  String get bannerTitle {
    switch (state) {
      case BridgeCapabilityState.connected:
        return 'Núcleo Rust conectado';
      case BridgeCapabilityState.unavailable:
        return 'Núcleo Rust no disponible (sin modo simulado)';
      case BridgeCapabilityState.error:
        return 'Error al inicializar el núcleo Rust';
    }
  }

  /// Detailed diagnostic banner message with expected FRB version.
  String get bannerMessage =>
      '$reason (biblioteca esperada: $nativeLibraryHint, flutter_rust_bridge $expectedFrbVersion)';
}

/// Exception thrown whenever a core operation is requested while FFI is not connected.
class BridgeUnavailableException implements Exception {
  const BridgeUnavailableException({
    required this.operation,
    required this.status,
  });

  final String operation;
  final BridgeStatus status;

  @override
  String toString() =>
      'BridgeUnavailableException($operation, state=${status.state.name}): ${status.bannerMessage}';
}

/// Mirrors `texsync_ffi::TargetFormat`.
enum TargetFormatDto {
  wordA4,
  wordLetter,
  powerPoint16x9Wide,
  powerPoint16x9Standard,
}

/// Mirrors `texsync_ffi::OfficeComApp` (closed enum preventing arbitrary ProgIDs).
enum OfficeComAppDto {
  word,
  powerPoint,
}

/// Mirrors `texsync_layout::LatexEngine`.
enum LatexEngineDto {
  xeLaTeX,
  luaLaTeX,
  pdfLaTeX,
}

/// Mirrors `texsync_bib::CitationStyle`.
enum CitationStyleDto {
  apa7,
  ieee,
}

/// Mirrors `texsync_ffi::PdfBackendRequest`.
sealed class PdfBackendRequestDto {
  const PdfBackendRequestDto();
}

final class OfficeDisplayListVectorPdfBackend extends PdfBackendRequestDto {
  const OfficeDisplayListVectorPdfBackend();
}

final class WindowsOfficeComExactPdfBackend extends PdfBackendRequestDto {
  const WindowsOfficeComExactPdfBackend({
    required this.app,
    this.preserveBookmarks = true,
  });

  final OfficeComAppDto app;
  final bool preserveBookmarks;
}

final class LatexTinyTexPdfBackend extends PdfBackendRequestDto {
  const LatexTinyTexPdfBackend({
    required this.engine,
    required this.workingDir,
  });

  final LatexEngineDto engine;
  final String workingDir;
}

/// Mirrors `texsync_ffi::SessionSummary`.
class SessionSummaryDto {
  const SessionSummaryDto({
    required this.sessionId,
    required this.title,
    required this.nodeCount,
    required this.revision,
    required this.pageCount,
    required this.canUndo,
    required this.canRedo,
  });

  final String sessionId;
  final String title;
  final int nodeCount;
  final int revision;
  final int pageCount;
  final bool canUndo;
  final bool canRedo;
}

/// Mirrors `texsync_ffi::TextEditRequest`.
class TextEditRequestDto {
  const TextEditRequestDto({
    required this.nodeId,
    required this.byteStart,
    required this.byteEnd,
    required this.replacement,
  });

  final int nodeId;
  final int byteStart;
  final int byteEnd;
  final String replacement;
}

/// Mirrors `texsync_ffi::HitTestResult`.
class HitTestResultDto {
  const HitTestResultDto({
    required this.page,
    required this.nodeId,
    required this.xPt,
    required this.yPt,
  });

  final int page;
  final int nodeId;
  final double xPt;
  final double yPt;
}

/// Mirrors `texsync_ffi::ExportArtifact`.
class ExportArtifactDto {
  const ExportArtifactDto({
    required this.mimeType,
    required this.suggestedFilename,
    required this.bytes,
    this.warnings = const <String>[],
  });

  final String mimeType;
  final String suggestedFilename;
  final Uint8List bytes;
  final List<String> warnings;
}

/// Mirrors `texsync_ffi::BibEntryDto`.
class BibEntryDto {
  const BibEntryDto({
    required this.citeKey,
    required this.entryType,
    required this.title,
    required this.year,
    required this.authors,
    required this.formattedReference,
    required this.inTextCitation,
    required this.wordInstrText,
    required this.zoteroFieldCode,
  });

  final String citeKey;
  final String entryType;
  final String title;
  final String year;
  final List<String> authors;
  final String formattedReference;
  final String inTextCitation;
  final String wordInstrText;
  final String zoteroFieldCode;
}

/// Mirrors `texsync_ffi::LatencyStats` (strictly real `std::time::Instant` measurements).
class LatencyStatsDto {
  const LatencyStatsDto({
    required this.openLatexAvgMs,
    required this.applyTextEditAvgMs,
    required this.emitLatexAvgMs,
    required this.renderDisplayListAvgMs,
    required this.exportPdfAvgMs,
    required this.exportDocxAvgMs,
    required this.importDocxAvgMs,
    required this.exportPptxAvgMs,
    required this.importPptxAvgMs,
    required this.lastRenderMs,
    required this.totalOperations,
  });

  final double openLatexAvgMs;
  final double applyTextEditAvgMs;
  final double emitLatexAvgMs;
  final double renderDisplayListAvgMs;
  final double exportPdfAvgMs;
  final double exportDocxAvgMs;
  final double importDocxAvgMs;
  final double exportPptxAvgMs;
  final double importPptxAvgMs;
  final double lastRenderMs;
  final int totalOperations;
}

/// Opaque payload wrapper for the serialized `DisplayList` returned by Rust.
///
/// Concrete FRB bindings map `texsync_layout::DisplayList` directly into this structure
/// without any `demoWord()`, `demoPowerPoint()`, or `demoPdf()` fallbacks.
class NativeDisplayListPayload {
  const NativeDisplayListPayload({
    required this.documentTitle,
    required this.revision,
    required this.pageCount,
    required this.totalCommands,
    required this.rawPages,
  });

  final String documentTitle;
  final int revision;
  final int pageCount;
  final int totalCommands;
  final List<Map<String, Object?>> rawPages;
}

/// Clean contract implemented by the `flutter_rust_bridge` (^2.9.0) generated adapter
/// and by [UnattachedTeXSyncBridge] when the native binary is absent.
abstract interface class TeXSyncCoreBridge {
  /// Current capability state (`connected`, `unavailable`, or `error`).
  BridgeCapabilityState get capabilityState;

  /// Detailed diagnostic status for rendering an honest banner in the UI.
  BridgeStatus get status;

  Future<SessionSummaryDto> openLatex({
    required String latexSource,
    required TargetFormatDto format,
  });

  Future<SessionSummaryDto> applyTextEdit({
    required String sessionId,
    required TextEditRequestDto edit,
  });

  Future<String> emitLatex({required String sessionId});

  Future<SessionSummaryDto> undo({required String sessionId});

  Future<SessionSummaryDto> redo({required String sessionId});

  Future<NativeDisplayListPayload> renderDisplayList({
    required String sessionId,
  });

  Future<HitTestResultDto?> hitTest({
    required String sessionId,
    required int page,
    required double xPt,
    required double yPt,
  });

  Future<ExportArtifactDto> exportPdf({
    required String sessionId,
    PdfBackendRequestDto backend = const OfficeDisplayListVectorPdfBackend(),
  });

  Future<ExportArtifactDto> exportDocx({required String sessionId});

  Future<SessionSummaryDto> importDocx({
    required Uint8List docxBytes,
    String? sourceRelPath,
  });

  Future<ExportArtifactDto> exportPptx({required String sessionId});

  Future<SessionSummaryDto> importPptx({
    required Uint8List pptxBytes,
    String? sourceRelPath,
  });

  Future<List<BibEntryDto>> parseBibtexEntries({
    required String bibtexSource,
    CitationStyleDto style = CitationStyleDto.apa7,
  });

  Future<void> closeSession({required String sessionId});

  Future<LatencyStatsDto> getLatencyStats({String? sessionId});
}

/// Explicit anti-simulation bridge used when `texsync_ffi` is not attached.
///
/// Guarantees zero synthetic documents (`DisplayListDto.demo*()`) and zero fake
/// telemetry (`math.Random(42)`). Every core call fails fast with
/// [BridgeUnavailableException] while [status] exposes an honest diagnostic banner.
class UnattachedTeXSyncBridge implements TeXSyncCoreBridge {
  const UnattachedTeXSyncBridge({
    BridgeStatus? status,
  }) : _status = status ?? const BridgeStatus.unavailable();

  factory UnattachedTeXSyncBridge.fromLoadError(
    Object error, {
    String nativeLibraryHint = 'texsync_ffi.dll',
  }) {
    return UnattachedTeXSyncBridge(
      status: BridgeStatus.error(
        reason: 'Fallo al cargar la biblioteca nativa: $error',
        nativeLibraryHint: nativeLibraryHint,
      ),
    );
  }

  final BridgeStatus _status;

  @override
  BridgeCapabilityState get capabilityState => _status.state;

  @override
  BridgeStatus get status => _status;

  Never _fail(String operation) {
    throw BridgeUnavailableException(operation: operation, status: _status);
  }

  @override
  Future<SessionSummaryDto> openLatex({
    required String latexSource,
    required TargetFormatDto format,
  }) async =>
      _fail('openLatex');

  @override
  Future<SessionSummaryDto> applyTextEdit({
    required String sessionId,
    required TextEditRequestDto edit,
  }) async =>
      _fail('applyTextEdit');

  @override
  Future<String> emitLatex({required String sessionId}) async =>
      _fail('emitLatex');

  @override
  Future<SessionSummaryDto> undo({required String sessionId}) async =>
      _fail('undo');

  @override
  Future<SessionSummaryDto> redo({required String sessionId}) async =>
      _fail('redo');

  @override
  Future<NativeDisplayListPayload> renderDisplayList({
    required String sessionId,
  }) async =>
      _fail('renderDisplayList');

  @override
  Future<HitTestResultDto?> hitTest({
    required String sessionId,
    required int page,
    required double xPt,
    required double yPt,
  }) async =>
      _fail('hitTest');

  @override
  Future<ExportArtifactDto> exportPdf({
    required String sessionId,
    PdfBackendRequestDto backend = const OfficeDisplayListVectorPdfBackend(),
  }) async =>
      _fail('exportPdf');

  @override
  Future<ExportArtifactDto> exportDocx({required String sessionId}) async =>
      _fail('exportDocx');

  @override
  Future<SessionSummaryDto> importDocx({
    required Uint8List docxBytes,
    String? sourceRelPath,
  }) async =>
      _fail('importDocx');

  @override
  Future<ExportArtifactDto> exportPptx({required String sessionId}) async =>
      _fail('exportPptx');

  @override
  Future<SessionSummaryDto> importPptx({
    required Uint8List pptxBytes,
    String? sourceRelPath,
  }) async =>
      _fail('importPptx');

  @override
  Future<List<BibEntryDto>> parseBibtexEntries({
    required String bibtexSource,
    CitationStyleDto style = CitationStyleDto.apa7,
  }) async =>
      _fail('parseBibtexEntries');

  @override
  Future<void> closeSession({required String sessionId}) async =>
      _fail('closeSession');

  @override
  Future<LatencyStatsDto> getLatencyStats({String? sessionId}) async =>
      _fail('getLatencyStats');
}
