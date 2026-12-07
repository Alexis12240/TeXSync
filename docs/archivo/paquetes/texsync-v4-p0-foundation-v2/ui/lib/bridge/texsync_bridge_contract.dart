// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

/// Anti-simulation Dart FFI bridge contract for TeXSync v4 (P0 Foundation v2 — Stage E).
///
/// Version alignment note:
/// - `ui/pubspec.yaml` MUST pin `flutter_rust_bridge: ^2.13.0` to match the
///   resolved Windows `pubspec.lock` and `core/Cargo.toml`.
///
/// Path-security separation:
/// - Explicit user-selected OS paths from `file_selector` (Windows drive prefixes,
///   spaces, Unicode accents) MUST flow through [TeXSyncCoreBridge.openUserFile]
///   and [TeXSyncCoreBridge.saveDocumentAtomic], validated in Rust via
///   `validate_user_selected_path(..., UserPathOp::OpenExisting | CreateOrOverwrite)`.
/// - Internal archive/project relative paths (`sourceRelPath` in `importDocx` /
///   `importPptx`) MUST NEVER receive raw absolute Windows paths.
///
/// Anti-simulation policy:
/// - Production UI code MUST NOT fall back to `DisplayListDto.demo*()` or fabricate
///   telemetry via `math.Random(42)` when the native Rust FFI library is absent.
/// - Inject [UnattachedTeXSyncBridge] until `frb_generated.dart` wires [FrbTeXSyncBridge].
library texsync_bridge_contract;

import 'dart:typed_data';

/// Expected `flutter_rust_bridge` Dart dependency constraint aligned with Windows `pubspec.lock`.
const String kExpectedFlutterRustBridgeVersion = '^2.13.0';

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
        'y genera los bindings con flutter_rust_bridge ^2.13.0.',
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

  /// Concise title suitable for a persistent honest banner in `TeXSyncShellV2`.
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

/// Exception thrown when Rust detects a concurrent modification or stale revision
/// during [TeXSyncCoreBridge.saveDocumentAtomic] (`FfiError::RevisionConflict`).
class RevisionConflictException implements Exception {
  const RevisionConflictException({
    required this.sessionId,
    required this.absolutePath,
    required this.expectedRevision,
    required this.actualRevision,
    this.expectedHash,
    this.actualHash,
    this.detail,
  });

  final String sessionId;
  final String absolutePath;
  final int expectedRevision;
  final int actualRevision;
  final String? expectedHash;
  final String? actualHash;
  final String? detail;

  @override
  String toString() {
    final hashNote = (expectedHash != null || actualHash != null)
        ? ' [hash esperado=$expectedHash, actual=$actualHash]'
        : '';
    final extra = (detail != null && detail!.isNotEmpty) ? ' — $detail' : '';
    return 'RevisionConflict($sessionId @ $absolutePath: '
        'esperada rev.$expectedRevision, actual rev.$actualRevision$hashNote)$extra';
  }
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
    this.contentHash,
  });

  final String sessionId;
  final String title;
  final int nodeCount;
  final int revision;
  final int pageCount;
  final bool canUndo;
  final bool canRedo;

  /// Optional cryptographic content digest of the file loaded from disk.
  final String? contentHash;
}

/// Mirrors `texsync_ffi::SaveAtomicResult` returned by `save_document_atomic`.
class SaveAtomicResultDto {
  const SaveAtomicResultDto({
    required this.absolutePath,
    required this.savedRevision,
    required this.bytesWritten,
    required this.contentHash,
    this.backupPath,
  });

  final String absolutePath;
  final int savedRevision;
  final int bytesWritten;
  final String contentHash;
  final String? backupPath;
}

/// Mirrors `texsync_pkg::CompileDiagnostic`.
class CompileDiagnosticDto {
  const CompileDiagnosticDto({
    required this.severity,
    required this.message,
    this.file,
    this.line,
  });

  /// `'error'` or `'warning'`.
  final String severity;
  final String message;
  final String? file;
  final int? line;
}

/// Mirrors `texsync_ffi::CompileLatexResult`.
class CompileLatexResultDto {
  const CompileLatexResultDto({
    required this.success,
    required this.engine,
    required this.elapsedMs,
    this.pdfBytes,
    this.synctexAvailable = false,
    this.diagnostics = const <CompileDiagnosticDto>[],
    this.logExcerpt = '',
  });

