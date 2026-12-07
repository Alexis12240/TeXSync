// SPDX-License-Identifier: Apache-2.0
import { createHash } from 'node:crypto';
import { mkdirSync, readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { localGlyphs } from './glyphs.mjs';

const here = fileURLToPath(new URL('.', import.meta.url));
const read = name => readFileSync(join(here, name), 'utf8');
const material = JSON.parse(read('material-symbols.json'));
const materialGlyphs = Object.fromEntries(Object.entries(material.commands).map(([id, name]) => [
  id, material.paths[name].map(path => `<path data-ink="base" d="${path}" data-solid="true"/>`).join(''),
]));
const glyphs = { ...localGlyphs, ...materialGlyphs };
const args = process.argv.slice(2);
const areas = {
  Home: 'Inicio', Insert: 'Insertar', Design: 'Diseño', Layout: 'Disposición',
  References: 'Referencias', Review: 'Revisar', View: 'Vista',
  frame: 'Pestañas y controles auxiliares', menu: 'Opciones con comando propio',
  none: 'Campos, contenedores y marcador interno',
};
const auxiliary = {
  GroupButton: 'Grupo contraído', Fold: 'Contraer cinta', RenameDocument: 'Cambiar nombre del documento',
  NoCommand: 'Sin comando', SearchInput: 'Campo de búsqueda', SearchCount: 'Contador de coincidencias',
  SearchPanel: 'Panel de búsqueda', ReplaceInput: 'Campo de reemplazo',
  RenameInput: 'Campo de nombre del documento', Body: 'Editor del documento',
};
const noGlyph = new Set(['NoCommand', 'Body', 'SearchInput', 'SearchPanel', 'SearchCount', 'ReplaceInput', 'RenameInput']);
const palette = {
  light: { bg: '#ffffff', base: '#18181b', blue: '#1e40af', teal: '#0f766e', amber: '#92400e', violet: '#6d28d9', rose: '#a61b50' },
  dark: { bg: '#18181b', base: '#f4f4f5', blue: '#93b5ff', teal: '#6ee7d8', amber: '#fcd38d', violet: '#c4b5fd', rose: '#f9a8c9' },
};
const names = { light: 'Claro', dark: 'Oscuro', contrast: 'Alto contraste' };
const strokeWidth = 1.06;
const slug = id => id.replace(/([a-z0-9])([A-Z])/g, '$1-$2').replace(/([A-Z])([A-Z][a-z])/g, '$1-$2').toLowerCase();
const decode = text => text.replace(/\\u([0-9a-f]{4})/gi, (_, hex) => String.fromCodePoint(parseInt(hex, 16)));
const esc = text => String(text).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
const sha = text => createHash('sha256').update(text.replaceAll('\r\n', '\n'), 'utf8').digest('hex');
const idLists = (source, type) => [...source.matchAll(new RegExp(`inline constexpr ${type} (\\w+)\\[\\] = \\{([\\s\\S]*?)\\};`, 'g'))];

function extractInventory(folder) {
  const header = readFileSync(join(folder, 'Ribbon.h'), 'utf8');
  const preview = readFileSync(join(folder, 'Preview.cpp'), 'utf8');
  const labels = new Map(Object.entries(auxiliary));
  const actions = idLists(header, 'Action').find(([, id]) => id === 'Actions')[2];
  for (const [, id, label] of actions.matchAll(/\{(\w+), L"([^"]+)"/g)) labels.set(id, decode(label));
  for (const [, label, id] of preview.matchAll(/Control\(L"BUTTON", L"([^"]*)", [^,\n]+, (\w+)\);/g)) {
    if (!labels.has(id) && label) labels.set(id, decode(label));
  }

  const placements = new Map();
  function addPlacement(id, area, group, tone) {
    const prior = placements.get(id) ?? [];
    prior.push({ area, group, tone });
    placements.set(id, prior);
  }
  const commands = new Map(idLists(header, 'Id').map(([, id, members]) => [id, members.match(/\w+/g)]));
  const groups = new Map(idLists(header, 'Group').map(([, id, entries]) => [id, entries]));
  for (const [, area, label, groupId] of idLists(header, 'Tab')[0][2].matchAll(/\{(\w+), L"([^"]+)", \d+, (\w+)\}/g)) {
    labels.set(area, decode(label));
    for (const [, groupLabel, list, tone] of groups.get(groupId).matchAll(/\{L"([^"]+)", (\w+), GroupLayout::\w+(?:, IconTone::(\w+))?[^}]*\}/g)) {
      for (const id of commands.get(list)) addPlacement(id, area, decode(groupLabel), tone?.toLowerCase() ?? 'blue');
    }
  }
  const menu = Object.fromEntries(idLists(header, 'MenuItem').map(([, group, entries]) => [
    group, [...entries.matchAll(/\{L"([^"]+)"(?:, (\w+)[^}]*)?\}/g)].map(([, label, id = 'NoCommand']) => {
      const decoded = decode(label);
      if (id !== 'NoCommand') {
        if (!labels.has(id)) labels.set(id, decoded);
        addPlacement(id, 'menu', group, id.startsWith('Symbol') ? 'violet' : 'blue');
      }
      return { label: decoded, id };
    }),
  ]));

  let number = -1;
  const enumBody = header.match(/enum Id : unsigned short \{([^}]+)\}/)[1];
  const rows = enumBody.split(',').map(entry => {
    const [id, explicit] = entry.trim().split(/\s*=\s*/);
    number = explicit ? Number(explicit) : number + 1;
    if (!labels.has(id)) throw new Error(`Falta etiqueta para ${id}`);
    const locations = placements.get(id) ?? [];
    const area = Object.hasOwn(areas, id) ? 'frame' : locations[0]?.area ?? (noGlyph.has(id) ? 'none' : 'frame');
    return { id, number, label: labels.get(id), area, locations, tone: locations[0]?.tone ?? 'blue',
      svg: noGlyph.has(id) ? null : `svg/${slug(id)}.svg` };
  });
  rows.push({ id: 'ExpandRibbon', number: null, label: 'Expandir cinta', area: 'frame', locations: [],
    tone: 'blue', svg: 'svg/expand-ribbon.svg', variantOf: 'Fold' });
  return { license: 'Apache-2.0', source: { 'Ribbon.h': sha(header), 'Preview.cpp': sha(preview) }, commands: rows, menus: menu };
}

