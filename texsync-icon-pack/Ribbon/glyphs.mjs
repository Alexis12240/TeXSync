// SPDX-License-Identifier: Apache-2.0
// Original TeXSync ribbon vectors. Coordinates use a 16 × 16 grid.
const path = (d, ink = 'base') => `<path data-ink="${ink}" d="${d}"/>`;
const dot = (x, y, r = 0.72, ink = 'accent') =>
  `<circle data-ink="${ink}" cx="${x}" cy="${y}" r="${r}" data-solid="true"/>`;
const b = d => path(d);
const a = d => path(d, 'accent');
const page = b('M12.5 6v7.5h-9V2.5H9l3.5 3.5H9V2.5');
const sheet = b('M3.5 2.5h9v11h-9z');
const lens = b('M11 6.5a4.5 4.5 0 1 1-9 0 4.5 4.5 0 0 1 9 0Z');
const handle = a('m10 10 4 4');
const calendar = b('M2.5 4h11v9.5h-11zM3 7h10');
const tabs = a('M5 2v3m6-3v3');
const globe = b('M13.5 8a5.5 5.5 0 1 1-11 0 5.5 5.5 0 0 1 11 0Z');
const frame = b('M2 6V2h4m4 0h4v4m0 4v4h-4m-4 0H2v-4');
const zoom = lens + handle;

export const localGlyphs = {
  MoreTabs: b('M3 4h4v2.5H3zM9 4h4v2.5H9z') + a('m5 10 3 3 3-3'),
  WordCount: b('M2 3h11M2 6h8m-8 3h4') + a('M8.5 11h6m-6 2.5h6m-4.8 1 .8-4.5m1.7 4.5.8-4.5'),
  Footnote: sheet + b('M5.5 6h3') + a('M5.5 10h5m-4 2h2'),
  CrossReference: b('M2 3h5v4H2zm7 6h5v4H9z') + a('M8.5 4.5H12V8m-1.5-1.5L12 8l1.5-1.5M4 8v3.5h3.5'),
  PageNumber: page + a('m6.5 8 1.5-1v5m-1.5 0H10'),
  Hyphenation: b('M2 6l2-3 2 3M3 5h2m5 5h2.5a1 1 0 0 1 0 2H10m0-2v4h2.5a1 1 0 0 0 0-2') + a('M7.5 6h3M2 10v3h5'),
  CitationStyle: b('M3 2.5h10v11H3zM5.5 11h5') + a('m7 5.5-1.5 1.5v1m5-2.5L9 7v1'),
  ZoomMenu: zoom + a('m10.5 2.5 2 2 2-2'),
  ZoomActual: frame + b('m6 6 1-1v6') + a('M9.5 6.5h.1m-.1 2.5h.1m2.4-3 1-1v6'),
  AcademicSample: sheet + a('M6 5h4m-2 0v2') + b('M5.5 9h5m-5 2h5'),
  ModernSample: sheet + b('M6 9h2m-2 2h4') + a('M6 5h4v2H6z'),
  ThesisSample: sheet + a('M6 5h4m-3.5 3h3') + dot(8, 11, .75),
  DateShort: calendar + tabs + a('M5 10h3'),
  DateLong: calendar + tabs + a('M5 9h6m-6 2h6'),
  DateIso: calendar + tabs + a('M5 10h1m1.5 0h1m1.5 0h1'),
  SymbolSection: b('M10 4c0-2-4-2.3-4-.3 0 2.3 5 2 5 4.3 0 2.2-5 1.8-5 4 0 2.3 4 2.3 4 .3') + a('M7.3 5.4c-3.8.8-3.2 3.3 1.3 4.9'),
  SymbolPlusMinus: b('M3.5 7h9M8 2.5v9') + a('M3.5 13h9'),
  SymbolTimes: b('m4 4 8 8') + a('m12 4-8 8'),
  SymbolAlpha: b('M9.5 8C8.5 2.5 3 3.5 3 8s5.5 5.5 6.5 0L12 4') + a('M9.5 8q1 5 3.5 4'),
  SymbolPi: b('M6 5v7m4-7v7h2') + a('M3 6q1-2 3-2h7'),
  SymbolBeta: b('M5 14V5.5a3.1 3.1 0 0 1 6.2 0c0 1.5-1.4 2.5-3.2 2.5') + a('M8 8c2.2 0 4 1 4 3 0 3.3-5 4-7 1.5'),
  SymbolDelta: b('m2.5 12.5 5.5-9 5.5 9') + a('M2.5 12.5h11'),
  SymbolLambda: b('M4.5 3.5H6l5 9h1.5') + a('m8 7-4 5.5'),
  SymbolOmega: b('M6 11v-1a4.2 4.2 0 1 1 4 0v1') + a('M3.5 11v2H6v-2m4 0v2h2.5v-2'),
  SymbolDegrees: b('M9.5 6.5a2.5 2.5 0 1 1-5 0 2.5 2.5 0 0 1 5 0Z') + a('M11.8 11.5h.2'),
  SymbolLessEqual: b('m12 3.5-8 4 8 4') + a('M4 14h8'),
  SymbolGreaterEqual: b('m4 3.5 8 4-8 4') + a('M4 14h8'),
  SymbolNotEqual: b('M3.5 6h9m-9 4h9') + a('m10 3.5-4 9'),
  SymbolApproximate: b('M3 6c3-4 7 4 10 0') + a('M3 10c3-4 7 4 10 0'),
  SymbolSquareRoot: b('M2 9h2l2.5 4 2.8-10H14') + a('M10.8 7h2.7m-2.7 2.8h2.7'),
  SymbolBullet: dot(8, 8, 2.4),
  SymbolRegistered: globe + a('M6.5 10.5V5.5h2a1.3 1.3 0 0 1 0 2.6h-2m2 0 1.5 2.4'),
};