  final bool success;
  final String engine;
  final double elapsedMs;
  final Uint8List? pdfBytes;
  final bool synctexAvailable;
  final List<CompileDiagnosticDto> diagnostics;
  final String logExcerpt;
}

/// Mirrors `texsync_layout::synctex::SyncTexPdfTarget`.
class SyncTexPdfTargetDto {
  const SyncTexPdfTargetDto({
    required this.page,
    required this.xPt,
    required this.yPt,
    this.widthPt = 0.0,
    this.heightPt = 0.0,
  });

  /// 1-based PDF page number.
  final int page;
  final double xPt;
  final double yPt;
  final double widthPt;
  final double heightPt;
}

/// Mirrors `texsync_layout::synctex::SyncTexSourceTarget`.
class SyncTexSourceTargetDto {
  const SyncTexSourceTargetDto({
    required this.file,
    required this.line,
    this.column,
  });

  final String file;

  /// 1-based source line number.
  final int line;
  final int? column;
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

/// Clean contract implemented by [FrbTeXSyncBridge] (`flutter_rust_bridge` `^2.13.0`)
/// and by [UnattachedTeXSyncBridge] when the native binary is absent.
abstract interface class TeXSyncCoreBridge {
  /// Current capability state (`connected`, `unavailable`, or `error`).
  BridgeCapabilityState get capabilityState;

  /// Detailed diagnostic status for rendering an honest banner in the UI.
  BridgeStatus get status;

  /// Opens a user-selected file from disk using an explicit absolute OS path
  /// (including Windows drive prefixes and Unicode characters) returned by
  /// `file_selector`. Never routed through `sourceRelPath`.
  Future<SessionSummaryDto> openUserFile({
    required String absolutePath,
  });

  /// Atomically writes the active session to [absolutePath] in Rust using
  /// NTFS-safe staging, symlink/junction validation, and optimistic concurrency
  /// checks against [expectedRevision] and optional [expectedHash].
  ///
  /// Throws [RevisionConflictException] when Rust reports `FfiError::RevisionConflict`.
  Future<SaveAtomicResultDto> saveDocumentAtomic({
    required String sessionId,
    required String absolutePath,
    required int expectedRevision,
    String? expectedHash,
  });

  /// Compiles the active session using a hardened local TeX engine
  /// (`'pdflatex'`, `'xelatex'`, or `'lualatex'`).
  Future<CompileLatexResultDto> compileLatex({
    required String sessionId,
    required String engine,
  });

  /// Resolves a source `(file, line)` coordinate to a PDF target via SyncTeX.
  Future<SyncTexPdfTargetDto?> synctexForward({
    required String sessionId,
    required String file,
    required int line,
  });

  /// Resolves a PDF `(page, xPt, yPt)` coordinate to a source location via SyncTeX.
  Future<SyncTexSourceTargetDto?> synctexReverse({
    required String sessionId,
    required int page,
    required double xPt,
    required double yPt,
  });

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

  /// Imports raw `.docx` bytes. [sourceRelPath] is strictly for internal
  /// relative project/archive identifiers (validated by `validate_safe_rel_path`),
  /// never raw absolute OS paths from `file_selector`.
  Future<SessionSummaryDto> importDocx({
    required Uint8List docxBytes,
    String? sourceRelPath,
  });

  Future<ExportArtifactDto> exportPptx({required String sessionId});

  /// Imports raw `.pptx` bytes. [sourceRelPath] is strictly for internal
  /// relative project/archive identifiers (validated by `validate_safe_rel_path`),
  /// never raw absolute OS paths from `file_selector`.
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
  Future<SessionSummaryDto> openUserFile({
    required String absolutePath,
  }) async =>
      _fail('openUserFile');

  @override
  Future<SaveAtomicResultDto> saveDocumentAtomic({
    required String sessionId,
    required String absolutePath,
    required int expectedRevision,
    String? expectedHash,
  }) async =>
      _fail('saveDocumentAtomic');

  @override
  Future<CompileLatexResultDto> compileLatex({
    required String sessionId,
    required String engine,
  }) async =>
      _fail('compileLatex');

  @override
  Future<SyncTexPdfTargetDto?> synctexForward({
    required String sessionId,
    required String file,
    required int line,
  }) async =>
      _fail('synctexForward');

