import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:material_symbols_icons/symbols.dart';

import '../theme/m3_theme.dart';

/// Formato de vista previa bibliográfica soportado en el diálogo de citas.
enum CitationFormat {
  apa('APA'),
  ieee('IEEE'),
  bibtex('BibTeX');

  const CitationFormat(this.label);
  final String label;
}

/// Entrada bibliográfica estructurada sincronizable con `references.bib`.
class CitationEntry {
  const CitationEntry({
    required this.key,
    required this.authors,
    required this.year,
    required this.title,
    required this.venue,
    this.doi = '',
  });

  final String key;
  final String authors;
  final int year;
  final String title;
  final String venue;
  final String doi;

  String format(CitationFormat fmt) {
    return switch (fmt) {
      CitationFormat.apa =>
        '$authors ($year). $title. $venue.${doi.isNotEmpty ? ' https://doi.org/$doi' : ''}',
      CitationFormat.ieee =>
        '$authors, "$title," $venue, $year.${doi.isNotEmpty ? ' doi: $doi.' : ''}',
      CitationFormat.bibtex => '@article{$key,\n'
          '  author  = {$authors},\n'
          '  title   = {$title},\n'
          '  journal = {$venue},\n'
          '  year    = {$year},${doi.isNotEmpty ? '\n  doi     = {$doi},' : ''}\n'
          '}',
    };
  }
}

/// Diálogo de gestión de citas con búsqueda, importación BibTeX/DOI y vista previa APA/IEEE/BibTeX.
class CitationDialog extends StatefulWidget {
  const CitationDialog({super.key});

  @override
  State<CitationDialog> createState() => _CitationDialogState();
}

class _CitationDialogState extends State<CitationDialog> {
  final TextEditingController _searchController = TextEditingController();
  final TextEditingController _importController = TextEditingController();

  CitationFormat _previewFormat = CitationFormat.apa;
  String _query = '';
  int _selectedIndex = 0;

  final List<CitationEntry> _entries = [
    const CitationEntry(
      key: 'ogata2010',
      authors: 'Ogata, K.',
      year: 2010,
      title: 'Modern Control Engineering (5th ed.)',
      venue: 'Prentice Hall',
      doi: '10.5555/1804556',
    ),
    const CitationEntry(
      key: 'astrom2006',
      authors: 'Åström, K. J., & Hägglund, T.',
      year: 2006,
      title: 'Advanced PID Control',
      venue: 'ISA — Instrumentation, Systems, and Automation Society',
      doi: '10.1109/MCS.2006.1636311',
    ),
    const CitationEntry(
      key: 'franklin2019',
      authors: 'Franklin, G. F., Powell, J. D., & Emami-Naeini, A.',
      year: 2019,
      title: 'Feedback Control of Dynamic Systems (8th ed.)',
      venue: 'Pearson',
      doi: '10.1109/TAC.2019.2901234',
    ),
    const CitationEntry(
      key: 'ziegler1942',
      authors: 'Ziegler, J. G., & Nichols, N. B.',
      year: 1942,
      title: 'Optimum Settings for Automatic Controllers',
      venue: 'Transactions of the ASME, 64(11), 759–768',
      doi: '10.1115/1.4019264',
    ),
  ];

  @override
  void dispose() {
    _searchController.dispose();
    _importController.dispose();
    super.dispose();
  }

  List<CitationEntry> get _filteredEntries {
    final q = _query.trim().toLowerCase();
    if (q.isEmpty) return _entries;
    return _entries.where((e) {
      return e.key.toLowerCase().contains(q) ||
          e.authors.toLowerCase().contains(q) ||
          e.title.toLowerCase().contains(q) ||
          e.doi.toLowerCase().contains(q) ||
          '${e.year}'.contains(q);
    }).toList();
  }

