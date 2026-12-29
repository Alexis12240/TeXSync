// El buzón de TeXSync: recibe reportes anónimos y los pone como issues en un repositorio de GitHub. La llave de GitHub solo está aquí.
// Vuelve a comprobar todo lo que llega: a esta dirección puede escribirle cualquiera, no solo TeXSync.

const MAX_BYTES = 16_000;
const NEW_PER_DAY = 40; // Issues nuevos.
const ALL_PER_DAY = 500; // Con los repetidos, que solo cambian un número.
const PER_SENDER = 20; // De una misma dirección de Internet al día. Solo está en la memoria; no se guarda.

const WARN_DAYS = 30; // Con esta antelación se avisa de que la llave de GitHub vence.

const FORMATS = ['Word', 'PowerPoint', 'LaTeX', 'PDF', 'ninguno'];
const VERSION = /^\d{1,4}\.\d{1,4}\.\d{1,4}(-[a-z]{1,20}\.\d{1,5})?$/;
const SYSTEM = /^(Windows \d{1,3}\.\d{1,3}\.\d{1,6}|Linux|macOS) (X64|Arm64|X86|Arm)$/;
const NAME = /^[\w.<>`+|,]{1,400}$/;

/** El reporte, solo con los datos que se conocen y con su forma; null si algo no cuadra. */
export function read(data) {
  if (typeof data !== 'object' || data === null) return null;
  const { id, version, system, format, errors, code, calls, closed, text } = data;
  const names = (list, max) => Array.isArray(list) && list.length <= max && list.every((n) => typeof n === 'string' && NAME.test(n));
  if (typeof text !== 'string' || text.length > 2000 || typeof version !== 'string' || !VERSION.test(version) || typeof system !== 'string' || !SYSTEM.test(system) || !FORMATS.includes(format)) return null;
  if (text.trim()) return { id: '', version, system, format, text: text.trim() };
  if (typeof id !== 'string' || !/^[0-9a-f]{12}$/.test(id) || typeof code !== 'string' || !/^0x[0-9A-F]{8}$/.test(code) || !names(errors, 5) || errors.length === 0 || !names(calls, 30) || typeof closed !== 'boolean') return null;
  return { id, version, system, format, errors, code, calls, closed, text: '' };
}

/** Orden de las versiones: 0.1.0-preliminar.9 < 0.1.0-preliminar.10 < 0.1.0. */
export function isNewer(a, b) {
  const parts = (v) => {
    const [numbers, preview] = v.split('-');
    return [...numbers.split('.').map(Number), preview ? Number(preview.split('.')[1]) : Infinity];
  };
  const [x, y] = [parts(a), parts(b)];
  const at = x.findIndex((n, i) => n !== y[i]);
  return at >= 0 && x[at] > y[at];
}

// Entre vallas de código, GitHub no avisa a los @nombres ni dibuja lo que venga.
const fence = (text) => '~~~~text\n' + text.replaceAll('~~~~', '~~~') + '\n~~~~';

const last = (name) => name.split('.').pop();

function title(report) {
  if (report.text) return `Mensaje: ${report.text.split('\n')[0].slice(0, 80).replaceAll('@', '')}`;
  const place = report.calls.find((c) => c.startsWith('TeXSync.')) ?? report.calls[0] ?? 'sin sitio';
  return `${last(report.errors.at(-1))} en ${place.replace(/^TeXSync\./, '')}`.slice(0, 200) + ` [${report.id}]`;
}

function body(report, seen) {
  const about = `- TeXSync ${report.version}\n- ${report.system}\n- Documento: ${report.format}`;
  if (report.text) return `${fence(report.text)}\n\n${about}`;
  const count = (group) => Object.entries(group).map(([name, times]) => `${name} (${times})`).join(', ');
  return [
    `**Veces: ${seen.times}**${seen.closed ? `, y en ${seen.closed} TeXSync se cerró` : ''}`,
    `- Versiones: ${count(seen.versions)}\n- Sistemas: ${count(seen.systems)}\n- Documentos: ${count(seen.formats)}`,
    fence(`${report.errors.join(' > ')} (${report.code})\n${report.calls.map((c) => '  ' + c).join('\n')}`),
    'Cada vez es un equipo distinto o una versión distinta.',
  ].join('\n\n');
}

/** Uno solo para todos: atiende de uno en uno, y así dos reportes iguales a la vez no abren dos issues. */
export class Buzon {
  #turn = Promise.resolve();
  #senders = new Map();
  #day = '';

  constructor(state, env) {
    this.storage = state.storage;
    this.env = env;
  }

  async fetch(request) {
    const checks = new URL(request.url).pathname === '/llave';
    const [sender, report] = [request.headers.get('x-de') ?? '', checks ? null : await request.json()];
    const done = this.#turn.then(() => (checks ? this.#checkKey() : this.#take(report, sender)));
    this.#turn = done.catch(() => {});
    try {
      return new Response(null, { status: await done });
    } catch (problem) {
      console.error(String(problem));
      return new Response(null, { status: 502 }); // TeXSync lo intenta otro día.
    }
  }

  async #take(report, sender) {
    const day = new Date().toISOString().slice(0, 10);
    if (day !== this.#day) {
      this.#day = day;
      this.#senders.clear();
    }

    const sent = (this.#senders.get(sender) ?? 0) + 1;
    const stored = await this.storage.get('hoy');
    const today = stored?.day === day ? stored : { day, created: 0, all: 0 };
    const known = report.id ? await this.storage.get('fallo:' + report.id) : undefined;
    if (sent > PER_SENDER || today.all >= ALL_PER_DAY || (!known && today.created >= NEW_PER_DAY)) return 429;
    this.#senders.set(sender, sent);

    if (known) await this.#again(known, report);
    else await this.#create(report);

    await this.storage.put('hoy', { day, created: today.created + (known ? 0 : 1), all: today.all + 1 });
    return 202;
  }

  /** Un issue, una sola vez por llave, cuando le queda poco: al vencer dejarían de llegar reportes sin que nadie lo notara. */
  async #checkKey() {
    await this.#github('GET', '/issues?per_page=1');
    const left = (Date.parse(this.expires) - Date.now()) / 86_400_000;
    if (left <= WARN_DAYS && (await this.storage.get('avisado')) !== this.expires) {
      const steps = 'Los reportes dejarán de llegar ese día. En GitHub, Settings, Developer settings, Fine-grained tokens, abre la llave y pulsa «Regenerate token». Luego, en Cloudflare, ponla como nuevo valor del secreto LLAVE_GITHUB del buzón. No la pegues aquí.';
      await this.#github('POST', '/issues', { title: `La llave del buzón vence el ${this.expires}`, body: steps, labels: ['buzón'] });
      await this.storage.put('avisado', this.expires);
    }

    return 204;
  }

  async #create(report) {
    const seen = add({ times: 0, closed: 0, versions: {}, systems: {}, formats: {}, newest: report.version }, report);
    const issue = await this.#github('POST', '/issues', { title: title(report), body: body(report, seen), labels: [report.text ? 'mensaje' : 'fallo'] });
    if (report.id) await this.storage.put('fallo:' + report.id, { issue: issue.number, first: report, seen });
  }

  async #again(known, report) {
    const back = isNewer(report.version, known.seen.newest);
    const seen = add(known.seen, report);
    const issue = await this.#github('PATCH', `/issues/${known.issue}`, { body: body(known.first, seen) });
    // Si ya se dio por arreglado y vuelve en una versión posterior a las que lo tenían, no estaba arreglado.
    if (back && issue.state === 'closed') await this.#github('PATCH', `/issues/${known.issue}`, { state: 'open' });
    await this.storage.put('fallo:' + report.id, { ...known, seen });
  }

  async #github(method, path, content) {
    const answer = await fetch(`${this.env.GITHUB_API ?? 'https://api.github.com'}/repos/${this.env.REPOSITORIO}${path}`, {
      method,
      headers: { authorization: `Bearer ${this.env.LLAVE_GITHUB}`, accept: 'application/vnd.github+json', 'x-github-api-version': '2022-11-28', 'user-agent': 'TeXSync-buzon', 'content-type': 'application/json' },
      body: content && JSON.stringify(content),
    });
    if (!answer.ok) throw new Error(`GitHub contestó ${answer.status} a ${method} ${path}`);
    this.expires = answer.headers.get('github-authentication-token-expiration')?.slice(0, 10); // Sin él, la llave no vence.
    return answer.json();
  }
}

function add(seen, report) {
  const one = (group, name) => ({ ...group, [name]: (group[name] ?? 0) + 1 });
  return {
    times: seen.times + 1,
    closed: seen.closed + (report.closed ? 1 : 0),
    versions: one(seen.versions, report.version),
    systems: one(seen.systems, report.system),
    formats: one(seen.formats, report.format),
    newest: isNewer(report.version, seen.newest) ? report.version : seen.newest,
  };
}

export default {
  async fetch(request, env) {
    if (request.method !== 'POST') return new Response('El buzón de TeXSync recibe reportes de fallos anónimos.\n', { status: request.method === 'GET' ? 200 : 405 });
    if (!(Number(request.headers.get('content-length') ?? Infinity) <= MAX_BYTES)) return new Response(null, { status: 413 });
    let report = null;
    try {
      report = read(JSON.parse(await request.text()));
    } catch {
      // No es JSON.
    }

    if (!report) return new Response(null, { status: 400 });
    const box = env.BUZON.get(env.BUZON.idFromName('uno'));
    return box.fetch('https://buzon/', { method: 'POST', headers: { 'x-de': request.headers.get('cf-connecting-ip') ?? '' }, body: JSON.stringify(report) });
  },

  /** Cada semana, por si no llega ningún reporte. */
  async scheduled(_event, env) {
    await env.BUZON.get(env.BUZON.idFromName('uno')).fetch('https://buzon/llave');
  },
};