  @override
  Future<SyncTexSourceTargetDto?> synctexReverse({
    required String sessionId,
    required int page,
    required double xPt,
    required double yPt,
  }) async =>
      _fail('synctexReverse');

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

/// Ready-to-wire `flutter_rust_bridge` (`^2.13.0`) adapter template.
///
/// Once `flutter_rust_bridge_codegen generate` produces `lib/bridge/frb_generated.dart`
/// and `lib/bridge/api.dart`, instantiate [FrbTeXSyncBridge] passing the generated
/// async FFI bindings (or subclass/bind directly in `frb_adapter.dart`).
///
/// Any unbound delegate fails fast with [BridgeUnavailableException] rather than
/// simulating data.
class FrbTeXSyncBridge implements TeXSyncCoreBridge {
  FrbTeXSyncBridge({
    BridgeStatus status = const BridgeStatus.connected(),
    Future<SessionSummaryDto> Function({required String absolutePath})?
        onOpenUserFile,
    Future<SaveAtomicResultDto> Function({
      required String sessionId,
      required String absolutePath,
      required int expectedRevision,
      String? expectedHash,
    })? onSaveDocumentAtomic,
    Future<CompileLatexResultDto> Function({
      required String sessionId,
      required String engine,
    })? onCompileLatex,
    Future<SyncTexPdfTargetDto?> Function({
      required String sessionId,
      required String file,
      required int line,
    })? onSynctexForward,
    Future<SyncTexSourceTargetDto?> Function({
      required String sessionId,
      required int page,
      required double xPt,
      required double yPt,
    })? onSynctexReverse,
    Future<SessionSummaryDto> Function({
      required String latexSource,
      required TargetFormatDto format,
    })? onOpenLatex,
    Future<SessionSummaryDto> Function({
      required String sessionId,
      required TextEditRequestDto edit,
    })? onApplyTextEdit,
    Future<String> Function({required String sessionId})? onEmitLatex,
    Future<SessionSummaryDto> Function({required String sessionId})? onUndo,
    Future<SessionSummaryDto> Function({required String sessionId})? onRedo,
    Future<NativeDisplayListPayload> Function({required String sessionId})?
        onRenderDisplayList,
    Future<HitTestResultDto?> Function({
      required String sessionId,
      required int page,
      required double xPt,
      required double yPt,
    })? onHitTest,
    Future<ExportArtifactDto> Function({
      required String sessionId,
      required PdfBackendRequestDto backend,
    })? onExportPdf,
    Future<ExportArtifactDto> Function({required String sessionId})?
        onExportDocx,
    Future<SessionSummaryDto> Function({
      required Uint8List docxBytes,
      String? sourceRelPath,
    })? onImportDocx,
    Future<ExportArtifactDto> Function({required String sessionId})?
        onExportPptx,
    Future<SessionSummaryDto> Function({
      required Uint8List pptxBytes,
      String? sourceRelPath,
    })? onImportPptx,
    Future<List<BibEntryDto>> Function({
      required String bibtexSource,
      required CitationStyleDto style,
    })? onParseBibtexEntries,
    Future<void> Function({required String sessionId})? onCloseSession,
    Future<LatencyStatsDto> Function({String? sessionId})? onGetLatencyStats,
  })  : _status = status,
        _onOpenUserFile = onOpenUserFile,
        _onSaveDocumentAtomic = onSaveDocumentAtomic,
        _onCompileLatex = onCompileLatex,
        _onSynctexForward = onSynctexForward,
        _onSynctexReverse = onSynctexReverse,
        _onOpenLatex = onOpenLatex,
        _onApplyTextEdit = onApplyTextEdit,
        _onEmitLatex = onEmitLatex,
        _onUndo = onUndo,
        _onRedo = onRedo,
        _onRenderDisplayList = onRenderDisplayList,
        _onHitTest = onHitTest,
        _onExportPdf = onExportPdf,
        _onExportDocx = onExportDocx,
        _onImportDocx = onImportDocx,
        _onExportPptx = onExportPptx,
        _onImportPptx = onImportPptx,
        _onParseBibtexEntries = onParseBibtexEntries,
        _onCloseSession = onCloseSession,
        _onGetLatencyStats = onGetLatencyStats;