const inventory = args[0] === '--snapshot' ? extractInventory(args[1]) : JSON.parse(read('inventory.json'));
const active = inventory.commands.filter(row => row.svg);
const enumRows = inventory.commands.filter(row => row.number !== null);
const enumIds = new Set(enumRows.map(row => row.id));
if (new Set(enumRows.map(row => row.number)).size !== enumRows.length ||
    Object.values(inventory.menus).flat().some(({ id }) => !enumIds.has(id))) {
  throw new Error('El inventario contiene valores repetidos o referencias a IDs desconocidos.');
}
const expectedIds = new Set(active.map(row => row.id));
const outputPaths = new Set(active.map(row => row.svg));
if (expectedIds.size !== active.length || outputPaths.size !== active.length ||
    expectedIds.size !== Object.keys(glyphs).length || Object.keys(glyphs).some(id => !expectedIds.has(id))) {
  throw new Error('El inventario, los SVG y el catálogo de glifos deben corresponder uno a uno.');
}
if (Object.keys(localGlyphs).some(id => Object.hasOwn(materialGlyphs, id))) {
  throw new Error('Cada comando debe tener una sola fuente vectorial.');
}
if (new Set(Object.values(localGlyphs)).size !== Object.keys(localGlyphs).length) {
  throw new Error('Hay geometrías locales duplicadas.');
}