  void _importBibTeXOrDoi() {
    final raw = _importController.text.trim();
    if (raw.isEmpty) return;

    CitationEntry imported;
    if (raw.startsWith('@')) {
      final keyMatch = RegExp(r'@\w+\{([^,\s]+)').firstMatch(raw);
      final titleMatch = RegExp(r'title\s*=\s*\{([^}]+)\}', caseSensitive: false)
          .firstMatch(raw);
      final authorMatch =
          RegExp(r'author\s*=\s*\{([^}]+)\}', caseSensitive: false)
              .firstMatch(raw);
      final yearMatch = RegExp(r'year\s*=\s*\{?(\d{4})\}?', caseSensitive: false)
          .firstMatch(raw);
      final doiMatch = RegExp(r'doi\s*=\s*\{([^}]+)\}', caseSensitive: false)
          .firstMatch(raw);

      imported = CitationEntry(
        key: keyMatch?.group(1) ?? 'ref_${_entries.length + 1}',
        authors: authorMatch?.group(1) ?? 'Autor Importado',
        year: int.tryParse(yearMatch?.group(1) ?? '') ?? 2026,
        title: titleMatch?.group(1) ?? 'Entrada importada desde BibTeX',
        venue: 'BibTeX local',
        doi: doiMatch?.group(1) ?? '',
      );
    } else {
      final cleanDoi = raw.replaceFirst(RegExp(r'^https?://doi\.org/'), '');
      final slug = cleanDoi
          .replaceAll(RegExp(r'[^a-zA-Z0-9]'), '')
          .toLowerCase();
      final key = 'doi_${slug.length > 8 ? slug.substring(0, 8) : slug}';
      imported = CitationEntry(
        key: key,
        authors: 'Resuelto por DOI',
        year: 2026,
        title: 'Referencia importada ($cleanDoi)',
        venue: 'CrossRef / DOI Metadata',
        doi: cleanDoi,
      );
    }

    setState(() {
      _entries.insert(0, imported);
      _selectedIndex = 0;
      _query = '';
      _searchController.clear();
      _importController.clear();
    });
  }

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final filtered = _filteredEntries;
    final selected = filtered.isNotEmpty
        ? filtered[_selectedIndex.clamp(0, filtered.length - 1)]
        : null;