  final BridgeStatus _status;

  final Future<SessionSummaryDto> Function({required String absolutePath})?
      _onOpenUserFile;
  final Future<SaveAtomicResultDto> Function({
    required String sessionId,
    required String absolutePath,
    required int expectedRevision,
    String? expectedHash,
  })? _onSaveDocumentAtomic;
  final Future<CompileLatexResultDto> Function({
    required String sessionId,
    required String engine,
  })? _onCompileLatex;
  final Future<SyncTexPdfTargetDto?> Function({
    required String sessionId,
    required String file,
    required int line,
  })? _onSynctexForward;
  final Future<SyncTexSourceTargetDto?> Function({
    required String sessionId,
    required int page,
    required double xPt,
    required double yPt,
  })? _onSynctexReverse;
  final Future<SessionSummaryDto> Function({
    required String latexSource,
    required TargetFormatDto format,
  })? _onOpenLatex;
  final Future<SessionSummaryDto> Function({
    required String sessionId,
    required TextEditRequestDto edit,
  })? _onApplyTextEdit;
  final Future<String> Function({required String sessionId})? _onEmitLatex;
  final Future<SessionSummaryDto> Function({required String sessionId})?
      _onUndo;
  final Future<SessionSummaryDto> Function({required String sessionId})?
      _onRedo;
  final Future<NativeDisplayListPayload> Function({required String sessionId})?
      _onRenderDisplayList;
  final Future<HitTestResultDto?> Function({
    required String sessionId,
    required int page,
    required double xPt,
    required double yPt,
  })? _onHitTest;
  final Future<ExportArtifactDto> Function({
    required String sessionId,
    required PdfBackendRequestDto backend,
  })? _onExportPdf;
  final Future<ExportArtifactDto> Function({required String sessionId})?
      _onExportDocx;
  final Future<SessionSummaryDto> Function({
    required Uint8List docxBytes,
    String? sourceRelPath,
  })? _onImportDocx;
  final Future<ExportArtifactDto> Function({required String sessionId})?
      _onExportPptx;
  final Future<SessionSummaryDto> Function({
    required Uint8List pptxBytes,
    String? sourceRelPath,
  })? _onImportPptx;
  final Future<List<BibEntryDto>> Function({
    required String bibtexSource,
    required CitationStyleDto style,
  })? _onParseBibtexEntries;
  final Future<void> Function({required String sessionId})? _onCloseSession;
  final Future<LatencyStatsDto> Function({String? sessionId})?
      _onGetLatencyStats;

  @override
  BridgeCapabilityState get capabilityState => _status.state;

  @override
  BridgeStatus get status => _status;

  Never _unbound(String operation) {
    throw BridgeUnavailableException(
      operation: operation,
      status: BridgeStatus.error(
        reason:
            'El enlace FRB para "$operation" aún no está conectado a frb_generated.dart.',
        nativeLibraryHint: _status.nativeLibraryHint,
      ),
    );
  }

  @override
  Future<SessionSummaryDto> openUserFile({required String absolutePath}) {
    final fn = _onOpenUserFile;
    if (fn == null) _unbound('openUserFile');
    return fn(absolutePath: absolutePath);
  }

  @override
  Future<SaveAtomicResultDto> saveDocumentAtomic({
    required String sessionId,
    required String absolutePath,
    required int expectedRevision,
    String? expectedHash,
  }) {
    final fn = _onSaveDocumentAtomic;
    if (fn == null) _unbound('saveDocumentAtomic');
    return fn(
      sessionId: sessionId,
      absolutePath: absolutePath,
      expectedRevision: expectedRevision,
      expectedHash: expectedHash,
    );
  }

  @override
  Future<CompileLatexResultDto> compileLatex({
    required String sessionId,
    required String engine,
  }) {
    final fn = _onCompileLatex;
    if (fn == null) _unbound('compileLatex');
    return fn(sessionId: sessionId, engine: engine);
  }

  @override
  Future<SyncTexPdfTargetDto?> synctexForward({
    required String sessionId,
    required String file,
    required int line,
  }) {
    final fn = _onSynctexForward;
    if (fn == null) _unbound('synctexForward');
    return fn(sessionId: sessionId, file: file, line: line);
  }