const luminance = hex => {
  const channels = hex.slice(1).match(/../g).map(part => parseInt(part, 16) / 255)
    .map(c => c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
  return channels[0] * .2126 + channels[1] * .7152 + channels[2] * .0722;
};
const ratio = (fg, bg) => {
  const [low, high] = [luminance(fg), luminance(bg)].sort((a, b) => a - b);
  return (high + .05) / (low + .05);
};
for (const { bg, ...inks } of Object.values(palette)) {
  for (const ink of Object.values(inks)) {
    if (ratio(ink, bg) < 4.5) throw new Error(`El contraste de ${ink} sobre ${bg} es insuficiente.`);
  }
}

const inks = '[data-ink]{fill:none;stroke:var(--base)}[data-ink="accent"]{stroke:var(--accent)}[data-solid]{fill:var(--accent);stroke:none}[data-solid][data-ink="base"]{fill:var(--base)}';
const props = (theme, tone) => `--base:${palette[theme].base};--accent:${palette[theme][tone]}`;
const forced = '--base:CanvasText;--accent:CanvasText;color-scheme:light dark;forced-color-adjust:none';
function renderSvg({ id, label, tone }) {
  const strokes = glyphs[id].replace(/ data-ink="(base|accent)"([^>]*?)( data-solid="true")?\/>/g, (_, ink, attrs, solid) => {
    const color = palette.light[ink === 'base' ? 'base' : tone];
    return ` data-ink="${ink}"${attrs}${solid ?? ''} ${solid ? 'fill' : 'stroke'}="${color}"/>`;
  });
  const source = material.commands[id];
  const attribution = source ? `\n  <!-- Material Symbols Outlined (${source}), Google LLC. Viewport adapted for TeXSync. -->` : '';
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" width="24" height="24" fill="none" stroke-width="${strokeWidth}" stroke-linecap="round" stroke-linejoin="round">
  <!-- SPDX-License-Identifier: Apache-2.0 -->${attribution}
  <title>${esc(label)}</title>
  <style>
    svg{${props('light', tone)}}${inks}
    @media(prefers-color-scheme:dark){svg{${props('dark', tone)}}}
    @media(forced-colors:active){svg{${forced}}}
  </style>
  ${strokes}
</svg>
`;
}

function renderContactSheet() {
  const themes = Object.keys(names);
  const headings = themes.map(theme => `<th scope="col">${names[theme]} · 16 px</th><th scope="col">${names[theme]} · 24 px</th>`).join('');
  const symbols = active.map(({ id }) => `<symbol id="g-${id}" viewBox="0 0 16 16">${glyphs[id]}</symbol>`).join('\n');
  const rows = Object.entries(areas).filter(([area]) => area !== 'none').map(([area, label]) => `
  <tbody id="${area}">
    <tr class="section"><th colspan="7" scope="rowgroup">${label}</th></tr>
    ${active.filter(r => r.area === area).map(({ label, id, tone }) => `<tr>
      <th scope="row"><span>${esc(label)}</span><code>${id}</code></th>
      ${themes.flatMap(theme => [16, 24].map(size => `<td class="${theme} ${tone}"><svg width="${size}" height="${size}" viewBox="0 0 16 16" aria-hidden="true"><use href="#g-${id}"/></svg></td>`)).join('')}
    </tr>`).join('\n')}
  </tbody>`).join('\n');
  const colors = Object.keys(palette).flatMap(theme => Object.keys(palette[theme]).filter(tone => tone !== 'bg' && tone !== 'base')
    .map(tone => `.${theme}.${tone}{${props(theme, tone)}}`)).join('\n');
  const excluded = inventory.commands.filter(row => !row.svg).map(row => `<code>${row.id}</code>`).join(', ');
  return `<!doctype html>
<!-- SPDX-License-Identifier: Apache-2.0 -->
<html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Iconos de la cinta · TeXSync</title>
<style>
  :root{color-scheme:light dark;font-family:system-ui,sans-serif;background:Canvas;color:CanvasText}
  body{max-width:1024px;margin:0 auto;padding:32px 24px}
  h1{font-size:2.2rem;line-height:1.1;margin:0 0 12px;letter-spacing:-.04em}
  p{margin:0 0 20px;line-height:1.55}
  nav{display:flex;flex-wrap:wrap;gap:8px 16px;margin:0 0 24px}
  a{color:LinkText;text-underline-offset:.2em}
  .grid{overflow:auto;border:1px solid #83838a;border-radius:10px}
  table{width:100%;border-collapse:collapse;min-width:680px}
  thead th{font-size:.75rem;font-weight:600;padding:14px 3px;text-align:center}
  thead th:first-child{text-align:left;padding-left:16px;width:35%}
  tbody th{padding:7px 16px;text-align:left;font-weight:600;font-size:.875rem}
  tbody td{width:10.8%;height:38px;text-align:center;border-inline-start:1px solid #80808048}
  tbody tr{border-top:1px solid #80808060}
  .section th{padding-top:9px;padding-bottom:9px;background:color-mix(in srgb,CanvasText 8%,Canvas);font-size:.8rem}
  td svg{vertical-align:middle;stroke-width:${strokeWidth};stroke-linecap:round;stroke-linejoin:round}
  code{font-size:.72rem}
  th code{display:block;font-weight:400;margin-top:2px}
  footer{margin-top:24px;font-size:.85rem}
  .light{background:${palette.light.bg}}.dark{background:${palette.dark.bg}}
  .contrast{background:#000;--base:#fff;--accent:#fff}
  ${colors}
  ${inks}
  @media(forced-colors:active){.grid td:is(.light,.dark,.contrast){background:Canvas;${forced}}}
</style></head><body>
<svg width="0" height="0" aria-hidden="true" style="position:absolute" xmlns="http://www.w3.org/2000/svg">${symbols}</svg>
<header><h1>Iconos de la cinta de TeXSync</h1>
<p>${active.length} iconos a tamaño real. La cinta usa Material Symbols Outlined y conserva dibujos de TeXSync para signos y comandos específicos. Con un tema de contraste de Windows, la hoja usa los colores del sistema.</p>
<nav aria-label="Secciones">${Object.entries(areas).filter(([area]) => area !== 'none').map(([area, label]) => `<a href="#${area}">${label}</a>`).join('')}</nav></header>
<main><div class="grid" tabindex="0" role="region" aria-label="Hoja de contacto">
<table aria-label="Iconos por comando y tema"><thead><tr><th scope="col">Comando</th>${headings}</tr></thead>
${rows}
</table></div></main>
<footer>IDs sin icono: ${excluded}. Material Symbols Outlined de Google LLC y recursos de TeXSync bajo Apache-2.0.</footer>
</body></html>
`;
}

const verify = args[0] === '--check';
function emit(file, contents) {
  if (verify) {
    if (read(file).replaceAll('\r\n', '\n') !== contents) throw new Error(`Volver a generar ${file}.`);
  } else writeFileSync(join(here, file), contents, 'utf8');
}

if (!verify) mkdirSync(join(here, 'svg'), { recursive: true });
if (args[0] === '--snapshot') emit('inventory.json', JSON.stringify(inventory, null, 2) + '\n');
for (const row of active) emit(row.svg, renderSvg(row));
emit('contact-sheet.html', renderContactSheet());
if (readdirSync(join(here, 'svg')).some(file => !outputPaths.has(`svg/${file}`))) {
  throw new Error('Hay archivos SVG fuera del inventario.');
}
console.log(`${active.length} iconos, ${inventory.commands.length - active.length} IDs sin icono, ${Object.values(inventory.menus).flat().filter(r => r.id === 'NoCommand').length} opciones sin comando. Contraste mínimo ${Math.min(...Object.values(palette).flatMap(({bg,...inks}) => Object.values(inks).map(ink => ratio(ink,bg)))).toFixed(2)}:1.`);