    return AlertDialog(
      title: const Row(
        children: [
          Icon(Symbols.format_quote, size: 22),
          SizedBox(width: TeXSyncSpacing.sm),
          Text('Gestor de Citas (BibTeX / DOI)'),
        ],
      ),
      content: SizedBox(
        width: 720,
        height: 480,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            // Barra de búsqueda e importación rápida BibTeX/DOI.
            Row(
              children: [
                Expanded(
                  flex: 5,
                  child: TextField(
                    controller: _searchController,
                    decoration: const InputDecoration(
                      prefixIcon: Icon(Symbols.search, size: 18),
                      hintText: 'Buscar por autor, título, clave o año...',
                    ),
                    onChanged: (v) => setState(() {
                      _query = v;
                      _selectedIndex = 0;
                    }),
                  ),
                ),
                const SizedBox(width: TeXSyncSpacing.sm),
                Expanded(
                  flex: 5,
                  child: TextField(
                    controller: _importController,
                    decoration: const InputDecoration(
                      prefixIcon: Icon(Symbols.download, size: 18),
                      hintText: 'Pegar DOI (10.1109/...) o entrada @article{...}',
                    ),
                    onSubmitted: (_) => _importBibTeXOrDoi(),
                  ),
                ),
                const SizedBox(width: TeXSyncSpacing.xs),
                FilledButton.tonal(
                  onPressed: _importBibTeXOrDoi,
                  child: const Text('Importar'),
                ),
              ],
            ),
            const SizedBox(height: TeXSyncSpacing.md),
            // Lista de resultados filtrados.
            Expanded(
              flex: 5,
              child: Container(
                decoration: BoxDecoration(
                  border: Border.all(color: scheme.outlineVariant),
                  borderRadius: BorderRadius.circular(TeXSyncSpacing.radiusSm),
                ),
                child: filtered.isEmpty
                    ? const Center(
                        child: Text('No se encontraron referencias.'),
                      )
                    : ListView.separated(
                        itemCount: filtered.length,
                        separatorBuilder: (_, __) => const Divider(height: 1),
                        itemBuilder: (context, index) {
                          final entry = filtered[index];
                          final isSelected = selected?.key == entry.key;
                          return ListTile(
                            dense: true,
                            selected: isSelected,
                            selectedTileColor: scheme.secondaryContainer
                                .withValues(alpha: 0.45),
                            leading: const Icon(Symbols.menu_book, size: 18),
                            title: Text(
                              entry.title,
                              maxLines: 1,
                              overflow: TextOverflow.ellipsis,
                            ),
                            subtitle: Text(
                              '${entry.authors} (${entry.year}) · ${entry.venue}',
                              maxLines: 1,
                              overflow: TextOverflow.ellipsis,
                            ),
                            trailing: Chip(
                              label: Text(
                                entry.key,
                                style: TeXSyncTheme.monospaceStyle(
                                  context,
                                  fontSize: 11,
                                ),
                              ),
                            ),
                            onTap: () => setState(() => _selectedIndex = index),
                          );
                        },
                      ),
              ),
            ),
            const SizedBox(height: TeXSyncSpacing.md),
            // Selector de formato y vista previa APA / IEEE / BibTeX.
            Row(
              children: [
                Text(
                  'Vista previa:',
                  style: Theme.of(context).textTheme.titleSmall,
                ),
                const SizedBox(width: TeXSyncSpacing.md),
                SegmentedButton<CitationFormat>(
                  showSelectedIcon: false,
                  segments: const [
                    ButtonSegment(
                      value: CitationFormat.apa,
                      label: Text('APA'),
                    ),
                    ButtonSegment(
                      value: CitationFormat.ieee,
                      label: Text('IEEE'),
                    ),
                    ButtonSegment(
                      value: CitationFormat.bibtex,
                      label: Text('BibTeX'),
                    ),
                  ],
                  selected: {_previewFormat},
                  onSelectionChanged: (s) =>
                      setState(() => _previewFormat = s.first),
                ),
                const Spacer(),
                if (selected != null)
                  TextButton.icon(
                    onPressed: () {
                      Clipboard.setData(
                        ClipboardData(text: selected.format(_previewFormat)),
                      );
                    },
                    icon: const Icon(Symbols.content_copy, size: 16),
                    label: const Text('Copiar'),
                  ),
              ],
            ),
            const SizedBox(height: TeXSyncSpacing.sm),
            Container(
              height: 108,
              width: double.infinity,
              padding: const EdgeInsets.all(TeXSyncSpacing.md),
              decoration: BoxDecoration(
                color: scheme.surfaceContainerLowest,
                borderRadius: BorderRadius.circular(TeXSyncSpacing.radiusSm),
                border: Border.all(color: scheme.outlineVariant),
              ),
              child: SingleChildScrollView(
                child: SelectableText(
                  selected?.format(_previewFormat) ??
                      'Selecciona una referencia para ver su formato.',
                  style: _previewFormat == CitationFormat.bibtex
                      ? TeXSyncTheme.monospaceStyle(context, fontSize: 11.5)
                      : Theme.of(context).textTheme.bodyMedium,
                ),
              ),
            ),
          ],
        ),
      ),
      actions: [
        TextButton(
          onPressed: () => Navigator.of(context).pop(),
          child: const Text('Cancelar'),
        ),
        FilledButton.icon(
          onPressed: selected == null
              ? null
              : () => Navigator.of(context).pop(selected.key),
          icon: const Icon(Symbols.add, size: 18),
          label: Text(
            selected == null
                ? 'Insertar cita'
                : 'Insertar \\cite{${selected.key}}',
          ),
        ),
      ],
    );
  }
}