  @override
  Future<SyncTexSourceTargetDto?> synctexReverse({
    required String sessionId,
    required int page,
    required double xPt,
    required double yPt,
  }) {
    final fn = _onSynctexReverse;
    if (fn == null) _unbound('synctexReverse');
    return fn(sessionId: sessionId, page: page, xPt: xPt, yPt: yPt);
  }

  @override
  Future<SessionSummaryDto> openLatex({
    required String latexSource,
    required TargetFormatDto format,
  }) {
    final fn = _onOpenLatex;
    if (fn == null) _unbound('openLatex');
    return fn(latexSource: latexSource, format: format);
  }

  @override
  Future<SessionSummaryDto> applyTextEdit({
    required String sessionId,
    required TextEditRequestDto edit,
  }) {
    final fn = _onApplyTextEdit;
    if (fn == null) _unbound('applyTextEdit');
    return fn(sessionId: sessionId, edit: edit);
  }

  @override
  Future<String> emitLatex({required String sessionId}) {
    final fn = _onEmitLatex;
    if (fn == null) _unbound('emitLatex');
    return fn(sessionId: sessionId);
  }

  @override
  Future<SessionSummaryDto> undo({required String sessionId}) {
    final fn = _onUndo;
    if (fn == null) _unbound('undo');
    return fn(sessionId: sessionId);
  }

  @override
  Future<SessionSummaryDto> redo({required String sessionId}) {
    final fn = _onRedo;
    if (fn == null) _unbound('redo');
    return fn(sessionId: sessionId);
  }

  @override
  Future<NativeDisplayListPayload> renderDisplayList({
    required String sessionId,
  }) {
    final fn = _onRenderDisplayList;
    if (fn == null) _unbound('renderDisplayList');
    return fn(sessionId: sessionId);
  }

  @override
  Future<HitTestResultDto?> hitTest({
    required String sessionId,
    required int page,
    required double xPt,
    required double yPt,
  }) {
    final fn = _onHitTest;
    if (fn == null) _unbound('hitTest');
    return fn(sessionId: sessionId, page: page, xPt: xPt, yPt: yPt);
  }

  @override
  Future<ExportArtifactDto> exportPdf({
    required String sessionId,
    PdfBackendRequestDto backend = const OfficeDisplayListVectorPdfBackend(),
  }) {
    final fn = _onExportPdf;
    if (fn == null) _unbound('exportPdf');
    return fn(sessionId: sessionId, backend: backend);
  }

  @override
  Future<ExportArtifactDto> exportDocx({required String sessionId}) {
    final fn = _onExportDocx;
    if (fn == null) _unbound('exportDocx');
    return fn(sessionId: sessionId);
  }

  @override
  Future<SessionSummaryDto> importDocx({
    required Uint8List docxBytes,
    String? sourceRelPath,
  }) {
    final fn = _onImportDocx;
    if (fn == null) _unbound('importDocx');
    return fn(docxBytes: docxBytes, sourceRelPath: sourceRelPath);
  }

  @override
  Future<ExportArtifactDto> exportPptx({required String sessionId}) {
    final fn = _onExportPptx;
    if (fn == null) _unbound('exportPptx');
    return fn(sessionId: sessionId);
  }

  @override
  Future<SessionSummaryDto> importPptx({
    required Uint8List pptxBytes,
    String? sourceRelPath,
  }) {
    final fn = _onImportPptx;
    if (fn == null) _unbound('importPptx');
    return fn(pptxBytes: pptxBytes, sourceRelPath: sourceRelPath);
  }

  @override
  Future<List<BibEntryDto>> parseBibtexEntries({
    required String bibtexSource,
    CitationStyleDto style = CitationStyleDto.apa7,
  }) {
    final fn = _onParseBibtexEntries;
    if (fn == null) _unbound('parseBibtexEntries');
    return fn(bibtexSource: bibtexSource, style: style);
  }

  @override
  Future<void> closeSession({required String sessionId}) {
    final fn = _onCloseSession;
    if (fn == null) _unbound('closeSession');
    return fn(sessionId: sessionId);
  }

  @override
  Future<LatencyStatsDto> getLatencyStats({String? sessionId}) {
    final fn = _onGetLatencyStats;
    if (fn == null) _unbound('getLatencyStats');
    return fn(sessionId: sessionId);
  }
}
